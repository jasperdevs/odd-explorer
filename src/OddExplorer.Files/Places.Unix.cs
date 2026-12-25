using System.Runtime.InteropServices;

namespace OddExplorer.Files;

public static unsafe partial class Places
{
    // ---- Linux ----

    private static readonly (PlaceKind Kind, string Key, string Folder)[] Xdg =
    [
        (PlaceKind.Desktop, "XDG_DESKTOP_DIR", "Desktop"), (PlaceKind.Documents, "XDG_DOCUMENTS_DIR", "Documents"), (PlaceKind.Downloads, "XDG_DOWNLOAD_DIR", "Downloads"),
        (PlaceKind.Pictures, "XDG_PICTURES_DIR", "Pictures"), (PlaceKind.Music, "XDG_MUSIC_DIR", "Music"), (PlaceKind.Videos, "XDG_VIDEOS_DIR", "Videos"),
    ];

    private static List<Place> LinuxStandard()
    {
        string home = Home;
        var list = new List<Place> { new(PlaceKind.Home, Paths.Name(home), home) };
        string settings = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } folder ? folder : home + "/.config";
        string[] lines = [];
        try { lines = File.ReadAllLines(settings + "/user-dirs.dirs"); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        var paths = UserDirs(lines, home);
        foreach (var (kind, key, usual) in Xdg)
        {
            string path = paths.GetValueOrDefault(key) ?? home + "/" + usual;
            // A folder that was switched off points to the home folder itself.
            if (path.TrimEnd('/') != home.TrimEnd('/') && Folder.Get(path) is { IsFolder: true }) list.Add(new Place(kind, Paths.Name(path), path));
        }
        list.Add(new Place(PlaceKind.Trash, "Trash", FreedesktopTrash.HomeFolder() + "/files"));
        return list;
    }

    /// <summary>XDG_DOWNLOAD_DIR="$HOME/Downloads", with quotes and \ before special letters.</summary>
    internal static Dictionary<string, string> UserDirs(IEnumerable<string> lines, string home)
    {
        var found = new Dictionary<string, string>();
        foreach (string raw in lines)
        {
            string line = raw.Trim();
            int equals = line.IndexOf('=');
            if (line.StartsWith('#') || equals < 0) continue;
            string value = line[(equals + 1)..].Trim();
            if (value.Length >= 2 && value[0] == '"' && value[^1] == '"') value = value[1..^1];
            value = System.Text.RegularExpressions.Regex.Replace(value, @"\\(.)", "$1");
            if (value.StartsWith("$HOME")) value = home + value[5..];
            if (value.StartsWith('/')) found[line[..equals].Trim()] = value.Length > 1 ? value.TrimEnd('/') : value;
        }
        return found;
    }

    private static readonly string[] RealTypes = ["ext2", "ext3", "ext4", "btrfs", "xfs", "vfat", "exfat", "ntfs", "ntfs3", "fuseblk", "f2fs", "jfs", "reiserfs", "zfs", "bcachefs", "hfsplus", "hfs", "apfs", "udf", "iso9660", "squashfs", "fuse.ntfs-3g", "fuse.exfat"];

    private static List<Drive> LinuxDrives()
    {
        var list = new List<Drive>();
        foreach (var mount in LinuxMounts.All())
        {
            if (!IsShown(mount.Path, mount.Type) || list.Any(d => d.Path == mount.Path)) continue;
            var silent = new Drive(mount.Path == "/" ? "" : Paths.Name(mount.Path), mount.Path, KindOf(mount), -1, -1, false, false, mount.Type) { Device = mount.Device };
            silent = silent with { CanEject = mount.Path != "/" && (silent.Kind != DriveKind.Fixed || mount.Path.StartsWith("/media/") || mount.Path.StartsWith("/run/media/")) };
            list.Add(Within(1500, silent, () =>
            {
                var facts = Disk.Real.Facts(mount.Path);
                return silent with { Total = facts.Total, Free = facts.Free, IsReady = true };
            }));
        }
        return list;
    }

    /// <summary>The root, and what people mounted. Not the many mounts that belong to the system (snap packages, /boot, containers).</summary>
    internal static bool IsShown(string path, string type)
    {
        if (LinuxMounts.IsNetwork(type) || !RealTypes.Contains(type)) return false;
        if (path == "/") return true;
        string[] system = ["/boot", "/snap", "/var", "/usr", "/etc", "/nix", "/sysroot", "/run", "/proc", "/sys", "/dev", "/tmp", "/app", "/root", "/ostree", "/efi", "/opt", "/srv"];
        if (path.StartsWith("/run/media/")) return true;
        return !system.Any(s => path == s || path.StartsWith(s + "/", StringComparison.Ordinal));
    }

    private static DriveKind KindOf(LinuxMounts.Mount mount)
    {
        if (mount.Type is "iso9660" or "udf" && mount.Device.StartsWith("/dev/sr")) return DriveKind.Optical;
        if (mount.Device.StartsWith("/dev/loop")) return DriveKind.Image;
        try
        {
            // /sys/dev/block/8:17 is the partition; the disk above it says whether it can be taken out.
            string at = new DirectoryInfo("/sys/dev/block/" + mount.DeviceNumber).ResolveLinkTarget(true)?.FullName ?? "";
            if (at.Contains("/usb")) return DriveKind.Removable;
            foreach (string file in new[] { at + "/removable", at + "/../removable" })
                if (File.Exists(file)) return File.ReadAllText(file).Trim() == "1" ? DriveKind.Removable : DriveKind.Fixed;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return DriveKind.Fixed;
    }

    private static List<Place> LinuxNetwork()
    {
        var list = new List<Place>();
        foreach (var mount in LinuxMounts.All())
            if (LinuxMounts.IsNetwork(mount.Type) && mount.Type != "fuse.gvfsd-fuse") list.Add(new Place(PlaceKind.Network, mount.Device, mount.Path));
        // What was opened in GNOME: "smb-share:server=nas,share=photos".
        string gvfs = $"/run/user/{Libc.getuid()}/gvfs";
        list.AddRange(Within(1500, [], () =>
        {
            var found = new List<Place>();
            try { Folder.Read(gvfs, part => found.AddRange(part.Where(e => e.IsFolder).Select(e => new Place(PlaceKind.Network, e.Name, gvfs + "/" + e.Name)))); }
            catch (FolderException) { }
            return found;
        }));
        return list;
    }

    private static List<Place> HomeCloud() =>
    [
        .. Dropbox(Home + "/.dropbox/info.json"),
        .. Nextcloud(Home + "/.config/Nextcloud/nextcloud.cfg"),
    ];

    private static bool LinuxEject(Drive drive, out string? problem)
    {
        // udisks is what the desktops use themselves; it needs no rights for sticks. Plain umount is for the rest.
        string device = drive.Device ?? "";
        if (Run("udisksctl", out problem, "unmount", "--no-user-interaction", "-b", device))
        {
            if (drive.Kind == DriveKind.Removable) Run("udisksctl", out _, "power-off", "--no-user-interaction", "-b", device);
            else if (drive.Kind == DriveKind.Optical) Run("eject", out _, device);
            return true;
        }
        return Run("umount", out problem, drive.Path);
    }

    /// <summary>Linux wakes whoever waits for this file as soon as something is mounted or taken away.</summary>
    private sealed partial class MountWait : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)] private struct Poll { public int File; public short Wanted, Got; }
        [LibraryImport("libc", SetLastError = true)] private static partial int poll(Poll* files, nuint count, int milliseconds);
        private volatile bool _stop;

        public MountWait() => new Thread(Wait) { IsBackground = true, Name = "Mounts" }.Start();

        private void Wait()
        {
            FileStream? file = null;
            try
            {
                file = new FileStream("/proc/self/mountinfo", FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 0);
                while (!_stop)
                {
                    var wait = new Poll { File = (int)file.SafeFileHandle.DangerousGetHandle(), Wanted = 2 };   // POLLPRI
                    if (poll(&wait, 1, 5000) <= 0 || (wait.Got & (2 | 8)) == 0) continue;
                    Thread.Sleep(300);   // several mounts often come together
                    if (!_stop) Tell();
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            finally { file?.Dispose(); }
        }

        public void Dispose() => _stop = true;
    }

    // ---- macOS ----

    private static List<Place> MacStandard()
    {
        string home = Home;
        var list = new List<Place> { new(PlaceKind.Home, Paths.Name(home), home) };
        // These folders have fixed names on every Mac; the Finder only shows them translated.
        foreach (var (kind, name) in new[] { (PlaceKind.Desktop, "Desktop"), (PlaceKind.Documents, "Documents"), (PlaceKind.Downloads, "Downloads"), (PlaceKind.Pictures, "Pictures"), (PlaceKind.Music, "Music"), (PlaceKind.Videos, "Movies") })
            if (Folder.Get(home + "/" + name) is { IsFolder: true }) list.Add(new Place(kind, name, home + "/" + name));
        list.Add(new Place(PlaceKind.Trash, "Trash", home + "/.Trash"));
        return list;
    }

    private static List<(string Path, string Type, string From, uint Flags)> MacMounts()
    {
        var list = new List<(string, string, string, uint)>();
        int count = MacCalls.Getfsstat(null, 0, 2);   // 2: do not wait for servers
        if (count <= 0) return list;
        var found = new MacCalls.StatFs[count + 4];
        fixed (MacCalls.StatFs* p = found)
        {
            count = MacCalls.Getfsstat(p, found.Length * sizeof(MacCalls.StatFs), 2);
            for (int i = 0; i < count; i++) list.Add((Libc.Text(p[i].On), Libc.Text(p[i].Type), Libc.Text(p[i].From), p[i].Flags));
        }
        return list;
    }

    private static List<Drive> MacDrives()
    {
        var list = new List<Drive>();
        foreach (var (path, type, from, flags) in MacMounts())
        {
            bool root = path == "/";
            if (!root && !path.StartsWith("/Volumes/") || (flags & 0x100000) != 0 && !root || (flags & 0x1000) == 0) continue;   // hidden, or on the network
            string name = root ? "" : Paths.Name(path);
            if (root)
                // The name of the start volume is the link in /Volumes that leads to "/".
                try { name = new DirectoryInfo("/Volumes").EnumerateFileSystemInfos().FirstOrDefault(f => f.LinkTarget == "/")?.Name ?? ""; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            var kind = root ? DriveKind.Fixed : type is "cd9660" or "udf" or "cddafs" ? DriveKind.Optical : DriveKind.Removable;
            var silent = new Drive(name, path, kind, -1, -1, false, !root, type) { Device = from };
            list.Add(Within(1500, silent, () => { var facts = Disk.Real.Facts(path); return silent with { Total = facts.Total, Free = facts.Free, IsReady = true }; }));
        }
        return list;
    }

    private static List<Place> MacNetwork() =>
        [.. MacMounts().Where(m => (m.Flags & 0x1000) == 0 && (m.Flags & 0x100000) == 0 && m.Type is not ("autofs" or "devfs")).Select(m => new Place(PlaceKind.Network, m.From, m.Path))];

    private static List<Place> MacCloud()
    {
        var list = new List<Place> { new(PlaceKind.Cloud, "iCloud Drive", Home + "/Library/Mobile Documents/com~apple~CloudDocs") };
        // Every service that uses Apple's file provider has its folder here: "GoogleDrive-ann@example.com", "OneDrive-Personal", "Dropbox".
        string storage = Home + "/Library/CloudStorage";
        try { Folder.Read(storage, part => { foreach (var e in part) if (e.IsFolder) list.Add(new Place(PlaceKind.Cloud, e.Name.Replace("GoogleDrive", "Google Drive"), storage + "/" + e.Name)); }); }
        catch (FolderException) { }
        list.AddRange(Dropbox(Home + "/.dropbox/info.json"));
        list.AddRange(Nextcloud(Home + "/Library/Preferences/Nextcloud/nextcloud.cfg"));
        return list;
    }

    private static bool MacEject(Drive drive, out string? problem) => Run("/usr/sbin/diskutil", out problem, "eject", drive.Path);

    /// <summary>Everything that is mounted shows up in /Volumes.</summary>
    private sealed class Volumes : IDisposable
    {
        private readonly FolderWatcher _watcher = new("/Volumes", _ => Tell());
        public void Dispose() => _watcher.Dispose();
    }
}
