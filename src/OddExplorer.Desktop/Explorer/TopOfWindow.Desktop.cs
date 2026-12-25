using System.Windows;
using System.Windows.Shell;
using OddSnap.Toolkit;
using OddSnap.UI;

namespace OddExplorer.Explorer;

internal static class TopOfWindow
{
    public static bool IsDarker => false;
    public static double Height => OddSnapWindowChrome.TitleBarHeight < 40 ? 40 : OddSnapWindowChrome.TitleBarHeight;

    /// <summary>The red, yellow and green button of a Mac, or the buttons that some Linux desktops have on the left.</summary>
    public static double Left => SystemLook.IsMac ? OddSnapWindowChrome.HasTallTitleBar ? 90 : 78 : 8 + ButtonsOn(0) * 36;
    public static double Right => SystemLook.IsMac ? 8 : 16 + Math.Max(1, ButtonsOn(1)) * 36;

    /// <summary>As in Finder and in Files of GNOME: the sidebar is the left side of the window, with the buttons of the window on it.</summary>
    public const bool HasTallSidebar = true;

    /// <summary>The place that is open has the color of the system on a Mac, as in OddSnap.</summary>
    public static bool HasBrightPlace => SystemLook.IsMac;

    /// <summary>In macOS 26 the sidebar is a panel with some room around it. Before and after, it is the side of the window.</summary>
    internal static bool HasSidebarPanel { get; set; } = !OperatingSystem.IsMacOSVersionAtLeast(27);

    /// <summary>The glass of the system on a Mac, and a shade of its own on Linux.</summary>
    public static void Ground(Sidebar sidebar, Splitter edge)
    {
        bool panel = SystemLook.IsMac && HasSidebarPanel && OddSnap.Toolkit.Desktop.Current.Glass == GlassKind.Liquid;
        sidebar.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "SidebarBackgroundBrush");
        sidebar.CornerRadius = new CornerRadius(panel ? 18 : 0);
        sidebar.Margin = new Thickness(panel ? 8 : 0);
        sidebar.Padding = new Thickness(2, panel ? 46 : Height, 2, 0);
        edge.HasLine = SystemLook.IsMac && !panel;
    }

    private static int ButtonsOn(int side) => OddSnap.Toolkit.Desktop.Current.WindowButtons.Split(':') is var sides && sides.Length > side
        ? sides[side].Split(',').Count(name => name.Trim() is "minimize" or "maximize" or "close") : 0;

    public static void Use(Window window)
    {
        window.ExtendsIntoTitleBar = true;
        window.TitleBarHeight = Height;
        // Mails and photos on a Mac are only promises of files.
        if (OperatingSystem.IsMacOS())
            window.Loaded += (_, _) => Shell.MacLoose.AcceptPromises(new System.Windows.Interop.WindowInteropHelper(window).Handle);
        WindowChrome.SetWindowChrome(window, new WindowChrome { CaptionHeight = Height });
    }

    public const bool HasSystemButtons = true;

    /// <summary>The first row of a small window is its title bar too, with the buttons of the system in it.</summary>
    public static void Join(Window window, double height)
    {
        window.ExtendsIntoTitleBar = true;
        WindowChrome.SetWindowChrome(window, new WindowChrome { CaptionHeight = height });
        void Follow(double scale) => OddSnapWindowChrome.SetTitleBarHeight(window, height * scale);
        Follow(UiScale.Current);
        UiScale.Changed += Follow;
        window.Closed += (_, _) => UiScale.Changed -= Follow;
    }

    public static void Scale(Window window) => OddSnapWindowChrome.SetTitleBarHeight(window, Height * UiScale.Current);
}
