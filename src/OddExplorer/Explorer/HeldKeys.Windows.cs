using System.Runtime.InteropServices;
using System.Windows.Input;

namespace OddExplorer.Explorer;

/// <summary>The keys as they are this moment. While something is dragged, WPF still says what was held when it began.</summary>
internal static partial class HeldKeys
{
    [LibraryImport("user32.dll")]
    private static partial short GetAsyncKeyState(int key);

    public static ModifierKeys Now => (Held(0x11) ? ModifierKeys.Control : 0) | (Held(0x10) ? ModifierKeys.Shift : 0) | (Held(0x12) ? ModifierKeys.Alt : 0);
    private static bool Held(int key) => GetAsyncKeyState(key) < 0;
}
