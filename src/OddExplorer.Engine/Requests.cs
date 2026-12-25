using System.Text.Json.Serialization;

namespace OddExplorer.Engine;

/// <summary>What another program, such as the command line, can ask an engine.</summary>
public enum AskFor
{
    /// <summary>Query, Options, Excerpts. Answers with Total and then Rows, in portions.</summary>
    Search,
    Status,
    /// <summary>Reads the folders again. Full: all of them, not only those that changed. Answers with Progress, and with Status at the end.</summary>
    LookAgain,
    /// <summary>What is directly in Folder, with everything below. Answers with Sizes.</summary>
    Sizes,
    /// <summary>The Count largest files, in Folder or everywhere. Answers with Rows.</summary>
    LargestFiles,
    LargestFolders,
    /// <summary>In Folders, or everywhere. Answers with Progress and then Groups.</summary>
    Duplicates,
    /// <summary>The Count files that were opened last. Answers with Rows.</summary>
    Opened,
    ForgetOpened,
}

/// <summary>One question. It says nothing about how it was typed, so the engine need not know the command line.</summary>
public sealed record EngineRequest(AskFor What)
{
    public SearchQuery? Query { get; init; }
    public SearchOptions? Options { get; init; }
    /// <summary>Also the words around what was found inside files.</summary>
    public bool Excerpts { get; init; }
    public string? Folder { get; init; }
    public IReadOnlyList<string>? Folders { get; init; }
    public int Count { get; init; } = int.MaxValue;
    public long MinSize { get; init; } = 1;
    public bool Full { get; init; }
}

public sealed record AnswerRow(string Path, long Size, DateTime ModifiedUtc, FileKind Kind, EntryFlags Flags, string? Excerpt = null);
public sealed record AnswerStatus(EngineStatus Names, ContentStatus Inside, string DataFolder);
public sealed record AnswerProgress(string Stage, long Done, long Total);

/// <summary>A part of the answer. There can be many, and only what is set counts.</summary>
public sealed record EngineAnswer
{
    public int? Total { get; init; }
    public bool UsedTypos { get; init; }
    public ResultNotice Notice { get; init; }
    public IReadOnlyList<AnswerRow>? Rows { get; init; }
    public IReadOnlyList<FolderSize>? Sizes { get; init; }
    public IReadOnlyList<DuplicateGroup>? Groups { get; init; }
    public AnswerStatus? Status { get; init; }
    public AnswerProgress? Progress { get; init; }
    /// <summary>This folder is not in the index, so nothing can be said about it.</summary>
    public string? NotIndexed { get; init; }
    /// <summary>The last one.</summary>
    public bool IsEnd { get; init; }
}

[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault)]
[JsonSerializable(typeof(EngineRequest))]
[JsonSerializable(typeof(EngineAnswer))]
internal sealed partial class EngineTalk : JsonSerializerContext;

public sealed partial class SearchEngine
{
    private const int RowsAtOnce = 1000;

    /// <summary>The saved index for one question, when the app is not running: it watches nothing and reads no folder by itself.</summary>
    public static SearchEngine OpenSaved(string dataFolder, ITextInPictures? textInPictures = null)
    {
        var engine = Open(dataFolder, new EngineOptions
        {
            Watch = false, ScanOnStart = false, BackgroundRefresh = false, ContentWorker = false, ContentIdleMilliseconds = 0,
            TextInPictures = textInPictures, SaveInterval = TimeSpan.FromDays(1),
        });
        engine.Start();
        return engine;
    }

    /// <summary>
    /// Reads what is new inside files, and comes back when that is done. The app does it in quiet moments, but nobody comes
    /// back for a saved index. Only for one from <see cref="OpenSaved"/>. <see cref="ContentStatus"/> says how far it is.
    /// Without something that reads pictures, the words that the app found in them stay as they are.
    /// </summary>
    /// <exception cref="IOException">What was read could not be saved.</exception>
    public void ReadInsideNow(CancellationToken ct = default)
    {
        if (!ContentEnabled || _options.ContentWorker)
            return;
        ContentIndex content;
        lock (_contentGate)
            content = _content ??= ContentIndex.Open(ContentPath) ?? throw new IOException("The words inside files could not be saved.");
        try
        {
            List<string> folders;
            lock (_gate)
                folders = [.. _settings.ContentFolders];
            List<(string Path, long Size, long Mtime)>? wanted;
            while ((wanted = ContentCandidates(folders, ct)) is null)
                Thread.Sleep(20); // the names moved under us
            var known = content.LoadFiles(PathComparer);
            var todo = wanted.Where(file => !known.Remove(file.Path, out var have) || have.Size != file.Size || have.Mtime != file.Mtime).ToList();
            content.Remove([.. known.Where(one => _options.TextInPictures is not null || FileKinds.OfName(one.Key) != FileKind.Picture).Select(one => (one.Value.Id, one.Value.State))]);
            _contentState = ContentState.Indexing;
            for (int i = 0; i < todo.Count; i++)
            {
                _contentPending = todo.Count - i;
                ct.ThrowIfCancellationRequested();
                content.Put(todo[i].Path, todo[i].Size, todo[i].Mtime, FileText.Extract(todo[i].Path, ContentIndex.MaxCharsPerFile, ct, _options.TextInPictures, false));
                if (i % 64 == 63)
                    content.Commit();
            }

            content.Commit();
            content.Checkpoint();
        }
        catch (Microsoft.Data.Sqlite.SqliteException ex)
        {
            throw new IOException("The words inside files could not be saved.", ex);
        }
        finally
        {
            _contentPending = 0;
            _contentState = ContentState.Idle;
        }
    }

    /// <summary>Answers in parts, each as soon as it is known.</summary>
    public void Answer(EngineRequest request, Action<EngineAnswer> tell, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(tell);
        if (request.What is AskFor.Sizes or AskFor.LargestFiles or AskFor.LargestFolders or AskFor.Duplicates or AskFor.Search)
            foreach (string folder in (request.Folders ?? []).Concat([request.Folder, request.Query?.InFolder]).OfType<string>().Where(Path.IsPathFullyQualified))
                if (Find(folder) is not { IsFolder: true })
                {
                    tell(new EngineAnswer { NotIndexed = folder, IsEnd = true });
                    return;
                }

        switch (request.What)
        {
            case AskFor.Search:
                AnswerSearch(request, tell, ct);
                break;
            case AskFor.Status:
                tell(new EngineAnswer { Status = new AnswerStatus(Status, ContentStatus, DataFolder) });
                break;
            case AskFor.LookAgain:
                AnswerLookAgain(request.Full, tell, ct);
                break;
            case AskFor.Sizes when request.Folder is { } folder:
                tell(new EngineAnswer { Sizes = FolderSizes(folder, ct) });
                break;
            case AskFor.LargestFiles:
                tell(new EngineAnswer { Rows = [.. BiggestFiles(request.Count, request.Folder, ct).Select(row => ToAnswer(row))] });
                break;
            case AskFor.LargestFolders:
                tell(new EngineAnswer { Sizes = BiggestFolders(request.Count, request.Folder, ct) });
                break;
            case AskFor.Duplicates:
                var progress = new TellDuplicates(tell);
                var groups = FindDuplicatesAsync(request.Folders is { Count: > 0 } some ? some : Roots, new DuplicateOptions { MinSize = request.MinSize }, progress, ct).GetAwaiter().GetResult();
                progress.Stop();
                tell(new EngineAnswer { Groups = groups });
                break;
            case AskFor.Opened:
                tell(new EngineAnswer { Rows = [.. RecentlyOpened(request.Count).Select(row => ToAnswer(row))] });
                break;
            case AskFor.ForgetOpened:
                ForgetOpened();
                break;
        }

        ct.ThrowIfCancellationRequested();
        tell(new EngineAnswer { IsEnd = true });
    }

    private void AnswerSearch(EngineRequest request, Action<EngineAnswer> tell, CancellationToken ct)
    {
        var options = request.Options ?? new SearchOptions { Count = int.MaxValue };
        var results = Search(request.Query ?? "", new SearchOptions { Sort = options.Sort, Descending = options.Descending, Typos = options.Typos, Count = 0 }, ct);
        tell(new EngineAnswer { Total = results.Total, UsedTypos = results.UsedTypos, Notice = results.Notice });
        string? words = request.Excerpts ? request.Query?.Content ?? results.Query.Content : null;
        long end = Math.Min(results.Total, options.First + (long)options.Count);
        for (int first = options.First; first < end; first += RowsAtOnce)
        {
            // Reading files for the words around takes long, so those come in small portions.
            for (int at = first, stop = (int)Math.Min(end, (long)first + RowsAtOnce), step = words is null ? RowsAtOnce : 20; at < stop; at += step)
            {
                ct.ThrowIfCancellationRequested();
                var rows = results.GetRows(at, Math.Min(step, stop - at));
                tell(new EngineAnswer { Rows = [.. rows.Where(row => !row.IsGone).Select(row => ToAnswer(row, words is null ? null : GetExcerpt(row.Path, words)))] });
            }
        }
    }

    private void AnswerLookAgain(bool full, Action<EngineAnswer> tell, CancellationToken ct)
    {
        Rescan(full);
        var idle = WhenIdleAsync(ct);
        while (!idle.Wait(200, ct))
            tell(new EngineAnswer { Progress = new AnswerProgress("names", Status.ScannedEntries, 0) });
        SaveNow();
        tell(new EngineAnswer { Status = new AnswerStatus(Status, ContentStatus, DataFolder) });
    }

    private static AnswerRow ToAnswer(SearchRow row, string? excerpt = null) => new(row.Path, row.Size, row.ModifiedUtc, row.Kind, row.Flags, excerpt);

    /// <summary>Tells at most five times a second, in the order in which it happens, and nothing after the end.</summary>
    private sealed class TellDuplicates(Action<EngineAnswer> tell) : IProgress<DuplicateProgress>
    {
        private long _last = -200;
        private bool _stopped;

        public void Report(DuplicateProgress now)
        {
            lock (this)
            {
                if (_stopped || Environment.TickCount64 - _last < 200) return;
                _last = Environment.TickCount64;
                // Called from the threads that compare. Whoever asked may be gone, and that is seen elsewhere.
                try { tell(new EngineAnswer { Progress = new AnswerProgress(now.Stage == DuplicateStage.Sizes ? "sizes" : "comparing", now.Done, now.Total) }); }
                catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { _stopped = true; }
            }
        }

        public void Stop() { lock (this) _stopped = true; }
    }
}

/// <summary>Asks the engine of an app that is running.</summary>
public static class RunningEngine
{
    /// <returns>False when there is none. Then the saved index can be asked, see <see cref="SearchEngine.OpenSaved"/>.</returns>
    /// <exception cref="IOException">It went away in the middle.</exception>
    public static bool Ask(string dataFolder, EngineRequest request, Action<EngineAnswer> tell, CancellationToken ct = default) =>
        PipeTalk.Ask(PipeTalk.NameFor(dataFolder), request, tell, ct);
}
