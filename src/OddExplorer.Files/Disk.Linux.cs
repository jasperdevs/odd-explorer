using System.Runtime.InteropServices;

namespace OddExplorer.Files;

internal static unsafe partial class LinuxCalls
{
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    public struct Statx
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(16)] public uint Links;
        [FieldOffset(20)] public uint Owner;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(32)] public ulong Id;
        [FieldOffset(40)] public long Size;
        [FieldOffset(48)] public long Blocks;
        [FieldOffset(64)] public long Accessed; [FieldOffset(72)] public uint AccessedNs;
        [FieldOffset(80)] public long Born; [FieldOffset(88)] public uint BornNs;
        [FieldOffset(96)] public long Changed; [FieldOffset(104)] public uint ChangedNs;
        [FieldOffset(112)] public long Modified; [FieldOffset(120)] public uint ModifiedNs;
        [FieldOffset(136)] public uint DeviceMajor;
        [FieldOffset(140)] public uint DeviceMinor;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct StatFs { public long Type, BlockSize; public ulong Blocks, Free, Available, Files, FreeFiles; public long FsId, NameLength, FragmentSize, Flags; public fixed long Spare[8]; }

    // By number, because older C libraries do not have these two as functions.
    [LibraryImport("libc", SetLastError = true, EntryPoint = "syscall")]
    public static partial long Syscall(long number, long a, void* b, long c, void* d, long e);
    [LibraryImport("libc", SetLastError = true)] public static partial int statfs(byte* path, StatFs* info);
    [LibraryImport("libc", SetLastError = true)] public static partial nint opendir(byte* path);
    [LibraryImport("libc", SetLastError = true)] public static partial byte* readdir(nint folder);
    [LibraryImport("libc", SetLastError = true)] public static partial int fallocate(int file, int mode, long offset, long size);
    [LibraryImport("libc", SetLastError = true)] public static partial int syncfs(int file);
    [LibraryImport("libc", SetLastError = true)] public static partial int sync_file_range(int file, long offset, long size, uint flags);
    [LibraryImport("libc")] public static partial int posix_fadvise(int file, long offset, long size, int advice);
    [LibraryImport("libc", SetLastError = true)] public static partial int ioctl(int file, nuint request, nint value);
    [LibraryImport("libc", SetLastError = true)] public static partial nint flistxattr(int file, byte* list, nuint size);
    [LibraryImport("libc", SetLastError = true)] public static partial nint fgetxattr(int file, byte* name, void* value, nuint size);
    [LibraryImport("libc", SetLastError = true)] public static partial int fsetxattr(int file, byte* name, void* value, nuint size, int flags);
}

internal sealed unsafe class LinuxDisk : UnixDisk
{
    private static readonly bool Arm = RuntimeInformation.ProcessArchitecture == Architecture.Arm64;
    private const int CloseOnExec = 0x80000;
    private static readonly int NoFollow = Arm ? 0x8000 : 0x20000, OnlyFolder = Arm ? 0x4000 : 0x10000;

    protected override int Creating => 0x40 | 0x80 | 2 | CloseOnExec | NoFollow;
    internal override int Reading => CloseOnExec | NoFollow | 0x800;
    protected override int OpeningFolder => CloseOnExec | OnlyFolder | NoFollow;
    protected override int NotEmpty => 39;

    protected override ProblemKind? KindOf(int code) => code switch
    {
        36 => ProblemKind.TooLong,
        84 => ProblemKind.NameNotAllowed,
        122 => ProblemKind.NoSpace,                                         // the quota
        101 or 103 or 107 or 110 or 112 or 113 or 116 or 123 => ProblemKind.DriveGone,
        121 => ProblemKind.ReadError,
        _ => null,
    };

    private static bool Convert(bool ok, in LinuxCalls.Statx x, out UnixStat stat)
    {
        stat = new UnixStat
        {
            Mode = x.Mode, Links = x.Links, Owner = x.Owner, Id = x.Id, Size = x.Size, Blocks = x.Blocks, Device = (ulong)x.DeviceMajor << 32 | x.DeviceMinor,
            Accessed = x.Accessed, AccessedNs = x.AccessedNs, Modified = x.Modified, ModifiedNs = x.ModifiedNs, Changed = x.Changed, ChangedNs = x.ChangedNs,
            // Not every file system knows when a file was made.
            Born = (x.Mask & 0x800) != 0 ? x.Born : x.Modified, BornNs = (x.Mask & 0x800) != 0 ? x.BornNs : x.ModifiedNs,
        };
        return ok;
    }

    internal override bool Stat(byte* path, bool follow, out UnixStat stat)
    {
        LinuxCalls.Statx x = default;
        long flags = follow ? 0 : 0x100;
        return Convert(LinuxCalls.Syscall(Arm ? 291 : 332, -100, path, flags, (void*)0xFFF, (long)&x) == 0, x, out stat);
    }

    internal override bool Stat(int file, out UnixStat stat)
    {
        LinuxCalls.Statx x = default;
        byte empty = 0;
        return Convert(LinuxCalls.Syscall(Arm ? 291 : 332, file, &empty, 0x1000, (void*)0xFFF, (long)&x) == 0, x, out stat);
    }

    protected override nint OpenFolder(byte* path) => LinuxCalls.opendir(path);

    protected override byte* NextName(nint folder, out byte kind)
    {
        byte* entry = LinuxCalls.readdir(folder);
        kind = entry == null ? (byte)0 : entry[18];
        return entry == null ? null : entry + 19;
    }

    protected override int RenameExclusive(byte* from, byte* to, out bool notSupported)
    {
        notSupported = false;
        if (LinuxCalls.Syscall(Arm ? 276 : 316, -100, from, -100, to, 1) == 0) return 0;
        // EINVAL: this file system does not know "never replace" (or the folder goes into itself, which the careful way finds too).
        notSupported = Marshal.GetLastPInvokeError() is Libc.Einval or 38 or 95;
        return -1;
    }

    protected override EntryFlags ExtraFlags(string name, in UnixStat stat) => 0;

    private static LinuxCalls.StatFs? Fs(string path)
    {
        LinuxCalls.StatFs info;
        fixed (byte* p = Libc.Bytes(path)) return LinuxCalls.statfs(p, &info) == 0 ? info : null;
    }

    private static bool IsNetworkType(long type, string path) => (uint)type switch
    {
        0x6969 or 0xFF534D42 or 0xFE534D42 or 0x517B or 0x01021997 or 0x5346414F or 0x00C36400 => true,   // nfs, cifs, smb, 9p, afs, ceph
        0x65735546 => LinuxMounts.For(path) is { } mount && LinuxMounts.IsNetwork(mount.Type),            // FUSE is many things
        _ => false,
    };

    public override bool IsNetwork(string path)
    {
        for (string? at = path; at != null; at = Paths.Parent(at)) if (Fs(at) is { } info) return IsNetworkType(info.Type, at);
        return false;
    }

    public override DriveFacts Facts(string folder)
    {
        if (Fs(folder) is not { } info) throw Error(folder);
        var look = LookThrough(folder) ?? throw new DiskException(ProblemKind.Gone, Libc.Enoent, folder);
        uint type = (uint)info.Type;
        long size = info.FragmentSize > 0 ? info.FragmentSize : info.BlockSize;
        bool fat = type == 0x4D44;
        // FAT, exFAT, NTFS (new driver) and Windows servers do not tell capitals apart.
        bool capitals = !(fat || type is 0x2011BAB0 or 0x7366746E or 0xFF534D42 or 0xFE534D42 or 0x517B);
        bool clones = type is 0x9123683E or 0x58465342 or 0xCA451A4E;   // btrfs, xfs, bcachefs
        var mount = LinuxMounts.For(folder);
        return new DriveFacts(look.Volume, mount?.Path ?? "/", mount?.Type ?? type.ToString("x"), (long)info.Available * size, (long)info.Blocks * size,
            capitals, IsNetworkType(info.Type, folder), clones, fat ? uint.MaxValue : long.MaxValue);
    }

    internal void Allocate(int file, long size, string path)
    {
        if (size == 0 || LinuxCalls.fallocate(file, 0, 0, size) == 0) return;
        if (Marshal.GetLastPInvokeError() is Libc.Enospc or 122) throw Error(path, true);
    }

    internal override void FlushFile(int file, bool settle, bool others, string path)
    {
        if (!settle) { LinuxCalls.sync_file_range(file, 0, 0, 2); return; }   // only a start: settling waits for all of them
        int result = others ? LinuxCalls.syncfs(file) : Libc.fsync(file);
        if (result != 0 && Marshal.GetLastPInvokeError() is not (Libc.Einval or 38 or 95)) throw Error(path, true);
    }

    internal override void Forget(int file) => LinuxCalls.posix_fadvise(file, 0, 0, 4);

    internal override string? CopyLook(int from, int to, in UnixStat stat, string target)
    {
        // A stick has no rights to keep; that is no reason to stop. Set-user-id and the like are left out on purpose.
        Libc.fchmod(to, stat.Mode & 0x3FF);
        string? lost = CopyAttributes(from, to);
        long* times = stackalloc long[4] { stat.Accessed, stat.AccessedNs, stat.Modified, stat.ModifiedNs };
        if (Libc.futimens(to, times) != 0 && Marshal.GetLastPInvokeError() is Libc.Eio or Libc.Enospc or Libc.Enodev) throw Error(target, true);
        return lost;
    }

    private static bool Matters(string name) => name.StartsWith("user.") && !name.StartsWith("user.xdg.") && !name.StartsWith("user.baloo.") && !name.StartsWith("user.dublincore.") && !name.StartsWith("user.mime_type");

    public override string Extras(string path)
    {
        using var file = OpenFor(path, Reading, false);
        int number = (int)file.DangerousGetHandle();
        byte[] list = new byte[65536];
        nint size;
        fixed (byte* p = list) size = LinuxCalls.flistxattr(number, p, (nuint)list.Length);
        if (size <= 0) return "";
        return string.Join('\n', Libc.Text(list.AsSpan(0, (int)size)).Split('\0').Where(Matters).Order(StringComparer.Ordinal));
    }

    private static string? CopyAttributes(int from, int to)
    {
        nint size = LinuxCalls.flistxattr(from, null, 0);
        if (size <= 0) return null;
        string? lost = null;
        byte[] list = new byte[size + 1024], value = new byte[65536];
        fixed (byte* names = list)
        fixed (byte* data = value)
        {
            size = LinuxCalls.flistxattr(from, names, (nuint)list.Length);
            for (byte* name = names; name < names + size;)
            {
                int length = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(name).Length;
                string text = Libc.Text(name);
                bool ours = text.StartsWith("user."), rights = text == "system.posix_acl_access";
                if (ours || rights)
                {
                    nint got = LinuxCalls.fgetxattr(from, name, data, (nuint)value.Length);
                    bool kept = got >= 0 && LinuxCalls.fsetxattr(to, name, data, (nuint)got, 0) == 0;
                    if (!kept && Matters(text))
                        lost = lost == null ? text : lost + " " + text;
                }
                name += length + 1;
            }
        }
        return lost;
    }

    public override Part? Clone(Source source, string path, CancellationToken ct)
    {
        var file = OpenFor(path, Creating, true, 0x180);
        var part = new UnixPart(this, path, file);
        if (LinuxCalls.ioctl((int)file.DangerousGetHandle(), 0x40049409, ((UnixSource)source).Number) == 0) return part;
        part.Dispose();
        return null;
    }
}

/// <summary>/proc/self/mountinfo, which says what is mounted where.</summary>
internal static class LinuxMounts
{
    public sealed record Mount(string Path, string Type, string Device, string DeviceNumber, bool IsBind);

    public static List<Mount> All()
    {
        var list = new List<Mount>();
        string[] lines;
        try { lines = File.ReadAllLines("/proc/self/mountinfo"); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return list; }
        foreach (string line in lines) if (Parse(line) is { } mount) list.Add(mount);
        return list;
    }

    /// <summary>"36 35 98:0 /mnt1 /mnt2 rw,noatime master:1 - ext3 /dev/root rw,errors=continue"</summary>
    internal static Mount? Parse(string line)
    {
        string[] halves = line.Split(" - ", 2);
        if (halves.Length != 2) return null;
        string[] left = halves[0].Split(' '), right = halves[1].Split(' ');
        return left.Length < 5 || right.Length < 2 ? null : new Mount(Plain(left[4]), right[0], Plain(right[1]), left[2], left[3] != "/");
    }

    /// <summary>Spaces and the like are written as \040.</summary>
    private static string Plain(string text)
    {
        if (!text.Contains('\\')) return text;
        var bytes = new List<byte>();
        byte[] all = System.Text.Encoding.UTF8.GetBytes(text);
        for (int i = 0; i < all.Length; i++)
        {
            if (all[i] == '\\' && i + 3 < all.Length && all[i + 1] is >= (byte)'0' and <= (byte)'3')
            { bytes.Add((byte)((all[i + 1] - '0') * 64 + (all[i + 2] - '0') * 8 + (all[i + 3] - '0'))); i += 3; }
            else bytes.Add(all[i]);
        }
        return System.Text.Encoding.UTF8.GetString(bytes.ToArray());
    }

    /// <summary>The last one that is the path or above it: later mounts lie on top of earlier ones.</summary>
    public static Mount? For(string path)
    {
        Mount? best = null;
        foreach (var mount in All())
            if ((mount.Path == "/" || path == mount.Path || path.StartsWith(mount.Path + "/", StringComparison.Ordinal)) && (best == null || mount.Path.Length >= best.Path.Length)) best = mount;
        return best;
    }

    public static bool IsNetwork(string type) => type is "nfs" or "nfs4" or "cifs" or "smb3" or "smbfs" or "9p" or "afs" or "ceph" or "davfs" or "fuse.sshfs" or "fuse.davfs2" or "fuse.rclone" or "fuse.gvfsd-fuse" or "fuse.glusterfs" or "fuse.curlftpfs";
}
