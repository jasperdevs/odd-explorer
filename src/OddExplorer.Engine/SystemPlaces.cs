namespace OddExplorer.Engine;

/// <summary>
/// What belongs to the system and not to the person: Windows and Program Files, /usr and /System, the memory that is kept on
/// the drive. Nothing in there may be offered for deleting. And what belongs to the apps, where the same file twice is
/// how it has to be. Only names are looked at, never the disk.
/// </summary>
public sealed class SystemPlaces
{
    private static readonly StringComparison Compare = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    // Directly on any drive of Windows. On a second one they are of another Windows, or are apps that were put there.
    private static readonly string[] OnDrives =
    [
        "Windows", "Program Files", "Program Files (x86)", "ProgramData", "Windows.old", "Recovery", "Boot", "EFI", "PerfLogs", "MSOCache", "Config.Msi",
        "WindowsApps", "WpSystem", "WUDownloadCache", "$Recycle.Bin", "System Volume Information", "$WinREAgent", "$Windows.~BT", "$Windows.~WS", "$SysReset", "$GetCurrent",
        "pagefile.sys", "hiberfil.sys", "swapfile.sys", "DumpStack.log", "DumpStack.log.tmp", "bootmgr", "BOOTNXT", "BOOTSECT.BAK",
    ];

    private readonly string[] _system, _own, _apps, _stays;

    /// <summary>The ones of this computer. Tests and measurements make some up.</summary>
    public static SystemPlaces Current { get; set; } = OfThisComputer();

    /// <param name="system">Folders and files of the system, with everything in them.</param>
    /// <param name="own">What belongs to the person although it lies in one of the others. The longest path decides.</param>
    /// <param name="apps">Where the apps keep their files.</param>
    /// <param name="stays">Folders that have to stay, though what is in them belongs to the person.</param>
    public SystemPlaces(IEnumerable<string> system, IEnumerable<string>? own = null, IEnumerable<string>? apps = null, IEnumerable<string>? stays = null)
    {
        _system = Clean(system);
        _own = Clean(own ?? []);
        _apps = Clean(apps ?? []);
        _stays = Clean(stays ?? []);
        static string[] Clean(IEnumerable<string> paths) => [.. paths.Where(path => path.Length > 0).Select(path => Path.TrimEndingDirectorySeparator(OperatingSystem.IsWindows() ? path.Replace('/', '\\') : path)).Distinct()];
    }

    private static SystemPlaces OfThisComputer()
    {
        static string Of(Environment.SpecialFolder folder) => Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);
        string home = Of(Environment.SpecialFolder.UserProfile);
        string In(string path) => home.Length == 0 ? "" : Path.Combine(home, path);
        if (OperatingSystem.IsWindows())
            return new SystemPlaces(
                [Of(Environment.SpecialFolder.Windows), Of(Environment.SpecialFolder.ProgramFiles), Of(Environment.SpecialFolder.ProgramFilesX86), Of(Environment.SpecialFolder.CommonApplicationData)],
                apps: [In("AppData"), Of(Environment.SpecialFolder.ApplicationData), Of(Environment.SpecialFolder.LocalApplicationData)],
                stays: [home, In("AppData/Local"), In("AppData/LocalLow"), In("AppData/Roaming"), Of(Environment.SpecialFolder.ApplicationData), Of(Environment.SpecialFolder.LocalApplicationData)]);
        if (OperatingSystem.IsMacOS())
            return new SystemPlaces(
                ["/System", "/Library", "/Applications", "/usr", "/bin", "/sbin", "/private", "/etc", "/var", "/opt", "/cores", "/dev"],
                ["/private/tmp", "/private/var/tmp", "/private/var/folders", "/var/tmp", "/var/folders", "/System/Volumes/Data/Users", In("Library/Mobile Documents"), In("Library/CloudStorage")],
                [In("Library"), In("Applications"), In(".Trash")],
                [home, "/Users"]);
        return new SystemPlaces(
            ["/usr", "/etc", "/var", "/boot", "/efi", "/bin", "/sbin", "/lib", "/lib32", "/lib64", "/libx32", "/opt", "/snap", "/nix", "/gnu", "/ostree", "/sysroot", "/root", "/run", "/proc", "/sys", "/dev", "/app", "/lost+found",
                "/swapfile", "/swap.img", "/swap", "/vmlinuz", "/vmlinuz.old", "/initrd.img", "/initrd.img.old"],
            ["/run/media", "/var/home", "/var/mnt", "/var/tmp", "/var/run/media", home],
            [In(".cache"), In(".config"), In(".local"), In(".var"), In("snap"), In(".mozilla"), In(".steam"), In(".wine")],
            [home, "/home", "/var/home"]);
    }

    /// <summary>It is one of those of the system, or lies in one.</summary>
    public bool Has(string path) => Math.Max(OnDrive(path), Longest(_system, path)) is > 0 and var system && system > Longest(_own, path);

    /// <summary>It is where the apps keep their files.</summary>
    public bool IsOfApps(string path) => Longest(_apps, path) is > 0 and var apps && apps > Longest(_own, path);

    /// <summary>Deleting it would break the computer or take everything of somebody: a drive, the system, their own folder, or what one of these is in.</summary>
    public bool MustStay(string path)
    {
        path = Path.TrimEndingDirectorySeparator(path);
        return Path.GetPathRoot(path) == path || Has(path) || Array.Exists(_stays, folder => IsIn(folder, path)) || Array.Exists(_apps, folder => IsIn(folder, path)) || Array.Exists(_system, folder => IsIn(folder, path));
    }

    /// <summary>What to go past when somebody asks about these folders. Who asks about a folder of the system itself wants to see it.</summary>
    internal Func<string, bool> Outside(IEnumerable<string> asked, bool andApps)
    {
        string[] here = [.. asked], system = [.. here.Where(Has)], apps = [.. here.Where(IsOfApps)];
        return path => Has(path) && !Array.Exists(system, folder => IsIn(path, folder)) || andApps && IsOfApps(path) && !Array.Exists(apps, folder => IsIn(path, folder));
    }

    /// <summary>All that could be there of the system on these drives and folders. None of them lies in another one.</summary>
    internal IEnumerable<string> Below(IEnumerable<string> folders)
    {
        var all = new List<string>(_system);
        foreach (string folder in folders)
            if (OperatingSystem.IsWindows() && Path.GetPathRoot(folder) is { Length: 3 } drive) all.AddRange(OnDrives.Select(name => Path.Combine(drive, name)));
        string[] once = [.. all.Distinct(StringComparer.FromComparison(Compare))];
        return once.Where(path => !Array.Exists(once, other => other.Length < path.Length && IsIn(path, other)) && folders.Any(folder => IsIn(path, folder)));
    }

    /// <summary>How long the longest of these is that the path is or lies in. 0: none.</summary>
    private static int Longest(string[] folders, string path)
    {
        int longest = 0;
        foreach (string folder in folders)
            if (folder.Length > longest && IsIn(path, folder)) longest = folder.Length;
        return longest;
    }

    private static int OnDrive(string path)
    {
        if (!OperatingSystem.IsWindows() || path.Length < 4 || path[1] != ':' || path[2] is not ('\\' or '/')) return 0;
        ReadOnlySpan<char> first = path.AsSpan(3);
        if (first.IndexOfAny('\\', '/') is >= 0 and var end) first = first[..end];
        foreach (string name in OnDrives)
            if (first.Equals(name, Compare)) return 3 + name.Length;
        return 0;
    }

    /// <summary>The same place, or anywhere below it.</summary>
    private static bool IsIn(string path, string folder) =>
        path.StartsWith(folder, Compare) && (path.Length == folder.Length || Path.EndsInDirectorySeparator(folder) || path[folder.Length] is '/' or '\\');
}
