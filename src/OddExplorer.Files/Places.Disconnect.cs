using System.ComponentModel;
using System.Runtime.InteropServices;

namespace OddExplorer.Files;

public static unsafe partial class Places
{
    [LibraryImport("mpr", StringMarshalling = StringMarshalling.Utf16, EntryPoint = "WNetCancelConnection2W")] private static partial int WNetCancelConnection2(string name, uint flags, int force);

    /// <summary>Takes a network drive or an open share away. Files on it that somebody has open are never cut off.</summary>
    /// <param name="problem">When it stays: what the system says, or null when files on it are open.</param>
    public static bool Disconnect(Place place, out string? problem)
    {
        string? why = null;
        bool done = FolderWatcher.LetGoFor(place.Path, () => OperatingSystem.IsWindows() ? WindowsDisconnect(place.Path, out why)
            : OperatingSystem.IsMacOS() ? Run("/usr/sbin/diskutil", out why, "unmount", place.Path)
            : place.Path.Contains("/gvfs/") ? Run("gio", out why, "mount", "-u", place.Path) : Run("umount", out why, place.Path));
        problem = why?.Contains("busy", StringComparison.OrdinalIgnoreCase) == true ? null : why;
        if (done) Tell();
        return done;
    }

    private static bool WindowsDisconnect(string path, out string? problem)
    {
        // "Z:" for a drive, "\\server\share" for the others. 1: it does not come back the next time either.
        int result = WNetCancelConnection2(path.TrimEnd('\\', '/'), 1, 0);
        problem = Why(result);
        return result == 0;
    }

    /// <summary>null when files are open there: that has a sentence of its own.</summary>
    internal static string? Why(int result) => result is 0 or 2401 /* ERROR_OPEN_FILES */ or 2402 or 2404 /* ERROR_DEVICE_IN_USE */ ? null : new Win32Exception(result).Message;
}
