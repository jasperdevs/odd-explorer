using System.Windows.Input;
using OddExplorer.Explorer;
using Xunit;

namespace OddExplorer.Tests;

/// <summary>What a film of the real app showed: flashes, names on top of names, keys that went nowhere.</summary>
public class CalmTests
{
    private static void With(string folder, Action<ExplorerWindow, MadeUpFiles> test) => AppThread.Run(() =>
    {
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        using var files = new MadeUpFiles();
        var window = new ExplorerWindow(files.Space, [Location.Folder(files.PathOf(folder))]);
        window.ShowWhenFilled();
        try
        {
            AppThread.Until(() => window.IsVisible && window.Active.Items.Count > 0, "The window did not come, or stayed empty.");
            AppThread.Settle();
            test(window, files);
        }
        finally
        {
            window.Close();
            AppThread.Settle();
        }
    });

    [Fact]
    public void TheOldNameIsNotUnderTheNewOne() => With("Documents/Letters", (window, files) =>
    {
        var items = window.Active.Items;
        var item = items.Items.First(one => !one.IsFolder);
        items.Select([item]);
        items.StartRename(item);
        var cell = items.Cells.Single(one => one.Item == item);
        Assert.True(cell.HidesName);
        items.RenameBox!.Text = "Another name.txt";
        items.EndRename(true);
        // At once, before the disk has answered.
        Assert.False(items.IsRenaming);
        Assert.False(cell.HidesName);
        Assert.StartsWith("Another name", cell.NameNow, StringComparison.Ordinal);
        AppThread.Until(() => items.Items.Any(one => one.Name == "Another name.txt"), "It was not renamed.");
    });

    [Fact]
    public void TheKeyboardGoesWithTheFilesIntoColumnsAndBack() => With("Documents", (window, _) =>
    {
        var pane = window.Active;
        pane.FocusItems();
        AppThread.Settle();
        if (!pane.Items.IsKeyboardFocusWithin)
            Assert.Skip("Windows does not give the keyboard to a window here.");
        pane.Use(pane.View with { View = ViewKind.Columns });
        AppThread.Settle();
        Assert.True(pane.Items.IsKeyboardFocusWithin, "The columns do not have the keyboard.");
        pane.Use(pane.View with { View = ViewKind.Details });
        AppThread.Settle();
        Assert.True(pane.Items.IsKeyboardFocusWithin, "The list does not have the keyboard.");
    });

    [Fact]
    public void ALargeFolderIsNeverCalledEmpty() => With("Documents", (window, files) =>
    {
        string empty = files.PathOf("Documents/Nothing"), large = files.PathOf("Documents/Many");
        Directory.CreateDirectory(empty);
        Directory.CreateDirectory(large);
        for (int i = 0; i < 1500; i++)
            File.WriteAllText(Path.Combine(large, $"{i}.txt"), "");
        var pane = window.Active;
        pane.Go(Location.Folder(empty));
        AppThread.Until(() => pane.Message.Length > 0, "An empty folder does not say so.");
        var said = new List<string>();
        pane.StateChanged += () => { if (pane.Folder == large && pane.Message.Length > 0) said.Add(pane.Message); };
        pane.Go(Location.Folder(large));
        AppThread.Until(() => pane.Items.Count == 1500, "The large folder did not come.");
        Assert.DoesNotContain(said, message => message.Contains("empty", StringComparison.Ordinal));
        Assert.Equal("", pane.Message);
    });

    [Fact]
    public void TheFirstPageIsThereAtOnceTheSecondTime() => With("Documents", (window, files) =>
    {
        var pane = window.Active;
        pane.Go(Location.Home);
        AppThread.Until(() => !pane.IsLate && pane.Items.Count > 0 && files.Space.LastHome is not null, "The first page did not come.");
        pane.Go(Location.Folder(files.PathOf("Documents")));
        AppThread.Until(() => !pane.IsLate, "The folder did not come.");
        pane.Go(Location.Home);
        Assert.False(pane.IsLate);
        Assert.NotEmpty(pane.Items.Items);
        // What somebody chooses before the drives have answered stays chosen.
        var chosen = pane.Items.Items[0];
        pane.Items.Select([chosen]);
        AppThread.Settle();
        Thread.Sleep(300);
        AppThread.Settle();
        Assert.Same(chosen, Assert.Single(pane.Chosen));
    });

    [Fact]
    public void ThePreviewKeepsAFileUntilTheNextIsRead() => With("Documents/Letters", (window, files) =>
    {
        string folder = files.PathOf("Documents/Letters");
        File.WriteAllText(Path.Combine(folder, "1.txt"), "The first");
        File.WriteAllText(Path.Combine(folder, "2.txt"), "The second");
        var pane = window.Active;
        AppThread.Until(() => pane.Items.Items.Any(item => item.Name == "2.txt"), "The new files are not seen.");
        pane.Items.Select(pane.Items.Items.Where(item => item.Name == "1.txt"));
        window.ShowQuickPreview();
        var view = window.Quick!.View;
        AppThread.Until(() => view.HasContent && view.Text == "The first", "The first text is missing.");
        pane.Items.Select(pane.Items.Items.Where(item => item.Name == "2.txt"));
        Assert.True(view.HasContent || view.IsOld, "Nothing is seen between two files.");
        AppThread.Until(() => view.HasContent && view.Text == "The second", "The second text is missing.");
        Assert.False(view.IsOld);
    });
}
