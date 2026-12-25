using System.Windows;

namespace OddSnap.UI;

/// <summary>
/// A round panel without a title bar: the search itself. The shared code knows OddSnap's toolbar under this name, and
/// gives windows of that kind their corners on Linux and macOS.
/// </summary>
public class CaptureToolbarWindow : Window;
