using System.Windows.Input;
using OddExplorer.Explorer;
using OddExplorer.Files;
using Xunit;

namespace OddExplorer.Tests;

/// <summary>What people do without thinking because every explorer lets them.</summary>
public class HabitTests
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

    [Fact]
    public void PicturesGetLargerStepByStepAndRowsComeBack()
    {
        var view = new ViewSettings();
        var seen = new List<(ViewKind, int)>();
        while (view.Resized(1) is { } larger)
            seen.Add(((view = larger).View, view.GridSize));
        Assert.Equal([(ViewKind.List, 96), (ViewKind.Grid, 64), (ViewKind.Grid, 96), (ViewKind.Grid, 144), (ViewKind.Grid, 208)], seen);
        for (int i = 0; i < 5; i++)
            view = view.Resized(-1)!;
        Assert.Equal(ViewKind.Details, view.View);
        Assert.Null(view.Resized(-1));
        Assert.Null(new ViewSettings { View = ViewKind.Columns }.Resized(1));
    }

    [Fact]
    public void AFilterLeavesOnlyWhatFitsAndGoesWithTheFolder() => With("Documents/Taxes", (window, files) =>
    {
        var pane = window.Active;
        int all = pane.Items.Count;
        Assert.True(window.Press(Key.F, ModifierKeys.Control | ModifierKeys.Shift));
        Assert.True(pane.NarrowBar.IsOpen);
        pane.NarrowBar.Box.Text = "LINDN";
        AppThread.Until(() => pane.Items.Count < all, "Nothing was filtered.");
        Assert.All(pane.Items.Items, item => Assert.Contains("lindn", item.Name, StringComparison.OrdinalIgnoreCase));
        pane.NarrowBar.Box.Text = "*.csv";
        AppThread.Until(() => pane.Items.Items.All(item => item.Extension == "csv"), "The pattern was not used.");
        // A new folder is seen, although it does not fit.
        window.Commands.NewFolder();
        AppThread.Until(() => pane.Items.IsRenaming, "The new folder can't be named.");
        Assert.False(pane.NarrowBar.IsOpen);
        AppThread.Until(() => pane.Items.Count == all + 1, "The others did not come back.");
        pane.Narrow();
        pane.NarrowBar.Box.Text = "lindn";
        AppThread.Until(() => pane.Items.Count < all, "Nothing was filtered the second time.");
        string other = files.PathOf("Documents/Letters");
        pane.Go(Location.Folder(other));
        AppThread.Until(() => !pane.IsLate && pane.Folder == other, "The other folder did not open.");
        Assert.False(pane.NarrowBar.IsOpen);
        Assert.Equal(Directory.GetFileSystemEntries(other).Length, pane.Items.Count);
    });

    [Fact]
    public void GroupsCloseAndOpen() => With("Documents/Taxes", (window, _) =>
    {
        var pane = window.Active;
        int all = pane.Items.Count;
        pane.Use(pane.View with { Group = GroupKey.Kind });
        AppThread.Until(() => pane.Items.HasGroups, "There are no groups.");
        pane.Items.SelectAll();
        pane.Items.FoldAll(true);
        Assert.Equal(0, pane.Items.Count);
        Assert.Empty(pane.Items.Chosen); // nothing can be deleted that nobody sees
        window.UpdateLayout();
        pane.Items.FoldAll(false);
        Assert.Equal(all, pane.Items.Count);
    });

    [Fact]
    public void PasteGoesIntoTheChosenFolder() => With("Documents", (window, files) =>
    {
        window.Active.Go(Location.Folder(files.PathOf("Documents/Taxes")));
        AppThread.Until(() => window.Active.Items.Items.Any(item => item.Extension == "csv"), "The folder did not open.");
        window.Active.Items.Select([window.Active.Items.Items.First(item => item.Extension == "csv")]);
        string name = window.Active.Chosen[0].Name;
        window.Commands.Copy(cut: false);
        window.Active.Go(Location.Folder(files.PathOf("Documents")), ["Letters"]);
        AppThread.Until(() => window.Active.Chosen is [{ Name: "Letters" }], "The folder is not chosen.");
        Assert.True(window.Press(Key.V, ModifierKeys.Control | ModifierKeys.Shift));
        AppThread.Until(() => File.Exists(files.PathOf("Documents/Letters/" + name)), "It is not in the chosen folder.");
        Assert.False(File.Exists(files.PathOf("Documents/" + name)));
        AppThread.Until(() => files.Space.Jobs.All.All(job => job.IsFinished), "Something is still being done.");
    });

    [Fact]
    public void OneFileLeavesTheTrashForGood() => With("Documents/Taxes", (window, files) =>
    {
        window.Active.Items.Select(window.Active.Items.Items.Where(item => !item.IsFolder).Take(2));
        window.Commands.Delete();
        AppThread.Until(() => files.Trash.List().Count == 2, "They are not in the trash.");
        window.Active.Go(Location.Trash);
        AppThread.Until(() => !window.Active.IsLate && window.Active.Items.Count == 2, "The trash is not shown.");
        window.Active.Items.Select([window.Active.Items.Items[0]]);
        window.SaysYes = true;
        window.Commands.Delete();
        AppThread.Until(() => window.Active.Items.Count == 1, "It is still there.");
        Assert.Single(files.Trash.List());
    });

    [Fact]
    public void DownloadsStartWithTheNewestAndOnlyPicturesArePictures() => AppThread.Run(() =>
    {
        using var files = new MadeUpFiles();
        var memory = files.Space.Memory;
        AppThread.Until(() => memory.For(files.PathOf("Downloads")).Descending, "The folders of the system were not asked.");
        Assert.Equal((SortKey.Modified, true, GroupKey.Modified), (memory.For(files.PathOf("Downloads")).Sort, memory.For(files.PathOf("Downloads")).Descending, memory.For(files.PathOf("Downloads")).Group));
        Assert.Equal(ViewKind.Grid, memory.For(files.PathOf("Pictures/2026 Lake trip")).View);
        Assert.Equal(ViewKind.Details, memory.For(files.PathOf("Pictures2")).View);
    });

    [Fact]
    public void BackShowsWhereSomeoneWas() => With("Documents/Taxes", (window, files) =>
    {
        var pane = window.Active;
        foreach (string folder in (string[])["Documents", "Documents/Letters"])
        {
            pane.Go(Location.Folder(files.PathOf(folder)));
            AppThread.Until(() => !pane.IsLate, "It did not open.");
        }

        Assert.Equal(["Documents", "Taxes"], pane.Past(forward: false).Select(one => one.Place.Title));
        pane.Step(pane.Past(forward: false)[1].Steps);
        AppThread.Until(() => pane.Folder == files.PathOf("Documents/Taxes"), "It did not go two steps back.");
        Assert.Equal(["Documents", "Letters"], pane.Past(forward: true).Select(one => one.Place.Title));
    });

    [Fact]
    public void ATabBecomesAWindow() => With("Documents/Taxes", (window, files) =>
    {
        window.AddTab(Location.Folder(files.PathOf("Documents/Letters")));
        Location? moved = null;
        window.NewWindowRequested += (place, _, _, _) => moved = place;
        window.MoveToWindow(window.Tabs[1], null);
        Assert.Equal(files.PathOf("Documents/Letters"), moved?.Path);
        Assert.Single(window.Tabs);
        window.MoveToWindow(window.Tabs[0], null); // the only one stays: its window would be empty
        Assert.Single(window.Tabs);
    });
}
