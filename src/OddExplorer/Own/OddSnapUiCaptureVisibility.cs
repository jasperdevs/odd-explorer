using System.Windows;

namespace OddSnap.UI;

/// <summary>OddSnap keeps its own windows out of its screenshots. OddExplorer takes none, so there is nothing to do.</summary>
internal static class OddSnapUiCaptureVisibility
{
    public static void Track(Window window) { }
}
