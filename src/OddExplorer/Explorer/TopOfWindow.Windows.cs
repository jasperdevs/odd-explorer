using System.Windows;
using OddSnap.UI;

namespace OddExplorer.Explorer;

/// <summary>The tabs stand where the title bar would be, beside the buttons of the window.</summary>
internal static class TopOfWindow
{
    public const double Height = 40;

    /// <summary>The row of tabs is darker than the window, as in the programs of Windows.</summary>
    public static bool IsDarker => true;
    public static double Left => 8;

    /// <summary>The sidebar is below the tabs, on the same ground as everything.</summary>
    public const bool HasTallSidebar = false;
    public static bool HasBrightPlace => false;
    public static void Ground(Sidebar sidebar, Splitter edge) { }

    /// <summary>Three buttons of 46.</summary>
    public static double Right => 146;

    public static void Use(Window window)
    {
        OddSnapWindowChrome.ExtendIntoTitleBar(window);
        window.SourceInitialized += (_, _) =>
        {
            nint handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            OddSnap.Native.Dwm.TrySetWindowCornerPreference(handle, OddSnap.Native.Dwm.DWMWCP_ROUND);
            OddSnap.Native.Dwm.TrySetImmersiveDarkMode(handle, Theme.IsDark);
        };
        Scale(window);
    }

    public static void Scale(Window window) => OddSnapWindowChrome.SetTitleBarHeight(window, Height * UiScale.Current);
}
