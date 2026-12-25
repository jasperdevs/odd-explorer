namespace OddExplorer.Files;

[Flags]
public enum EntryFlags
{
    None = 0,
    Folder = 1,
    Hidden = 2,
    System = 4,
    ReadOnly = 8,
    /// <summary>A symbolic link or a junction. With Folder: it leads to a folder.</summary>
    Link = 16,
    BrokenLink = 32,
    /// <summary>The content is only in the cloud. Reading it would download it.</summary>
    OnlineOnly = 64,
    /// <summary>It is there, but the system does not say more about it.</summary>
    Unreadable = 128,
    /// <summary>A folder that people see as one thing: .app on a Mac.</summary>
    Package = 256,
}

/// <summary>A file or folder in a listing. Small: a folder can have 100,000 of them. Size is -1 for a folder.</summary>
public readonly record struct Entry(string Name, long Size, long ModifiedTicksUtc, long CreatedTicksUtc, EntryFlags Flags)
{
    public bool IsFolder => (Flags & EntryFlags.Folder) != 0;
    public bool IsLink => (Flags & EntryFlags.Link) != 0;
    /// <summary>A folder of its own, not a link to one: the only thing that is ever walked into.</summary>
    internal bool IsRealFolder => (Flags & (EntryFlags.Folder | EntryFlags.Link)) == EntryFlags.Folder;
}

public enum FolderProblem
{
    Gone, NoAccess,
    /// <summary>A drive without a disc or card in it.</summary>
    NotReady,
    /// <summary>A network place that does not answer.</summary>
    Offline,
    TooLong, NotAFolder, Other,
}

public sealed class FolderException(FolderProblem reason, string path, Exception? inner = null)
    : IOException($"{reason}: {path}", inner)
{
    public FolderProblem Reason { get; } = reason;
    public string Path { get; } = path;
}

/// <summary>Why something could not be done with a file.</summary>
public enum ProblemKind
{
    /// <summary>Another program has it open. Problem.LockedBy says which, when the system tells.</summary>
    Locked,
    NoAccess, NoSpace, TooLong, Gone,
    /// <summary>The name is taken there.</summary>
    Exists,
    ReadError, WriteError,
    /// <summary>What arrived on the disk is not what was sent. The copy was removed.</summary>
    CheckFailed,
    /// <summary>The drive was pulled out or the network went away. The job stopped.</summary>
    DriveGone,
    NameNotAllowed,
    /// <summary>Over 4 GB, to a drive with FAT32.</summary>
    TooLargeForDrive,
    /// <summary>It changed while it was copied, or since then.</summary>
    Changed,
    /// <summary>A folder into itself.</summary>
    IntoItself,
    /// <summary>A file where a folder is wanted, or the other way round.</summary>
    KindDiffers,
    CannotTrash,
    /// <summary>The system wants more rights for this, for example for symbolic links on Windows.</summary>
    NeedsRights,
    /// <summary>The target cannot keep everything that belongs to the file (streams, encryption). When moving, the original stays.</summary>
    LostParts,
    /// <summary>Not a file or folder: a pipe, a socket, a device.</summary>
    Special,
    /// <summary>The content is in the cloud, and nobody said that it may be downloaded.</summary>
    OnlineOnly,
    Other,
    /// <summary>Undo or "put back": the trash was emptied, or somebody took it out of there.</summary>
    NotInTrash,
    /// <summary>"Put back": the trash does not say where it was.</summary>
    PlaceUnknown,
    /// <summary>An archive, or something in it, that is not what it should be: cut off, or packed in a way that we cannot read.</summary>
    Damaged,
    /// <summary>It is in an archive with a password.</summary>
    NeedsPassword,
    /// <summary>A copy that the power cut short, perhaps: a part of it is empty, and its original was not found. It was left as it is. Only in a job with IsReport.</summary>
    MayBeTorn,
    /// <summary>It was to be deleted or replaced, but the disk could not take a copy of it that was made just before. So it stays, for now: that copy is made again.</summary>
    CopyNotSafe,
}

/// <summary>What did not work with one file, and why. Job.Retry tries exactly these again.</summary>
public sealed record Problem(string Path, ProblemKind Kind, string? LockedBy = null, string? Detail = null)
{
    /// <summary>It is there and complete, but not everything about it could be kept (LostParts).</summary>
    public bool IsNote { get; init; }
    internal Item? Again { get; init; }
}
