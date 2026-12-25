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

    private static int ButtonsOn(int side) => OddSnap.Toolkit.Desktop.Current.WindowButtons.Split(':') is var sides && sides.Length > side
        ? sides[side].Split(',').Count(name => name.Trim() is "minimize" or "maximize" or "close") : 0;

    public static void Use(Window window)
    {
        window.ExtendsIntoTitleBar = true;
        window.TitleBarHeight = Height;
        WindowChrome.SetWindowChrome(window, new WindowChrome { CaptionHeight = Height });
    }

    public static void Scale(Window window) => OddSnapWindowChrome.SetTitleBarHeight(window, Height * UiScale.Current);
}
