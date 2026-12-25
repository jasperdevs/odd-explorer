using OddExplorer.Explorer;
using OddExplorer.UI;
using Xunit;

namespace OddExplorer.Tests;

/// <summary>Every window opens, light and dark, and can be drawn.</summary>
public class PictureTests
{
    public static TheoryData<string, string, bool> All()
    {
        var all = new TheoryData<string, string, bool>();
        // "1/3" is the second of three parts, to run them side by side.
        var part = (Environment.GetEnvironmentVariable("ODDEXPLORER_TEST_PART") ?? "0/1").Split('/').Select(int.Parse).ToArray();
        // Only some of them, while working on one window: "ExplorerGrid,Settings".
        string[] only = Environment.GetEnvironmentVariable("ODDEXPLORER_TEST_ONLY")?.Split(',', StringSplitOptions.RemoveEmptyEntries) ?? [];
        int count = 0;
        foreach (string look in AppThread.Looks)
            foreach (string name in Rooms.All.Where(name => only.Length == 0 || only.Contains(name)))
                foreach (bool dark in (bool[])[true, false])
                    if (count++ % part[1] == part[0])
                        all.Add(name, look, dark);
        return all;
    }

    [Theory]
    [MemberData(nameof(All))]
    public void Opens(string name, string look, bool dark) => AppThread.Run(() =>
    {
        AppThread.UseLook(look, dark);
        using var files = new MadeUpFiles();
        var window = Rooms.Open(name, files);
        bool isMacForSite = Environment.GetEnvironmentVariable("ODDEXPLORER_TEST_GLASS") == "1" && (name, look) == ("Settings", "mac");
        if (isMacForSite)
            window.Width = 895;
        if (name == "ExplorerPictures")
            (window.Width, window.Height) = look == "mac" ? (1100, 779) : (940, 745); // the shapes in the picture with all three systems
        if (Rooms.Tight && window.ResizeMode is (System.Windows.ResizeMode.CanResize or System.Windows.ResizeMode.CanResizeWithGrip))
            (window.Width, window.Height) = (Math.Max(window.MinWidth, 300), Math.Max(window.MinHeight, 200));
        if (window is SearchWindow search && name is not ("SearchEmpty" or "SearchNothing"))
            AppThread.Until(() => search.List.Count > 0, "No results came.");
        AppThread.Until(() => ItemPictures.Shared.IsIdle, "The pictures did not come.");
        AppThread.Wait(300); // the preview, and what else comes a little later
        if (isMacForSite)
        {
            // On a Mac the system draws this menu, with the page in its color.
            System.Windows.DependencyObject part = ((SettingsWindow)window).GeneralTab;
            while (part is not System.Windows.Controls.Border { Child: System.Windows.Controls.Grid })
                part = System.Windows.Media.VisualTreeHelper.GetChild(part, 0);
            ((System.Windows.Controls.Border)part).SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "AccentFillColorDefaultBrush");
        }
        AppThread.Save(window, $"{look}-{(dark ? "dark" : "light")}-{name}");
        Assert.True(window.IsVisible);
        Assert.InRange(window.ActualWidth, 300, 1920);
        Assert.InRange(window.ActualHeight, 120, 1080);
        window.Close();
        AppThread.Settle();
    });
}
