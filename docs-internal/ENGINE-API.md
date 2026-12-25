# OddExplorer engine: public API

Namespace `OddExplorer.Engine`, assembly `OddExplorer.Engine` (net9.0, no window code). Everything here is thread-safe.
Events are raised on background threads: marshal to the UI thread yourself. Nothing throws for bad input, damaged
files or unreadable folders; the only exceptions are `OperationCanceledException` from a cancelled call,
`ObjectDisposedException` after `Dispose`, and `ArgumentException` for a null or empty folder argument.

## SearchEngine

```csharp
public sealed class SearchEngine : IDisposable
{
    static SearchEngine Open(string dataFolder, EngineOptions? options = null); // makes the folder (user-only), reads settings; fast, no scan
    string DataFolder { get; }

    void Start();                         // returns at once: loads the saved index, starts watching, catches up in the background
    Task WhenIdleAsync(CancellationToken ct = default); // done when loading and all queued scans are finished
    void Stop();                          // stops watching and background work, saves; Start may be called again
    void Dispose();                       // Stop, then frees everything

    EngineStatus Status { get; }          // a snapshot, cheap
    event Action<EngineStatus>? StatusChanged;  // state, progress and warnings; at most about 10 per second
    event Action? IndexChanged;           // entries were added, removed or changed; at most about 4 per second: run the search again

    SearchResults Search(SearchQuery query, SearchOptions? options = null, CancellationToken ct = default);
    SearchResults Search(string text, SearchOptions? options = null, CancellationToken ct = default);
    Task<SearchResults?> SearchLatestAsync(SearchQuery query, SearchOptions? options = null); // cancels the call before it; null when a newer call came

    SearchRow? RefreshEntry(string path); // reads size, time and attributes of one entry from disk now; null when it is gone (and removes it).
                                          // "Gone" is only what the disk clearly says is not there while its root answers. When the root is away
                                          // (stick pulled out, network computer off) the entry stays and comes back as the index has it, flagged Offline
    void RecordOpened(string path, string? query = null); // the user opened this result for this typed text: feeds ranking
    IReadOnlyList<SearchRow> RecentlyOpened(int count);  // files opened from the app that are still in the index, latest first
    void ForgetOpened();                  // clears everything that was learned from RecordOpened
    bool LearnFromOpened { get; set; }    // false: RecordOpened does nothing and ranking ignores use; starts as EngineOptions says

    IReadOnlyList<string> Roots { get; }
    bool AddRoot(string folder);          // saved, scanned in the background; false when already covered
    bool RemoveRoot(string folder);       // entries below it leave the index
    IReadOnlyList<string> Excludes { get; }
    void SetExcludes(IEnumerable<string> patterns); // folder names (`node_modules`, `.Trash*`) or full paths; rescans
    void Rescan(bool full = false);       // catch up now; full = list every folder again
    void SaveNow();                       // writes the index if it changed

    bool ContentEnabled { get; set; }     // inside-files search, off by default; saved
    IReadOnlyList<string> ContentFolders { get; }
    bool AddContentFolder(string folder);
    bool RemoveContentFolder(string folder); // also forgets the text of files below it
    ContentStatus ContentStatus { get; }
    string? GetExcerpt(string path, string text, int radius = 80); // reads the file again; null when not found or not readable

    SearchRow? Find(string path);         // the entry with exactly this path, null when not indexed; a folder's Size is the sum of everything below
    long? FolderSize(string path);        // bytes below a folder, from the index, at once; null when the folder is not indexed
    bool HasFolder(string path);          // was this folder really read into the index? false when it is no entry, and when it is one that the scan
                                          // did not look into (behind a link or junction, another disk, only in a cloud, left out, not reached yet). No disk access

    IReadOnlyList<SearchRow> BiggestFiles(int count, string? folder = null, CancellationToken ct = default, bool withSystem = true);
    IReadOnlyList<FolderSize> FolderSizes(string folder, CancellationToken ct = default);    // what is directly in the folder, biggest first, folders with the sum of everything below
    IReadOnlyList<FolderSize> BiggestFolders(int count, string? folder = null, CancellationToken ct = default, bool withSystem = true);
    long SystemSize(string? folder = null);                                                  // what withSystem: false leaves out
    Task<IReadOnlyList<DuplicateGroup>> FindDuplicatesAsync(IEnumerable<string> folders, DuplicateOptions? options = null,
        IProgress<DuplicateProgress>? progress = null, CancellationToken ct = default);       // never deletes anything

    string PipeName { get; }              // depends on the data folder, so tests do not meet the real app
    void StartPipeServer();               // lets the command `oddexplorer` ask this live index; current user only
    void StopPipeServer();

    static SearchEngine OpenSaved(string dataFolder, ITextInPictures? textInPictures = null); // the list as it was saved, for one question: watches and changes nothing
    void ReadInsideNow(CancellationToken ct = default);   // for a saved list: reads what is new inside files, and comes back when it is done
    void Answer(EngineRequest request, Action<EngineAnswer> tell, CancellationToken ct = default);   // the same answers as through the pipe
}
```

## Options, defaults, helpers

```csharp
public sealed class EngineOptions
{
    bool Watch = true;                    // live updates with FileSystemWatcher
    bool ScanOnStart = true;              // first scan or catch-up in Start
    bool BackgroundRefresh = true;        // after a catch-up, quietly reread sizes and times of unchanged folders
    int SearchThreads = 0;                // 0 = processors, at most 8
    int ScanThreads = 0;                  // 0 = processors, at most 8
    TimeSpan SaveInterval = 5 minutes;    // saved this long after the first unsaved change
    bool? CaseSensitiveNames = null;      // null = Linux yes, Windows and macOS no
    ITextInPictures? TextInPictures;      // the app's reader for text in pictures; null = pictures are not read
    bool LearnFromOpened = true;          // ranking by use; also a property on the engine
}

public static class FileText
{
    // Readable text of a text, code, PDF, docx, xlsx, pptx, odt, html or rtf file, for the preview. Null when it has
    // none, is a cloud placeholder, broken, locked or binary. Only throws OperationCanceledException.
    static string? Read(string path, int maxChars, CancellationToken ct = default);
}

public static class EngineDefaults
{
    static string DataFolder { get; }                 // LocalAppData/OddExplorer/index, the same as the app's AppStoragePaths.IndexDirectory;
                                                      // a portable copy (program in <folder>/current): <folder>/OddExplorer Data/index
    static IReadOnlyList<string> Roots();             // Windows: fixed local drives; elsewhere: home and the app folders
    static IReadOnlyList<string> Excludes { get; }    // $RECYCLE.BIN, System Volume Information, /proc, .Trash*, ...
}

public static class FileKinds
{
    static FileKind OfName(string name);              // by the extension of a file name or path, any case; Other when unknown
}

public static class RunningEngine                     // another process, such as the command, asks the app that runs
{
    static bool Ask(string dataFolder, EngineRequest request, Action<EngineAnswer> tell, CancellationToken ct = default); // false: no app is there
}

public sealed record EngineRequest(AskFor What);         // Search, biggest files, folder sizes, duplicates, status, a catch-up. See Requests.cs
public sealed record EngineAnswer;                    // comes in parts: rows, sizes, progress. The last one has IsEnd

public static class CloudFiles
{
    static bool IsPlaceholder(string path);           // online-only file (OneDrive, iCloud, Dropbox): its data must not be read
}

public interface ITextInPictures
{
    bool CanRead(string extension);                   // "png", "jpg" ... without the dot, lower case
    string? ReadText(string path, CancellationToken ct); // called on a low-priority background thread; null = nothing
}
```

## Queries

```csharp
public sealed class SearchQuery            // what the user typed plus what the app's buttons say; both are combined (and)
{
    string Text = "";                      // words, "phrases", -exclude, * ? wildcards, kind: ext: size: date: in: path: content:
    FileKind? Kind;                        // button filters; null = any
    IReadOnlyList<string>? Extensions;     // without dot
    long? MinSize; long? MaxSize;          // bytes, inclusive
    DateTime? ModifiedFrom; DateTime? ModifiedBefore; // local or UTC by its Kind; from inclusive, before exclusive
    string? InFolder;                      // only below this folder: a full path (any characters, no quoting needed, a
                                           // separator at the end is fine) or a folder name. The folder itself is not a result.
                                           // With empty Text: everything below it. A path that is not indexed: no results.
    string? PathContains;
    string? Content;                       // text inside files (needs the content index): every word must be in the file,
                                           // anywhere in a word, no case, no accents; words under 3 letters cannot be looked up
}

public sealed class SearchOptions
{
    SortBy Sort = SortBy.Relevance;        // Relevance, Name, Path, Size, Modified
    bool Descending;                       // ignored for Relevance (always best first)
    int First = 0; int Count = 100;        // the window of rows put in SearchResults.Rows
    bool Typos = true;                     // second try with typos (letters only, never digits) when nothing matches as typed
}

public sealed class SearchResults
{
    int Total { get; }                     // all results, for the virtual list
    int ExactCount { get; }                // results that match as typed; 0 when UsedTypos (the two are never mixed)
    bool UsedTypos { get; }
    ResultNotice Notice { get; }           // None, ContentNeedsThreeLetters, ContentIndexOff
    TimeSpan Elapsed { get; }
    ParsedQuery Query { get; }
    IReadOnlyList<SearchRow> Rows { get; } // the window asked for in SearchOptions
    IReadOnlyList<SearchRow> GetRows(int first, int count);     // any other window; cheap, no disk access
    IReadOnlyList<SearchRow> RefreshRows(int first, int count); // the same, after reading size and time from disk
}

public sealed class SearchRow
{
    string Name; string Folder; string Path;   // Path = Folder + separator + Name
    long Size;                                  // bytes; 0 for folders
    DateTime ModifiedUtc;
    FileKind Kind;                              // Other, Folder, Document, Picture, Video, Audio, Archive, Code, App
    EntryFlags Flags;                           // Folder, Hidden, System, Link, CloudPlaceholder, Offline, Gone
    bool IsFolder; bool IsCloudPlaceholder; bool IsGone; // Gone: removed since the search ran
    IReadOnlyList<MatchRange> NameMatches;      // (Start, Length) in Name, UTF-16 units, sorted, not overlapping
}

public static class QueryParser { static ParsedQuery Parse(string text, DateTime? now = null); } // never throws
public sealed class ParsedQuery { ... }        // Terms (Text, Kind: Word/Phrase/Wildcard/Path, Negated) and the typed filters; for filter chips and tests
```

## Status

```csharp
public sealed class EngineStatus
{
    EngineState State;                    // Stopped, Loading, Scanning, CatchingUp, Ready
    int Files; int Folders;               // in the index now
    long ScannedEntries; string? CurrentFolder; // progress of the running scan: entries so far, and the root that is read
    int UnreadableFolders;                // skipped: no rights
    int CloudFoldersNotEntered;           // online-only folders that were listed as entries but not opened
    bool LoadedFromDisk;                  // false = the saved index was missing or not trusted
    DateTime? LastSavedUtc;
    IReadOnlyList<RootStatus> Roots;      // Path, Offline, Watching, PeriodicRescan, LastScanUtc
    int WatchLimit;                       // Linux: the inotify limit that was hit, 0 = not hit
    string? WatchLimitFix;                // the sysctl line that raises it
    IReadOnlyList<string> Warnings;       // plain sentences for a status page
}

public sealed class ContentStatus
{
    bool Enabled; ContentState State;     // Off, Idle, Indexing, Paused (the user is typing)
    int Indexed; int Pending; int Skipped; // Skipped: locked, broken, password, too big, cloud-only
    long DatabaseBytes;
}
```

## Big files and duplicates

```csharp
public sealed record FolderSize(string Name, string Path, long Size, int Files, bool IsFolder);
public sealed class DuplicateOptions { long MinSize = 1; bool Everything; }  // Everything: also the folders of the system and of the apps
public readonly record struct DuplicateProgress(DuplicateStage Stage, int Done, int Total, long BytesHashed) { TimeSpan? Left; } // Sizes, Edges, Full, Done
public sealed class SystemPlaces { static Current; bool Has(path); bool IsOfApps(path); bool MustStay(path); } // MustStay: never offer it for deleting
public sealed record DuplicateGroup(long Size, IReadOnlyList<string> Paths);  // WastedBytes = Size * (Paths.Count - 1)
```

## Example

```csharp
using OddExplorer.Engine;

var engine = SearchEngine.Open(EngineDefaults.DataFolder, new EngineOptions());
if (engine.Roots.Count == 0)
    foreach (string root in EngineDefaults.Roots()) engine.AddRoot(root);

engine.StatusChanged += s => ui.Post(() => statusText.Text = s.State == EngineState.Ready
    ? $"{s.Files:N0} files" : $"{s.State}: {s.ScannedEntries:N0} {s.CurrentFolder}");
engine.IndexChanged += () => ui.Post(RunSearch);        // results may have changed: ask again
engine.Start();                                         // returns at once, results from the first second on
engine.StartPipeServer();                               // the command `oddexplorer` now answers from this index

async void RunSearch()                                  // on every key
{
    var query = new SearchQuery { Text = box.Text, Kind = picturesButton.On ? FileKind.Picture : null };
    SearchResults? results = await engine.SearchLatestAsync(query, new SearchOptions { Count = 60 });
    if (results is null) return;                        // a newer key won
    list.ItemCount = results.Total;                     // virtual list
    list.RowsNeeded = (first, count) => results.GetRows(first, count);
    foreach (SearchRow row in results.Rows)
        Draw(row.Name, row.NameMatches, row.Folder, row.Size, row.ModifiedUtc, row.Kind, row.IsCloudPlaceholder);
    if (results.Notice == ResultNotice.ContentNeedsThreeLetters) hint.Text = "Type at least 3 letters";
}

void OnOpen(SearchRow row)
{
    engine.RecordOpened(row.Path, box.Text);            // next time this one is first for this text
    Shell.Open(row.Path);
}

engine.Dispose();                                       // on exit: stops, saves
```

## Hosting notes

- One `SearchEngine` per data folder per process. A second process (the command `oddexplorer`) talks to it through the pipe.
- `Search` takes a few milliseconds and may be called from the UI thread; `SearchLatestAsync` runs on the thread pool.
- Rows are built when asked for (`Rows`, `GetRows`), so only what is on screen costs anything. After `IndexChanged`
  old results stay usable; rows whose entry went away come back with `IsGone`.
- Call `RefreshRows` (or `RefreshEntry`) for what is on screen or in the preview: sizes and times of files in folders
  that did not change since the last run can be stale until the background refresh reaches them.
- The engine never reads the data of cloud placeholder files and never deletes or changes any file.
- Files in the data folder: `index.odx` (names), `engine.json` (roots, excludes, content folders), `usage.json`
  (what was opened), `content.db` (text inside files, only when switched on). All user-only.
- Search inside files only reads files in `ContentFolders` that are also below an indexed root. Switching
  `ContentEnabled` off keeps `content.db`; `RemoveContentFolder` takes that folder's text out of it.
- The command `oddexplorer` (src/OddExplorer.Commands) uses `EngineDefaults.DataFolder` unless the environment variable
  `ODDEXPLORER_DATA` says otherwise. Through the pipe it can also start a catch-up in the running app. Folders are
  settings, and go to the app through `AppTalk`.
