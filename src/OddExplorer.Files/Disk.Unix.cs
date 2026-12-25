using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace OddExplorer.Files;

/// <summary>
/// The calls that Linux and macOS share. Paths go to the system as bytes made here: on Linux a name can hold bytes that are
/// no valid text, and .NET would turn them into "?", so that such a file could be seen but never reached. Here each such byte
/// becomes a lone half surrogate (U+DC80 to U+DCFF, as Python does) and turns back into the same byte.
/// </summary>
internal static unsafe partial class Libc
{
    public const int Enoent = 2, Eintr = 4, Eio = 5, Enxio = 6, Eacces = 13, Eexist = 17, Exdev = 18, Enodev = 19, Enotdir = 20, Eisdir = 21, Einval = 22, Efbig = 27, Enospc = 28, Erofs = 30;
    private const string C = "libc";

    [LibraryImport(C, SetLastError = true)] public static partial int rename(byte* from, byte* to);
    [LibraryImport(C, SetLastError = true)] public static partial int link(byte* from, byte* to);
    [LibraryImport(C, SetLastError = true)] public static partial int unlink(byte* path);
    [LibraryImport(C, SetLastError = true)] public static partial int rmdir(byte* path);
    [LibraryImport(C, SetLastError = true)] public static partial int mkdir(byte* path, uint mode);
    [LibraryImport(C, SetLastError = true)] public static partial int symlink(byte* target, byte* path);
    [LibraryImport(C, SetLastError = true)] public static partial nint readlink(byte* path, byte* buffer, nuint size);
    [LibraryImport(C, SetLastError = true)] public static partial int fchmod(int file, uint mode);
    [LibraryImport(C, SetLastError = true)] public static partial int fsync(int file);
    [LibraryImport(C, SetLastError = true)] public static partial int ftruncate(int file, long size);
    [LibraryImport(C, SetLastError = true)] public static partial long lseek(int file, long offset, int from);
    [LibraryImport(C, SetLastError = true)] public static partial nint pread(int file, byte* buffer, nuint size, long offset);
    [LibraryImport(C, SetLastError = true)] public static partial nint pwrite(int file, byte* buffer, nuint size, long offset);
    [LibraryImport(C, SetLastError = true)] public static partial int futimens(int file, long* times);
    [LibraryImport(C, SetLastError = true)] public static partial int utimensat(int folder, byte* path, long* times, int flags);
    [LibraryImport(C, SetLastError = true)] public static partial int closedir(nint folder);
    [LibraryImport(C, SetLastError = true)] public static partial int access(byte* path, int mode);
    [LibraryImport(C)] public static partial uint getuid();
    [LibraryImport(C, SetLastError = true, EntryPoint = "open")] private static partial int OpenPlain(byte* path, int flags, uint mode);
    // On Apple's own processors the third argument of open is looked for on the stack, behind the eight of the registers.
    [LibraryImport(C, SetLastError = true, EntryPoint = "open")]
    private static partial int OpenApple(byte* path, int flags, long r2, long r3, long r4, long r5, long r6, long r7, long mode);
    [LibraryImport(C, SetLastError = true, EntryPoint = "fcntl")] private static partial int FcntlPlain(int file, int command, nint value);
    [LibraryImport(C, SetLastError = true, EntryPoint = "fcntl")]
    private static partial int FcntlApple(int file, int command, long r2, long r3, long r4, long r5, long r6, long r7, nint value);

    private static readonly bool OnStack = OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64;
    public static int Open(byte* path, int flags, uint mode) => OnStack ? OpenApple(path, flags, 0, 0, 0, 0, 0, 0, mode) : OpenPlain(path, flags, mode);
    public static int Fcntl(int file, int command, nint value) => OnStack ? FcntlApple(file, command, 0, 0, 0, 0, 0, 0, value) : FcntlPlain(file, command, value);

    /// <summary>The bytes of a name or path, with a zero at the end.</summary>
    public static byte[] Bytes(string text)
    {
        var bytes = new byte[Encoding.UTF8.GetMaxByteCount(text.Length) + 1];
        int count = 0;
        for (int i = 0; i < text.Length;)
        {
            if (text[i] is >= '\uDC80' and <= '\uDCFF' && (i == 0 || !char.IsHighSurrogate(text[i - 1]))) { bytes[count++] = (byte)(text[i++] - 0xDC00); continue; }
            Rune.DecodeFromUtf16(text.AsSpan(i), out var rune, out int used);   // another lone half becomes U+FFFD
            count += rune.EncodeToUtf8(bytes.AsSpan(count));
            i += used;
        }
        return bytes.AsSpan(0, count + 1).ToArray();
    }

    public static string Text(ReadOnlySpan<byte> bytes)
    {
        if (System.Text.Unicode.Utf8.IsValid(bytes)) return Encoding.UTF8.GetString(bytes);
        var text = new StringBuilder(bytes.Length);
        while (bytes.Length > 0)
        {
            if (Rune.DecodeFromUtf8(bytes, out var rune, out int used) == System.Buffers.OperationStatus.Done) { text.Append(rune.ToString()); bytes = bytes[used..]; }
            else { text.Append((char)(0xDC00 + bytes[0])); bytes = bytes[1..]; }
        }
        return text.ToString();
    }

    public static string Text(byte* zeroEnded) => Text(MemoryMarshal.CreateReadOnlySpanFromNullTerminated(zeroEnded));
}

/// <summary>What stat says, the same for both systems.</summary>
internal struct UnixStat
{
    public uint Mode, Links, Flags, Owner;
    public ulong Device, Id;
    public long Size, Blocks;
    public long Accessed, AccessedNs, Modified, ModifiedNs, Changed, ChangedNs, Born, BornNs;

    public readonly bool IsFolder => (Mode & 0xF000) == 0x4000;
    public readonly bool IsLink => (Mode & 0xF000) == 0xA000;
    public readonly bool IsFile => (Mode & 0xF000) == 0x8000;
    public static long Ticks(long seconds, long ns) => seconds <= -62135596800 || seconds >= 253402300800 ? 0 : (seconds + 62135596800) * 10_000_000 + ns / 100;
}

internal abstract unsafe class UnixDisk : Disk
{
    protected abstract int Creating { get; }     // O_CREAT|O_EXCL|O_RDWR|O_CLOEXEC|O_NOFOLLOW
    internal abstract int Reading { get; }      // O_RDONLY|O_CLOEXEC|O_NOFOLLOW|O_NONBLOCK
    protected abstract int OpeningFolder { get; }

    /// <summary>false: failed, with the reason in the last system error.</summary>
    internal abstract bool Stat(byte* path, bool follow, out UnixStat stat);
    internal abstract bool Stat(int file, out UnixStat stat);
    protected abstract nint OpenFolder(byte* path);
    /// <summary>The next name (without the end zero). null: the end or an error.</summary>
    protected abstract byte* NextName(nint folder, out byte kind);
    /// <summary>0, or -1 with the reason in the last system error. NotSupported when the drive has no such call.</summary>
    protected abstract int RenameExclusive(byte* from, byte* to, out bool notSupported);
    protected abstract EntryFlags ExtraFlags(string name, in UnixStat stat);
    protected abstract ProblemKind? KindOf(int code);
    internal abstract void FlushFile(int file, bool settle, bool others, string path);
    /// <summary>Times (with nanoseconds), rights and extended attributes, from one open file or folder to another. Returns what was lost.</summary>
    internal abstract string? CopyLook(int from, int to, in UnixStat stat, string target);
    internal abstract void Forget(int file);

    internal DiskException Error(string path, bool writing = false) => Error(Marshal.GetLastPInvokeError(), path, writing);

    internal DiskException Error(int code, string path, bool writing = false) => new(KindOf(code) ?? code switch
    {
        Libc.Enoent => ProblemKind.Gone,
        1 or Libc.Eacces or Libc.Erofs => ProblemKind.NoAccess,
        Libc.Enospc => ProblemKind.NoSpace,
        Libc.Eexist => ProblemKind.Exists,
        Libc.Enotdir or Libc.Eisdir => ProblemKind.KindDiffers,
        Libc.Efbig => ProblemKind.TooLargeForDrive,
        Libc.Einval when writing => ProblemKind.NameNotAllowed,   // a colon or question mark on a stick with FAT
        16 or 26 => ProblemKind.Locked,                            // busy
        Libc.Enodev or Libc.Enxio => ProblemKind.DriveGone,
        Libc.Eio => writing ? ProblemKind.WriteError : ProblemKind.ReadError,
        _ => ProblemKind.Other,
    }, code, path);

    // ---- Looking ----

    private Entry Make(string name, in UnixStat stat, byte* path)
    {
        var flags = ExtraFlags(name, stat);
        bool folder = stat.IsFolder;
        if (stat.IsLink)
        {
            flags |= EntryFlags.Link;
            if (Stat(path, true, out var target)) folder = target.IsFolder;
            else flags |= EntryFlags.BrokenLink;
        }
        else if ((stat.Mode & 0x92) == 0 && !folder) flags |= EntryFlags.ReadOnly;   // nobody may write
        if (folder) flags |= EntryFlags.Folder;
        if (name.StartsWith('.')) flags |= EntryFlags.Hidden;
        if (stat.IsFolder && OperatingSystem.IsMacOS() && name.EndsWith(".app", StringComparison.OrdinalIgnoreCase)) flags |= EntryFlags.Package;
        return new Entry(name, folder ? -1 : stat.Size, UnixStat.Ticks(stat.Modified, stat.ModifiedNs), UnixStat.Ticks(stat.Born, stat.BornNs), flags);
    }

    internal Info ToInfo(string path, in UnixStat stat, byte* raw) =>
        new(Make(Paths.Name(path), stat, raw), stat.Mode, stat.Device, stat.Id, UnixStat.Ticks(stat.Changed, stat.ChangedNs), stat.Links, stat.Owner);

    public override void List(string folder, Action<Entry> each, CancellationToken ct = default)
    {
        byte[] start = Libc.Bytes(folder[^1] == '/' ? folder : folder + "/");
        nint handle;
        fixed (byte* p = start) handle = OpenFolder(p);
        if (handle == 0) throw Error(folder);
        // One buffer for all paths: the folder, then each name behind it.
        byte[] path = new byte[start.Length + 1024];
        start.CopyTo(path, 0);
        int at = start.Length - 1;
        try
        {
            fixed (byte* p = path)
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    byte* name = NextName(handle, out _);
                    if (name == null)
                    {
                        int code = Marshal.GetLastPInvokeError();
                        if (code != 0) throw Error(code, folder);
                        return;
                    }
                    var bytes = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(name);
                    if (bytes.SequenceEqual("."u8) || bytes.SequenceEqual(".."u8) || bytes.Length > 1023) continue;
                    bytes.CopyTo(path.AsSpan(at));
                    path[at + bytes.Length] = 0;
                    if (Stat(p, false, out var stat)) each(Make(Libc.Text(bytes), stat, p));
                    // Gone between the two calls is no entry. Anything else is one that says nothing about itself.
                    else if (Marshal.GetLastPInvokeError() != Libc.Enoent) each(new Entry(Libc.Text(bytes), 0, 0, 0, EntryFlags.Unreadable));
                }
        }
        finally { Libc.closedir(handle); }
    }

    public override Entry? Get(string path) => Look(path)?.Entry;

    public override Info? Look(string path) => Look(path, false);
    public override Info? LookThrough(string path) => Look(path, true);

    private Info? Look(string path, bool follow)
    {
        fixed (byte* p = Libc.Bytes(path))
        {
            if (Stat(p, follow, out var stat)) return ToInfo(path, stat, p);
            int code = Marshal.GetLastPInvokeError();
            return code is Libc.Enoent or Libc.Enotdir ? null : throw Error(code, path);
        }
    }

    public override void CheckFolder(string path)
    {
        fixed (byte* p = Libc.Bytes(path))
        {
            nint handle = OpenFolder(p);
            if (handle == 0) throw Error(path);
            Libc.closedir(handle);
        }
    }

    // ---- Changing ----

    public override Renaming Rename(string from, string to)
    {
        fixed (byte* a = Libc.Bytes(from))
        fixed (byte* b = Libc.Bytes(to))
        {
            if (RenameExclusive(a, b, out bool notSupported) == 0) return Renaming.Done;
            int code = Marshal.GetLastPInvokeError();
            if (notSupported) return RenameCarefully(a, b, from, to);
            return code switch
            {
                Libc.Eexist => Renaming.Exists,
                Libc.Exdev => Renaming.OtherDrive,
                _ => throw Error(code, from, true),
            };
        }
    }

    /// <summary>
    /// For drives (some network and FUSE ones) without "rename, but never replace". A file gets its new name as a second name
    /// first, which fails when the name is taken, and then loses the old one. Without second names only a look is left.
    /// </summary>
    private Renaming RenameCarefully(byte* a, byte* b, string from, string to)
    {
        if (!Stat(a, false, out var stat)) throw Error(from);
        if (Stat(b, false, out _)) return Renaming.Exists;
        if (Marshal.GetLastPInvokeError() != Libc.Enoent) throw Error(to, true);
        if (stat.IsFile && stat.Links == 1 && Libc.link(a, b) == 0)
        {
            if (Libc.unlink(a) == 0) return Renaming.Done;
            int why = Marshal.GetLastPInvokeError();
            Libc.unlink(b);   // the second name made above; the file still has its first
            throw Error(why, from, true);
        }
        if (stat.IsFile && Marshal.GetLastPInvokeError() == Libc.Eexist) return Renaming.Exists;
        // The system itself refuses to rename a folder onto a file, or onto a folder with something in it.
        if (Libc.rename(a, b) == 0) return Renaming.Done;
        int code = Marshal.GetLastPInvokeError();
        return code == Libc.Exdev ? Renaming.OtherDrive : code == Libc.Eexist ? Renaming.Exists : throw Error(code, from, true);
    }

    public override bool MakeFolder(string path)
    {
        fixed (byte* p = Libc.Bytes(path))
        {
            if (Libc.mkdir(p, 0x1FF) == 0) return true;   // 0777, less what the person's own umask takes away
            return Marshal.GetLastPInvokeError() == Libc.Eexist ? false : throw Error(path, true);
        }
    }

    public override void DeleteFile(string path, Info? expected)
    {
        fixed (byte* p = Libc.Bytes(path))
        {
            if (!Stat(p, false, out var stat)) throw Error(path);
            if (stat.IsFolder) throw new DiskException(ProblemKind.KindDiffers, 0, path);
            if (expected is { } before && !ToInfo(path, stat, p).IsUnchanged(before)) throw new DiskException(ProblemKind.Changed, 0, path);
            if (Libc.unlink(p) != 0) throw Error(path, true);
        }
    }

    public override bool DeleteWhen(string path, Func<Source, bool> check)
    {
        using var source = Open(path);
        if (!check(source)) return false;
        DeleteFile(path, source.Info);   // as it was before the check. Whatever writes into it changes a date that nobody can put back
        return true;
    }

    protected abstract int NotEmpty { get; }

    public override bool DeleteEmptyFolder(string path)
    {
        fixed (byte* p = Libc.Bytes(path))
        {
            if (Libc.rmdir(p) == 0) return true;
            int code = Marshal.GetLastPInvokeError();
            return code == NotEmpty || code == Libc.Eexist ? false : throw Error(code, path, true);
        }
    }

    public override bool CopyLink(string from, string to)
    {
        byte* target = stackalloc byte[4097];
        fixed (byte* a = Libc.Bytes(from))
        fixed (byte* b = Libc.Bytes(to))
        {
            nint length = Libc.readlink(a, target, 4096);
            if (length < 0) throw Error(from);
            target[length] = 0;
            if (Libc.symlink(target, b) != 0) return Marshal.GetLastPInvokeError() == Libc.Eexist ? false : throw Error(to, true);
            if (Stat(a, false, out var stat))
            {
                long* times = stackalloc long[4] { stat.Accessed, stat.AccessedNs, stat.Modified, stat.ModifiedNs };
                Libc.utimensat(OperatingSystem.IsMacOS() ? -2 : -100, b, times, OperatingSystem.IsMacOS() ? 0x20 : 0x100);   // the link itself
            }
            return true;
        }
    }

    public override bool MakeLink(string target, string path, bool toFolder)
    {
        fixed (byte* a = Libc.Bytes(target))
        fixed (byte* b = Libc.Bytes(path))
            return Libc.symlink(a, b) == 0 || (Marshal.GetLastPInvokeError() == Libc.Eexist ? false : throw Error(path, true));
    }

    public override string? CopyFolderLook(string from, string to)
    {
        using var a = OpenFor(from, OpeningFolder, false);
        using var b = OpenFor(to, OpeningFolder, true);
        int source = (int)a.DangerousGetHandle(), target = (int)b.DangerousGetHandle();
        if (!Stat(source, out var stat)) throw Error(from);
        return CopyLook(source, target, stat, to);
    }

    public override void FlushFolder(string path)
    {
        using var file = OpenFor(path, OpeningFolder, false);
        FlushFile((int)file.DangerousGetHandle(), true, false, path);
    }

    public override void FlushContent(string path, bool alone, Func<bool>? hurry = null)
    {
        if (!alone && OperatingSystem.IsLinux()) return;   // SettleAll writes everything that is in memory there
        using var file = OpenFor(path, Reading, false);
        FlushFile((int)file.DangerousGetHandle(), alone, false, path);
    }

    public override Source OpenPastMemory(string path)
    {
        var source = (UnixSource)Open(path);
        Forget(source.Number);
        return source;
    }

    public override void SettleAll(string folder)
    {
        using var file = OpenFor(folder, OpeningFolder, false);
        FlushFile((int)file.DangerousGetHandle(), true, true, folder);
    }

    protected SafeFileHandle OpenFor(string path, int flags, bool writing, uint mode = 0)
    {
        fixed (byte* p = Libc.Bytes(path))
        {
            int file;
            do file = Libc.Open(p, flags, mode); while (file < 0 && Marshal.GetLastPInvokeError() == Libc.Eintr);
            if (file < 0) throw Error(path, writing);
            return new SafeFileHandle(file, true);
        }
    }

    // ---- Content ----

    public override Source Open(string path)
    {
        // A pipe would wait for ever for somebody to write into it, so look first; "do not wait" covers the moment in between.
        fixed (byte* p = Libc.Bytes(path))
        {
            if (!Stat(p, false, out var stat)) throw Error(path);
            if (!stat.IsFile) throw new DiskException(stat.IsFolder || stat.IsLink ? ProblemKind.KindDiffers : ProblemKind.Special, 0, path);
        }
        return new UnixSource(this, path, OpenFor(path, Reading, false));
    }

    // 0600: nobody else may look into it before it has the rights of the original. Plain: 0666, less the person's umask.
    public override Part Create(string path, Source? like = null, bool plain = false) => new UnixPart(this, path, OpenFor(path, Creating, true, plain ? 0x1B6u : 0x180u));

    public override string? LinkText(string path)
    {
        byte* target = stackalloc byte[4097];
        fixed (byte* p = Libc.Bytes(path))
        {
            nint length = Libc.readlink(p, target, 4096);
            return length < 0 ? null : Libc.Text(new ReadOnlySpan<byte>(target, (int)length));
        }
    }
}

internal sealed unsafe class UnixSource : Source
{
    private readonly UnixDisk _disk;
    private readonly SafeFileHandle _file;
    internal readonly UnixStat Stat;
    public override Info Info { get; }

    public UnixSource(UnixDisk disk, string path, SafeFileHandle file) : base(path)
    {
        _disk = disk; _file = file;
        if (!disk.Stat(Number, out Stat)) { var e = disk.Error(path); file.Dispose(); throw e; }
        Info = disk.ToInfo(path, Stat, null);
    }

    internal int Number => (int)_file.DangerousGetHandle();
    public override Info Now() => _disk.Stat(Number, out var stat) ? _disk.ToInfo(Path, stat, null) : throw _disk.Error(Path);

    public override int Read(long offset, Span<byte> buffer)
    {
        fixed (byte* p = buffer)
            while (true)
            {
                nint done = Libc.pread(Number, p, (nuint)buffer.Length, offset);
                if (done >= 0) return (int)done;
                if (Marshal.GetLastPInvokeError() != Libc.Eintr) throw _disk.Error(Path);
            }
    }

    public override IReadOnlyList<(long, long)>? Data()
    {
        if (Info.Size < 65536 || Stat.Blocks * 512 >= Info.Size) return null;
        int data = OperatingSystem.IsMacOS() ? 4 : 3, hole = OperatingSystem.IsMacOS() ? 3 : 4;   // the same names, swapped numbers
        var list = new List<(long, long)>();
        for (long at = 0; at < Info.Size;)
        {
            long start = Libc.lseek(Number, at, data);
            if (start < 0) return Marshal.GetLastPInvokeError() == Libc.Enxio ? list : null;   // only a hole is left, or it cannot say
            long end = Libc.lseek(Number, start, hole);
            if (end < 0) return null;
            end = Math.Min(end, Info.Size);
            if (end <= start) return start >= Info.Size ? list : null;
            list.Add((start, end - start));
            at = end;
        }
        return list;
    }

    public override void Dispose() => _file.Dispose();
}

internal sealed unsafe class UnixPart(UnixDisk disk, string path, SafeFileHandle file) : Part(path)
{
    private int Number => (int)file.DangerousGetHandle();
    private bool _isGone;

    public override void Reserve(long size, bool holes)
    {
        if (!holes && disk is LinuxDisk linux) linux.Allocate(Number, size, Path);
        if (Libc.ftruncate(Number, size) != 0) throw disk.Error(Path, true);
    }

    public override void Write(long offset, ReadOnlySpan<byte> data)
    {
        while (data.Length > 0)
        {
            nint done;
            fixed (byte* p = data) done = Libc.pwrite(Number, p, (nuint)data.Length, offset);
            if (done < 0 && Marshal.GetLastPInvokeError() == Libc.Eintr) continue;
            if (done < 0) throw disk.Error(Path, true);
            if (done == 0) throw new DiskException(ProblemKind.WriteError, 0, Path);
            data = data[(int)done..];
            offset += done;
        }
    }

    public override string? CopyLook(Source source) => IsWhole ? null : disk.CopyLook(((UnixSource)source).Number, Number, ((UnixSource)source).Stat, Path);
    public override void Flush(bool settle, bool others = false) => disk.FlushFile(Number, settle, others, Path);
    public override void WriteOut() => disk.FlushFile(Number, OperatingSystem.IsLinux(), false, Path);   // there the other way only starts it

    public override Source ReadBack()
    {
        disk.Forget(Number);
        return disk.Open(Path);
    }

    public override bool Place(string target)
    {
        file.Dispose();   // a program cannot be started while anybody has it open for writing
        var result = disk.Rename(Path, target);
        if (result == Renaming.OtherDrive) throw new DiskException(ProblemKind.WriteError, Libc.Exdev, target);
        return Placed = result == Renaming.Done;
    }

    public override void Dispose()
    {
        if (!Placed && !_isGone) fixed (byte* p = Libc.Bytes(Path)) Libc.unlink(p);
        _isGone = true;
        file.Dispose();
    }
}
