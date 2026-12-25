# OddExplorer.Files: the public API

Spec and reasons: `FILES-SPEC.md`. How it works: `FILES-NOTES.md`. Namespace `OddExplorer.Files`, `net9.0`, no window code.
**State:** all of it is written and tested on Windows; see FILES-NOTES.md for what has not run yet, and for how it works.
Paths must be absolute; `ArgumentException` otherwise. Nothing here is for the window's own thread except `FileJobs`, whose
methods return at once and never wait for a disk, and the properties of `Job`. Not so in `FileJobs`: `LookNow`, `InTrash`, and the three answers of `InterruptedJob`.

```csharp
[Flags] enum EntryFlags { None, Folder, Hidden, System, ReadOnly, Link, BrokenLink, OnlineOnly, Unreadable, Package }
record struct Entry(string Name, long Size /* -1: folder */, long ModifiedTicksUtc, long CreatedTicksUtc, EntryFlags Flags) { bool IsFolder; bool IsLink; }

static class Folder
    void Read(string path, Action<List<Entry>> portion, CancellationToken ct = default)  // first portion quickly; throws FolderException
    Entry? Get(string path)                                      // null: not there; links not followed
    FolderProblem? Check(string path)                            // null: may be read
enum FolderProblem { Gone, NoAccess, NotReady, Offline, TooLong, NotAFolder, Other }
class FolderException : IOException { FolderProblem Reason; string Path; }

class FolderWatcher(string path, Action<FolderChanges> changed) : IDisposable   // start it before Folder.Read
record FolderChanges(bool ReadAgain, IReadOnlyList<string> Removed, IReadOnlyList<Entry> AddedOrChanged,
                     IReadOnlyList<(string Old, Entry New)> Renamed, bool FolderIsGone)

static class Names
    NameProblem? Check(string folder, string name, bool ignoreExisting = false, string? itself = null)   // itself: path or name of the file being renamed
    string ForbiddenLetters(string folder)                       // "\ / : * ? " < > |", for the message
    string Free(string folder, string name, bool isFolder)       // the name itself when it is free, else "Name (2).txt"
    string Extension(string name)                                // ".txt", ".tar.gz", "" for ".gitignore"
    bool AreSame(string a, string b)                             // two paths, one place?
enum NameProblem { Empty, Letters, Reserved, EndsWithDotOrSpace, TooLong, Exists }

class RenameRules                                                // set what is needed, the rest does nothing
    string Find, Replace; bool UseRegex, MatchCapitals
    Capitals Capitals { AsIs, Lower, Upper, Title, Sentence }    string Before, After
    bool Number; int NumberStart, NumberStep, NumberDigits; NamePart NumberPlace { Before, After }; string NumberSeparator; bool DropOldName
    string DateFormat ("yyyy-MM-dd", "" for none); NamePart DatePlace; string DateSeparator
    int RemoveFrom, RemoveCount; bool RemoveFromEnd
    ExtensionRule Extension { Keep, Change, Lower, Upper }; string NewExtension
    string? Mistake                                              // what is wrong with the regular expression or date
    string Apply(Entry entry, int index)
    IReadOnlyList<RenamePreview> Preview(IReadOnlyList<(string Path, Entry Entry)> files)
record RenamePreview(string Path, string OldName, string NewName, NameProblem? Problem, bool IsDuplicate) { bool IsChanged; bool Works; }

static class Places                                              // up to 2 s with a dead network drive
    IReadOnlyList<Place> Standard();  IReadOnlyList<Place> Cloud();  IReadOnlyList<Place> Network()
    IReadOnlyList<Drive> Drives()
    event Action? Changed                                        // a drive came or went; any thread
    bool Eject(Drive drive, out string? problem)
record Place(PlaceKind Kind, string Name, string Path)           // Path is "" for the Recycle Bin of Windows: use ITrash.List
enum PlaceKind { Home, Desktop, Documents, Downloads, Pictures, Music, Videos, Trash, Cloud, Network }
record Drive(string Name, string Path, DriveKind Kind, long Total, long Free, bool IsReady, bool CanEject, string Format)   // -1: not known
enum DriveKind { Fixed, Removable, Network, Optical, Image }

class FileJobs(FileJobsOptions options) : IAsyncDisposable       // DisposeAsync returns at once; its task ends when all files are clean (see below). The next start offers the rest in Interrupted
    IReadOnlyList<Job> All;  void ForgetFinished();  event Action? Changed   // at most 10 times a second, any thread; also for NextUndo and Interrupted, and for what another app or command did
    Job Copy(IReadOnlyList<string> sources, string toFolder, JobOptions? options = null)
    Task LetGo(string folder)                                    // before ejecting: what was copied there is written, and nothing there is read back any more
    Job Compress(IReadOnlyList<string> sources, string toFolder, string name)   // a taken name gets a number
    Job AddToZip(IReadOnlyList<string> sources, string zipPath, JobOptions? options = null)   // Results: the ZIP file. Questions as in Copy; TargetPath is then the ZIP file and the way in it
    Job Extract(IReadOnlyList<string> archives, string? toFolder = null, JobOptions? options = null)        // null: beside each. More than one thing in it: a folder of its own
    Job Extract(string archive, IReadOnlyList<string> inside, string toFolder, JobOptions? options = null)   // some of it ("d/a"), as if copied out of a folder
    Job Arrive(IReadOnlyList<string> staged, string toFolder, JobOptions? options = null)   // files that a drop has written into a hidden folder at the target:
                                                                                             // they only get their names; questions, Continue and Undo are those of Copy
    Job Move(IReadOnlyList<string> sources, string toFolder, JobOptions? options = null)
    Job Duplicate(IReadOnlyList<string> sources)
    Job Delete(IReadOnlyList<string> paths, bool forever = false)   // forever asks first: QuestionKind.DeleteForever
    Job Rename(string path, string newName);  Job RenameMany(IReadOnlyList<(string Path, string NewName)> names)
    Job NewFolder(string inFolder, string name);  Job NewFile(string inFolder, string name, ReadOnlyMemory<byte> content = default)   // taken: "Name (2)", see Results
    Job Link(IReadOnlyList<string> sources, string toFolder)
    Job Restore(IReadOnlyList<TrashedItem> items)                // out of the trash to From, whose folder is made again; taken: "Name (2)", see Results. Undo: into the trash again
    IReadOnlyList<TrashedItem> InTrash()                         // like ITrash.List, with From filled in from the undo steps where the system does not tell it (Mac). Reads the disk
    UndoStep? NextUndo, NextRedo;  Job? Undo();  Job? Redo()     // also after a restart; at most 50 steps; one list for all apps and commands with this JournalFolder. What is known in memory; Changed comes when a look behind finds more
    void LookNow()                                               // the truth of the folder is in NextUndo, NextRedo and Interrupted after this. For commands, before they ask. Waits for the disk
    Task Ready;  IReadOnlyList<InterruptedJob> Interrupted       // what was cut off the last time. Before Ready has ended, NextUndo and NextRedo can say null because nobody has looked yet
class FileJobsOptions { required string JournalFolder; ITrash Trash = Trash.System; IShortcuts? Shortcuts; bool Verify = true; TimeProvider Clock }
record UndoStep(JobKind Kind, int Count, string FirstName) { string? Folder, From; DateTime StartedUtc; int Folders }   // Count: what was chosen and done, Folders: how many of these are folders (0 also when not known). Folder null: not one folder, or not known (Restore)
class InterruptedJob { JobKind Kind; string? ToFolder; DateTime StartedUtc; IReadOnlyList<string> Sources; bool HasFinal; Job Continue(); Job? Undo(); void Forget(); }
                                                                 // HasFinal: some of it is gone for good, or may be. Undo: null when nothing can be taken back; older steps are not touched
                                                                 // Continue, Undo, Forget: InvalidOperationException when another app or command has answered already

class Job                                                        // every property may be read from any thread
    Guid Id; JobKind Kind; JobState State; bool IsFinished; string? ToFolder, FromFolder, CurrentPath
    long Items, ItemsDone, Bytes, BytesDone; double BytesPerSecond; TimeSpan? Left
    IReadOnlyList<string> Sources                                // full paths it was started with; New: what it was to make; Restore: the places in the trash; Undo, Redo: empty
    UndoStep? TakenBack                                          // Undo, Redo, when ended: the step it worked on, if anything of it was really taken back; else null
    bool FoundNothing                                            // Undo, Redo, when ended: another app or a command was faster (took the step, or did something after it). Nothing was done; NextUndo knows what is next now
    int DoneCount, DoneFolders                                   // when ended: how many of what was chosen are done, and how many of these are folders. The same numbers as in its UndoStep. 0 for ZIP, New, Link
    bool IsStopping                                              // Cancel was asked for, and the job has not ended yet
    bool HasChanged, CanUndo                                     // when ended. HasChanged false: all was skipped, nothing on the disk is another way
    IReadOnlyList<Problem> Problems; IReadOnlyList<string> Results; Question? Question; Task Completion
    bool IsChecking; Task Checked     // a copy is Done when all files have their names. Behind it the disk is still written, and on another drive the copy is read back. If that
                                      // finds something that making the copy again does not cure, the job becomes DoneWithProblems after all. Checked ends when it is over (or at once); a command that exits should wait for it
    bool IsReport; void Forget()      // IsReport: nobody asked for it. The start has found copies that a power cut may have left torn; it has finished, Problems names them, Retry
                                      // does nothing, and it is there again at each start until Forget. Forget takes any finished job out of All
    void Pause(); void Resume(); void Cancel(); void Skip(); Job Retry()
enum JobKind { Copy, Move, Delete, DeleteForever, Rename, New, Link, Undo, Redo, Restore, Compress, Extract, AddToZip }
enum JobState { Waiting, Counting, Running, Paused, NeedsAnswer, Checking, Securing /* its copy is written first, then something goes */,
                Finishing /* all bytes of a large file are written, the system is not done with it */, Done, DoneWithProblems, Canceled }
record JobOptions(Choice? IfExists = null, bool Verify = true)
record Problem(string Path, ProblemKind Kind, string? LockedBy = null, string? Detail = null) { bool IsNote }   // IsNote: done, but something could not be kept
enum ProblemKind { Locked, NoAccess, NoSpace, TooLong, Gone, Exists, ReadError, WriteError, CheckFailed, DriveGone, NameNotAllowed, TooLargeForDrive,
                   Changed, IntoItself, KindDiffers, CannotTrash, NeedsRights, LostParts, Special, OnlineOnly, Other, NotInTrash /* emptied, or taken out */, PlaceUnknown /* TrashedItem.From is null */,
                   MayBeTorn /* this copy may not be whole and was left as it is: its original was not found, or it has something in it that is not from there and can be somebody's work. In a job with IsReport, or late in the job that copied */,
                   CopyNotSafe /* this original was not deleted, trashed or replaced: a copy of it is not on the disk yet, because the disk failed or another program holds it. Retry helps when that is over */ }

record Question(QuestionKind Kind, Entry Source, string SourcePath, Entry? Target, string? TargetPath, bool? SameContent, int MoreLikeThis)
    long Bytes                                                   // NoSpace: how much is missing; OnlineOnly: how much would be downloaded
    bool IsOurs                                                  // Exists, FolderExists: this same job (or an earlier run of it) has brought what has the name
    bool KindsDiffer                                             // one is a folder and the other a file, or one of them is a link to a folder
    void Answer(Choice choice, bool forAll = false, string? newName = null)
enum QuestionKind { Exists         /* Replace, KeepBoth, Skip, ReplaceOlder */, FolderExists /* Merge, KeepBoth, Skip, Replace */,
                    DeleteForever  /* Continue, Cancel */, CannotTrash /* Continue: for good, Skip */, NoSpace /* Continue, Skip */, OnlineOnly /* Continue, Skip */ }
enum Choice { Replace, KeepBoth, Skip, Merge, ReplaceOlder, Continue, Cancel }

interface ITrash { TrashedItem? Put(string path); void Restore(TrashedItem item, string to); IReadOnlyList<TrashedItem> List(); void Remove(TrashedItem item); void Empty(); bool Works(string path); }
record TrashedItem(string Path, string? From, DateTime DeletedUtc, Entry Entry)
static class Trash { ITrash System }
interface IShortcuts { string Extension; void Make(string target, string path); }   // null in the options: .lnk on Windows, else symbolic links
```

Changes to FILES-SPEC.md: `Job` has `IsFinished`; `FileJobs` has `ForgetFinished`, `Ready`, `Interrupted`; `ITrash` has `Remove`; `Question` has
`Bytes`; `JobKind.Link`; more reasons in `ProblemKind`; `Problem.IsNote`; `FileJobs.Restore`; the enums `NamePart`, `ExtensionRule`.

Undo or Redo while the opposite is still at work (here or in another app) gives a job that picks its step when its turn comes. When there is nothing
then, it ends as `Done` and has done nothing (`FoundNothing`).

`Undo()` is for the step that `NextUndo` shows. `NextUndo` goes on to the one before it at once; the job takes the step from the folder a moment later. It takes this one or
none. A command that means "the last one, whichever" calls `LookNow` and `Undo` again when it has `FoundNothing`.

How long closing can take: a job stops after the call to the system that it is in. Then at most 2 s for what is written behind, and at most 2 s when another app holds the list.
One call cannot be cut short: on a server that hangs it can take a minute. Whoever does not want to wait that long may end the app; that is no worse than a crash, and
the next start puts it in order.

What an Undo leaves out (Skip, or a name that is taken) is not forgotten: that part of the step stays and is offered again, before older steps.
So `NextUndo` can say the same after an Undo that ended as `Done`; `TakenBack` tells whether anything happened.

Good to know: `CannotTrash` can also come while something is replaced, when the trash of that drive failed. An answer "for all" is never used for a
file that the same job has just brought, so `Exists` can come once more after "replace all". Undo after the trash was emptied: `NotInTrash`, with the old path.
