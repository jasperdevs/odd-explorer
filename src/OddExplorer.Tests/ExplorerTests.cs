using System.Diagnostics;
using System.Windows.Input;
using OddExplorer.Explorer;
using OddExplorer.Files;
using Xunit;

namespace OddExplorer.Tests;

/// <summary>The explorer window, used the way a person does. Only made-up files, with a clipboard and a trash of their own.</summary>
public class ExplorerTests
{
    private static void With(string folder, Action<ExplorerWindow, MadeUpFiles> test) => AppThread.Run(() =>
    {
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        using var files = new MadeUpFiles();
        var window = new ExplorerWindow(files.Space, [Location.Folder(files.PathOf(folder))]);
        window.Show();
        try
        {
            AppThread.Until(() => window.Active.Items.Count > 0, "The folder stayed empty.");
            test(window, files);
        }
        finally
        {
            window.Close();
            AppThread.Settle();
        }
    });

    private static string[] Names(ExplorerWindow window) => [.. window.Active.Items.Items.Select(item => item.Name)];

    private static void Choose(ExplorerWindow window, params string[] names)
    {
        AppThread.Until(() => names.All(Names(window).Contains), "Not there: " + string.Join(", ", names));
        window.Active.Items.Select(window.Active.Items.Items.Where(item => names.Contains(item.Name)));
    }

    private static void GoTo(ExplorerWindow window, string path)
    {
        window.Active.Go(Location.Folder(path));
        AppThread.Until(() => window.Active.Folder == path && window.Active.Items.Count > 0, "The other folder did not open.");
    }

    private static void Idle(MadeUpFiles files) => AppThread.Until(() => files.Space.Jobs.All.All(job => job.IsFinished), "Something is still being done.");

    [Fact]
    public void CopyPasteAndUndo() => With("Documents/Taxes", (window, files) =>
    {
        const string name = "Invoice 2026-02 Lindner.txt";
        Choose(window, name);
        window.Commands.Copy(cut: false);
        GoTo(window, files.PathOf("Documents/Letters"));
        window.Commands.Paste();
        string there = files.PathOf("Documents/Letters/" + name);
        AppThread.Until(() => File.Exists(there) && window.Active.Chosen is [{ Name: name }], "The copy is not there, or not chosen.");
        Assert.True(File.Exists(files.PathOf("Documents/Taxes/" + name)));
        Idle(files);
        window.Commands.Undo();
        AppThread.Until(() => !File.Exists(there) && !Names(window).Contains(name), "Undo left the copy there.");
        Assert.True(File.Exists(files.PathOf("Documents/Taxes/" + name)));
        Idle(files);
        window.Commands.Redo();
        AppThread.Until(() => File.Exists(there), "It was not done again.");
    });

    [Fact]
    public void CutPasteMovesAndUndoMovesBack() => With("Documents/Taxes", (window, files) =>
    {
        Choose(window, "Invoice 2026-02 Lindner.txt", "Invoices overview.csv");
        window.Commands.Copy(cut: true);
        GoTo(window, files.PathOf("Projects/weather-station"));
        window.Commands.Paste();
        AppThread.Until(() => window.Active.Chosen.Count == 2, "Both are not there.");
        Idle(files);
        Assert.False(File.Exists(files.PathOf("Documents/Taxes/Invoices overview.csv")));
        window.Commands.Undo();
        AppThread.Until(() => File.Exists(files.PathOf("Documents/Taxes/Invoices overview.csv")) && File.Exists(files.PathOf("Documents/Taxes/Invoice 2026-02 Lindner.txt")), "They did not come back.");
        AppThread.Until(() => !Names(window).Contains("Invoices overview.csv"), "It is still shown.");
    });

    [Fact]
    public void DeleteGoesToTheTrashAndUndoBringsItBack() => With("Documents/Taxes", (window, files) =>
    {
        const string name = "Invoice 2026-02 Lindner.txt";
        string path = files.PathOf("Documents/Taxes/" + name), before = File.ReadAllText(path);
        Choose(window, name);
        Assert.True(window.Press(OperatingSystem.IsMacOS() ? Key.Back : Key.Delete, OperatingSystem.IsMacOS() ? ModifierKeys.Control : ModifierKeys.None));
        AppThread.Until(() => !Names(window).Contains(name), "It is still shown.");
        Assert.Single(files.Trash.List());
        // What came after it is chosen, to go on from there.
        AppThread.Until(() => window.Active.Chosen is [{ Name: "Invoice 2026-03 Lindner.txt" }], "Nothing is chosen after it.");
        Idle(files);
        window.Commands.Undo();
        AppThread.Until(() => Names(window).Contains(name), "It did not come back.");
        Assert.Equal(before, File.ReadAllText(path));
        Assert.Empty(files.Trash.List());
    });

    [Fact]
    public void ReplacingAsksAndUndoBringsTheOldOneBack() => With("Documents/Taxes", (window, files) =>
    {
        const string name = "Invoice 2026-02 Lindner.txt";
        string there = files.PathOf("Documents/Letters/" + name);
        File.WriteAllText(there, "an older one");
        Choose(window, name);
        window.Commands.Copy(cut: false);
        GoTo(window, files.PathOf("Documents/Letters"));
        var asked = new List<Question>();
        window.AnswerForTests = question => { asked.Add(question); question.Answer(Choice.Replace); };
        window.Commands.Paste();
        AppThread.Until(() => asked.Count > 0, "Nobody was asked.");
        Idle(files);
        Assert.StartsWith("Invoice", File.ReadAllText(there));
        Assert.Equal(QuestionKind.Exists, Assert.Single(asked).Kind);
        window.Commands.Undo();
        Idle(files);
        Assert.Equal("an older one", File.ReadAllText(there));
    });

    [Fact]
    public void RenameKeepsTheChoiceAndRefusesTakenNames() => With("Documents/Taxes", (window, files) =>
    {
        Choose(window, "Invoices overview.csv");
        window.Commands.RenameTo(window.Active.Chosen[0], "Invoice 2026-02 Lindner.txt");
        Assert.Contains("already", window.Said);
        window.Commands.RenameTo(window.Active.Chosen[0], "All of them.csv");
        AppThread.Until(() => window.Active.Chosen is [{ Name: "All of them.csv" }], "The new name is not there.");
        Idle(files);
        window.Commands.RenameTo(window.Active.Chosen[0], "ALL OF THEM.csv"); // the same letters in capitals
        AppThread.Until(() => Names(window).Contains("ALL OF THEM.csv"), "Capitals did not change.");
        Assert.Equal(3, window.Active.Items.Count);
    });

    [Fact]
    public void ANewFolderCanBeNamedAtOnce() => With("Documents/Taxes", (window, files) =>
    {
        window.Commands.NewFolder();
        AppThread.Until(() => window.Active.Items.IsRenaming, "It did not ask for a name.");
        Assert.True(Directory.Exists(files.PathOf("Documents/Taxes/New folder")));
        Assert.Equal("New folder", window.Active.Items.Items[0].Name); // folders first
    });

    [Fact]
    public void UpAndBackRemember() => With("Documents/Taxes", (window, files) =>
    {
        Choose(window, "Invoices overview.csv");
        window.Active.Up();
        AppThread.Until(() => window.Active.Chosen is [{ Name: "Taxes" }], "Going up did not choose the folder one came from.");
        window.Active.Back();
        AppThread.Until(() => window.Active.Chosen is [{ Name: "Invoices overview.csv" }], "Going back lost what was chosen.");
        window.Active.Forward();
        AppThread.Until(() => window.Active.Folder == files.PathOf("Documents"), "Forward did not go forward.");
    });

    [Fact]
    public void TabsCloseAndOpenAgain() => With("Documents/Taxes", (window, files) =>
    {
        window.AddTab(Location.Folder(files.PathOf("Pictures")));
        window.AddTab(Location.Folder(files.PathOf("Music")), inBack: true);
        Assert.Equal(["Taxes", "Pictures", "Music"], window.Tabs.Select(tab => tab.Active.Place.Title));
        Assert.Equal(files.PathOf("Pictures"), window.Active.Folder);
        window.CloseTab(1);
        Assert.Equal(files.PathOf("Music"), window.Active.Folder);
        window.ReopenTab();
        Assert.Equal(files.PathOf("Pictures"), window.Active.Folder);
        window.OpenBeside(Location.Folder(files.PathOf("Videos")));
        window.Close();
        var saved = files.Space.Explorer.Tabs;
        Assert.Equal(3, saved.Count);
        Assert.Contains(saved, tab => tab.Right is not null);
        var again = new ExplorerWindow(files.Space);
        again.Show();
        Assert.Equal([files.PathOf("Taxes"), files.PathOf("Music"), files.PathOf("Pictures")], again.Tabs.Select(tab => files.PathOf(tab.Panes.First().Place.Title)));
        Assert.Equal(files.PathOf("Videos"), again.Tabs[2].Panes.Last().Folder);
        again.Close();
    });

    [Fact]
    public void TwoSidesCopyToTheOther() => With("Documents/Taxes", (window, files) =>
    {
        Choose(window, "Invoices overview.csv");
        var left = window.Active;
        window.OpenBeside(Location.Folder(files.PathOf("Documents/Letters")));
        Assert.True(window.HasTwoSides);
        Assert.Same(left, window.Other);
        window.Press(Key.F6, ModifierKeys.None);
        Assert.Same(left, window.Active);
        Assert.True(window.Press(Key.F5, ModifierKeys.Shift));
        AppThread.Until(() => window.Other!.Items.Items.Any(item => item.Name == "Invoices overview.csv"), "It is not on the other side.");
        Assert.True(File.Exists(files.PathOf("Documents/Taxes/Invoices overview.csv")));
    });

    [Fact]
    public void SearchingAndComingBack() => With("Documents/Taxes", (window, files) =>
    {
        Choose(window, "Invoices overview.csv");
        window.SearchBox.Text = "2026-03";
        AppThread.Until(() => window.Active.Place.Kind == PageKind.Search && window.Active.Items.Items is [{ Name: "Invoice 2026-03 Lindner.txt" }], "The folder was not searched, or a number was taken for a typing mistake.");
        window.SearchBox.Text = "sunset"; // not in this folder
        AppThread.Until(() => window.Active.Items.Count == 0, "Something outside of the folder was found.");
        window.SearchBox.Text = "";
        AppThread.Until(() => window.Active.Folder == files.PathOf("Documents/Taxes") && window.Active.Chosen is [{ Name: "Invoices overview.csv" }], "Emptying the box did not go back.");
    });

    [Fact]
    public void WhatOthersDoShowsUp() => With("Documents/Taxes", (window, files) =>
    {
        string path = files.PathOf("Documents/Taxes/From another program.txt");
        File.WriteAllText(path, "x");
        AppThread.Until(() => Names(window).Contains("From another program.txt"), "A new file did not show up.");
        File.Move(path, files.PathOf("Documents/Taxes/Another name.txt"));
        AppThread.Until(() => Names(window).Contains("Another name.txt") && !Names(window).Contains("From another program.txt"), "The new name did not show up.");
        File.Delete(files.PathOf("Documents/Taxes/Another name.txt"));
        AppThread.Until(() => window.Active.Items.Count == 3, "It is still shown.");
    });

    [Fact]
    public void AFolderThatGoesAwayIsLeft() => With("Documents/Taxes", (window, files) =>
    {
        Directory.Move(files.PathOf("Documents/Taxes"), files.PathOf("Documents/Taxes of before"));
        AppThread.Until(() => window.Active.Items.Count == 0 || window.Active.Folder == files.PathOf("Documents"), "It still shows a folder that is gone.");
        Assert.True(window.IsVisible);
    });

    [Fact]
    public void AHundredThousandFilesScroll() => With("Documents/Taxes", (window, files) =>
    {
        var many = Enumerable.Range(0, 100_000).Select(i => new Item(files.Root, new Entry($"File {i * 7919 % 100_000}.txt", i, 0, 0, EntryFlags.None))).ToArray();
        var clock = Stopwatch.StartNew();
        var arranged = Arranger.Arrange([.. many.Select(item => new Arranger.Copy(item, item.Entry, item.Size))], new ViewSettings(), showHidden: false, foldersFirst: true, DateTime.UtcNow);
        long sorting = clock.ElapsedMilliseconds;
        Assert.Equal("File 2.txt", arranged.Items[2].Name); // 2 comes before 10
        clock.Restart();
        var items = window.Active.Items;
        items.Show(arranged, new ViewSettings(), fromTop: true);
        AppThread.Settle();
        long showing = clock.ElapsedMilliseconds;
        Assert.InRange(items.Cells.Count(), 5, 80);
        items.Select([arranged.Items[99_999]]);
        AppThread.Settle();
        Assert.Contains(items.Cells, cell => cell.Item == arranged.Items[99_999]);
        Assert.InRange(items.Cells.Count(), 5, 80);
        // Far from what it takes, so that a busy computer does not fail it.
        Assert.True(sorting < 8000 && showing < 3000, $"Sorting took {sorting} ms, showing {showing} ms.");
    });

    [Fact]
    public void DroppingKnowsWhatWouldHappen() => With("Documents/Taxes", (window, files) =>
    {
        string taxes = files.PathOf("Documents/Taxes"), file = Path.Combine(taxes, "Invoices overview.csv");
        Assert.Null(Commands.WishFor(taxes, [file], null)); // it is there already
        Assert.Equal(DropWish.Copy, Commands.WishFor(taxes, [file], DropWish.Copy)); // a second one, when that is wanted
        Assert.Equal(DropWish.Move, Commands.WishFor(files.PathOf("Music"), [file], null));
        Assert.Null(Commands.WishFor(taxes, [files.PathOf("Documents")], DropWish.Move)); // into itself
        Assert.Null(Commands.WishFor(taxes, [taxes], DropWish.Copy));
        Assert.Equal(DropWish.Link, Commands.WishFor(files.PathOf("Music"), [file], DropWish.Link));
    });

    [Fact]
    public void ManyGetNewNames() => With("Pictures/2026 Lake trip", (window, files) =>
    {
        window.Active.Items.SelectAll();
        var items = window.Active.Chosen;
        files.Space.Jobs.RenameMany([.. items.Select((item, i) => (item.Path, $"Lake {i + 1}.png"))]);
        AppThread.Until(() => Names(window).SequenceEqual(["Lake 1.png", "Lake 2.png"]), "They have other names.");
        Idle(files);
        window.Commands.Undo();
        AppThread.Until(() => Names(window).Contains("Sunset from the boat.png"), "Undo did not bring the old names back.");
    });

    [Fact]
    public void TheAddressTakesWhatPeopleType() => With("Documents/Taxes", (window, files) =>
    {
        string here = files.PathOf("Documents/Taxes");
        Assert.Equal(files.PathOf("Documents"), Location.Read("..", here));
        Assert.Equal(files.PathOf("Music"), Location.Read("\"" + files.PathOf("Music") + "\"", here));
        Assert.Equal(files.Root, Location.Read("~", here));
        window.Press(Key.L, ModifierKeys.Control);
        Assert.True(window.Address.IsTyping);
        Assert.Equal(here, window.Address.Box.Text);
    });
}

/// <summary>What is drawn when a system has no icons.</summary>
public class PlainIconTests
{
    [Fact]
    public void AFolderAndAPageAreThereInEverySize()
    {
        foreach (int size in (int[])[16, 20, 48, 96])
        {
            foreach (bool isFolder in (bool[])[true, false])
            {
                var icon = PlainIcons.Draw(isFolder, size);
                Assert.Equal(size * size * 4, icon.Bgra.Length);
                Assert.Equal(0, icon.Bgra[3]); // the corner is empty
                Assert.Equal(255, icon.Bgra[(size / 2 * size + size / 2) * 4 + 3]);
                for (int i = 0; i < icon.Bgra.Length; i += 4)
                    Assert.True(icon.Bgra[i] <= icon.Bgra[i + 3] && icon.Bgra[i + 1] <= icon.Bgra[i + 3] && icon.Bgra[i + 2] <= icon.Bgra[i + 3]);
                if (Environment.GetEnvironmentVariable("ODDEXPLORER_TEST_PICTURES") is { Length: > 0 } folder)
                    File.WriteAllBytes(Path.Combine(folder, $"plain-{(isFolder ? "folder" : "page")}-{size}.bgra"), icon.Bgra);
            }
        }
    }
}
