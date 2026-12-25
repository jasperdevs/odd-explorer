namespace OddExplorer.Engine;

// The small public types the app works with. The engine itself is SearchEngine.cs.

/// <summary>What a file is, decided from its extension. A folder is a Folder (a macOS .app folder is an App).</summary>
public enum FileKind : byte { Other, Folder, Document, Picture, Video, Audio, Archive, Code, App }

[Flags]
public enum EntryFlags : ushort
{
    None = 0,
    Folder = 1,
    Hidden = 2,
    System = 4,
    /// <summary>Symbolic link, junction or other reparse point. Never followed.</summary>
    Link = 8,
    /// <summary>Online-only cloud file or folder. Its data is never read.</summary>
    CloudPlaceholder = 16,
    /// <summary>Its root (a removable or network drive) is not there right now.</summary>
    Offline = 32,
    /// <summary>The entry left the index after the search ran.</summary>
    Gone = 64,
}

public enum SortBy { Relevance, Name, Path, Size, Modified }

public enum ResultNotice
{
    None,
    /// <summary>The content index finds text from three letters on: ask the user to type more.</summary>
    ContentNeedsThreeLetters,
    /// <summary>content: was asked for but inside-files search is off.</summary>
    ContentIndexOff,
}

public enum EngineState { Stopped, Loading, Scanning, CatchingUp, Ready }

public enum ContentState { Off, Idle, Indexing, Paused }

public enum DuplicateStage { Sizes, Edges, Full, Done }

public enum TermKind { Word, Phrase, Wildcard, Path }

public readonly record struct MatchRange(int Start, int Length);

public sealed record QueryTerm(string Text, TermKind Kind, bool Negated);

public sealed record FolderSize(string Name, string Path, long Size, int Files, bool IsFolder);

public sealed class DuplicateOptions
{
    /// <summary>Also the folders of the system and of the apps, where the same file twice is how it has to be. Without this only when they are asked for by themselves.</summary>
    public bool Everything { get; init; }
    /// <summary>Files smaller than this are not compared. Empty files never are.</summary>
    public long MinSize { get; init; } = 1;
}

public readonly record struct DuplicateProgress(DuplicateStage Stage, int Done, int Total, long BytesHashed)
{
    /// <summary>How long it will go on, at the pace so far. Null in the first moments, when nobody can know.</summary>
    public TimeSpan? Left { get; init; }
}

public sealed record DuplicateGroup(long Size, IReadOnlyList<string> Paths)
{
    public long WastedBytes => Size * (Paths.Count - 1);
}

public sealed record RootStatus(string Path, bool Offline, bool Watching, bool PeriodicRescan, DateTime? LastScanUtc);

/// <summary>The app gives this so text in pictures can be found; the engine has no reader of its own.</summary>
public interface ITextInPictures
{
    /// <summary>Extension without dot, lower case.</summary>
    bool CanRead(string extension);
    /// <summary>Called on a low-priority background thread. Null or empty when there is no text.</summary>
    string? ReadText(string path, CancellationToken ct);
}

public sealed class EngineOptions
{
    public bool Watch { get; init; } = true;
    public bool ScanOnStart { get; init; } = true;
    public bool BackgroundRefresh { get; init; } = true;
    public int SearchThreads { get; init; }
    public int ScanThreads { get; init; }
    public TimeSpan SaveInterval { get; init; } = TimeSpan.FromMinutes(5);
    public bool? CaseSensitiveNames { get; init; }
    public ITextInPictures? TextInPictures { get; init; }
    public bool LearnFromOpened { get; init; } = true;

    // For tests: a small watcher buffer makes an overflow easy to cause, short waits keep tests fast.
    internal int WatcherBufferBytes { get; init; } = 64 * 1024;
    internal int BatchMilliseconds { get; init; } = 200;
    internal int ContentIdleMilliseconds { get; init; } = 1500;
    /// <summary>False: the text inside files can be asked for but nothing new is read (the command line without the app).</summary>
    internal bool ContentWorker { get; init; } = true;
    internal TimeSpan FallbackRescan { get; init; } = TimeSpan.FromMinutes(5);
    /// <summary>The first scan of a root does not wait until the root is watched: that takes long on Linux.</summary>
    internal bool WatchBesideFirstScan { get; init; } = OperatingSystem.IsLinux();
    /// <summary>For tests: called right before a root is watched, on the thread that does it.</summary>
    internal Action? WatchingBegins { get; init; }
}

public sealed class SearchQuery
{
    public string Text { get; init; } = "";
    public FileKind? Kind { get; init; }
    public IReadOnlyList<string>? Extensions { get; init; }
    public long? MinSize { get; init; }
    public long? MaxSize { get; init; }
    public DateTime? ModifiedFrom { get; init; }
    public DateTime? ModifiedBefore { get; init; }
    public string? InFolder { get; init; }
    public string? PathContains { get; init; }
    public string? Content { get; init; }

    public static implicit operator SearchQuery(string text) => new() { Text = text ?? "" };
}

public sealed class SearchOptions
{
    public SortBy Sort { get; init; } = SortBy.Relevance;
    public bool Descending { get; init; }
    public int First { get; init; }
    public int Count { get; init; } = 100;
    public bool Typos { get; init; } = true;
    /// <summary>The same search again because something changed. Nobody is typing, so reading files does not wait for it.</summary>
    public bool IsRepeat { get; init; }
}

public sealed class SearchRow
{
    public required string Name { get; init; }
    /// <summary>The folder the entry is in, without a separator at the end (except for a drive root).</summary>
    public required string Folder { get; init; }
    public string Path => Folder.Length == 0 ? Name : System.IO.Path.Join(Folder, Name);
    public long Size { get; init; }
    public DateTime ModifiedUtc { get; init; }
    public FileKind Kind { get; init; }
    public EntryFlags Flags { get; init; }
    public IReadOnlyList<MatchRange> NameMatches { get; init; } = [];

    public bool IsFolder => (Flags & EntryFlags.Folder) != 0;
    public bool IsCloudPlaceholder => (Flags & EntryFlags.CloudPlaceholder) != 0;
    public bool IsGone => (Flags & EntryFlags.Gone) != 0;

    internal static readonly SearchRow GoneRow = new() { Name = "", Folder = "", Flags = EntryFlags.Gone };
}

public sealed class EngineStatus
{
    public EngineState State { get; init; }
    public int Files { get; init; }
    public int Folders { get; init; }
    public long ScannedEntries { get; init; }
    public string? CurrentFolder { get; init; }
    public int UnreadableFolders { get; init; }
    public int CloudFoldersNotEntered { get; init; }
    public bool LoadedFromDisk { get; init; }
    public DateTime? LastSavedUtc { get; init; }
    public IReadOnlyList<RootStatus> Roots { get; init; } = [];
    public int WatchLimit { get; init; }
    public string? WatchLimitFix { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

public sealed class ContentStatus
{
    public bool Enabled { get; init; }
    public ContentState State { get; init; }
    public int Indexed { get; init; }
    public int Pending { get; init; }
    /// <summary>A chosen folder was not looked through to the end yet, so a word that is not found can still be in it.</summary>
    public bool IsReading { get; init; }
    public int Skipped { get; init; }
    public long DatabaseBytes { get; init; }
}
