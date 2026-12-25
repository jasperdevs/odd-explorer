# The library that touches files: src/OddExplorer.Files

What the explorer does with files: showing a folder, copying, moving, renaming, making, deleting, undoing. `net9.0`, one
project for all three systems, **no window code**, no other project of ours, nothing but the .NET library and system calls
(P/Invoke). Tests in `src/OddExplorer.Files.Tests` (xunit.v3 3.2.2, an executable, like `src/OddExplorer.Tests`).

**The one rule above all: no file is ever lost or damaged.** When something is not certain, stop, keep both, and say so.
A name may change here when there is a better one, but the abilities may not get fewer. The UI is written against this
page, so keep the shape, and write every change into `docs-internal/FILES-API.md`.

```csharp
namespace OddExplorer.Files;

[Flags] public enum EntryFlags { None = 0, Folder = 1, Hidden = 2, System = 4, ReadOnly = 8, Link = 16, BrokenLink = 32, OnlineOnly = 64, Unreadable = 128, Package = 256 /* .app on a Mac */ }

/// A file or folder in a listing. Small: a folder can have 100,000 of them.
public readonly record struct Entry(string Name, long Size /* -1: folder */, long ModifiedTicksUtc, long CreatedTicksUtc, EntryFlags Flags);

public static class Folder
{
    /// All entries in one go or in portions (first portion quickly), in no order. Never opens files (cloud!). Throws FolderException with a reason.
    public static void Read(string path, Action<List<Entry>> portion, CancellationToken ct);
    public static Entry? Get(string path);
    /// null: exists and may be read. Otherwise why not: Gone, NoAccess, NotReady (empty drive), Offline (network), TooLong, Other
    public static FolderProblem? Check(string path);
}

/// What happens in one folder, gathered for a moment (100 ms) so that 10,000 changes are a few calls. Falls back to looking again
/// now and then where the system reports nothing (network folders, full buffers, inotify limits).
public sealed class FolderWatcher : IDisposable
{
    public FolderWatcher(string path, Action<FolderChanges> changed);   // may be called on any thread
}
public sealed record FolderChanges(bool ReadAgain, IReadOnlyList<string> Removed, IReadOnlyList<Entry> AddedOrChanged, IReadOnlyList<(string Old, Entry New)> Renamed, bool FolderIsGone);

public enum JobKind { Copy, Move, Delete /* to the Recycle Bin or Trash */, DeleteForever, Rename, New, Undo, Redo }
public enum JobState { Waiting, Counting, Running, Paused, NeedsAnswer, Checking, Done, DoneWithProblems, Canceled }

/// One queue. Jobs on the same drive run one after another; a job that touches no drive of another running one may run beside it.
/// Quick things (rename, new, move inside a drive) never wait behind a long copy.
public sealed class FileJobs : IAsyncDisposable
{
    public FileJobs(FileJobsOptions options);     // folder for the journal, the trash to use, verify on/off, clock for tests
    public IReadOnlyList<Job> All { get; }
    public event Action? Changed;                 // gathered, at most 10 times a second; any thread

    public Job Copy(IReadOnlyList<string> sources, string toFolder, JobOptions? options = null);
    public Job Move(IReadOnlyList<string> sources, string toFolder, JobOptions? options = null);
    public Job Duplicate(IReadOnlyList<string> sources);                       // beside itself: "Name (2).txt"
    public Job Delete(IReadOnlyList<string> paths, bool forever = false);
    public Job Rename(string path, string newName);
    public Job RenameMany(IReadOnlyList<(string Path, string NewName)> names); // also swaps and circles: a→b, b→a
    public Job NewFolder(string inFolder, string name);
    public Job NewFile(string inFolder, string name, ReadOnlyMemory<byte> content = default);
    public Job Link(IReadOnlyList<string> sources, string toFolder);           // shortcut (.lnk through an interface) or symlink

    public UndoStep? NextUndo { get; }  public UndoStep? NextRedo { get; }     // what it would do: Kind, Count, first name
    public Job? Undo();  public Job? Redo();
}

public sealed class Job
{
    public Guid Id; public JobKind Kind; public JobState State; public string? ToFolder; public string? FromFolder;
    public long Items, ItemsDone, Bytes, BytesDone; public double BytesPerSecond; public TimeSpan? Left; public string? CurrentPath;
    public IReadOnlyList<Problem> Problems;       // what did not work, each with why, and can be tried again
    public IReadOnlyList<string> Results;         // the paths that came out of it, to select them in the window
    public Question? Question;                    // when it needs an answer
    public Task Completion;
    public void Pause(); public void Resume(); public void Cancel(); public void Skip(); public Job Retry();
}

/// "Report.pdf is there already." Everything the window needs to show both: sizes, dates, whether they are the same.
public sealed record Question(QuestionKind Kind /* Exists, FolderExists, DeleteForever, CannotTrash, NoSpace, OnlineOnly */, Entry Source, string SourcePath, Entry? Target, string? TargetPath, bool? SameContent, int MoreLikeThis)
{ public void Answer(Choice choice, bool forAll, string? newName = null); }
public enum Choice { Replace, KeepBoth, Skip, Merge, ReplaceOlder, Continue, Cancel }

public sealed record JobOptions(Choice? IfExists = null, bool Verify = true);

public static class Names
{
    /// null when a file may have this name there; otherwise why not (Empty, Letters, Reserved, EndsWithDotOrSpace, TooLong, Exists).
    public static NameProblem? Check(string folder, string name, bool ignoreExisting = false, string? itself = null);
    /// "Name (2).txt", "archive (2).tar.gz". Knows folders: "v1.2" is no extension there.
    public static string Free(string folder, string name, bool isFolder);
    public static bool AreSame(string a, string b);   // by the rules of the drive: capitals count on some
}

/// Renaming many at once: rules that make new names from old ones, with a preview. Pure, no disk except for Check.
public sealed class RenameRules { /* Find/replace (also regular expressions), text before/after, numbering (start, step, digits),
    capitals (as is, lower, UPPER, Title, Sentence), date taken from Modified, remove a range, extension: keep/change.
    IReadOnlyList<RenamePreview> Preview(IReadOnlyList<(string Path, Entry Entry)>) with each problem and duplicate marked */ }

public static class Places
{
    public static IReadOnlyList<Place> Standard();   // Home, Desktop, Documents, Downloads, Pictures, Music, Videos, Trash; from the system (known folders, xdg-user-dirs), not guessed
    public static IReadOnlyList<Drive> Drives();     // name, path, kind (Fixed, Removable, Network, Optical, Image), total, free, IsReady, CanEject; no pseudo file systems on Linux, no hidden volumes on a Mac; never hangs on a dead network drive (time limit)
    public static IReadOnlyList<Place> Cloud();      // OneDrive, iCloud Drive, Dropbox, Google Drive, Nextcloud…: only what is really there
    public static IReadOnlyList<Place> Network();    // connected shares and mounts
    public static event Action? Changed;             // a stick was plugged in; light (no polling faster than 2 s, better the system's events)
    public static bool Eject(Drive drive, out string? problem);
}

public interface ITrash { TrashedItem? Put(string path); void Restore(TrashedItem item, string to); IReadOnlyList<TrashedItem> List(); void Empty(); bool Works(string path); }
```

## How it works, and what must hold

**Copying a file.** Write to a temporary name in the target folder that says what it is (`.Name.oddexplorer-part`, hidden),
reserve the room first, copy in blocks (or let the system clone: `CopyFileEx` with progress on Windows incl. ReFS block clone,
`clonefile`/`copyfile` on macOS, `FICLONE`/`copy_file_range` on Linux), keep dates, attributes, permissions (mode bits), extended
attributes, alternate streams (Windows; also the "from the internet" mark), sparse files. Flush to the disk, check, then rename
into place without replacing. The check: hash of what was read against what is on the disk, read back past the cache where that is
possible (measure what it costs; on by default when the target is another drive, off for clones inside one, decide and say why).
A source that changes while it is copied is noticed (size, date) and copied again once, then reported.

**Moving.** Inside a drive: a rename that never replaces (`MoveFileEx` without replace, `renameat2(RENAME_NOREPLACE)`,
`renamex_np(RENAME_EXCL)`, and a careful way where a file system lacks these). To another drive: copy everything, check
everything, and only then remove each source that arrived, one by one. A source folder goes only when it is empty.

**Replacing.** The file that is replaced goes to the Recycle Bin or Trash first (or is kept beside under a temporary name until the
new one is in place, when that drive has no trash). Never delete first and write second. Undo brings the old one back.

**Folders into themselves**, a file onto itself, a folder on a file with the same name and the other way round, links to parents:
refused or handled, never an endless copy. Links are copied as links, never followed.

**Names that differ only in capitals** going to a drive that does not tell them apart: ask, never merge silently. Renaming only the
capitals works. Unicode forms (NFC/NFD) likewise.

**Stopped in the middle** (canceled, app killed, power gone): a journal on disk (append only, flushed before each step that matters)
knows what was going on. At the next start: leftover `-part` files that are ours are removed, a half move is reported and can be
continued or undone, and nothing that exists only once is ever removed. Test this by killing a child process at random points,
many times, and comparing the trees.

**Problems** never end a job: the file is noted with why (Locked + by which program if Windows says so through the Restart Manager,
NoAccess, NoSpace, TooLong, Gone, ReadError, WriteError, DriveGone, NameNotAllowed there), the rest goes on, and "try again" does
only those. No room: known before it starts where possible, else pauses and asks. A drive that is pulled out: the job stops with that reason, sources
untouched.

**Online only files** are never opened without a question that says how much would be downloaded. Moving them inside the same cloud
folder is a plain rename and needs none.

**Long paths** (more than 260 letters), names with a dot or space at the end that exist already, `CON`, surrogates, emoji, right to left,
newline in names on Linux: everything that exists can be shown, renamed, moved and deleted. Read-only files. Hidden files. 100,000 small
files (measure; many small files in parallel on an SSD when it helps).

**Trash.** Windows: `IFileOperation` or `SHFileOperationW` with undo allowed, never silently deleting for good (it does that for files that are
too large, or on drives without a bin: find out first and ask). Restore needs the item (`$I`/`$R` pair). macOS: `NSFileManager
trashItemAtURL` through the Objective-C runtime. Linux: the freedesktop.org trash specification, own home trash and `.Trash-uid` on
other drives, with `.trashinfo`. The Windows and macOS trash may not be used in tests on the owner's PC: put `ITrash` behind the interface with a
folder version for tests, and mark the real one's tests to run only when the environment variable `ODDEXPLORER_TEST_TRASH=1` is set (GitHub Actions sets it).

**Undo** for copy (the copies go to the trash, only when they are unchanged since), move (back, only where nothing is in the way, else ask),
rename, new, delete (restore), replace (old one back). Steps are kept for this run of the app, and also in the journal so that undo
works after a restart; at most 50. An undo that is no longer safe says why and does nothing.

## Tests that count most
Full disk (a small VHD needs administrator rights: use a target stream/quotas hook that throws `ERROR_DISK_FULL` at a chosen byte, and on Linux
in Actions a small tmpfs), pulled drive (hook that throws device errors), locked source and target, access denied, long paths, links and
circles, capitals, changes during the copy, killed at any point (child process), 100,000 files, all letters, zero bytes, > 4 GB sparse,
date and attribute fidelity, streams, conflicts with every choice, undo of everything, a random test: thousands of random operations with random
faults against a model, checking after each that no content that existed is gone. Hooks for faults belong in one internal interface around the few system calls.
