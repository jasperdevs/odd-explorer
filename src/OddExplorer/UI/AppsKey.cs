using System.Windows.Controls;
using System.Windows.Input;

namespace OddExplorer.UI;

/// <summary>
/// The menu key opens a menu when it goes down, and WPF closes an open menu when that key comes up. So the menu was gone again
/// before anybody saw it. The first time it comes up belongs to the opening.
/// </summary>
internal static class AppsKey
{
    public static void Keep(ContextMenu menu)
    {
        bool wentDownHere = false;
        menu.Opened += (_, _) => wentDownHere = false;
        menu.PreviewKeyDown += (_, e) => wentDownHere |= e.Key == Key.Apps;
        menu.PreviewKeyUp += (_, e) => e.Handled |= e.Key == Key.Apps && !wentDownHere;
    }
}
