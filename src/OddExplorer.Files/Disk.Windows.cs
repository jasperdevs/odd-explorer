using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using static OddExplorer.Files.Win;

namespace OddExplorer.Files;

/// <summary>Windows. Every path goes to the system in its long form (\\?\), which also keeps names with a dot or space at the end.</summary>
internal sealed unsafe class WindowsDisk : Disk
{
    // ---- Errors ----

    internal static DiskException Error(string path, bool writing = false) => Error(Marshal.GetLastPInvokeError(), path, writing);

    internal static DiskException Error(int code, string path, bool writing = false)
    {
        var kind = code switch
        {
            2 or 3 => ProblemKind.Gone,                                   // file, path not found
            5 or 1346 or 65 => ProblemKind.NoAccess,
            19 => ProblemKind.NoAccess,                                   // write protected
            32 or 33 or 1224 => ProblemKind.Locked,                       // sharing, lock, mapped
            39 or 112 or 1295 or 1816 => ProblemKind.NoSpace,
            80 or 183 => ProblemKind.Exists,
            206 or 111 => ProblemKind.TooLong,
            123 or 161 => ProblemKind.NameNotAllowed,
            267 => ProblemKind.KindDiffers,                               // not a folder
            223 => ProblemKind.TooLargeForDrive,
            1314 => ProblemKind.NeedsRights,
            21 or 55 or 433 or 1005 or 1006 or 1112 or 1167 or 1617 or 53 or 64 or 59 or 67 or 121 or 1231 or 1232 or 1233 or 1236 or 2250 => ProblemKind.DriveGone,
            >= 358 and <= 404 => ProblemKind.OnlineOnly,                  // the cloud provider did not deliver
            23 or 1117 or 30 or 483 or 1392 => writing ? ProblemKind.WriteError : ProblemKind.ReadError,
            29 => ProblemKind.WriteError,
            _ => ProblemKind.Other,
        };
        return new DiskException(kind, code, path) { Offline = code is 53 or 64 or 59 or 67 or 121 or 1231 or 1232 or 1233 or 1236 or 2250 };
    }

    // ---- Looking ----

    internal static EntryFlags FlagsOf(uint attributes, uint tag)
    {
        var flags = EntryFlags.None;
        if ((attributes & Win.Directory) != 0) flags |= EntryFlags.Folder;
        else if ((attributes & Win.ReadOnly) != 0) flags |= EntryFlags.ReadOnly;   // on a folder it only means "has its own icon"
        if ((attributes & Win.Hidden) != 0) flags |= EntryFlags.Hidden;
        if ((attributes & Win.System) != 0) flags |= EntryFlags.System;
        // Only tags that stand for another name are links. Others are compressed, deduplicated or cloud files.
        if ((attributes & ReparsePoint) != 0 && (tag & 0x20000000) != 0) flags |= EntryFlags.Link;
        else if ((attributes & (RecallOnData | RecallOnOpen | Win.Offline)) != 0) flags |= EntryFlags.OnlineOnly;
        return flags;
    }

    private static Entry Make(string name, uint attributes, uint tag, long size, long written, long created, string path)
    {
        var flags = FlagsOf(attributes, tag);
        if ((flags & EntryFlags.Link) != 0 && LeadsNowhere(path)) flags |= EntryFlags.BrokenLink;
        return new Entry(name, (flags & EntryFlags.Folder) != 0 ? -1 : size, Ticks(written), Ticks(created), flags);
    }

    private const long FileTimeZero = 504911232000000000;
    private static long Ticks(long fileTime) => fileTime <= 0 || fileTime > DateTime.MaxValue.Ticks - FileTimeZero ? 0 : fileTime + FileTimeZero;

    /// <summary>Asks only for attributes, so nothing is opened for reading. Links to other computers are not tried: that could take a minute.</summary>
    private static bool LeadsNowhere(string path)
    {
        string? target = LinkTarget(path, out _);
        if (target == null || target.StartsWith(@"\\") && !target.StartsWith(@"\\?\")) return false;
        using var file = CreateFile(Paths.Raw(path), ReadAttributes, ShareAll, 0, OpenExisting, BackupSemantics, 0);
        return file.IsInvalid && Marshal.GetLastPInvokeError() is 2 or 3 or 1921;
    }

    public override void List(string folder, Action<Entry> each, CancellationToken ct = default)
    {
        FindData data;
        nint handle = FindFirstFileEx(Paths.Raw(Paths.Join(folder, "*")), 1, &data, 0, null, 2);
        if (handle == -1)
        {
            int code = Marshal.GetLastPInvokeError();
            if (code == 2) return;   // an empty root has not even "."
            throw Error(code, folder);
        }
        try
        {
            do
            {
                ct.ThrowIfCancellationRequested();
                if (data.Name[0] == '.' && (data.Name[1] == 0 || data.Name[1] == '.' && data.Name[2] == 0)) continue;
                each(FromFind(&data, folder));
            }
            while (FindNextFile(handle, &data));
            int code = Marshal.GetLastPInvokeError();
            if (code != 18) throw Error(code, folder);
        }
        finally { FindClose(handle); }
    }

    private static Entry FromFind(FindData* data, string folder)
    {
        var name = new string(data->Name);
        return Make(name, data->Attributes, data->Tag, (long)data->SizeHigh << 32 | data->SizeLow, data->Written, data->Created,
            (data->Attributes & ReparsePoint) != 0 ? Paths.Join(folder, name) : "");
    }

    /// <summary>FindFirstFile would take such a name for a question about many, and answer with another file. No file has one of these letters.</summary>
    private static bool IsPattern(string path) => Paths.Name(path).AsSpan().IndexOfAny("*?<>\"") >= 0;

    public override Entry? Get(string path)
    {
        if (Paths.IsRoot(path)) return Look(path)?.Entry;
        if (IsPattern(path)) return null;
        FindData data;
        nint handle = FindFirstFileEx(Paths.Raw(path), 1, &data, 0, null, 0);
        if (handle != -1)
        {
            FindClose(handle);
            return FromFind(&data, Paths.Parent(path)!);
        }
        int code = Marshal.GetLastPInvokeError();
        if (code is 2 or 3 or 18 or 267) return null;
        if (code == 5) return Look(path)?.Entry;   // the folder may not be listed, but the file may be known
        throw Error(code, path);
    }

    public override Info? Look(string path)
    {
        using var file = CreateFile(Paths.Raw(path), ReadAttributes, ShareAll, 0, OpenExisting, BackupSemantics | OpenReparsePoint, 0);
        if (!file.IsInvalid) return InfoOf(file, path);
        int code = Marshal.GetLastPInvokeError();
        if (code is 2 or 3 or 267) return null;
        if (code is 5 or 32 && !Paths.IsRoot(path) && !IsPattern(path))
        {
            // Some files of the system do not even say who they are, but their folder does.
            FindData data;
            nint handle = FindFirstFileEx(Paths.Raw(path), 1, &data, 0, null, 0);
            if (handle != -1)
            {
                FindClose(handle);
                return new Info(FromFind(&data, Paths.Parent(path)!), data.Attributes, 0, 0, 0);
            }
        }
        throw Error(code, path);
    }

    public override Info? LookThrough(string path)
    {
        using var file = CreateFile(Paths.Raw(path), ReadAttributes, ShareAll, 0, OpenExisting, BackupSemantics, 0);
        if (!file.IsInvalid) return InfoOf(file, path);
        int code = Marshal.GetLastPInvokeError();
        return code is 2 or 3 or 267 ? null : throw Error(code, path);
    }

    internal static Info InfoOf(SafeFileHandle file, string path)
    {
        HandleInfo info; BasicInfo basic; IdInfo id; TagInfo tag = default;
        if (!GetFileInformationByHandle(file, &info)) throw Error(path);
        long changed = GetFileInformationByHandleEx(file, BasicInfoClass, &basic, (uint)sizeof(BasicInfo)) ? basic.Changed : 0;
        if ((info.Attributes & ReparsePoint) != 0 && !GetFileInformationByHandleEx(file, TagInfoClass, &tag, (uint)sizeof(TagInfo))) tag = default;
        ulong volume = info.Volume;
        UInt128 number = (ulong)info.IdHigh << 32 | info.IdLow;
        if (GetFileInformationByHandleEx(file, IdInfoClass, &id, (uint)sizeof(IdInfo))) { volume = id.Volume; number = new UInt128(id.High, id.Low); }
        var entry = Make(Paths.Name(path), info.Attributes, tag.Tag, (long)info.SizeHigh << 32 | info.SizeLow, info.Written, info.Created, path);
        return new Info(entry, info.Attributes, volume, number, changed, info.Links);
    }

    public override void CheckFolder(string path)
    {
        using (var file = CreateFile(Paths.Raw(path), ListFolder | ReadAttributes, ShareAll, 0, OpenExisting, BackupSemantics, 0))
        {
            if (file.IsInvalid) throw Error(path);
            HandleInfo info;
            if (GetFileInformationByHandle(file, &info) && (info.Attributes & Win.Directory) == 0) throw new DiskException(ProblemKind.KindDiffers, 267, path);
        }
        // A drive without a disc opens fine and fails only when it is read.
        if (Paths.IsRoot(path))
        {
            FindData data;
            nint handle = FindFirstFileEx(Paths.Raw(Paths.Join(path, "*")), 1, &data, 0, null, 0);
            if (handle != -1) FindClose(handle);
            else if (Marshal.GetLastPInvokeError() != 2) throw Error(path);
        }
    }

    public override bool IsNetwork(string path)
    {
        string root = Paths.Root(path);
        return root.StartsWith(@"\\") ? !root.StartsWith(@"\\?\") && !root.StartsWith(@"\\.\") : root.Length > 0 && GetDriveType(root) == 4;
    }

    public override DriveFacts Facts(string folder)
    {
        char* text = stackalloc char[1024];
        string root = GetVolumePathName(Paths.Raw(folder), text, 1024) ? new string(text) : Paths.Raw(Paths.Root(folder));
        if (root[^1] != '\\') root += "\\";
        char* format = stackalloc char[64];
        format[0] = '\0';
        if (!GetVolumeInformation(root, null, 0, out uint serial, out _, out uint flags, format, 64)) throw Error(folder);
        // The room for this person in this folder, which can be less than the drive has.
        if (!GetDiskFreeSpaceEx(Paths.Raw(folder), out long free, out long total, out _) && !GetDiskFreeSpaceEx(root, out free, out total, out _)) free = total = long.MaxValue;
        string kind = new(format);
        ulong id = (LookThrough(folder) ?? LookThrough(root))?.Volume ?? serial;   // the folder itself may be missing
        bool capitals = false;
        using (var handle = CreateFile(Paths.Raw(folder), ReadAttributes, ShareAll, 0, OpenExisting, BackupSemantics, 0))
        {
            uint sensitive;   // Windows can switch this on for single folders, and WSL does
            if (!handle.IsInvalid && GetFileInformationByHandleEx(handle, CaseInfoClass, &sensitive, 4)) capitals = (sensitive & 1) != 0;
        }
        bool network = IsNetwork(folder);
        return new DriveFacts(id, root, kind, free, total, capitals, network, !network && (flags & 0x08000000) != 0, kind == "FAT32" || kind == "FAT" ? uint.MaxValue : long.MaxValue);
    }

    public override string? WhoLocks(string path)
    {
        char* key = stackalloc char[64];
        if (RmStartSession(out uint session, 0, key) != 0) return null;
        try
        {
            fixed (char* name = path)
            {
                char* one = name;
                if (RmRegisterResources(session, 1, &one, 0, null, 0, null) != 0) return null;
            }
            uint count = 8;
            var list = new LockingProgram[8];
            fixed (LockingProgram* first = list)
            {
                if (RmGetList(session, out _, ref count, first, out _) != 0 || count == 0) return null;
                var names = new List<string>();
                for (int i = 0; i < count; i++)
                {
                    string program = new(first[i].Name);
                    if (program.Length > 0 && !names.Contains(program)) names.Add(program);
                }
                return names.Count == 0 ? null : string.Join(", ", names);
            }
        }
        finally { RmEndSession(session); }
    }

    // ---- Changing ----

    public override Renaming Rename(string from, string to)
    {
        // Neither "replace" nor "copy to another drive" is ever allowed here.
        int code = 0;
        for (int wait = 20; ; wait *= 2)
        {
            if (MoveFileEx(Paths.Raw(from), Paths.Raw(to), 0)) return Renaming.Done;
            code = Marshal.GetLastPInvokeError();
            // A folder cannot move while any file in it is open. Virus scanners and the search of Windows look into new ones for a moment.
            if (code is not (5 or 32) || wait > 400 || !IsFolder(from) || Exists(to)) break;
            Thread.Sleep(wait);
        }
        return code switch
        {
            80 or 183 => Renaming.Exists,
            17 => Renaming.OtherDrive,
            // "Access denied" is also what a taken name gives when it is a folder.
            5 when !SameButForCapitals(from, to) && Exists(to) => Renaming.Exists,
            _ => throw Error(code, code is 123 or 206 ? to : from, true),
        };
    }

    private bool IsFolder(string path) { try { return Get(path) is { IsRealFolder: true }; } catch (DiskException) { return false; } }
    private static bool SameButForCapitals(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    private bool Exists(string path) { try { return Get(path) != null; } catch (DiskException) { return true; } }

    public override bool MakeFolder(string path)
    {
        if (CreateDirectory(Paths.Raw(path), 0)) return true;
        int code = Marshal.GetLastPInvokeError();
        if (code is 80 or 183 || code == 5 && Exists(path)) return false;
        throw Error(code, path, true);
    }

    public override void DeleteFile(string path, Info? expected)
    {
        // Looking and removing happen on one open file. While it is open nobody can write to it, when it has to be a certain one.
        using var file = CreateFile(Paths.Raw(path), DeleteRight | ReadAttributes, expected == null ? ShareAll : ShareRead, 0, OpenExisting, BackupSemantics | OpenReparsePoint, 0);
        if (file.IsInvalid) throw Error(path, true);
        var info = InfoOf(file, path);
        if (info.Entry.IsRealFolder) throw new DiskException(ProblemKind.KindDiffers, 0, path);
        if (expected is { } before && !info.IsUnchanged(before)) throw new DiskException(ProblemKind.Changed, 0, path);
        Delete(file, info.Mode, path);
    }

    public override bool DeleteWhen(string path, Func<Source, bool> check)
    {
        var file = CreateFile(Paths.Raw(path), GenericRead | DeleteRight, ShareRead, 0, OpenExisting, OpenReparsePoint | Sequential, 0);
        if (file.IsInvalid) { var e = Error(path, true); file.Dispose(); throw e; }
        using var source = new WindowsSource(path, file);
        if (source.Info.Entry.IsLink) throw new DiskException(ProblemKind.KindDiffers, 0, path);
        if (!check(source)) return false;
        Delete(file, source.Info.Mode, path);
        return true;
    }

    /// <summary>Marks the open file or folder as deleted. Also works when it is read-only.</summary>
    internal static void Delete(SafeFileHandle file, uint attributes, string path)
    {
        uint how = 0x1 | 0x2 | 0x10;   // delete, the name goes at once, read-only does not matter
        if (SetFileInformationByHandle(file, DispositionInfoExClass, &how, 4)) return;
        int code = Marshal.GetLastPInvokeError();
        if (code is 145 or 32 or 33 or 1224) throw Error(code, path, true);
        // Drives that do not know this newer call (FAT, older servers).
        byte delete = 1;
        if ((attributes & Win.ReadOnly) != 0)
        {
            using var rights = CreateFile(Paths.Raw(path), WriteAttributes, ShareAll, 0, OpenExisting, BackupSemantics | OpenReparsePoint, 0);
            SetAttributes(rights, attributes & ~Win.ReadOnly);
            if (SetFileInformationByHandle(file, DispositionInfoClass, &delete, 1)) return;
            code = Marshal.GetLastPInvokeError();
            SetAttributes(rights, attributes);
            throw Error(code, path, true);
        }
        if (!SetFileInformationByHandle(file, DispositionInfoClass, &delete, 1)) throw Error(path, true);
    }

    private static bool SetAttributes(SafeFileHandle file, uint attributes)
    {
        if (file.IsInvalid) return false;
        var basic = new BasicInfo { Attributes = attributes == 0 ? Normal : attributes };   // a time of 0 stays as it is
        return SetFileInformationByHandle(file, BasicInfoClass, &basic, (uint)sizeof(BasicInfo));
    }

    public override bool DeleteEmptyFolder(string path)
    {
        using var file = CreateFile(Paths.Raw(path), DeleteRight | ReadAttributes, ShareAll, 0, OpenExisting, BackupSemantics | OpenReparsePoint, 0);
        if (file.IsInvalid) throw Error(path, true);
        var info = InfoOf(file, path);
        if (!info.Entry.IsFolder) throw new DiskException(ProblemKind.KindDiffers, 0, path);
        try { Delete(file, info.Mode, path); return true; }
        catch (DiskException e) when (e.Code == 145) { return false; }
    }

    // ---- Links ----

    /// <summary>Where a symbolic link or junction leads, as it is written in it.</summary>
    internal static string? LinkTarget(string path, out bool junction)
    {
        junction = false;
        using var file = CreateFile(Paths.Raw(path), ReadAttributes, ShareAll, 0, OpenExisting, BackupSemantics | OpenReparsePoint, 0);
        if (file.IsInvalid) return null;
        byte[] data = new byte[16384];
        fixed (byte* p = data)
        {
            if (!DeviceIoControl(file, 0x900A8, null, 0, p, (uint)data.Length, out _, 0)) return null;
            uint tag = *(uint*)p;
            junction = tag == TagMountPoint;
            if (tag != TagSymlink && tag != TagMountPoint) return null;
            int start = tag == TagSymlink ? 20 : 16;
            int offset = *(ushort*)(p + 8), length = *(ushort*)(p + 10), shownOffset = *(ushort*)(p + 12), shownLength = *(ushort*)(p + 14);
            if (shownLength > 0) { offset = shownOffset; length = shownLength; }
            if (start + offset + length > data.Length) return null;
            string target = new((char*)(p + start + offset), 0, length / 2);
            return target.StartsWith(@"\??\") ? @"\\?\" + target[4..] : target;
        }
    }

    public override bool CopyLink(string from, string to)
    {
        using var source = CreateFile(Paths.Raw(from), GenericRead, ShareAll, 0, OpenExisting, BackupSemantics | OpenReparsePoint, 0);
        if (source.IsInvalid) throw Error(from);
        var info = InfoOf(source, from);
        byte[] data = new byte[16384];
        fixed (byte* p = data)
        {
            if (!DeviceIoControl(source, 0x900A8, null, 0, p, (uint)data.Length, out uint size, 0)) throw Error(from);
            if (*(uint*)p == TagSymlink)
            {
                string? target = LinkTarget(from, out _) ?? throw new DiskException(ProblemKind.ReadError, 0, from);
                if (!MakeLink(target, to, info.Entry.IsFolder)) return false;
            }
            else
            {
                // Junctions and the links of WSL: an empty folder or file that gets the same data.
                if (info.Entry.IsFolder ? !MakeFolder(to) : !MakeEmptyFile(to)) return false;
                using var made = CreateFile(Paths.Raw(to), GenericWrite | DeleteRight | ReadAttributes, ShareRead, 0, OpenExisting, BackupSemantics | OpenReparsePoint, 0);
                if (made.IsInvalid) throw Error(to, true);
                if (!DeviceIoControl(made, 0x900A4, p, size, null, 0, out _, 0))
                {
                    int code = Marshal.GetLastPInvokeError();
                    Delete(made, 0, to);   // it is empty and was made one line above
                    throw Error(code is 1 or 50 ? 1314 : code, to, true);
                }
            }
        }
        using var file = CreateFile(Paths.Raw(to), WriteAttributes, ShareAll, 0, OpenExisting, BackupSemantics | OpenReparsePoint, 0);
        BasicInfo basic;
        if (!file.IsInvalid && GetFileInformationByHandleEx(source, BasicInfoClass, &basic, (uint)sizeof(BasicInfo)))
        {
            basic.Changed = 0;
            basic.Attributes &= Win.ReadOnly | Win.Hidden | Win.System | Archive | NotIndexed;
            if (basic.Attributes == 0) basic.Attributes = Normal;
            SetFileInformationByHandle(file, BasicInfoClass, &basic, (uint)sizeof(BasicInfo));
        }
        return true;
    }

    private static bool MakeEmptyFile(string path)
    {
        using var file = CreateFile(Paths.Raw(path), GenericWrite, 0, 0, CreateNew, OpenReparsePoint, 0);
        if (!file.IsInvalid) return true;
        return Marshal.GetLastPInvokeError() is 80 or 183 ? false : throw Error(path, true);
    }

    public override bool MakeLink(string target, string path, bool toFolder)
    {
        // 2: without administrator rights, which works when the developer mode of Windows is on.
        if (CreateSymbolicLink(Paths.Raw(path), target, (toFolder ? 1u : 0) | 2) != 0) return true;
        int code = Marshal.GetLastPInvokeError();
        if (code is 80 or 183) return false;
        throw Error(code is 1 or 50 ? 1314 : code, path, true);
    }

    // ---- What belongs to a file besides its content ----

    public override string? CopyFolderLook(string from, string to)
    {
        using var source = CreateFile(Paths.Raw(from), GenericRead, ShareAll, 0, OpenExisting, BackupSemantics | OpenReparsePoint, 0);
        if (source.IsInvalid) throw Error(from);
        string? lost = CopyExtras(source, from, null, to);
        using var file = CreateFile(Paths.Raw(to), WriteAttributes | ReadAttributes, ShareAll, 0, OpenExisting, BackupSemantics, 0);
        if (file.IsInvalid) throw Error(to, true);
        CopyBasics(source, file, from, to);
        return lost;
    }

    internal static void CopyBasics(SafeFileHandle source, SafeFileHandle target, string from, string to)
    {
        BasicInfo basic;
        if (!GetFileInformationByHandleEx(source, BasicInfoClass, &basic, (uint)sizeof(BasicInfo))) throw Error(from);
        basic.Changed = 0;
        basic.Attributes &= Win.ReadOnly | Win.Hidden | Win.System | Archive | NotIndexed;
        if (basic.Attributes == 0) basic.Attributes = Normal;
        if (SetFileInformationByHandle(target, BasicInfoClass, &basic, (uint)sizeof(BasicInfo))) return;
        // A date that the drive cannot hold (FAT starts in 1980) must not stop the copy.
        int code = Marshal.GetLastPInvokeError();
        if (code != 87) throw Error(code, to, true);
        basic.Created = basic.Accessed = 0;
        if (SetFileInformationByHandle(target, BasicInfoClass, &basic, (uint)sizeof(BasicInfo))) return;
        basic.Written = 0;
        if (!SetFileInformationByHandle(target, BasicInfoClass, &basic, (uint)sizeof(BasicInfo))) throw Error(to, true);
    }

    /// <summary>Alternate streams (with the mark "from the internet") and extended attributes. Returns what could not be kept, when it matters.</summary>
    internal static string? CopyExtras(SafeFileHandle source, string from, SafeFileHandle? target, string to)
    {
        string? lost = null;
        foreach (var (name, length) in Streams(source))
            if (!CopyStream(from, to, name) && length > 0 && !Trivial(name)) lost = lost == null ? name : lost + " " + name;
        if (target != null && !CopyAttributes(source, target)) lost = lost == null ? "attributes" : lost + " attributes";
        return lost;
    }

    /// <summary>All streams besides the content itself. Empty on drives that have none.</summary>
    private static List<(string Name, long Length)> Streams(SafeFileHandle file)
    {
        var found = new List<(string, long)>();
        for (int size = 4096; size <= 16 << 20; size *= 4)
        {
            byte[] data = System.Buffers.ArrayPool<byte>.Shared.Rent(size);
            try
            {
                fixed (byte* p = data)
                {
                    if (!GetFileInformationByHandleEx(file, StreamInfoClass, p, (uint)size))
                    {
                        if (Marshal.GetLastPInvokeError() is 234 or 122) continue;   // more than fits
                        return found;
                    }
                    for (byte* at = p; ; at += *(uint*)at)
                    {
                        string name = new((char*)(at + 24), 0, *(int*)(at + 4) / 2);
                        if (name.Length > 0 && name != "::$DATA") found.Add((name, *(long*)(at + 8)));
                        if (*(uint*)at == 0) return found;
                    }
                }
            }
            finally { System.Buffers.ArrayPool<byte>.Shared.Return(data); }
        }
        throw new DiskException(ProblemKind.ReadError, 0, "", "too many streams");
    }

    public override string Extras(string path)
    {
        // Asking for no more than this disturbs nobody, and nobody can refuse it.
        using var file = CreateFile(Paths.Raw(path), ReadAttributes, ShareAll, 0, OpenExisting, BackupSemantics, 0);
        if (file.IsInvalid) throw Error(path);
        string text = string.Join('\n', Streams(file).Where(s => s.Length > 0 && !Trivial(s.Name)).Select(s => $"{s.Name} {s.Length}").Order(StringComparer.Ordinal));
        return (InfoOf(file, path).Mode & Encrypted) != 0 ? text + "\nencrypted" : text;
    }

    /// <summary>Notes of the system about a file that nobody misses on a stick.</summary>
    private static bool Trivial(string stream) => stream.StartsWith(":Zone.Identifier:", StringComparison.OrdinalIgnoreCase)
        || stream.StartsWith(":SmartScreen:", StringComparison.OrdinalIgnoreCase) || stream.StartsWith(":com.apple.quarantine:") || stream.StartsWith(":com.dropbox.");

    private static bool CopyStream(string from, string to, string name)
    {
        using var source = CreateFile(Paths.Raw(from) + name, GenericRead, ShareAll, 0, OpenExisting, Sequential, 0);
        if (source.IsInvalid) throw Error(from);
        // Shared for everything, because the file itself is open too, with the right to rename and delete it.
        using var target = CreateFile(Paths.Raw(to) + name, GenericWrite, ShareAll, 0, CreateNew, 0, 0);
        if (target.IsInvalid)
        {
            int code = Marshal.GetLastPInvokeError();
            return code is 112 or 39 ? throw Error(code, to, true) : false;
        }
        byte[] buffer = new byte[65536];
        long offset = 0;
        for (int read; (read = Read(source, offset, buffer, from)) > 0; offset += read) Write(target, offset, buffer.AsSpan(0, read), to);
        FlushOnly(target, to);
        return true;
    }

    private static bool CopyAttributes(SafeFileHandle source, SafeFileHandle target)
    {
        IoStatus status;
        byte[] data = new byte[1024];
        while (true)
        {
            fixed (byte* p = data)
            {
                int result = NtQueryEaFile(source, &status, p, (uint)data.Length, 0, null, 0, null, 1);
                if (result is unchecked((int)0x80000005) or unchecked((int)0xC0000023) && data.Length < 65536) { data = new byte[65536]; continue; }
                if (result != 0 || status.Information == 0) return true;   // none, or a drive without them
                // Names that begin with $KERNEL belong to Windows and are made again by it.
                bool ours = false;
                for (byte* at = p; ; at += *(uint*)at)
                {
                    if (Marshal.PtrToStringAnsi((nint)(at + 8), Math.Min((int)at[5], 7)) != "$KERNEL") ours = true;
                    if (*(uint*)at == 0) break;
                }
                return !ours || NtSetEaFile(target, &status, p, (uint)status.Information) == 0;
            }
        }
    }

    public override void FlushFolder(string path)
    {
        using var courtesy = new Courtesy(path);
        using var file = courtesy.Open(GenericWrite);
        if (file.IsInvalid) return;   // not every server has this; the files themselves were flushed
        if (!FlushFileBuffers(file) && Error(path) is { Kind: ProblemKind.DriveGone or ProblemKind.WriteError } e) throw e;
    }

    public override void FlushContent(string path, bool alone, Func<bool>? hurry = null)
    {
        const long large = 8 << 20;
        // Whoever opens the file while it is flushed has to wait for that (Courtesy). So a large one is written before: reading past the memory of the
        // system writes that part first, and it can be left off at any moment.
        bool isWritten = hurry != null && Look(path) is { } info && info.Size > large && ReadThrough(path, hurry);
        using var courtesy = new Courtesy(path, true);
        using var file = courtesy.Open(GenericWrite);
        if (file.IsInvalid)
        {
            int code = Marshal.GetLastPInvokeError();
            courtesy.Dispose();   // reading asks anew
            // A program has it open and lets others only read: a document, for hours perhaps. Reading writes the content too.
            if (code == 32 && (isWritten || ReadThrough(path, hurry ?? (() => false)))) return;
            throw Error(code, path, true);
        }
        IoStatus status;
        // 1: only the content. The rest would make the drive write its diary for each file, one after the other.
        if (!alone && NtFlushBuffersFileEx(file, 1, null, 0, &status) == 0) return;
        if (!FlushFileBuffers(file)) throw Error(path, true);
    }

    public override Source OpenPastMemory(string path) => new WindowsGuest(path);

    /// <returns>false: not to the end, because somebody is in a hurry.</returns>
    private static bool ReadThrough(string path, Func<bool> hurry)
    {
        using var source = new WindowsGuest(path);
        var memory = Aligned.Rent(1 << 20);
        try
        {
            for (long at = 0; at < source.Info.Size; at += memory.Span.Length)
            {
                if (hurry()) return false;
                if (source.Read(at, memory.Span) == 0) break;
            }
            return true;
        }
        finally { Aligned.Return(memory); }
    }

    public override void SettleAll(string folder)
    {
        // The content is with the drive already (FlushContent). Sizes and names are in the diary of NTFS, and any flush writes all of that and then
        // empties the memory of the drive. The right to add files, which this job has just used, is enough for it.
        using var courtesy = new Courtesy(folder);
        using var file = courtesy.Open(0x2 | ReadAttributes);
        if (file.IsInvalid || !FlushFileBuffers(file)) throw Error(folder, true);
    }

    // ---- Content ----

    [ThreadStatic] private static ManualResetEvent? _done;
    private static NativeOverlapped At(long offset) =>
        new() { OffsetLow = (int)offset, OffsetHigh = (int)(offset >> 32), EventHandle = (_done ??= new(false)).SafeWaitHandle.DangerousGetHandle() };
    /// <summary>Files that were opened for Courtesy may answer "later" (997). Then this waits.</summary>
    private static bool IsDone(SafeFileHandle file, NativeOverlapped* at, out uint done)
    {
        done = 0;
        return Marshal.GetLastPInvokeError() == 997 && GetOverlappedResult(file, at, out done, true);
    }

    internal static int Read(SafeFileHandle file, long offset, Span<byte> buffer, string path)
    {
        if (buffer.Length == 0) return 0;
        var at = At(offset);
        fixed (byte* p = buffer)
        {
            if (ReadFile(file, p, (uint)buffer.Length, out uint done, &at) || IsDone(file, &at, out done)) return (int)done;
            int code = Marshal.GetLastPInvokeError();
            return code == 38 ? 0 : throw Error(code, path);
        }
    }

    internal static void Write(SafeFileHandle file, long offset, ReadOnlySpan<byte> data, string path)
    {
        while (data.Length > 0)
        {
            var at = At(offset);
            uint done;
            fixed (byte* p = data) if (!WriteFile(file, p, (uint)data.Length, out done, &at) && !IsDone(file, &at, out done)) throw Error(path, true);
            if (done == 0) throw new DiskException(ProblemKind.WriteError, 0, path);
            data = data[(int)done..];
            offset += done;
        }
    }

    /// <summary>To the drive, without waiting for the drive's own memory. Many small files then share one wait (Flush with settle).</summary>
    internal static void FlushOnly(SafeFileHandle file, string path)
    {
        IoStatus status;
        if (NtFlushBuffersFileEx(file, 2, null, 0, &status) == 0) return;
        if (!FlushFileBuffers(file)) throw Error(path, true);
    }

    public override Source Open(string path)
    {
        // Others may go on writing: that is noticed afterwards by size and date.
        var file = CreateFile(Paths.Raw(path), GenericRead, ShareAll, 0, OpenExisting, Sequential, 0);
        if (file.IsInvalid) { var e = Error(path); file.Dispose(); throw e; }
        return new WindowsSource(path, file);
    }

    public override string? LinkText(string path) => LinkTarget(path, out _);

    private const string Zone = ":Zone.Identifier";
    public override byte[]? Origin(string path)
    {
        try { return File.ReadAllBytes(Paths.Raw(path) + Zone) is { Length: > 0 and < 65536 } note ? note : null; } catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException) { return null; }
    }
    public override void MarkOrigin(string path, byte[] note)
    {
        try { File.WriteAllBytes(Paths.Raw(path) + Zone, note); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException) { }   // FAT has no place for it
    }

    public override Part Create(string path, Source? like = null, bool plain = false)
    {
        uint attributes = (plain ? Archive : Win.Hidden | NotIndexed) | Async;   // for Place
        if (like is WindowsSource source && (source.Info.Mode & Encrypted) != 0) attributes |= Encrypted;
        var file = CreateFile(Paths.Raw(path), GenericRead | GenericWrite | DeleteRight, ShareRead, 0, CreateNew, attributes, 0);
        if (file.IsInvalid && (attributes & Encrypted) != 0)
            file = CreateFile(Paths.Raw(path), GenericRead | GenericWrite | DeleteRight, ShareRead, 0, CreateNew, attributes & ~Encrypted, 0);
        if (file.IsInvalid) { var e = Error(path, true); file.Dispose(); throw e; }
        return new WindowsPart(path, file);
    }

    /// <summary>On ReFS (Dev Drive) CopyFileEx shares the blocks by itself.</summary>
    public override Part? Clone(Source source, string path, CancellationToken ct)
    {
        nint cancel = (nint)NativeMemory.AllocZeroed(4);
        int code = 0;
        // Taking the registration away waits for it, so the memory is not used after it is freed.
        using (ct.Register(() => Volatile.Write(ref *(int*)cancel, 1)))
            if (!CopyFileEx(Paths.Raw(source.Path), Paths.Raw(path), null, 0, (int*)cancel, 1)) code = Marshal.GetLastPInvokeError();   // 1: fail when the name is taken
        NativeMemory.Free((void*)cancel);
        if (code != 0)
        {
            ct.ThrowIfCancellationRequested();
            throw Error(code, path, true);
        }
        var file = CreateFile(Paths.Raw(path), GenericRead | GenericWrite | DeleteRight, ShareRead, 0, OpenExisting, Async, 0);
        if (file.IsInvalid)
        {
            // Read-only files come out read-only. The part is ours, so this may be taken away until the look is copied.
            using (var rights = CreateFile(Paths.Raw(path), WriteAttributes, ShareAll, 0, OpenExisting, 0, 0)) SetAttributes(rights, Win.Hidden);
            file = CreateFile(Paths.Raw(path), GenericRead | GenericWrite | DeleteRight, ShareRead, 0, OpenExisting, Async, 0);
        }
        if (file.IsInvalid) { var e = Error(path, true); file.Dispose(); throw e; }
        return new WindowsPart(path, file) { IsWhole = true };
    }
}

internal sealed unsafe class WindowsSource : Source
{
    private readonly SafeFileHandle _file;
    public override Info Info { get; }

    public WindowsSource(string path, SafeFileHandle file) : base(path)
    {
        _file = file;
        try { Info = WindowsDisk.InfoOf(file, path); }
        catch { file.Dispose(); throw; }
        if (Info.Entry.IsFolder) { file.Dispose(); throw new DiskException(ProblemKind.KindDiffers, 0, path); }
    }

    internal SafeFileHandle Handle => _file;
    public override Info Now() => WindowsDisk.InfoOf(_file, Path);
    public override int Read(long offset, Span<byte> buffer) => WindowsDisk.Read(_file, offset, buffer, Path);

    public override IReadOnlyList<(long, long)>? Data()
    {
        if ((Info.Mode & Sparse) == 0 || Info.Size == 0) return null;
        var list = new List<(long, long)>();
        var all = new Win.Range { Offset = 0, Length = Info.Size };
        var found = new Win.Range[512];
        fixed (Win.Range* p = found)
            while (true)
            {
                bool done = DeviceIoControl(_file, 0x940CF, &all, 16, p, (uint)(found.Length * 16), out uint bytes, 0);
                if (!done && Marshal.GetLastPInvokeError() != 234) return null;   // cannot say: copy all of it
                int count = (int)bytes / 16;
                for (int i = 0; i < count; i++)
                {
                    long end = Math.Min(found[i].Offset + found[i].Length, Info.Size);
                    if (end > found[i].Offset) list.Add((found[i].Offset, end - found[i].Offset));
                }
                if (done) return list;
                if (count == 0) return null;
                all.Offset = found[count - 1].Offset + found[count - 1].Length;
                all.Length = Info.Size - all.Offset;
            }
    }

    public override void Dispose() => _file.Dispose();
}

/// <summary>
/// A finished copy, which is read back while it belongs to the person already. When another program wants it in a way that does not go together with this, or
/// a folder above gets another name, that program waits for the piece that is being read, and here the file is closed and opened again later.
/// </summary>
internal sealed unsafe class WindowsGuest : Source
{
    private SafeFileHandle _file;
    private Courtesy _courtesy;
    public override Info Info { get; }

    public WindowsGuest(string path) : base(path)
    {
        (_file, _courtesy) = Open();
        try { Info = Now(); }
        catch { Dispose(); throw; }
    }

    private (SafeFileHandle, Courtesy) Open()
    {
        var courtesy = new Courtesy(Path);
        var file = courtesy.Open(GenericRead, 0x8 | 0x4);   // no buffering, sequential
        if (file.IsInvalid) { var e = WindowsDisk.Error(Path); file.Dispose(); courtesy.Dispose(); throw e; }
        int low = 1;   // what a person waits for goes first
        SetFileInformationByHandle(file, 12, &low, 4);
        return (file, courtesy);
    }

    private void GiveWay()
    {
        Dispose();
        for (int wait = 10; ; wait = Math.Min(wait * 2, 500))
        {
            Thread.Sleep(wait);
            try { (_file, _courtesy) = Open(); break; }
            catch (DiskException e) when (e.Kind == ProblemKind.Locked && wait < 500) { }
        }
        var now = Now();
        if (now.Id != Info.Id || now.Size != Info.Size || now.Modified != Info.Modified) throw new DiskException(ProblemKind.Gone, 0, Path);   // it is a file of theirs now
    }

    public override Info Now() => WindowsDisk.InfoOf(_file, Path);

    public override int Read(long offset, Span<byte> buffer)
    {
        if (_courtesy.IsWanted) GiveWay();
        return WindowsDisk.Read(_file, offset, buffer, Path);
    }

    public override void Dispose() { _file.Dispose(); _courtesy.Dispose(); }
}

/// <summary>
/// Windows refuses to open a file that another program has open, unless both allow what the other one does, and most programs allow nobody to write. This asks
/// Windows (with an "oplock") to let such a program wait until the file is closed here, instead of refusing it. For files opened with Async. Not every drive
/// can do it: servers and some sticks refuse, and then it is as if this were not here. End it after the file is closed.
/// </summary>
internal sealed unsafe class Courtesy : IDisposable
{
    private static readonly System.Collections.Concurrent.ConcurrentBag<ManualResetEvent> Events = [];
    private readonly SafeFileHandle _file;
    private ManualResetEvent? _event;
    private byte* _memory;
    private readonly bool _isOurs;
    private readonly int _error;
    public bool IsGranted { get; }

    /// <summary>For a file or folder that is opened right after this. It is opened here before, only to look at it: that can disturb nobody. If the question came
    /// after the real opening, somebody could be refused in between.</summary>
    /// <param name="itself">Not what it leads to, when it is a link.</param>
    public Courtesy(string path, bool itself = false)
        : this(CreateFile(Paths.Raw(path), ReadAttributes, ShareAll, 0, OpenExisting, (itself ? OpenReparsePoint : 0) | BackupSemantics | Async, 0)) => _isOurs = true;

    public Courtesy(SafeFileHandle file)
    {
        _file = file;
        if (file.IsInvalid) { _error = Marshal.GetLastPInvokeError(); return; }
        if (!Events.TryTake(out _event)) _event = new(false);
        _event.Reset();
        // The question, the answer and the state belong to Windows until the answer comes.
        _memory = (byte*)NativeMemory.AllocZeroed(96);
        var state = (NativeOverlapped*)_memory;
        state->EventHandle = _event.SafeWaitHandle.DangerousGetHandle();
        ushort* question = (ushort*)(_memory + 40);
        question[0] = 1; question[1] = 12;
        ((uint*)question)[1] = 1 | 2;   // others may read, and we are asked before anybody is refused
        ((uint*)question)[2] = 1;       // it is a request
        bool isOver = DeviceIoControl(file, 0x90240, question, 12, _memory + 56, 24, out _, (nint)_memory);
        IsGranted = !isOver && Marshal.GetLastPInvokeError() == 997;
        if (!IsGranted) Free();
    }

    /// <summary>The real opening. It must not wait: when somebody has the file already in a way that forbids this, Windows would wait for us, and we for Windows.</summary>
    public SafeFileHandle Open(uint access, uint options = 0)
    {
        if (_file.IsInvalid) { Marshal.SetLastPInvokeError(_error); return new SafeFileHandle(-1, true); }
        // An empty name below the handle that is open already is the same file, whatever it is called by now.
        var name = new NtString();
        var what = new NtObject { Length = sizeof(NtObject), Root = _file.DangerousGetHandle(), Name = &name };
        IoStatus status;
        // For backup, one call after the other, and 0x100: do not wait for an oplock.
        int code = NtOpenFile(out nint file, access | 0x100000, &what, &status, ShareAll, options | 0x4000 | 0x20 | 0x100);
        Marshal.SetLastPInvokeError(code >= 0 ? 0 : RtlNtStatusToDosError(code));
        return new SafeFileHandle(code >= 0 ? file : -1, true);
    }

    /// <summary>Somebody waits for the file.</summary>
    public bool IsWanted => IsGranted && _event?.WaitOne(0) == true;

    /// <summary>Takes it back while the file stays open.</summary>
    public void End()
    {
        if (_memory != null) CancelIoEx(_file, (NativeOverlapped*)_memory);
        Dispose();
    }

    /// <summary>After the file is closed: that is the answer to whoever waits.</summary>
    public void Dispose()
    {
        if (_isOurs) _file.Dispose();
        if (_memory == null) return;
        if (_event!.WaitOne(5000)) Free();
        else { _memory = null; _event = null; }   // Windows may still write there, so it stays
    }

    private void Free()
    {
        NativeMemory.Free(_memory);
        _memory = null;
        Events.Add(_event!);
        _event = null;
    }
}

internal sealed unsafe class WindowsPart(string path, SafeFileHandle handle) : Part(path)
{
    private SafeFileHandle _file = handle;
    private bool _isGone;

    // A disk that has to end one file before the next is begun takes many times as long, and so it is when the files are still open (CopySpeedTests.Ways_to_the_disk).
    public override void Rest() => _file.Dispose();

    private void Again()
    {
        if (!_file.IsClosed) return;
        _file = CreateFile(Paths.Raw(Path), DeleteRight | ReadAttributes, ShareAll, 0, OpenExisting, OpenReparsePoint | Async, 0);
        if (_file.IsInvalid) { var e = WindowsDisk.Error(Path, true); _file.Dispose(); throw e; }
    }

    public override void Reserve(long size, bool holes)
    {
        if (holes) DeviceIoControl(_file, 0x900C4, null, 0, null, 0, out _, 0);
        else if (!SetFileInformationByHandle(_file, AllocationInfoClass, &size, 8))
        {
            var e = WindowsDisk.Error(Path, true);
            if (e.Kind != ProblemKind.Other) throw e;
        }
        if (!SetFileInformationByHandle(_file, EndOfFileInfoClass, &size, 8)) throw WindowsDisk.Error(Path, true);
    }

    public override void Write(long offset, ReadOnlySpan<byte> data) => WindowsDisk.Write(_file, offset, data, Path);

    public override string? CopyLook(Source source)
    {
        var from = (WindowsSource)source;
        string? lost = null;
        if (!IsWhole)
        {
            lost = WindowsDisk.CopyExtras(from.Handle, from.Path, _file, Path);
            if ((from.Info.Mode & Encrypted) != 0 && (WindowsDisk.InfoOf(_file, Path).Mode & Encrypted) == 0) lost = lost == null ? "encryption" : lost + " encryption";
        }
        // Last, because writing a stream changes the date.
        WindowsDisk.CopyBasics(from.Handle, _file, from.Path, Path);
        return lost;
    }

    public override void Flush(bool settle, bool others = false)
    {
        if (!settle) WindowsDisk.FlushOnly(_file, Path);
        else if (!FlushFileBuffers(_file)) throw WindowsDisk.Error(Path, true);
    }

    public override Source ReadBack()
    {
        var back = CreateFile(Paths.Raw(Path), GenericRead, ShareAll, 0, OpenExisting, NoBuffering | Sequential, 0);
        if (back.IsInvalid) { var e = WindowsDisk.Error(Path); back.Dispose(); throw e; }
        return new WindowsSource(Path, back);
    }

    public override bool Place(string target)
    {
        Again();
        // On the open file, so that nothing can come between the check and the name.
        string name = Paths.Raw(target);
        int size = 24 + name.Length * 2;
        byte* info = stackalloc byte[size + 2];
        new Span<byte>(info, size + 2).Clear();
        *(int*)(info + 16) = name.Length * 2;   // the first field says "replace": it stays 0
        name.CopyTo(new Span<char>(info + 20, name.Length));
        // From this moment on it belongs to everybody. Who opens it before it is closed here waits for that, and is not refused.
        using var courtesy = new Courtesy(_file);
        if (SetFileInformationByHandle(_file, RenameInfoClass, info, (uint)size)) { Placed = true; _file.Dispose(); return true; }
        int code = Marshal.GetLastPInvokeError();
        courtesy.End();
        if (code is 80 or 183) return false;
        throw WindowsDisk.Error(code, target, true);
    }

    public override void Dispose()
    {
        if (!Placed && !_isGone)
            try { Again(); WindowsDisk.Delete(_file, 0, Path); }
            catch (DiskException) { }   // the drive is gone: the journal removes it at the next start
        _isGone = true;
        _file.Dispose();
    }
}
