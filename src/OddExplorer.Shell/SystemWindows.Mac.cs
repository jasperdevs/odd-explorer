using System.Runtime.InteropServices;

namespace OddExplorer.Shell;

internal static class MacWindows
{
    [DllImport("/System/Library/Frameworks/AppKit.framework/AppKit")] private static extern byte NSPerformService(nint name, nint pasteboard);

    /// <summary>
    /// The window of Finder, through a service that Finder offers to every app. Telling Finder to do it with a script would
    /// need a permission that the person has to give first.
    /// </summary>
    internal static bool ShowInfo(IReadOnlyList<string> paths) => Apple.Pool(() =>
    {
        bool shown = false;
        foreach (string path in paths.Take(10))
        {
            nint kind = Apple.Text("NSStringPboardType"), board = Apple.Send(Apple.Class("NSPasteboard", "AppKit"), "pasteboardWithUniqueName");
            Apple.Send(board, "declareTypes:owner:", Apple.List([kind]), 0);
            Apple.Send(board, "setString:forType:", Apple.Text(path), kind);
            shown |= NSPerformService(Apple.Text("Finder/Show Info"), board) != 0;
            Apple.Send(board, "releaseGlobally");
        }

        return shown;
    });
}
