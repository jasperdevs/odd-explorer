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
        WindowReveal.ShowWhenDrawn(window);
        // Half of this is how short the handle of a scroll bar may get. Among 50,000 files it was too small to be taken hold of.
        window.Resources[SystemParameters.VerticalScrollBarButtonHeightKey] = 72.0;
        OddSnapWindowChrome.ExtendIntoTitleBar(window);
        window.SourceInitialized += (_, _) =>
        {
            nint handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            OddSnap.Native.Dwm.TrySetWindowCornerPreference(handle, OddSnap.Native.Dwm.DWMWCP_ROUND);
            OddSnap.Native.Dwm.TrySetImmersiveDarkMode(handle, Theme.IsDark);
            Fill();
        };
        Theme.Changed += Fill;
        window.Closed += (_, _) => Theme.Changed -= Fill;
        Scale(window);

        // What Windows shows where nothing was drawn yet, while the window is made larger.
        void Fill()
        {
            if (PresentationSource.FromVisual(window) is System.Windows.Interop.HwndSource { CompositionTarget: { } target } && window.Background is System.Windows.Media.SolidColorBrush { Color: var color })
                target.BackgroundColor = color;
        }
    }

    /// <summary>A window without a title bar has the buttons that it draws itself.</summary>
    public const bool HasSystemButtons = false;
    public static void Join(Window window, double height) { }

    public static void Scale(Window window) => OddSnapWindowChrome.SetTitleBarHeight(window, Height * UiScale.Current);
}
