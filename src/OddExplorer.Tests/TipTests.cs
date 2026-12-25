using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OddExplorer.Explorer;
using OddExplorer.UI;
using Xunit;

namespace OddExplorer.Tests;

/// <summary>The bubble of a file goes with the first thing that anybody does.</summary>
public class TipTests
{
    private static void With(Action<ExplorerWindow, MadeUpFiles> test) => AppThread.Run(() =>
    {
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        using var files = new MadeUpFiles();
        var window = new ExplorerWindow(files.Space, [Location.Folder(files.PathOf("Documents/Letters"))]);
        window.ShowWhenFilled();
        var (isUsed, place) = (FileTip.IsUsed, FileTip.Place);
        (FileTip.IsUsed, FileTip.Place) = (_ => true, _ => new(100, 100));
        try
        {
            AppThread.Until(() => window.IsVisible && window.Active.Items.Count > 0, "The window did not come, or stayed empty.");
            AppThread.Settle();
            test(window, files);
        }
        finally
        {
            FileTip.Interrupt();
            (FileTip.IsUsed, FileTip.Place) = (isUsed, place);
            window.Close();
            AppThread.Settle();
        }
    });

    private static ItemCell Show(ExplorerWindow window)
    {
        var cell = window.Active.Items.Cells.First(one => one.Item is { IsFolder: false });
        // On a slow computer the list can still be filled anew, which sends the bubble away until the mouse moves. So it moves.
        int x = 100;
        long moved = 0;
        AppThread.Until(() =>
        {
            if (FileTip.Shown is not null)
                return true;
            if (Environment.TickCount64 - moved < 2000)
                return false;
            moved = Environment.TickCount64;
            int now = x += 30;
            FileTip.Place = _ => new(now, 100);
            cell = window.Active.Items.Cells.First(one => one.Item is { IsFolder: false });
            FileTip.Over(cell, () => "About it");
            return false;
        }, "The bubble did not come.");
        Assert.Equal("About it", FileTip.Shown);
        return cell;
    }

    [Fact]
    public void ItGoesWithTheMouse() => With((window, _) =>
    {
        var cell = Show(window);
        FileTip.Leave(cell);
        Assert.Null(FileTip.Shown);
    });

    [Fact]
    public void ItGoesWithAnyKeyAndStaysAwayUntilTheMouseMoves() => With((window, _) =>
    {
        var cell = Show(window);
        AppThread.Press(window, "F13");
        Assert.Null(FileTip.Shown);
        FileTip.Over(cell, () => "Again");
        AppThread.Wait(900);
        Assert.Null(FileTip.Shown);
        FileTip.Place = _ => new(110, 100);
        FileTip.Over(cell, () => "Again");
        AppThread.Until(() => FileTip.Shown == "Again", "It does not come back with the mouse.");
    });

    [Fact]
    public void ItGoesWithTheFolder() => With((window, files) =>
    {
        Show(window);
        window.Active.Go(Location.Folder(files.PathOf("Documents")));
        AppThread.Until(() => FileTip.Shown is null, "It is still about a file of the folder before.");
    });

    [Fact]
    public void ItGoesWhenItsFileIsNotThereAnyMore() => With((window, _) =>
    {
        Show(window).Leave();
        Assert.Null(FileTip.Shown);
    });

    [Fact]
    public void ItDoesNotComeOverAMenu() => With((window, _) =>
    {
        var cell = Show(window);
        var menu = new ContextMenu { Items = { new MenuItem { Header = "One" } }, PlacementTarget = cell };
        FileTip.StayAwayFrom(menu);
        menu.IsOpen = true;
        AppThread.Until(() => FileTip.Shown is null, "It is still there under the menu.");
        menu.IsOpen = false;
        AppThread.Settle();
    });

    [Fact]
    public void ItDoesNotComeInAWindowThatIsNotUsed() => With((window, _) =>
    {
        FileTip.IsUsed = _ => false;
        FileTip.Over(window.Active.Items.Cells.First(), () => "About it");
        AppThread.Wait(900);
        Assert.Null(FileTip.Shown);
    });
}
