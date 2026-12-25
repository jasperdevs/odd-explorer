using Wpf.Ui.Controls;

namespace OddExplorer.UI;

internal static class Toggles
{
    /// <summary>A switch with On or Off in front of it, as in Windows. The other systems show no word.</summary>
    public static ToggleSwitch New(bool isOn)
    {
        var toggle = new ToggleSwitch { OffContent = "Off", OnContent = "On", IsChecked = isOn };
#if WINDOWS
        toggle.LabelPosition = ElementPlacement.Left;
#endif
        return toggle;
    }
}
