using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace OddExplorer.Shell;

[SupportedOSPlatform("windows")]
internal static unsafe class WindowsActions
{
    [DllImport("shlwapi", CharSet = CharSet.Unicode)] private static extern int AssocQueryStringW(uint flags, int what, string extension, string? verb, char* result, uint* length);
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool SystemParametersInfoW(uint action, uint number, string text, uint how);

    private static readonly ConcurrentDictionary<string, bool> Prints = new(StringComparer.OrdinalIgnoreCase);

    internal static string KindOf(string file) => Path.GetExtension(file);

    /// <summary>Asked in the registry, once for each kind: a command, a "drop target" or a "delegate" does it.</summary>
    internal static bool CanPrint(string extension) => extension.Length > 1 && Prints.GetOrAdd(extension, static kind => ((int[])[1, 17, 18]).Any(what => Has(kind, what)));

    private static bool Has(string extension, int what)
    {
        uint length = 0;
        // Without "ignore unknown" (0x400) it would answer for the entry that all unknown files have.
        return AssocQueryStringW(0x400, what, extension, "print", null, &length) >= 0 && length > 1;
    }

    /// <summary>All at once, so that Windows shows its window for pictures only one time.</summary>
    internal static bool Print(nint window, IReadOnlyList<string> files)
    {
        if (!files.All(File.Exists))
            return false;
        var thread = MenuThread.Free();
        try
        {
            var (done, isLate) = thread.RunAsync(() => MenuPart.Do(files, "print", window) ? "done" : null, TimeSpan.FromMinutes(10), null, CancellationToken.None).GetAwaiter().GetResult();
            return isLate || done is not null; // somebody still has the window for printing open
        }
        finally { thread.Return(); }
    }

    /// <summary>Windows makes a copy of its own, and says it to all windows.</summary>
    internal static bool SetBackground(string file) => SystemParametersInfoW(0x14, 0, file, 3);
}

#if WINDOWS
/// <summary>The window "Share" of Windows. https://learn.microsoft.com/windows/apps/develop/ui-input/display-ui-objects</summary>
internal static class WindowsShare
{
    private static bool? s_isPossible;

    /// <summary>Asked once: every menu wants to know it.</summary>
    internal static bool IsPossible => s_isPossible ??= OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) && Windows.ApplicationModel.DataTransfer.DataTransferManager.IsSupported();

    internal static async Task<bool> ShowAsync(nint window, IReadOnlyList<string> files)
    {
        var items = new List<Windows.Storage.IStorageItem>();
        foreach (string file in files)
            items.Add(await Windows.Storage.StorageFile.GetFileFromPathAsync(file));
        var manager = Windows.ApplicationModel.DataTransfer.DataTransferManagerInterop.GetForWindow(window);
        manager.DataRequested += Fill;
        Windows.ApplicationModel.DataTransfer.DataTransferManagerInterop.ShowShareUIForWindow(window);
        return true;

        void Fill(Windows.ApplicationModel.DataTransfer.DataTransferManager sender, Windows.ApplicationModel.DataTransfer.DataRequestedEventArgs e)
        {
            sender.DataRequested -= Fill;
            e.Request.Data.Properties.Title = items[0].Name;
            e.Request.Data.SetStorageItems(items);
        }
    }
}
#endif
