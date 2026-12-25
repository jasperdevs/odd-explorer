using System.Runtime.InteropServices;

namespace OddExplorer.Files;

/// <summary>On Intel the names with 64-bit file numbers have an ending; on Apple's own processors they are the only ones.</summary>
internal static unsafe partial class MacCalls
{
    [StructLayout(LayoutKind.Explicit, Size = 144)]
    public struct MacStat
    {
        [FieldOffset(0)] public int Device;
        [FieldOffset(4)] public ushort Mode;
        [FieldOffset(6)] public ushort Links;
        [FieldOffset(8)] public ulong Id;
        [FieldOffset(16)] public uint Owner;
        [FieldOffset(32)] public long Accessed; [FieldOffset(40)] public long AccessedNs;
        [FieldOffset(48)] public long Modified; [FieldOffset(56)] public long ModifiedNs;
        [FieldOffset(64)] public long Changed; [FieldOffset(72)] public long ChangedNs;
        [FieldOffset(80)] public long Born; [FieldOffset(88)] public long BornNs;
        [FieldOffset(96)] public long Size;
        [FieldOffset(104)] public long Blocks;
        [FieldOffset(116)] public uint Flags;
    }

    [StructLayout(LayoutKind.Explicit, Size = 2168)]
    public struct StatFs
    {
        [FieldOffset(0)] public uint BlockSize;
        [FieldOffset(8)] public ulong Blocks;
        [FieldOffset(24)] public ulong Available;
        [FieldOffset(64)] public uint Flags;
        [FieldOffset(72)] public fixed byte Type[16];
        [FieldOffset(88)] public fixed byte On[1024];
        [FieldOffset(1112)] public fixed byte From[1024];
    }

    private static readonly bool Arm = RuntimeInformation.ProcessArchitecture == Architecture.Arm64;
    private const string C = "libc";

    [LibraryImport(C, SetLastError = true, EntryPoint = "stat")] private static partial int StatArm(byte* path, MacStat* stat);
    [LibraryImport(C, SetLastError = true, EntryPoint = "stat$INODE64")] private static partial int StatIntel(byte* path, MacStat* stat);
    [LibraryImport(C, SetLastError = true, EntryPoint = "lstat")] private static partial int LstatArm(byte* path, MacStat* stat);
    [LibraryImport(C, SetLastError = true, EntryPoint = "lstat$INODE64")] private static partial int LstatIntel(byte* path, MacStat* stat);
    [LibraryImport(C, SetLastError = true, EntryPoint = "fstat")] private static partial int FstatArm(int file, MacStat* stat);
    [LibraryImport(C, SetLastError = true, EntryPoint = "fstat$INODE64")] private static partial int FstatIntel(int file, MacStat* stat);
    [LibraryImport(C, SetLastError = true, EntryPoint = "opendir")] private static partial nint OpendirArm(byte* path);
    [LibraryImport(C, SetLastError = true, EntryPoint = "opendir$INODE64")] private static partial nint OpendirIntel(byte* path);
    [LibraryImport(C, SetLastError = true, EntryPoint = "readdir")] private static partial byte* ReaddirArm(nint folder);
    [LibraryImport(C, SetLastError = true, EntryPoint = "readdir$INODE64")] private static partial byte* ReaddirIntel(nint folder);
    [LibraryImport(C, SetLastError = true, EntryPoint = "statfs")] private static partial int StatfsArm(byte* path, StatFs* info);
    [LibraryImport(C, SetLastError = true, EntryPoint = "statfs$INODE64")] private static partial int StatfsIntel(byte* path, StatFs* info);
    [LibraryImport(C, SetLastError = true, EntryPoint = "getfsstat")] private static partial int GetfsstatArm(StatFs* list, int size, int flags);
    [LibraryImport(C, SetLastError = true, EntryPoint = "getfsstat$INODE64")] private static partial int GetfsstatIntel(StatFs* list, int size, int flags);

    public static int Stat(byte* path, MacStat* stat) => Arm ? StatArm(path, stat) : StatIntel(path, stat);
    public static int Lstat(byte* path, MacStat* stat) => Arm ? LstatArm(path, stat) : LstatIntel(path, stat);
    public static int Fstat(int file, MacStat* stat) => Arm ? FstatArm(file, stat) : FstatIntel(file, stat);
    public static nint Opendir(byte* path) => Arm ? OpendirArm(path) : OpendirIntel(path);
    public static byte* Readdir(nint folder) => Arm ? ReaddirArm(folder) : ReaddirIntel(folder);
    public static int Statfs(byte* path, StatFs* info) => Arm ? StatfsArm(path, info) : StatfsIntel(path, info);
    public static int Getfsstat(StatFs* list, int size, int flags) => Arm ? GetfsstatArm(list, size, flags) : GetfsstatIntel(list, size, flags);

    [LibraryImport(C, SetLastError = true)] public static partial int renamex_np(byte* from, byte* to, uint flags);
    [LibraryImport(C, SetLastError = true)] public static partial int clonefile(byte* from, byte* to, uint flags);
    [LibraryImport(C, SetLastError = true)] public static partial int fcopyfile(int from, int to, nint state, uint flags);
    [LibraryImport(C, SetLastError = true)] public static partial int fchflags(int file, uint flags);
    [LibraryImport(C, SetLastError = true)] public static partial int fsetattrlist(int file, void* list, void* data, nuint size, uint options);
    [LibraryImport(C, SetLastError = true)] public static partial int getattrlist(byte* path, void* list, void* data, nuint size, uint options);
    [LibraryImport(C, SetLastError = true)] public static partial nint flistxattr(int file, byte* list, nuint size, int options);
    [LibraryImport(C, SetLastError = true)] public static partial nint pathconf(byte* path, int name);
    [LibraryImport(C, SetLastError = true)] public static partial nint getxattr(byte* path, byte* name, void* value, nuint size, uint position, int options);
    [LibraryImport(C, SetLastError = true)] public static partial int setxattr(byte* path, byte* name, void* value, nuint size, uint position, int options);
}

internal sealed unsafe class MacDisk : UnixDisk
{
    public override byte[]? Origin(string path)
    {
        byte* value = stackalloc byte[1024];
        fixed (byte* p = Libc.Bytes(path), name = "com.apple.quarantine\0"u8)
        {
            nint size = MacCalls.getxattr(p, name, value, 1024, 0, 0);
            return size > 0 ? new Span<byte>(value, (int)size).ToArray() : null;
        }
    }
    public override void MarkOrigin(string path, byte[] note)
    {
        fixed (byte* p = Libc.Bytes(path), name = "com.apple.quarantine\0"u8, value = note) MacCalls.setxattr(p, name, value, (nuint)note.Length, 0, 0);
    }

    private const int CloseOnExec = 0x1000000, NoFollow = 0x100;
    protected override int Creating => 0x200 | 0x800 | 2 | CloseOnExec | NoFollow;
    internal override int Reading => CloseOnExec | NoFollow | 4;
    protected override int OpeningFolder => CloseOnExec | NoFollow | 0x100000;
    protected override int NotEmpty => 66;

    protected override ProblemKind? KindOf(int code) => code switch
    {
        63 => ProblemKind.TooLong,
        92 => ProblemKind.NameNotAllowed,
        69 => ProblemKind.NoSpace,                                          // the quota
        50 or 51 or 53 or 57 or 60 or 64 or 65 or 70 or 83 => ProblemKind.DriveGone,
        _ => null,
    };

    private static bool Convert(bool ok, in MacCalls.MacStat x, out UnixStat stat)
    {
        stat = new UnixStat
        {
            Mode = x.Mode, Links = x.Links, Owner = x.Owner, Flags = x.Flags, Device = (uint)x.Device, Id = x.Id, Size = x.Size, Blocks = x.Blocks,
            Accessed = x.Accessed, AccessedNs = x.AccessedNs, Modified = x.Modified, ModifiedNs = x.ModifiedNs,
            Changed = x.Changed, ChangedNs = x.ChangedNs, Born = x.Born, BornNs = x.BornNs,
        };
        return ok;
    }

    internal override bool Stat(byte* path, bool follow, out UnixStat stat)
    {
        MacCalls.MacStat x = default;
        return Convert((follow ? MacCalls.Stat(path, &x) : MacCalls.Lstat(path, &x)) == 0, x, out stat);
    }

    internal override bool Stat(int file, out UnixStat stat)
    {
        MacCalls.MacStat x = default;
        return Convert(MacCalls.Fstat(file, &x) == 0, x, out stat);
    }

    public override string? Spelling(string path)
    {
        // struct attrlist with ATTR_CMN_NAME. The answer: its length, then where the name begins (counted from here) and its length.
        uint* list = stackalloc uint[6] { 5, 1, 0, 0, 0, 0 };
        byte* data = stackalloc byte[1100];
        fixed (byte* p = Libc.Bytes(path)) if (MacCalls.getattrlist(p, list, data, 1100, 1) != 0) return null;   // FSOPT_NOFOLLOW
        int start = 4 + *(int*)(data + 4);
        return start is >= 12 and < 1100 ? Libc.Text(data + start) : null;
    }

    protected override nint OpenFolder(byte* path) => MacCalls.Opendir(path);

    protected override byte* NextName(nint folder, out byte kind)
    {
        byte* entry = MacCalls.Readdir(folder);
        kind = entry == null ? (byte)0 : entry[20];
        return entry == null ? null : entry + 21;
    }

    protected override int RenameExclusive(byte* from, byte* to, out bool notSupported)
    {
        notSupported = false;
        if (MacCalls.renamex_np(from, to, 4) == 0) return 0;
        notSupported = Marshal.GetLastPInvokeError() is 45 or 102 or Libc.Einval;
        return -1;
    }

    protected override EntryFlags ExtraFlags(string name, in UnixStat stat)
    {
        var flags = EntryFlags.None;
        if ((stat.Flags & 0x8000) != 0) flags |= EntryFlags.Hidden;
        if ((stat.Flags & 0x40000000) != 0) flags |= EntryFlags.OnlineOnly;   // SF_DATALESS: iCloud took the content away
        if ((stat.Flags & 0x2) != 0) flags |= EntryFlags.ReadOnly;            // locked in the Finder
        return flags;
    }

    private static bool Fs(string path, out MacCalls.StatFs info)
    {
        fixed (MacCalls.StatFs* to = &info)
        fixed (byte* p = Libc.Bytes(path)) return MacCalls.Statfs(p, to) == 0;
    }

    public override bool IsNetwork(string path)
    {
        for (string? at = path; at != null; at = Paths.Parent(at)) if (Fs(at, out var info)) return (info.Flags & 0x1000) == 0;   // MNT_LOCAL
        return false;
    }

    public override DriveFacts Facts(string folder)
    {
        if (!Fs(folder, out var info)) throw Error(folder);
        var look = LookThrough(folder) ?? throw new DiskException(ProblemKind.Gone, Libc.Enoent, folder);
        string type = Libc.Text(info.Type);
        nint capitals;
        fixed (byte* p = Libc.Bytes(folder)) capitals = MacCalls.pathconf(p, 11);   // _PC_CASE_SENSITIVE; -1: cannot say
        return new DriveFacts(look.Volume, Libc.Text(info.On), type, (long)info.Available * info.BlockSize, (long)info.Blocks * info.BlockSize,
            capitals == 1, (info.Flags & 0x1000) == 0, type == "apfs", type == "msdos" ? uint.MaxValue : long.MaxValue);
    }

    internal override void FlushFile(int file, bool settle, bool others, string path)
    {
        // Only F_FULLFSYNC empties the drive's own memory, and then for everything that was handed over before.
        if (settle && Libc.Fcntl(file, 51, 0) != -1) return;
        if (Libc.fsync(file) != 0 && Marshal.GetLastPInvokeError() is not (45 or 102 or Libc.Einval)) throw Error(path, true);
    }

    internal override void Forget(int file) => Libc.Fcntl(file, 48, 1);   // F_NOCACHE

    internal override string? CopyLook(int from, int to, in UnixStat stat, string target)
    {
        string? lost = null;
        // Rights with access lists, flags, extended attributes with the resource fork.
        if (MacCalls.fcopyfile(from, to, 0, 1 | 2 | 4) != 0)
        {
            int code = Marshal.GetLastPInvokeError();
            if (code is Libc.Enospc or 69 or Libc.Eio or Libc.Enodev or Libc.Enxio) throw Error(code, target, true);
            lost = "attributes";
        }
        // A locked file cannot be renamed, so the copy could not get its name.
        if ((stat.Flags & 6) != 0) { MacCalls.fchflags(to, stat.Flags & 0xFFFF & ~6u); lost = lost == null ? "lock" : lost + " lock"; }
        long* times = stackalloc long[4] { stat.Accessed, stat.AccessedNs, stat.Modified, stat.ModifiedNs };
        Libc.futimens(to, times);
        // The date it was made: struct attrlist with ATTR_CMN_CRTIME.
        uint* list = stackalloc uint[6] { 5, 0x200, 0, 0, 0, 0 };
        long* born = stackalloc long[2] { stat.Born, stat.BornNs };
        MacCalls.fsetattrlist(to, list, born, 16, 0);
        return lost;
    }

    public override string Extras(string path)
    {
        using var file = OpenFor(path, Reading, false);
        byte[] list = new byte[65536];
        nint size;
        fixed (byte* p = list) size = MacCalls.flistxattr((int)file.DangerousGetHandle(), p, (nuint)list.Length, 0);
        if (size <= 0) return "";
        // Notes that the system itself makes, and makes again.
        string[] own = ["com.apple.quarantine", "com.apple.provenance", "com.apple.lastuseddate", "com.apple.macl", "com.apple.metadata:kMDItemWhereFroms"];
        return string.Join('\n', Libc.Text(list.AsSpan(0, (int)size)).Split('\0').Where(n => n != "" && !own.Any(n.StartsWith)).Order(StringComparer.Ordinal));
    }

    public override Part? Clone(Source source, string path, CancellationToken ct)
    {
        var from = (UnixSource)source;
        if ((from.Stat.Flags & 6) != 0) return null;   // locked, see CopyLook
        fixed (byte* a = Libc.Bytes(source.Path))
        fixed (byte* b = Libc.Bytes(path))
            if (MacCalls.clonefile(a, b, 1 | 2) != 0) return Marshal.GetLastPInvokeError() is Libc.Enospc or Libc.Eexist ? throw Error(path, true) : null;
        return new UnixPart(this, path, OpenFor(path, Reading, true)) { IsWhole = true };
    }
}
