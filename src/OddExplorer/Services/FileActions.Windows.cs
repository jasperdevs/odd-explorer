using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using OddSnap.Native;

namespace OddExplorer.Services;

internal static partial class FileActions
{
    private static void Reveal(string path)
    {
        using var _ = Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
    }

    private static void Discard(string path) => RecycleBin.Send(path);

    public static void CopyText(string text) => Set(() => System.Windows.Clipboard.SetText(text));

    public static void CopyFiles(IEnumerable<string> paths)
    {
        var list = new StringCollection();
        list.AddRange([.. paths]);
        Set(() => System.Windows.Clipboard.SetFileDropList(list));
    }

    /// <summary>Another program can hold the clipboard for a moment.</summary>
    private static void Set(Action copy)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                copy();
                return;
            }
            catch (COMException ex)
            {
                if (attempt == 8)
                    throw new IOException(Words.T("The clipboard is busy. Try again in a moment."), ex);
                Thread.Sleep(30);
            }
        }
    }
}
