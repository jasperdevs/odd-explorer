using OddExplorer.Explorer;
using OddExplorer.Files;
using Xunit;

namespace OddExplorer.Tests;

/// <summary>A key that is pressed right after something else happened must never hit a file that nobody meant.</summary>
public class WrongFileTests
{
    private static void With(string folder, Action<ExplorerWindow, MadeUpFiles> test) => AppThread.Run(() =>
    {
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        using var files = new MadeUpFiles();
        var window = new ExplorerWindow(files.Space, [Location.Folder(files.PathOf(folder))]);
        window.Show();
        try
        {
            AppThread.Until(() => window.Active.Items.Count > 2 && !window.Active.IsLate, "The folder did not come.");
            AppThread.Settle();
            test(window, files);
        }
        finally
        {
            window.Close();
            AppThread.Settle();
        }
    });

    private static Item[] FilesOf(ExplorerWindow window) => [.. window.Active.Items.Items.Where(item => !item.IsFolder)];
    private static void Finished(MadeUpFiles files, int jobs) => AppThread.Until(() => files.Space.Jobs.All.Count >= jobs && files.Space.Jobs.All.All(job => job.IsFinished), "The job did not end.");

    [Fact]
    public void AfterANoTheSameFileIsStillChosen() => With("Documents/Taxes", (window, files) =>
    {
        var first = FilesOf(window)[0];
        window.Active.Items.Select([first]);
        window.AnswerForTests = question => question.Answer(Choice.Cancel);
        window.Commands.Delete(forever: true);
        Finished(files, 1);
        AppThread.Wait(200);
        Assert.True(File.Exists(first.Path));
        Assert.Same(first, Assert.Single(window.Active.Chosen));
    });

    [Fact]
    public void AfterDeletingTheNextOneIsChosen() => With("Documents/Taxes", (window, files) =>
    {
        var all = FilesOf(window);
        window.Active.Items.Select([all[0]]);
        window.Commands.Delete();
        Finished(files, 1);
        AppThread.Until(() => window.Active.Chosen is [var now] && now == all[1], "The next one is not chosen.");
    });

    [Fact]
    public void WhoChoseSomethingElseKeepsIt() => With("Documents/Taxes", (window, files) =>
    {
        var pane = window.Active;
        var (before, mine) = (FilesOf(window)[0], FilesOf(window)[1]);
        pane.Items.Select([before]);
        pane.SelectWhenThere(["Pasted.txt"]);
        pane.Items.Select([mine]);
        File.WriteAllText(files.PathOf("Documents/Taxes/Pasted.txt"), "");
        AppThread.Until(() => pane.Items.Items.Any(item => item.Name == "Pasted.txt"), "The new file is not shown.");
        AppThread.Wait(200);
        Assert.Same(mine, Assert.Single(pane.Chosen));
        // And without that it is chosen.
        pane.SelectWhenThere(["Second.txt"]);
        File.WriteAllText(files.PathOf("Documents/Taxes/Second.txt"), "");
        AppThread.Until(() => pane.Chosen is [{ Name: "Second.txt" }], "The new file is not chosen.");
    });

    /// <summary>Many pasted files do not come at once. A key right after hits all of them or nothing.</summary>
    [Fact]
    public void AllThatWasPastedIsChosenAlsoWhenItComesInParts() => With("Documents/Taxes", (window, files) =>
    {
        var pane = window.Active;
        void Make(string name) => File.WriteAllText(files.PathOf("Documents/Taxes/" + name), "");
        string[] names = ["New 1.txt", "New 2.txt", "New 3.txt"];
        pane.SelectWhenThere(names);
        for (int i = 0; i < names.Length; i++)
        {
            Make(names[i]);
            AppThread.Until(() => pane.Chosen.Count == i + 1, $"{names[i]} is not chosen.");
        }

        // Who chooses only one of them meanwhile keeps that.
        string[] more = ["More 1.txt", "More 2.txt", "More 3.txt"];
        pane.SelectWhenThere(more);
        Make(more[0]);
        Make(more[1]);
        AppThread.Until(() => pane.Chosen.Count == 2, "The first two are not chosen.");
        pane.Items.Select([pane.Items.Items.First(item => item.Name == more[0])]);
        Make(more[2]);
        AppThread.Until(() => pane.Items.Items.Any(item => item.Name == more[2]), "The last one did not come.");
        AppThread.Wait(200);
        Assert.Equal(more[0], Assert.Single(pane.Chosen).Name);
    });

    [Fact]
    public void EscapeInTheFilesEndsTheFilter() => With("Documents/Taxes", (window, _) =>
    {
        var pane = window.Active;
        int all = pane.Items.Count;
        pane.Narrow();
        pane.NarrowBar.Box.Text = "overview";
        AppThread.Until(() => pane.Items.Count == 1, "It is not filtered.");
        pane.FocusItems();
        AppThread.Press(window, "Escape");
        AppThread.Until(() => pane.Items.Count == all && !pane.NarrowBar.IsOpen, "The filter is still there.");
    });

    [Fact]
    public void TheNameThatIsBeingTypedStays() => With("Documents/Taxes", (window, files) =>
    {
        var (items, all) = (window.Active.Items, FilesOf(window));
        items.StartRename(all[1]);
        items.RenameBox!.Text = "Half typ";
        // The answer for the file before comes late, once good and once bad.
        window.Commands.RenameTo(window.Active, items, all[0], "Good.txt");
        AppThread.Until(() => File.Exists(files.PathOf("Documents/Taxes/Good.txt")), "It was not renamed.");
        window.Commands.RenameTo(window.Active, items, all[2], "");
        AppThread.Wait(400);
        Assert.Equal("Half typ", items.RenameBox?.Text);
    });

    [Fact]
    public void ACopyThatEndsLeavesTheFilterAlone() => With("Documents/Taxes", (window, files) =>
    {
        var pane = window.Active;
        pane.Narrow();
        var bar = pane.Children.OfType<NarrowBar>().Single();
        if (!bar.Box.IsKeyboardFocusWithin)
            Assert.Skip("The system does not give the keyboard to a window here.");
        bar.Box.Text = "2025";
        pane.SelectWhenThere(["Something else.txt"]);
        Assert.True(bar.IsOpen);
        Assert.Equal("2025", bar.Text);
    });

    [Fact]
    public void AFolderThatIsGoneShowsNoFiles() => With("Documents", (window, files) =>
    {
        string many = Directory.CreateDirectory(files.PathOf("Documents/Many")).FullName;
        for (int i = 0; i < 800; i++)
            File.WriteAllText(Path.Combine(many, $"{i}.txt"), "");
        window.Active.Go(Location.Folder(many));
        AppThread.Until(() => window.Active.Items.Count == 800, "The files did not come.");
        window.Active.Use(window.Active.View with { Descending = true });
        Directory.Delete(many, recursive: true);
        AppThread.Until(() => window.Active.Items.Count == 0 || window.Active.Folder != many, "Files are shown that are not there.");
        AppThread.Wait(300);
        Assert.True(window.Active.Items.Count == 0 || window.Active.Folder != many);
    });

    [Fact]
    public void AWindowThatWasATabKnowsTheWayBack() => With("Documents/Taxes", (window, files) =>
    {
        window.Active.Go(Location.Folder(files.PathOf("Documents/Letters")));
        AppThread.Until(() => !window.Active.IsLate, "It did not open.");
        string chosen = window.Active.Items.Items[0].Name;
        window.Active.Items.Select([window.Active.Items.Items[0]]);
        window.AddTab(Location.Home);
        ExplorerWindow? made = null;
        window.NewWindowRequested += (place, _, _, tab) =>
        {
            made = new ExplorerWindow(files.Space, [place]);
            made.TakePast(tab!);
            made.Show();
        };
        window.MoveToWindow(window.Tabs[0], null);
        try
        {
            AppThread.Until(() => made is { Active: { IsLate: false, Chosen.Count: 1 } }, "It is not chosen in the new window.");
            Assert.Equal(chosen, made!.Active.Chosen[0].Name);
            Assert.Equal(["Taxes"], made.Active.Past(forward: false).Select(one => one.Place.Title));
        }
        finally
        {
            made?.Close();
        }
    });
}
