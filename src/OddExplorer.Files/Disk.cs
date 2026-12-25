namespace OddExplorer.Files;

/// <summary>A system call that failed, already sorted into the reasons that people are told.</summary>
internal sealed class DiskException(ProblemKind kind, int code, string path, string? detail = null)
    : IOException($"{kind} ({code}): {path}{(detail == null ? "" : " " + detail)}")
{
    public ProblemKind Kind { get; } = kind;
    public int Code { get; } = code;
    public string Path { get; } = path;
    public string? Detail { get; } = detail;
    /// <summary>The network did not answer.</summary>
    public bool Offline { get; init; }
}

internal enum Renaming { Done, Exists, OtherDrive }

/// <summary>What the system knows about one file or folder itself (links are not followed).</summary>
/// <param name="Mode">Windows: the attributes. Otherwise: the mode bits.</param>
/// <param name="Changed">When anything about it changed, also its name or rights. 0: not known.</param>
internal readonly record struct Info(Entry Entry, uint Mode, ulong Volume, UInt128 Id, long Changed, uint Links = 1, uint Owner = 0)
{
    // Owner: not on Windows.
    public long Size => Entry.Size;
    public long Modified => Entry.ModifiedTicksUtc;
    /// <summary>One file, whatever the two paths look like.</summary>
    public bool IsSameFile(Info other) => Id != 0 && Id == other.Id && Volume == other.Volume;
    /// <summary>Nothing says that the content was touched between the two looks.</summary>
    public bool IsUnchanged(Info before) => Size == before.Size && Modified == before.Modified && Changed == before.Changed && Id == before.Id
        && Entry.IsFolder == before.Entry.IsFolder && Entry.IsLink == before.Entry.IsLink;
}

/// <param name="Clones">Copies inside this drive can share the blocks with the original.</param>
/// <param name="LargestFile">4 GB on FAT32.</param>
internal sealed record DriveFacts(ulong Id, string Root, string Format, long Free, long Total, bool CapitalsCount, bool IsNetwork, bool Clones, long LargestFile = long.MaxValue)
{
    /// <summary>One call can wait for many files (Disk.SettleAll). FAT and servers have no diary of their own that would make that certain.</summary>
    public bool SettlesTogether => !IsNetwork && (!OperatingSystem.IsWindows() || Format is "NTFS" or "ReFS");
}

/// <summary>
/// The few things this library does with a disk. Everything that changes something goes through here, so that tests can
/// make any single step fail. There is no call that overwrites or replaces: a name that is taken is always an answer
/// (Renaming.Exists, false), never something that is written over.
/// </summary>
internal abstract class Disk
{
    public static readonly Disk Real = OperatingSystem.IsWindows() ? new WindowsDisk()
        : OperatingSystem.IsMacOS() ? new MacDisk() : new LinuxDisk();

    // Looking. Never opens a file for reading.
    public abstract void List(string folder, Action<Entry> each, CancellationToken ct = default);
    /// <summary>null: there is nothing with that name.</summary>
    public abstract Entry? Get(string path);
    /// <summary>How the name is really written, when Get answers with the name it was asked for and "a.txt" also finds "A.txt". null: not known.</summary>
    public virtual string? Spelling(string path) => null;
    /// <summary>Like Get, with what is needed to recognize the file again.</summary>
    public abstract Info? Look(string path);
    /// <summary>Throws when the folder is not there or may not be read. Follows links.</summary>
    public abstract void CheckFolder(string path);
    /// <summary>The identity of the folder that a path really leads to, links followed.</summary>
    public abstract Info? LookThrough(string path);

    /// <summary>The drive is not plugged in, which is something else than a folder that somebody removed.</summary>
    public virtual bool IsAway(string folder)
    {
        try
        {
            if (LookThrough(folder) != null) return false;
            if (OperatingSystem.IsWindows()) return LookThrough(Paths.Root(folder)) == null;
            string[] names = folder.Split('/');
            int depth = folder.StartsWith("/run/media/") ? 5 : folder.StartsWith("/media/") ? 4 : folder.StartsWith("/Volumes/") || folder.StartsWith("/mnt/") ? 3 : 0;
            return depth > 0 && names.Length >= depth && LookThrough(string.Join('/', names.Take(depth))) == null;
        }
        catch (DiskException) { return true; }
    }

    public abstract DriveFacts Facts(string folder);
    public abstract bool IsNetwork(string path);
    /// <summary>Which programs have the file open. Empty: not known.</summary>
    public virtual string? WhoLocks(string path) => null;

    // Changing.
    public abstract Renaming Rename(string from, string to);
    /// <summary>
    /// By this a file can be told for certain from another one, also after it was moved: the number that the system gave to it, and its date. "": the drive gives no numbers.
    /// Linux gives a number again when its file is gone, and there the date of creation tells the two apart. Windows does not, but it gives a file that takes the name of
    /// one that is just gone the date of creation of that one, so there it says nothing.
    /// </summary>
    public string Mark(Info file) => file.Id == 0 ? "" : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{file.Id:x} {file.Modified} {(ReusesNumbers ? file.Entry.CreatedTicksUtc : 0)}");
    protected virtual bool ReusesNumbers => OperatingSystem.IsLinux();
    /// <summary>false: the name is taken.</summary>
    public abstract bool MakeFolder(string path);
    /// <summary>Removes one file or link for good. With <paramref name="expected"/>: only when it is still exactly that one.</summary>
    public abstract void DeleteFile(string path, Info? expected);
    /// <summary>
    /// Removes a file for good, but only when <paramref name="check"/> has read it and says so. Windows: from before the check until it is gone nobody can write into it, and when
    /// somebody has it open for writing, this throws Locked. Elsewhere no system can keep others out, so it is looked at once more right before it goes, and what was
    /// touched stays (Changed).
    /// </summary>
    /// <returns>false: the check said no.</returns>
    public abstract bool DeleteWhen(string path, Func<Source, bool> check);
    /// <summary>false: it is not empty, and stays.</summary>
    public abstract bool DeleteEmptyFolder(string path);
    /// <summary>false: the name is taken.</summary>
    public abstract bool CopyLink(string from, string to);
    /// <summary>false: the name is taken.</summary>
    public abstract bool MakeLink(string target, string path, bool toFolder);
    /// <summary>Dates, attributes, rights and extra parts of a folder, when everything is in it. Returns what could not be kept.</summary>
    public abstract string? CopyFolderLook(string from, string to);
    /// <summary>Makes sure that what was made and renamed in this folder is on the disk itself.</summary>
    public abstract void FlushFolder(string path);
    /// <summary>Hands the content of a file that is complete to the drive. <paramref name="alone"/>: and waits until the drive has it, and everything about it.
    /// Otherwise SettleAll does that for many files at once. Other programs may use the file meanwhile, and are not refused.</summary>
    /// <param name="hurry">Whether somebody waits for this. Otherwise it is done in a way that takes longer and keeps nobody from the file. null: always.</param>
    public abstract void FlushContent(string path, bool alone, Func<bool>? hurry = null);
    /// <summary>Waits until all files that FlushContent was called for are on the disk itself, with their names. <paramref name="folder"/>: any one on that drive.
    /// Throws when that is not certain.</summary>
    public abstract void SettleAll(string folder);

    // Copying one file.
    public abstract Source Open(string path);
    /// <summary>For checking a copy: what the drive says, and not what the system still remembers, as far as it allows that.
    /// Other programs that want the file go first.</summary>
    public abstract Source OpenPastMemory(string path);
    /// <summary>A new hidden file. Throws when the name is taken. <paramref name="like"/>: the original, when it matters from the start (encryption).
    /// <paramref name="plain"/>: for a file that is new and copies nothing: visible, with the usual rights.</summary>
    public abstract Part Create(string path, Source? like = null, bool plain = false);
    /// <summary>What belongs to a file besides its content and would be missed: names and sizes, as one text to compare.</summary>
    public abstract string Extras(string path);
    /// <summary>What is written in a link. null: it cannot be read.</summary>
    public abstract string? LinkText(string path);
    /// <summary>Lets the system make a copy that shares the blocks. null: this drive cannot, copy it.</summary>
    public virtual Part? Clone(Source source, string path, CancellationToken ct) => null;

    /// <summary>The note that the system gave a file because it came from the internet. null: it has none.</summary>
    public virtual byte[]? Origin(string path) => null;
    /// <summary>What comes out of a file from the internet comes from there too, and the system should ask before it is run.</summary>
    public virtual void MarkOrigin(string path, byte[] note) { }

    public Info Need(string path) => Look(path) ?? throw new DiskException(ProblemKind.Gone, 0, path);
}

/// <summary>A file that is open for reading.</summary>
internal abstract class Source(string path) : IDisposable
{
    public string Path { get; } = path;
    /// <summary>As it was when it was opened.</summary>
    public abstract Info Info { get; }
    public abstract Info Now();
    /// <summary>0: the end.</summary>
    public abstract int Read(long offset, Span<byte> buffer);
    /// <summary>The parts that hold data, for files with holes. null: all of it.</summary>
    public virtual IReadOnlyList<(long Offset, long Length)>? Data() => null;
    public abstract void Dispose();
}

/// <summary>
/// A copy that is not there yet under its real name. Until Place it is only a leftover: Dispose removes it.
/// </summary>
internal abstract class Part(string path) : IDisposable
{
    public string Path { get; } = path;
    public bool Placed { get; protected set; }
    /// <summary>The system made it, with everything that belongs to it.</summary>
    public bool IsWhole { get; init; }
    /// <summary>Reserves the room before the first byte. Throws NoSpace.</summary>
    public abstract void Reserve(long size, bool holes);
    public abstract void Write(long offset, ReadOnlySpan<byte> data);
    /// <summary>Dates, attributes, rights, streams. Returns what this drive cannot keep, null: everything is there.</summary>
    public abstract string? CopyLook(Source source);
    /// <summary>Hands the content to the disk. <paramref name="settle"/>: and waits until the disk really has it.
    /// <paramref name="others"/>: together with all parts that were handed over before.</summary>
    public abstract void Flush(bool settle, bool others = false);
    /// <summary>What was written so far goes to the drive, and this waits for it. Its own memory is not emptied.</summary>
    public virtual void WriteOut() => Flush(false);
    /// <summary>All of it is written and has its look. It can be flushed by its path now, and stays closed until it gets its name.</summary>
    public virtual void Rest() { }
    /// <summary>Reads back what is on the disk, past the memory where the system allows it.</summary>
    public abstract Source ReadBack();
    /// <summary>Gives it its real name and closes it: from then on other programs use it, and nobody may be refused. false: the name is taken, and nothing happened.</summary>
    public abstract bool Place(string target);
    /// <summary>It was made under its real name from the start (the notes of the trash).</summary>
    public void Keep() => Placed = true;
    public abstract void Dispose();
}
