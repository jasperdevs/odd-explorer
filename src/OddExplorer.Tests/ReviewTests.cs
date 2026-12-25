using System.Windows;
using DragDropEffects = System.Windows.DragDropEffects;
using System.Windows.Input;
using OddExplorer.Explorer;
using OddExplorer.Services;
using OddSnap.Services;
using Xunit;

namespace OddExplorer.Tests;

/// <summary>Faults that somebody found by using it, so that they stay away.</summary>
public class ReviewTests
{
    private const DragDropEffects Copy = DragDropEffects.Copy, Move = DragDropEffects.Move, Link = DragDropEffects.Link, All = Copy | Move | Link;

    [Fact]
    public void OnlyCopyMeansThatTheFileStays()
    {
        Assert.Equal(DropWish.Copy, Drops.Possible(DropWish.Move, Copy, ours: false));
        Assert.Equal(DropWish.Copy, Drops.Possible(DropWish.Ask, Copy, ours: false));
        Assert.Equal(DropWish.Move, Drops.Possible(DropWish.Move, All, ours: false));
        Assert.Null(Drops.Possible(DropWish.Copy, Link, ours: false));
        Assert.Equal(DropWish.Move, Drops.Possible(DropWish.Move, Copy, ours: true));
    }

    [Fact]
    public void NobodyIsToldThatFilesWereMoved()
    {
        foreach (DropWish wish in Enum.GetValues<DropWish>())
            for (int allowed = 0; allowed < 8; allowed++)
                Assert.Equal(DragDropEffects.None, Drops.Answered(wish, (DragDropEffects)allowed) & Move);
        Assert.Equal(Copy, Drops.Answered(DropWish.Move, All));
        Assert.Equal(Move, Drops.Shown(DropWish.Move, All));
        Assert.Equal(DragDropEffects.None, Drops.Shown(null, All));
    }

    [Fact]
    public void EveryDriveHasAName()
    {
        Assert.Equal("Computer", KnownPlaces.Named("/"));
        Assert.All(new KnownPlaces().Drives(), drive => Assert.NotEmpty(drive.Name));
    }

    [Theory]
    [InlineData(@"Could not find a part of the path 'C:\Users\ada\Divorce papers\a.txt'.")]
    [InlineData(@"Access to C:\Users\ada\Divorce papers is denied")]
    [InlineData("The JSON value could not be read. Path: $['/home/ada/Divorce papers'].View")]
    [InlineData("no such file: /home/ada/Divorce papers")]
    [InlineData(@"\\server\Divorce papers is offline")]
    [InlineData("“Divorce papers” is gone")]
    public void TheLogHasNoNames(string message)
    {
        string entry = AppDiagnostics.Entry("ERROR", "test", message, new IOException(message, new InvalidOperationException(message)));
        Assert.DoesNotContain("Divorce", entry, StringComparison.Ordinal);
        Assert.DoesNotContain("ada", entry, StringComparison.Ordinal);
        Assert.Contains("System.IO.IOException", entry, StringComparison.Ordinal);
    }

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

    private static void Choose(ExplorerWindow window, string name) => window.Active.Items.Select(window.Active.Items.Items.Where(item => item.Name == name));

    [Fact]
    public void WhatWasSkippedCanBePastedAgain() => With("Documents/Taxes", (window, files) =>
    {
        const string name = "Invoice 2026-02 Lindner.txt";
        File.WriteAllText(files.PathOf("Documents/Letters/" + name), "another");
        Choose(window, name);
        window.Commands.Copy(cut: true);
        window.Active.Go(Location.Folder(files.PathOf("Documents/Letters")));
        AppThread.Until(() => window.Active.Items.Items.Any(item => item.Name == name), "The other folder did not open.");
        int asked = 0;
        window.AnswerForTests = question => { asked++; question.Answer(OddExplorer.Files.Choice.Skip); };
        window.Commands.Paste();
        AppThread.Until(() => asked > 0 && files.Space.Jobs.All.All(job => job.IsFinished), "The question was not answered.");
        AppThread.Wait(200);
        Assert.True(File.Exists(files.PathOf("Documents/Taxes/" + name)));
        Assert.NotNull(files.Clipboard.Get());
        // Without the other one it works, and then there is nothing left to paste.
        File.Delete(files.PathOf("Documents/Letters/" + name));
        window.Commands.Paste();
        AppThread.Until(() => files.Clipboard.Get() is null, "What was moved can still be pasted.");
        Assert.False(File.Exists(files.PathOf("Documents/Taxes/" + name)));
    });

    [Fact]
    public void PuttingBackCanBeUndone() => With("Documents/Taxes", (window, files) =>
    {
        string path = files.PathOf("Documents/Taxes/Invoice 2026-02 Lindner.txt");
        files.Space.Jobs.Delete([path]);
        AppThread.Until(() => files.Trash.List().Count == 1 && !File.Exists(path), "It was not deleted.");
        window.Active.Go(Location.Trash);
        AppThread.Until(() => window.Active.Items.Count == 1, "The trash is not shown.");
        window.RestoreTrashed(window.Active, window.Active.Items.Items);
        AppThread.Until(() => File.Exists(path) && window.Active.Items.Count == 0, "It is not back.");
        window.Commands.Undo();
        AppThread.Until(() => !File.Exists(path) && files.Trash.List().Count == 1, "Undo did not work.");
    });

    [Fact]
    public void AWrongNameStaysToBeMadeRight() => With("Documents/Taxes", (window, files) =>
    {
        const string name = "Invoice 2026-02 Lindner.txt";
        Choose(window, name);
        var item = window.Active.Items.Current!;
        window.Commands.RenameTo(item, "a/b.txt");
        AppThread.Until(() => window.Active.Items.RenameBox?.Text == "a/b.txt", "What was typed is gone.");
        Assert.True(File.Exists(files.PathOf("Documents/Taxes/" + name)));
    });

    [Fact]
    public void HalfAWindowKeepsDateAndSize() => With("Documents", (window, files) =>
    {
        var list = window.Active.Items;
        Assert.Contains(list.Header.Shown, column => column.Key == SortKey.Kind);
        window.OpenBeside(Location.Folder(files.PathOf("Pictures")));
        AppThread.Settle();
        Assert.Equal([SortKey.Name, SortKey.Modified, SortKey.Size], list.Header.Shown.Select(column => column.Key));
        Assert.Equal(list.ActualWidth, list.Header.Shown.Sum(column => column.Width), 40.0);
    });

    [Fact]
    public void ManyFoldersOpenOnlyAFewTabs() => With("Documents/Taxes", (window, files) =>
    {
        string many = files.PathOf("Many");
        for (int i = 0; i < 40; i++)
            Directory.CreateDirectory(Path.Combine(many, "Folder " + i));
        window.Active.Go(Location.Folder(many));
        AppThread.Until(() => window.Active.Items.Count == 40, "The folders are not there.");
        window.Active.Items.SelectAll();
        window.Active.Items.OpenChosen(elsewhere: false);
        Assert.Equal(16, window.Tabs.Count);
    });

    [Fact]
    public void ANewFolderInColumnsCanBeNamed() => With("Documents/Taxes", (window, files) =>
    {
        window.Active.Use(window.Active.View with { View = ViewKind.Columns });
        AppThread.Until(() => window.Active.Items.Count > 0, "The column stayed empty.");
        window.Commands.NewFolder();
        AppThread.Until(() => window.Active.Lists.Any(list => list.IsRenaming), "The new folder can't be named.");
        Assert.True(Directory.Exists(files.PathOf("Documents/Taxes/New folder")));
    });

    [Fact]
    public void TabsAreKeptWhenAnEmptyWindowClosesLast() => AppThread.Run(() =>
    {
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        using var files = new MadeUpFiles();
        var first = new ExplorerWindow(files.Space, [Location.Folder(files.PathOf("Documents")), Location.Folder(files.PathOf("Pictures"))]);
        first.Show();
        var second = new ExplorerWindow(files.Space, [Location.Home]);
        second.Show();
        first.Close();
        second.Close();
        AppThread.Settle();
        Assert.Equal(2, files.Space.Explorer.Tabs.Count);
    });

    [Fact]
    public void FilesGoToTheColumnUnderTheMouse() => With("Documents", (window, files) =>
    {
        window.Active.Use(window.Active.View with { View = ViewKind.Columns });
        AppThread.Until(() => window.Active.Items.Items.Any(item => item.Name == "Taxes"), "The column stayed empty.");
        window.Active.Items.Select([window.Active.Items.Items.First(item => item.Name == "Taxes")]);
        AppThread.Until(() => window.Active.Lists.Count() == 3 && window.Active.Lists.Last().Count > 0, "The second column stayed empty.");
        var (first, second) = (window.Active.Lists.ElementAt(1), window.Active.Lists.Last());
        string[] one = [second.Items.First(item => !item.IsFolder).Path];
        Assert.Equal(DropWish.Move, first.WhatWouldHappen!(null, one, null));
        Assert.Null(second.WhatWouldHappen!(null, one, null));
    });

    [Fact]
    public void TypingAPlaceGoesOnWhenADriveComes() => With("Documents", (window, _) =>
    {
        window.Address.StartTyping();
        window.Address.Box.Text = "C:/half a pa";
        window.Address.Show(Location.Folder(window.Active.Folder!));
        Assert.True(window.Address.IsTyping);
        Assert.Equal("C:/half a pa", window.Address.Box.Text);
        window.Address.Show(Location.Home);
        Assert.False(window.Address.IsTyping);
    });

    [Fact]
    public void WhatIsInTheTrashIsNotTheFileAtItsOldPlace()
    {
        var entry = new Files.Entry("a.txt", 1, 0, 0, Files.EntryFlags.None);
        Assert.Equal("/trash/1", new Item("/old", entry) { Trashed = new Files.TrashedItem("/trash/1", "/old/a.txt", DateTime.UtcNow, entry) }.ContentPath);
        var plain = new Item("/old", entry);
        Assert.Equal(plain.Path, plain.ContentPath);
    }

    [Fact]
    public void UninstallingTakesAllButWhatWasCutOff()
    {
        string folder = Directory.CreateTempSubdirectory("oddexplorer-test").FullName;
        string journal = Path.Combine(folder, "journal");
        void Fill()
        {
            Directory.CreateDirectory(Path.Combine(folder, "logs"));
            File.WriteAllText(Path.Combine(folder, "logs", "a.log"), "");
            File.WriteAllText(Path.Combine(folder, "settings.json"), "");
            Directory.CreateDirectory(journal);
            File.WriteAllText(Path.Combine(journal, "1.step"), "");
        }

        Fill();
        AppStoragePaths.Remove(folder);
        Assert.False(Directory.Exists(folder));
        Fill();
        File.WriteAllText(Path.Combine(journal, "2.job"), "");
        AppStoragePaths.Remove(folder);
        Assert.Equal([journal], Directory.GetFileSystemEntries(folder));
        Directory.Delete(folder, recursive: true);
    }
}
