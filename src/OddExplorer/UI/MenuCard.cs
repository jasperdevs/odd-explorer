using System.Windows;
using System.Windows.Controls;
using OddSnap.Presentation;

namespace OddExplorer.UI;

/// <summary>
/// What a box looks like that opens over a window and is no menu of the system: the same as one. Its own shade tells it from what is below it.
/// Without that the names in it seem to be a part of the page.
/// </summary>
internal static class MenuCard
{
    public static void Dress(Border box)
    {
        box.SetResourceReference(Border.BackgroundProperty, OperatingSystem.IsWindows() ? "ContextMenuBackground" : "PopupBackgroundBrush");
        box.SetResourceReference(Border.BorderBrushProperty, "SurfaceStrokeColorFlyoutBrush");
        // On Windows a surface only has a line in contrast themes.
        if (OperatingSystem.IsWindows())
            box.SetResourceReference(Border.BorderThicknessProperty, Look.OutlineKey);
        else
            box.BorderThickness = new Thickness(1);
        box.CornerRadius = new CornerRadius(Look.SurfaceRadius);
        box.Padding = new Thickness(4);
    }
}
