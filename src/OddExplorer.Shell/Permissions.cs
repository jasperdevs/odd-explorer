namespace OddExplorer.Shell;

public enum Who { Others, Group, Owner }

/// <summary>What somebody may do. For a folder, Read is to look inside, and Write to change what is in it too.</summary>
public enum Access
{
    Nothing, Read, Write,
    /// <summary>What nobody chooses by hand: write without read, or go through a folder without seeing what is in it. It is shown and left alone.</summary>
    Other
}

public enum PermissionProblem
{
    Gone,
    /// <summary>It belongs to someone else.</summary>
    NotOwner,
    /// <summary>The system would take a special right away with it, and nobody asked for that.</summary>
    WouldLoseSpecial,
    /// <summary>Nobody may change it, not even its owner.</summary>
    Locked,
    ReadOnlyDrive,
    /// <summary>The drive has no permissions, such as a stick from Windows.</summary>
    NotKept,
    IsLink, Other
}

/// <summary>What the disk knows about one file or folder, a link not followed.</summary>
public sealed record UnixFile(UnixFileMode Mode, bool IsFolder, bool IsLink, long Size)
{
    /// <summary>null: this system does not say it.</summary>
    public uint? Owner { get; init; }
    public uint? Group { get; init; }
    public long? OnDisk { get; init; }
    public DateTime? CreatedUtc { get; init; }
    public DateTime? OpenedUtc { get; init; }
    public bool IsLocked { get; init; }

    /// <summary>Which drive it is on, and its number there. A file with several names has the same one under each.</summary>
    public (ulong Drive, ulong Number)? Id { get; init; }
    public uint Names { get; init; } = 1;
}

/// <summary>How they are read and written. Tests have files of their own.</summary>
public interface IUnixFiles
{
    /// <summary>null: it is not there, or nobody may know.</summary>
    UnixFile? Read(string path);

    string OwnerName(uint id);
    string GroupName(uint id);

    /// <summary>null: this person may change its permissions.</summary>
    PermissionProblem? WhyNot(UnixFile file);

    /// <summary>All of them at once. Never through a link.</summary>
    PermissionProblem? Set(string path, UnixFileMode mode);
}

/// <param name="Closed">Folders that nobody could look into: what is in them is not counted.</param>
public sealed record InsideCount(long Files, long Folders, long Bytes, long? OnDisk, long Closed);

/// <param name="NotDone">Files and folders that stayed as they were.</param>
/// <param name="Closed">Folders that could not be looked into.</param>
/// <param name="OtherDrives">Drives that are shown somewhere in the folder. They are left alone.</param>
public sealed record InsideChange(long All, long NotDone, PermissionProblem? Why, long Closed, long OtherDrives);

/// <summary>Who may do what with a file, in the three steps that people choose from, and everything inside a folder at once.</summary>
public static class Permissions
{
    private const UnixFileMode Run = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

    /// <summary>null on Windows and on a Mac: those show a window of their own.</summary>
    public static IUnixFiles? Files { get; set; } = OperatingSystem.IsLinux() ? new LinuxFiles() : null;

    private static int Place(Who who) => (int)who * 3;
    private static int Of(UnixFileMode mode, Who who) => (int)mode >> Place(who) & 7;

    public static Access Of(UnixFileMode mode, bool isFolder, Who who) => (Of(mode, who), isFolder) switch
    {
        (0, _) => Access.Nothing,
        (5, true) or (4 or 5, false) => Access.Read,
        (7, true) or (6 or 7, false) => Access.Write,
        _ => Access.Other
    };

    public static bool IsProgram(UnixFileMode mode) => (mode & Run) != 0;

    /// <summary>
    /// Only what one of the three may do is different afterwards. Whoever may do nothing with a program can't run it either, and
    /// can again once they may read it.
    /// </summary>
    public static UnixFileMode With(UnixFileMode mode, bool isFolder, Who who, Access access)
    {
        int now = Of(mode, who), run = (now & 6) != 0 ? now & 1 : IsProgram(mode) ? 1 : 0;
        int wanted = access switch
        {
            Access.Nothing => 0,
            Access.Read => isFolder ? 5 : 4 | run,
            Access.Write => isFolder ? 7 : 6 | run,
            _ => now
        };
        return (UnixFileMode)((int)mode & ~(7 << Place(who)) | wanted << Place(who));
    }

    /// <summary>Whoever can read it can run it, and its owner always.</summary>
    public static UnixFileMode WithProgram(UnixFileMode mode, bool runs) =>
        !runs ? mode & ~Run : mode | UnixFileMode.UserExecute | (UnixFileMode)((int)mode >> 2 & (int)Run);

    /// <summary>Read anew before: somebody else can have changed it since it was shown. And after: some drives say yes and do nothing.</summary>
    public static PermissionProblem? Change(IUnixFiles files, string path, Func<UnixFile, UnixFileMode> wanted)
    {
        if (files.Read(path) is not { } file) return PermissionProblem.Gone;
        if (file.IsLink) return PermissionProblem.IsLink;
        var mode = wanted(file);
        if (mode == file.Mode) return null;
        if ((files.WhyNot(file) ?? files.Set(path, mode)) is { } problem) return problem;
        return files.Read(path) is { } after && after.Mode != mode ? PermissionProblem.NotKept : null;
    }

    /// <summary>Links are counted as what they are, other drives are not looked into, and a file with two names takes its room once.</summary>
    /// <param name="withThem">The files and folders themselves count too.</param>
    /// <param name="so">How far it is, a few times a second. On the thread that calls.</param>
    public static InsideCount Count(IUnixFiles files, IReadOnlyList<string> paths, bool withThem, Action<InsideCount>? so, CancellationToken ct)
    {
        long all = 0, folders = 0, bytes = 0, closed = 0, last = Environment.TickCount64;
        long? onDisk = 0;
        var seen = new HashSet<(ulong, ulong)>();
        var open = new Stack<(string Path, ulong? Drive)>();
        // What was found can be in a folder that was found as well.
        var given = paths.ToHashSet();
        foreach (string path in paths)
        {
            string? above = Path.GetDirectoryName(path);
            while (above is not null && !given.Contains(above)) above = Path.GetDirectoryName(above);
            if (above is null) Add(path, null, withThem);
        }

        while (open.TryPop(out var folder))
        {
            foreach (string path in In(folder.Path, () => closed++))
            {
                ct.ThrowIfCancellationRequested();
                Add(path, folder.Drive, counts: true);
            }

            if (so is null || Environment.TickCount64 - last < 200) continue;
            last = Environment.TickCount64;
            so(Now());
        }

        return Now();

        InsideCount Now() => new(all, folders, bytes, onDisk, closed);

        void Add(string path, ulong? drive, bool counts)
        {
            if (files.Read(path) is not { } file) return;
            bool isNew = file.Names < 2 || file.IsFolder || file.Id is not { } id || seen.Add(id);
            if (counts && file.IsFolder) folders++;
            else if (counts) all++;
            if (!file.IsFolder && isNew) bytes += file.Size;
            if (isNew) onDisk += file.OnDisk;
            if (file is { IsFolder: true, IsLink: false } && (drive is null || file.Id?.Drive is not { } other || other == drive)) open.Push((path, file.Id?.Drive));
        }
    }

    /// <summary>Whoever is named may do the same with everything in the folder. What can be run as a program stays one. Links are left alone.</summary>
    public static InsideChange ChangeInside(IUnixFiles files, string folder, IReadOnlyDictionary<Who, Access> chosen, Action<long>? so, CancellationToken ct)
    {
        long all = 0, notDone = 0, closed = 0, drives = 0, last = Environment.TickCount64;
        PermissionProblem? why = null;
        ulong? drive = files.Read(folder)?.Id?.Drive;
        var steps = new Stack<(string Path, bool IsLast)>();
        Enter(folder);
        while (steps.TryPop(out var step))
        {
            ct.ThrowIfCancellationRequested();
            // A folder comes last: what is in it can't be reached anymore once its owner may not look inside.
            if (step.IsLast)
            {
                Do(step.Path);
                continue;
            }

            if (files.Read(step.Path) is not { IsLink: false } file) continue;
            if (!file.IsFolder)
            {
                Do(step.Path);
                continue;
            }

            if (drive is not null && file.Id?.Drive is { } other && other != drive)
            {
                drives++;
                continue;
            }

            // And the other way around: the owner has to get in first.
            Change(files, step.Path, now => now.Mode | Wanted(now) & (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute));
            steps.Push((step.Path, true));
            Enter(step.Path);
        }

        return new InsideChange(all, notDone, why, closed, drives);

        void Enter(string path)
        {
            foreach (string inside in In(path, () => closed++)) steps.Push((inside, false));
        }

        void Do(string path)
        {
            all++;
            if (Change(files, path, Wanted) is { } problem)
            {
                // Gone in the meantime is no problem.
                if (problem == PermissionProblem.Gone) all--;
                else (notDone, why) = (notDone + 1, why ?? problem);
            }

            if (so is null || Environment.TickCount64 - last < 200) return;
            last = Environment.TickCount64;
            so(all);
        }

        UnixFileMode Wanted(UnixFile file) => chosen.Aggregate(file.Mode, (mode, one) => With(mode, file.IsFolder, one.Key, one.Value));
    }

    private static readonly EnumerationOptions Everything = new() { AttributesToSkip = 0, IgnoreInaccessible = false, ReturnSpecialDirectories = false };

    private static List<string> In(string folder, Action isClosed)
    {
        var found = new List<string>();
        try { found.AddRange(Directory.EnumerateFileSystemEntries(folder, "*", Everything)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { isClosed(); }
        return found;
    }
}
