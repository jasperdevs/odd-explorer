using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;

namespace OddExplorer.Shell;

/// <summary>
/// Asks the system itself: .NET follows links when it changes permissions, and does not say who owns a file.
/// https://man7.org/linux/man-pages/man2/statx.2.html https://man7.org/linux/man-pages/man2/chmod.2.html
/// </summary>
internal sealed unsafe class LinuxFiles : IUnixFiles
{
    private const int Here = -100 /* AT_FDCWD */, NoLinks = 0x100, NoMounting = 0x800, Range = 34;
    private const uint Everything = 0xFFF, HasCreated = 0x800;

    /// <summary>The same on every processor, which is not true for the older "stat".</summary>
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct Stat
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(8)] public ulong Attributes;
        [FieldOffset(16)] public uint Names;
        [FieldOffset(20)] public uint Owner;
        [FieldOffset(24)] public uint Group;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(32)] public ulong Number;
        [FieldOffset(40)] public ulong Size;
        [FieldOffset(48)] public ulong Blocks;
        [FieldOffset(64)] public long Opened;
        [FieldOffset(80)] public long Created;
        [FieldOffset(136)] public uint DriveMajor;
        [FieldOffset(140)] public uint DriveMinor;
    }

    [DllImport("libc", SetLastError = true)] private static extern int statx(int folder, byte* path, int flags, uint mask, Stat* result);
    [DllImport("libc", SetLastError = true)] private static extern int fchmodat(int folder, byte* path, uint mode, int flags);
    [DllImport("libc")] private static extern uint geteuid();
    [DllImport("libc")] private static extern uint getegid();
    [DllImport("libc")] private static extern int getgroups(int count, uint* groups);
    [DllImport("libc")] private static extern int getpwuid_r(uint id, byte* entry, byte* texts, nint length, byte** result);
    [DllImport("libc")] private static extern int getgrgid_r(uint id, byte* entry, byte* texts, nint length, byte** result);

    private static bool s_hasStatx = true;

    public UnixFile? Read(string path) => Quiet.Try(() =>
    {
        if (!s_hasStatx) return ReadSimply(path);
        Stat found = default;
        try
        {
            fixed (byte* name = Glib.Utf8(path))
                if (statx(Here, name, NoLinks | NoMounting, Everything, &found) != 0)
                    return Marshal.GetLastPInvokeError() == 38 /* not in this kernel */ ? ReadSimply(path) : null;
        }
        catch (EntryPointNotFoundException)
        {
            s_hasStatx = false; // before 2018
            return ReadSimply(path);
        }

        int kind = found.Mode & 0xF000;
        return new UnixFile((UnixFileMode)(found.Mode & 0xFFF), kind == 0x4000, kind == 0xA000, (long)found.Size)
        {
            Owner = found.Owner, Group = found.Group, OnDisk = (long)found.Blocks * 512, Names = found.Names,
            CreatedUtc = (found.Mask & HasCreated) != 0 && found.Created > 0 ? DateTime.UnixEpoch.AddSeconds(found.Created) : null,
            OpenedUtc = found.Opened > 0 ? DateTime.UnixEpoch.AddSeconds(found.Opened) : null,
            Id = ((ulong)found.DriveMajor << 32 | found.DriveMinor, found.Number),
            IsLocked = (found.Attributes & 0x30 /* never changes, only grows */) != 0,
        };
    }, null);

    /// <summary>Without the owner. Whether something may be changed is found out by trying.</summary>
    private static UnixFile? ReadSimply(string path)
    {
        if (OperatingSystem.IsWindows()) return null;
        var file = new FileInfo(path);
        bool isLink = file.LinkTarget is not null, isFolder = !isLink && Directory.Exists(path);
        return isLink || isFolder || file.Exists ? new UnixFile(file.UnixFileMode, isFolder, isLink, isFolder ? 0 : file.Length) : null;
    }

    public PermissionProblem? WhyNot(UnixFile file)
    {
        if (file.Owner is not { } owner) return null;
        if (file.IsLocked) return PermissionProblem.Locked;
        uint me = geteuid();
        if (me == 0) return null;
        if (me != owner) return PermissionProblem.NotOwner;
        // The system quietly takes this mark away from whoever is not in the group.
        return (file.Mode & UnixFileMode.SetGroup) != 0 && file.Group is { } group && !IsIn(group) ? PermissionProblem.WouldLoseSpecial : null;
    }

    private static bool IsIn(uint group)
    {
        if (getegid() == group) return true;
        int count = getgroups(0, null);
        if (count <= 0) return false;
        uint[] groups = new uint[count];
        fixed (uint* all = groups) count = getgroups(count, all);
        return count > 0 && groups.AsSpan(0, count).Contains(group);
    }

    public PermissionProblem? Set(string path, UnixFileMode mode)
    {
        fixed (byte* name = Glib.Utf8(path))
        {
            if (fchmodat(Here, name, (uint)mode, NoLinks) == 0) return null;
            int error = Marshal.GetLastPInvokeError();
            // Older systems can't be told to leave links alone, so that is looked at just before.
            if (error is 95 or 38 or 22 && Read(path) is { IsLink: false })
                error = fchmodat(Here, name, (uint)mode, 0) == 0 ? 0 : Marshal.GetLastPInvokeError();
            return error switch
            {
                0 => null,
                2 or 20 => PermissionProblem.Gone,
                30 => PermissionProblem.ReadOnlyDrive,
                // It was asked before whether this person may: what is left is a drive that has no permissions.
                1 or 95 or 38 => PermissionProblem.NotKept,
                _ => PermissionProblem.Other
            };
        }
    }

    private readonly ConcurrentDictionary<(uint Id, bool IsGroup), string> _names = new();

    public string OwnerName(uint id) => _names.GetOrAdd((id, false), _ => Name(id, isGroup: false) ?? NameIn("/etc/passwd", id) ?? id.ToString());
    public string GroupName(uint id) => _names.GetOrAdd((id, true), _ => Name(id, isGroup: true) ?? NameIn("/etc/group", id) ?? id.ToString());

    /// <summary>People and groups can also come from a server, so the system is asked and not only its files.</summary>
    private static string? Name(uint id, bool isGroup) => Quiet.Try(() =>
    {
        // Larger than both entries are anywhere. The name is the first thing in each.
        byte* entry = stackalloc byte[256];
        for (int length = 4096; length <= 4 << 20; length *= 4)
        {
            byte* result = null;
            fixed (byte* texts = new byte[length])
            {
                int error = isGroup ? getgrgid_r(id, entry, texts, length, &result) : getpwuid_r(id, entry, texts, length, &result);
                if (error == Range) continue; // a group with very many people in it
                return error == 0 && result != null && Marshal.PtrToStringUTF8(*(nint*)result) is { Length: > 0 } name ? name : null;
            }
        }

        return null;
    }, null);

    internal static string? NameIn(string file, uint id) => Quiet.Try(() =>
        File.ReadLines(file, Encoding.UTF8).Select(line => line.Split(':')).FirstOrDefault(parts => parts.Length > 2 && parts[0].Length > 0 && parts[2] == id.ToString())?[0], null);
}
