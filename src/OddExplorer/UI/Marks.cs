using System.Windows;
using System.Windows.Controls;
using OddSnap.Presentation;

namespace OddExplorer.UI;

/// <summary>In a contrast theme every surface has the same color, so what is chosen gets an outline there.</summary>
internal static class Marks
{
    public static void Outline(Border part, bool isChosen, Thickness? edges = null)
    {
        part.BorderThickness = isChosen && Theme.Contrast is not null ? edges ?? new Thickness(2) : default;
        part.SetResourceReference(Border.BorderBrushProperty, "AccentFillColorDefaultBrush");
    }

    public static void Outline(System.Windows.Controls.Control part, bool isChosen)
    {
        if (Theme.Contrast is null)
            return;
        part.BorderThickness = new Thickness(isChosen ? 2 : 0);
        part.SetResourceReference(System.Windows.Controls.Control.BorderBrushProperty, "AccentFillColorDefaultBrush");
    }
}
