using System.IO.Enumeration;
using System.Runtime.InteropServices;

namespace OddExplorer.Engine;

public static class EngineDefaults
{
    /// <summary>
    /// Where the app and its command keep the index when nothing else is said: OddExplorer/index in the part of the user's
    /// AppData that stays on this computer. A portable copy (the program runs from "current" beside a folder
    /// "OddExplorer Data") keeps it there instead. The same rule as the app's AppStoragePaths.IndexDirectory.
    /// </summary>
    public static string DataFolder
    {
        get
        {
            try
            {
                string? above = Path.GetDirectoryName(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (!string.IsNullOrEmpty(above))
                {
                    string portable = Path.Combine(above, "OddExplorer Data");
                    if (Directory.Exists(portable)) return Path.Combine(portable, "index");
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
            if (string.IsNullOrEmpty(local)) local = Path.Combine(Path.GetTempPath(), "oddexplorer-" + Environment.UserName);
            return Path.Combine(local, "OddExplorer", "index");
        }
    }

    /// <summary>A sensible first choice of what to index. The app decides; this only suggests.</summary>
    public static IReadOnlyList<string> Roots()
    {
        var roots = new List<string>();
        try
        {
            if (OperatingSystem.IsWindows())
            {
                foreach (DriveInfo drive in DriveInfo.GetDrives())
                    if (drive.DriveType == DriveType.Fixed && drive.IsReady) roots.Add(drive.RootDirectory.FullName);
            }
            else
            {
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (home.Length > 0 && Directory.Exists(home)) roots.Add(home);
                string[] apps = OperatingSystem.IsMacOS()
                    ? ["/Applications", "/System/Applications"]
                    : ["/usr/share/applications", "/var/lib/flatpak/exports/share/applications", "/var/lib/snapd/desktop/applications"];
                foreach (string folder in apps)
                    if (Directory.Exists(folder)) roots.Add(folder);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return roots;
    }

    /// <summary>Folders that are listed as an entry but never opened. A name applies anywhere, a path only there.</summary>
    public static IReadOnlyList<string> Excludes { get; } =
    [
        "$RECYCLE.BIN", "System Volume Information", ".Trash*", ".Spotlight-V100", ".fseventsd", ".DocumentRevisions-V100",
        ".TemporaryItems", "/proc", "/sys", "/dev", "/run", "/private/var/folders", "/private/var/vm", "/System/Volumes",
    ];
}

/// <summary>The user's list of folders that are not opened while scanning.</summary>
internal sealed class ExcludeList
{
    private readonly HashSet<string> _names;
    private readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> _nameLookup;
    private readonly List<string> _patterns = [];
    private readonly HashSet<string> _paths;
    private readonly bool _ignoreCase;

    /// <summary>The list as the user wrote it. Rust reads it the same way (rules.rs).</summary>
    public IReadOnlyList<string> Patterns { get; }

    public ExcludeList(IEnumerable<string> patterns, bool caseSensitive)
    {
        Patterns = [.. patterns.Select(pattern => pattern ?? "")];
        _ignoreCase = !caseSensitive;
        StringComparer comparer = caseSensitive ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        _names = new HashSet<string>(comparer);
        _paths = new HashSet<string>(comparer);
        _nameLookup = _names.GetAlternateLookup<ReadOnlySpan<char>>();
        foreach (string raw in Patterns)
        {
            string pattern = (raw ?? "").Trim();
            if (pattern.Length == 0) continue;
            if (pattern.IndexOfAny(['/', '\\']) >= 0) _paths.Add(Trim(pattern));
            else if (pattern.IndexOfAny(['*', '?']) >= 0) _patterns.Add(pattern);
            else _names.Add(pattern);
        }
    }

    private static string Trim(string path) => path.Length > 1 ? path.TrimEnd('/', '\\') is { Length: > 0 } t ? t : path : path;

    public bool IsExcluded(ReadOnlySpan<char> name, string fullPath)
    {
        if (_nameLookup.Contains(name)) return true;
        foreach (string pattern in _patterns)
            if (FileSystemName.MatchesSimpleExpression(pattern, name, _ignoreCase)) return true;
        return _paths.Count > 0 && _paths.Contains(Trim(fullPath));
    }
}

public static class CloudFiles
{
    // Windows: FILE_ATTRIBUTE_OFFLINE, RECALL_ON_OPEN, RECALL_ON_DATA_ACCESS.
    internal const int WinOffline = 0x1000, WinRecallOnOpen = 0x40000, WinRecallOnData = 0x400000;
    internal const int WinPinned = 0x80000, WinUnpinned = 0x100000;
    internal const int WinAnyRecall = WinOffline | WinRecallOnOpen | WinRecallOnData;
    // macOS: SF_DATALESS in st_flags.
    internal const uint MacDataless = 0x40000000;

    /// <summary>
    /// True for an online-only cloud file (OneDrive, iCloud, Dropbox and the like): reading it would download it.
    /// The engine asks this right before it would open any file for its content, and then does not.
    /// False when the file is not there or cannot be asked about.
    /// </summary>
    public static bool IsPlaceholder(string path)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                // GetAttributes does not open the file and gives the recall bits as they are.
                int attributes = (int)File.GetAttributes(path);
                return (attributes & WinAnyRecall) != 0;
            }
            if (OperatingSystem.IsMacOS())
            {
                if (Posix.TryLStat(path, out Posix.Stat stat)) return (stat.UserFlags & MacDataless) != 0;
                // The flag cannot be read (see Posix): be careful where online-only files live.
                return Posix.Works ? false : InMacCloudFolder(path);
            }
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>iCloud Drive and the folders of other cloud programs on macOS. Only a fallback: see IsPlaceholder.</summary>
    internal static bool InMacCloudFolder(string path)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length == 0) return false;
        string library = Path.Combine(home, "Library");
        return path.StartsWith(Path.Combine(library, "Mobile Documents") + "/", StringComparison.OrdinalIgnoreCase) ||
               path.StartsWith(Path.Combine(library, "CloudStorage") + "/", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// lstat on macOS and Linux, for what .NET does not show: the file's identity (hard links) and macOS's
/// "data is not on this disk" flag. It goes through the runtime's own native helper, which hides the differences
/// between systems and processors. That helper is not a public API, so the first call checks its answer against
/// what .NET itself says about a file; if they ever disagree (a new runtime), this reports "do not know" instead
/// of wrong data, and a test fails on CI.
/// </summary>
internal static class Posix
{
    [StructLayout(LayoutKind.Sequential)]
    private struct FileStatus
    {
        public int Flags;
        public int Mode;
        public uint Uid;
        public uint Gid;
        public long Size;
        public long ATime;
        public long ATimeNsec;
        public long MTime;
        public long MTimeNsec;
        public long CTime;
        public long CTimeNsec;
        public long BirthTime;
        public long BirthTimeNsec;
        public long Dev;
        public long RDev;
        public long Ino;
        public uint UserFlags;
        // Room in case a later runtime adds fields: the native side must never write past our struct.
        public long Spare1, Spare2, Spare3, Spare4;
    }

    public struct Stat
    {
        public long Size;
        public long Device;
        public long Inode;
        public uint UserFlags;
        public int Mode;
    }

    [DllImport("libSystem.Native", EntryPoint = "SystemNative_LStat", SetLastError = true)]
    private static extern int LStat([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out FileStatus output);

    // macOS itself, for when the runtime's helper cannot be reached (a single-file app has it built in, out of
    // reach). The layout of its answer is the same on Intel and Apple processors; Intel needs the "$INODE64" name.
    [DllImport("libc", EntryPoint = "lstat", SetLastError = true)]
    private static extern unsafe int MacLStat([MarshalAs(UnmanagedType.LPUTF8Str)] string path, byte* output);

    [DllImport("libc", EntryPoint = "lstat$INODE64", SetLastError = true)]
    private static extern unsafe int MacLStatIntel([MarshalAs(UnmanagedType.LPUTF8Str)] string path, byte* output);

    private static unsafe bool MacStat(string path, out FileStatus status)
    {
        status = default;
        byte* buffer = stackalloc byte[512]; // the real thing is 144 bytes
        new Span<byte>(buffer, 512).Clear();
        int result = RuntimeInformation.ProcessArchitecture == Architecture.X64 ? MacLStatIntel(path, buffer) : MacLStat(path, buffer);
        if (result != 0) return false;
        status.Dev = *(int*)buffer;
        status.Mode = *(ushort*)(buffer + 4);
        status.Ino = *(long*)(buffer + 8);
        status.MTime = *(long*)(buffer + 48);
        status.Size = *(long*)(buffer + 96);
        status.UserFlags = *(uint*)(buffer + 116);
        return true;
    }

    private static int s_state; // 0 not checked, 1 the runtime's helper works, 3 macOS's own call works, 2 neither

    /// <summary>False: file identity and the macOS "not on this disk" flag cannot be read here.</summary>
    public static bool Works
    {
        get
        {
            if (s_state == 0)
            {
                if (OperatingSystem.IsWindows()) s_state = 2;
                else if (Check(false)) s_state = 1;
                else if (OperatingSystem.IsMacOS() && Check(true)) s_state = 3;
                else s_state = 2;
            }
            return s_state != 2;
        }
    }

    private static bool Ask(bool mac, string path, out FileStatus status) => mac ? MacStat(path, out status) : LStat(path, out status) == 0;

    // Neither call is a public .NET API, so each is only trusted after it agreed with what .NET itself says
    // about a file we know: our own program file.
    private static bool Check(bool mac)
    {
        try
        {
            string? probe = Environment.ProcessPath;
            if (!File.Exists(probe)) return false;
            if (!Ask(mac, probe, out FileStatus status)) return false;
            var info = new FileInfo(probe);
            if (info.LinkTarget is not null) return false; // lstat describes the link itself: no fair comparison
            const int RegularFile = 0x8000, TypeMask = 0xF000;
            long seconds = new DateTimeOffset(info.LastWriteTimeUtc).ToUnixTimeSeconds();
            return status.Size == info.Length && (status.Mode & TypeMask) == RegularFile && status.MTime == seconds && status.Ino != 0;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or IOException or UnauthorizedAccessException or MarshalDirectiveException)
        {
            return false;
        }
    }

    public static bool TryLStat(string path, out Stat stat)
    {
        stat = default;
        if (!Works) return false;
        try
        {
            if (!Ask(s_state == 3, path, out FileStatus status)) return false;
            stat = new Stat { Size = status.Size, Device = status.Dev, Inode = status.Ino, UserFlags = status.UserFlags, Mode = status.Mode };
            return true;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }
}

/// <summary>Facts about the disks that the scan needs.</summary>
internal static class Volumes
{
    /// <summary>Places where another file system starts (not Windows: there those are reparse points already).</summary>
    public static HashSet<string> MountPoints()
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (OperatingSystem.IsWindows()) return set;
        try
        {
            foreach (DriveInfo drive in DriveInfo.GetDrives())
            {
                string path = drive.Name;
                if (path.Length > 1) path = path.TrimEnd('/');
                if (path != "/") set.Add(path);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return set;
    }

    /// <summary>
    /// Does this file system change a folder's modified time whenever a name in it is added, removed or renamed?
    /// Catching up after a restart relies on that. Where we are not sure (FAT, exFAT, network, unknown), every
    /// folder is listed again instead.
    /// </summary>
    public static bool FolderTimesTrusted(string path)
    {
        try
        {
            string format;
            if (OperatingSystem.IsWindows())
            {
                string? root = Path.GetPathRoot(path);
                if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal)) return false;
                var drive = new DriveInfo(root);
                if (drive.DriveType is DriveType.Network or DriveType.CDRom) return false;
                format = drive.DriveFormat;
            }
            else
            {
                DriveInfo? best = null;
                foreach (DriveInfo drive in DriveInfo.GetDrives())
                {
                    string mount = drive.Name;
                    bool under = mount == "/" || path == mount || path.StartsWith(mount.TrimEnd('/') + "/", StringComparison.Ordinal);
                    if (under && (best is null || mount.Length > best.Name.Length)) best = drive;
                }
                if (best is null) return false;
                format = best.DriveFormat;
            }
            switch (format.ToLowerInvariant())
            {
                // Not HFS+: its times are whole seconds, so a change in the same second as the last look would be missed.
                case "ntfs": case "refs": case "apfs": case "ext2": case "ext3": case "ext4": case "btrfs": case "xfs":
                case "zfs": case "f2fs": case "bcachefs": case "tmpfs": case "overlay": case "overlayfs":
                    return true;
                default:
                    return false;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }
}
