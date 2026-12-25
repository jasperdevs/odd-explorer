using System.Collections.Concurrent;
using System.Text.Json;
using Odd.Core;

namespace OddExplorer.Engine;

/// <summary>
/// The engine the app hosts: one long-lived object per data folder. It owns the index of names, keeps it current,
/// answers searches and saves itself. See docs-internal/ENGINE-API.md.
/// The index itself, reading folders into it and searching it are Rust's (core/engine, called through CoreIndex).
/// Here is what goes on around it: what is scanned when, watching for changes, saving, what was opened before.
/// </summary>
public sealed partial class SearchEngine : IDisposable
{
    private readonly CoreIndex _ix;
    private readonly bool _caseSensitive;
    private readonly EngineOptions _options;
    private readonly Settings _settings;
    private readonly UsageStore _usage;
    private readonly object _gate = new();
    private readonly string _indexPath;

    private bool _started, _disposed;
    private CancellationTokenSource _cts = new();
    private WorkQueue? _jobs;
    private ChangeFeed? _feed;
    private volatile EngineState _state = EngineState.Stopped;
    private volatile ScanCount? _activeScan;
    private volatile bool _loadedFromDisk;
    private long _savedVersion = -1, _notifiedVersion = -1;
    private DateTime? _lastSaved;
    private int _watchLimit;
    private readonly ConcurrentDictionary<string, RootInfo> _rootInfo;
    private readonly HashSet<string> _queuedScans;

    private Timer? _progressTimer, _changedTimer, _saveTimer, _fallbackTimer, _usageTimer;
    private int _changedScheduled, _saveScheduled;
    private CancellationTokenSource? _latestSearch;
    private long _lastSearchTick;
    private volatile bool _learn;

    private sealed class RootInfo
    {
        public long Unreadable, CloudFolders;
        public DateTime? LastScanUtc;
    }

    /// <summary>
    /// How many entries the scan that runs has read so far, which Rust says ten times a second, and the root it
    /// reads. Which folder inside it is not told: the scan is one call.
    /// </summary>
    private sealed class ScanCount(string root) : IProgress<Progress>
    {
        public readonly string Root = root;
        public long Entries;

        public void Report(Progress value) => Volatile.Write(ref Entries, value.Done);
    }

    public event Action<EngineStatus>? StatusChanged;
    public event Action? IndexChanged;

    private SearchEngine(string dataFolder, EngineOptions options)
    {
        DataFolder = dataFolder;
        _options = options;
        bool caseSensitive = _caseSensitive = options.CaseSensitiveNames ?? NameRules.DefaultCaseSensitive;
        _ix = CoreIndex.New(caseSensitive);
        _indexPath = Path.Combine(dataFolder, "index.odx");
        _settings = Settings.Load(Path.Combine(dataFolder, "engine.json"));
        _usage = new UsageStore(Path.Combine(dataFolder, "usage.json"), caseSensitive);
        _learn = options.LearnFromOpened;
        StringComparer comparer = caseSensitive ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        _rootInfo = new ConcurrentDictionary<string, RootInfo>(comparer);
        _queuedScans = new HashSet<string>(comparer);
    }

    public static SearchEngine Open(string dataFolder, EngineOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataFolder);
        dataFolder = Path.GetFullPath(dataFolder);
        SafeFile.CreateUserOnlyFolder(dataFolder);
        return new SearchEngine(dataFolder, options ?? new EngineOptions());
    }

    public string DataFolder { get; }

    internal CoreIndex Index => _ix;
    internal ChangeFeed? Feed => _feed;

    // ---- life ----

    public void Start()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started) return;
            _started = true;
            _cts = new CancellationTokenSource();
            _jobs = new WorkQueue(_cts.Token, OnQueueDrained);
        }
        SetState(EngineState.Loading);
        _jobs.Add(LoadJob);
    }

    public async Task WhenIdleAsync(CancellationToken ct = default)
    {
        while (true)
        {
            WorkQueue? jobs = _jobs;
            if (jobs is null || (jobs.Pending == 0 && _feed?.HasPending != true)) return;
            await Task.Delay(15, ct).ConfigureAwait(false);
        }
    }

    public void Stop()
    {
        WorkQueue? jobs;
        ChangeFeed? feed;
        lock (_gate)
        {
            if (!_started) return;
            _started = false;
            _cts.Cancel();
            jobs = _jobs;
            _jobs = null;
            feed = _feed;
            _feed = null;
        }
        _latestSearch?.Cancel();
        StopPipeServer();
        ContentStop();
        feed?.Dispose();
        jobs?.Stop();
        DisposeTimer(ref _progressTimer);
        DisposeTimer(ref _changedTimer);
        DisposeTimer(ref _saveTimer);
        DisposeTimer(ref _fallbackTimer);
        DisposeTimer(ref _usageTimer);
        Volatile.Write(ref _changedScheduled, 0);
        Volatile.Write(ref _saveScheduled, 0);
        lock (_queuedScans) _queuedScans.Clear();
        SaveIndex(false);
        _usage.Save();
        SetState(EngineState.Stopped);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
        }
        Stop();
        lock (_gate) _disposed = true;
        ContentDispose();
        // A call that still runs keeps the index open until it is back. Whoever asks after this hears that it is closed.
        _ix.Dispose();
    }

    private static void DisposeTimer(ref Timer? timer) => Interlocked.Exchange(ref timer, null)?.Dispose();

    private void LoadJob(CancellationToken ct)
    {
        _loadedFromDisk = _ix.Read(_indexPath, out _);
        List<string> roots;
        lock (_gate) roots = [.. _settings.Roots];
        // The settings say which roots there are; the saved index may be from before a change.
        var changes = new CoreIndex.Changes();
        foreach (CoreIndex.Root root in _ix.Roots().Roots)
            if (!roots.Contains(root.Path, PathComparer)) changes.Remove(root.Id);
        foreach (string path in roots) changes.AddRoot(path);
        _ix.Do(changes);
        _savedVersion = _loadedFromDisk ? _ix.Now().Version : -1;
        _usage.Load();
        if (_options.Watch)
        {
            var feed = new ChangeFeed(_ix, _caseSensitive, CurrentExcludes, _options.WatcherBufferBytes, _options.BatchMilliseconds)
            {
                Missed = root => QueueScan(root, false, false),
                NewFolder = QueueSubtree,
                CatchUpWith = QueueCatchUp,
                LookAgainIn = QueueFolder,
                Changed = NotifyIndexChanged,
                WatchLimitHit = limit => { _watchLimit = limit; EnsureFallbackTimer(); RaiseStatus(); },
                NeedsPeriodic = EnsureFallbackTimer,
            };
            lock (_gate)
            {
                if (_started) _feed = feed; else feed.Dispose();
            }
        }
        foreach (string root in roots)
        {
            if (_options.ScanOnStart) QueueScan(root, false, false);
            else StartWatching(root);
        }
        ContentStart();
        NotifyIndexChanged();
    }

    private StringComparer PathComparer => _caseSensitive ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    /// <summary>The folders the user leaves out, as written. Rust reads the list (core/engine/src/rules.rs).</summary>
    private string[] CurrentExcludes()
    {
        lock (_gate) return [.. _settings.Excludes];
    }

    private void StartWatching(string root)
    {
        ChangeFeed? feed = _feed;
        if (feed is null) return;
        _options.WatchingBegins?.Invoke();
        if (!feed.Start(root)) EnsureFallbackTimer();
    }

    // Roots that cannot be watched (no inotify watches left, or the system refused) are looked at every few minutes.
    private void EnsureFallbackTimer()
    {
        if (_fallbackTimer is not null) return;
        var timer = new Timer(_ =>
        {
            ChangeFeed? feed = _feed;
            if (feed is null) return;
            foreach (string root in feed.RootsNeedingPeriodicRescan()) QueueScan(root, false, true);
        }, null, _options.FallbackRescan, _options.FallbackRescan);
        if (Interlocked.CompareExchange(ref _fallbackTimer, timer, null) is not null) timer.Dispose();
    }

    private void QueueScan(string root, bool full, bool background)
    {
        WorkQueue? jobs = _jobs;
        if (jobs is null) return;
        string key = (full ? "F" : "C") + (background ? "b" : "f") + root;
        lock (_queuedScans)
        {
            if (!_queuedScans.Add(key)) return; // the same scan is waiting already
        }
        // A waiting foreground scan does not sit behind the slow background reread: that one steps aside.
        if (!background) Interlocked.Exchange(ref _backgroundRun, null)?.Cancel();
        jobs.Add(ct =>
        {
            lock (_queuedScans) _queuedScans.Remove(key);
            if (!background)
            {
                ScanRootJob(root, full, false, ct);
                return;
            }
            using var mine = new CancellationTokenSource();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, mine.Token);
            Volatile.Write(ref _backgroundRun, mine);
            ScanRootJob(root, full, true, linked.Token);
            Interlocked.CompareExchange(ref _backgroundRun, null, mine);
            if (mine.IsCancellationRequested && !ct.IsCancellationRequested) QueueScan(root, full, true);
        }, !background);
    }

    private CancellationTokenSource? _backgroundRun;

    private void ScanRootJob(string root, bool full, bool background, CancellationToken ct)
    {
        if (_ix.Find(root) is not { } found || (found.Flags & F.Root) == 0) return;
        bool listed = (found.Flags & F.Listed) != 0;
        bool first = !listed;
        // Watch first, then scan: what changes during the scan is then not missed. But on Linux the system has to be
        // asked for every single folder, which takes as long as reading them all, and a first scan would show nothing
        // until that is through. So there both run at once, and what changed meanwhile is caught up with afterwards.
        Task? watching = null;
        if (first && !background && _options.WatchBesideFirstScan && _feed is not null && Volumes.FolderTimesTrusted(root))
            watching = Task.Factory.StartNew(() => StartWatching(root), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        else StartWatching(root);
        var count = new ScanCount(root);
        if (!background)
        {
            SetState(first ? EngineState.Scanning : EngineState.CatchingUp);
            _activeScan = count;
            StartProgress();
        }
        CoreIndex.Scanned scanned = default;
        try
        {
            // A root that is not there (a drive that was pulled out) keeps its entries and is marked as away.
            bool there = DiskNow.Answers(root);
            _ix.Do(new CoreIndex.Changes().SetFlag(found.Id, F.Offline, !there));
            if (there)
            {
                // A root that was never listed has nothing to catch up with: all of it is read, in one go.
                ScanMode mode = full || !listed || !Volumes.FolderTimesTrusted(root) ? ScanMode.Full : ScanMode.CatchUp;
                // One is left for the windows: the first time is when somebody opens them to look around.
                int threads = _options.ScanThreads > 0 ? _options.ScanThreads : Math.Clamp(Environment.ProcessorCount - 1, 1, 8);
                scanned = Scan([(found.Id, root, mode != ScanMode.CatchUp)], mode, background ? 1 : threads, background, count, ct);
            }
            if (watching is not null)
            {
                try { watching.Wait(ct); }
                catch (AggregateException) { EnsureFallbackTimer(); } // not watched: looked at every few minutes instead
                // Not for a root that could not be read: it would be the first scan again, and so on without end.
                if (_ix.Find(root) is { } now && (now.Flags & F.Listed) != 0) QueueScan(root, false, false);
            }
        }
        finally
        {
            if (!background)
            {
                _activeScan = null;
                StopProgress();
            }
        }
        if (ct.IsCancellationRequested) return;
        RootInfo info = _rootInfo.GetOrAdd(root, _ => new RootInfo());
        info.Unreadable = scanned.Unreadable;
        info.CloudFolders = scanned.CloudFolders;
        info.LastScanUtc = DateTime.UtcNow;
        // After a catch-up the names are right but sizes of files in unchanged folders may be old: reread
        // everything once, slowly, without getting in the way.
        if (!background && !full && !first && _options.BackgroundRefresh) QueueScan(root, true, true);
        NotifyIndexChanged();
    }

    /// <summary>
    /// Lets Rust read the folders below the seeds into the index. `slowly`: with one thread the scan runs on the
    /// thread that asks, so for a reread that must not get in the way this thread steps back meanwhile.
    /// </summary>
    private CoreIndex.Scanned Scan(IReadOnlyCollection<(int Id, string Path, bool List)> seeds, ScanMode mode, int threads, bool slowly,
        IProgress<Progress>? progress, CancellationToken ct)
    {
        Thread me = Thread.CurrentThread;
        ThreadPriority before = me.Priority;
        if (slowly) me.Priority = ThreadPriority.BelowNormal;
        ChangeFeed? feed = _feed;
        feed?.ReadingBegins();
        try
        {
            return _ix.Scan(seeds, mode, threads, CurrentExcludes(), Volumes.MountPoints(), progress, ct);
        }
        finally
        {
            feed?.ReadingEnded();
            if (slowly) me.Priority = before;
        }
    }

    private void QueueSubtree(string folder)
    {
        _jobs?.Add(ct =>
        {
            if (_ix.Find(folder) is not { } found || (found.Flags & (F.Folder | F.NoEnter | F.Listed)) != F.Folder) return;
            Scan([(found.Id, folder, true)], ScanMode.Full, 1, false, null, ct);
            NotifyIndexChanged();
        }, false);
    }

    /// <summary>
    /// Catches up with folders and all that is below them. For one with a new name or place: a file that was made in
    /// it shortly before was reported with the old path, where nothing is any more, and a scan that was on its way
    /// there found nothing either. And for one that was read before the system watched it.
    /// </summary>
    private void QueueCatchUp(IReadOnlyCollection<string> folders)
    {
        _jobs?.Add(ct =>
        {
            // Not again for a folder that lies in another one of them.
            var all = new HashSet<string>(folders, StringComparer.Ordinal);
            string[] asked = [.. all.Where(folder =>
            {
                for (string? above = Path.GetDirectoryName(folder); above is not null; above = Path.GetDirectoryName(above))
                    if (all.Contains(above)) return false;
                return true;
            })];
            (int What, string Root)[] places = _ix.Look(asked);
            foreach (IGrouping<string, int> some in Enumerable.Range(0, asked.Length).GroupBy(i => places[i].Root))
            {
                bool trusted = some.Key.Length > 0 && Volumes.FolderTimesTrusted(some.Key);
                var seeds = new List<(int, string, bool)>();
                foreach (int i in some)
                    if (_ix.Find(asked[i]) is { } found && (found.Flags & (F.Folder | F.NoEnter)) == F.Folder) seeds.Add((found.Id, asked[i], !trusted));
                if (seeds.Count > 0) Scan(seeds, trusted ? ScanMode.CatchUp : ScanMode.Full, 1, false, null, ct);
            }
            NotifyIndexChanged();
        }, false);
    }

    /// <summary>Reads the names in one folder again, and goes into the folders in it that are new.</summary>
    private void QueueFolder(string folder)
    {
        _jobs?.Add(ct =>
        {
            if (_ix.Find(folder) is not { } found || (found.Flags & (F.Folder | F.NoEnter)) != F.Folder) return;
            Scan([(found.Id, folder, true)], ScanMode.Shallow, 1, false, null, ct);
            NotifyIndexChanged();
        }, false);
    }

    // Runs on the work thread whenever it has nothing left to do.
    private void OnQueueDrained()
    {
        if (_cts.IsCancellationRequested) return;
        if (_state != EngineState.Ready)
        {
            _ix.Do(new CoreIndex.Changes().TrimExcess());
            SaveIndex(true);
            SetState(EngineState.Ready);
            ContentNotifyChanged();
        }
    }

    // ---- saving ----

    public void SaveNow()
    {
        SaveIndex(false);
        _usage.Save();
    }

    private readonly object _saveGate = new();

    private void SaveIndex(bool mayCompact)
    {
        lock (_saveGate)
        {
            try
            {
                if (mayCompact)
                {
                    // Holes from removed entries are pressed out when they are worth it. Only here, on the work
                    // thread with no scan running, because every entry gets a new number.
                    CoreIndex.Facts facts = _ix.Now();
                    if (facts.Count - facts.Live > Math.Max(1000, facts.Live / 10) && _ix.Do(new CoreIndex.Changes().Compact())[0] != 0)
                        NotifyIndexChanged();
                }
                long version = _ix.Now().Version;
                if (version == _savedVersion) return;
                _ix.Save(_indexPath, []);
                _savedVersion = version;
                _lastSaved = DateTime.UtcNow;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or EngineException)
            {
                // Disk full or folder gone: the index stays in memory and the next save tries again.
            }
        }
    }

    private void ScheduleSave()
    {
        if (Interlocked.Exchange(ref _saveScheduled, 1) != 0) return;
        var timer = new Timer(_ =>
        {
            Volatile.Write(ref _saveScheduled, 0);
            DisposeTimer(ref _saveTimer);
            _jobs?.Add(_ => SaveIndex(true), false);
        }, null, _options.SaveInterval, Timeout.InfiniteTimeSpan);
        Interlocked.Exchange(ref _saveTimer, timer)?.Dispose();
    }

    // ---- events ----

    private void SetState(EngineState state)
    {
        if (_state == state) return;
        _state = state;
        RaiseStatus();
    }

    private void RaiseStatus()
    {
        Action<EngineStatus>? handler = StatusChanged;
        if (handler is null) return;
        try { handler(Status); }
        catch (Exception e) when (e is not OutOfMemoryException) { /* a listener's mistake is not the engine's */ }
    }

    private void StartProgress()
    {
        var timer = new Timer(_ =>
        {
            RaiseStatus();
            if (VersionNow() is long version && version != Volatile.Read(ref _notifiedVersion)) NotifyIndexChanged();
        }, null, 100, 100);
        Interlocked.Exchange(ref _progressTimer, timer)?.Dispose();
    }

    private void StopProgress() => DisposeTimer(ref _progressTimer);

    /// <summary>The number that goes up with every change to the index. Null when the engine was just closed: a timer may still come by.</summary>
    private long? VersionNow()
    {
        try { return _ix.Now().Version; }
        catch (ObjectDisposedException) { return null; }
    }

    // Many small changes become one event, a quarter of a second later.
    private void NotifyIndexChanged()
    {
        if (Interlocked.Exchange(ref _changedScheduled, 1) != 0) return;
        var timer = new Timer(_ =>
        {
            Volatile.Write(ref _changedScheduled, 0);
            DisposeTimer(ref _changedTimer);
            if (VersionNow() is not long version || Interlocked.Exchange(ref _notifiedVersion, version) == version) return;
            if (version != _savedVersion) ScheduleSave();
            ContentNotifyChanged();
            try { IndexChanged?.Invoke(); }
            catch (Exception e) when (e is not OutOfMemoryException) { }
        }, null, 250, Timeout.Infinite);
        Interlocked.Exchange(ref _changedTimer, timer)?.Dispose();
    }

    public EngineStatus Status
    {
        get
        {
            ScanCount? scan = _activeScan;
            ChangeFeed? feed = _feed;
            var roots = new List<RootStatus>();
            var warnings = new List<string>();
            int files = 0, folders = 0;
            long unreadable = 0, cloud = 0;
            try
            {
                (int live, folders, CoreIndex.Root[] all) = _ix.Roots();
                files = live - folders;
                foreach (CoreIndex.Root root in all)
                {
                    _rootInfo.TryGetValue(root.Path, out RootInfo? info);
                    bool offline = (root.Flags & F.Offline) != 0;
                    roots.Add(new RootStatus(root.Path, offline, feed?.IsWatching(root.Path) == true, feed?.IsPeriodic(root.Path) == true, info?.LastScanUtc));
                    if (offline) warnings.Add($"{root.Path} is not connected. Its files stay in the list.");
                }
            }
            catch (ObjectDisposedException)
            {
                // Closed: nothing is in it any more.
            }
            // What the last scan of each root met. A scan that runs says it when it is through.
            foreach (RootInfo info in _rootInfo.Values)
            {
                unreadable += info.Unreadable;
                cloud += info.CloudFolders;
            }
            int limit = _watchLimit;
            string? fix = null;
            if (limit > 0)
            {
                fix = "sudo sysctl fs.inotify.max_user_watches=" + Math.Max(524288, limit * 4);
                warnings.Add($"The system only lets this user watch {limit} folders for changes. The rest is looked at every few minutes. To lift the limit: {fix}");
            }
            if (unreadable > 0) warnings.Add($"{unreadable} folders could not be read (no rights).");
            if (cloud > 0) warnings.Add($"{cloud} online-only folders are listed but were not opened.");
            return new EngineStatus
            {
                State = _state,
                Files = files,
                Folders = folders,
                ScannedEntries = scan is null ? 0 : Volatile.Read(ref scan.Entries),
                CurrentFolder = scan?.Root,
                UnreadableFolders = (int)Math.Min(unreadable, int.MaxValue),
                CloudFoldersNotEntered = (int)Math.Min(cloud, int.MaxValue),
                LoadedFromDisk = _loadedFromDisk,
                LastSavedUtc = _lastSaved,
                Roots = roots,
                WatchLimit = limit,
                WatchLimitFix = fix,
                Warnings = warnings,
            };
        }
    }

    // ---- searching ----

    public SearchResults Search(string text, SearchOptions? options = null, CancellationToken ct = default) =>
        Search(new SearchQuery { Text = text ?? "" }, options, ct);

    public SearchResults Search(SearchQuery query, SearchOptions? options = null, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        query ??= new SearchQuery();
        options ??= new SearchOptions();
        Volatile.Write(ref _lastSearchTick, Environment.TickCount64);
        ParsedQuery parsed = QueryParser.Parse(query);
        var env = new SearchEnvironment
        {
            Threads = _options.SearchThreads > 0 ? _options.SearchThreads : Math.Clamp(Environment.ProcessorCount, 1, 8),
            Usage = _learn ? _usage : null,
            Content = ContentSearchHook(),
            Refresh = RefreshEntry,
        };
        return Searcher.Run(_ix, parsed, options, env, ct);
    }

    public Task<SearchResults?> SearchLatestAsync(SearchQuery query, SearchOptions? options = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var mine = new CancellationTokenSource();
        CancellationTokenSource? before = Interlocked.Exchange(ref _latestSearch, mine);
        before?.Cancel();
        return Task.Run(() =>
        {
            try
            {
                SearchResults results = Search(query, options, mine.Token);
                return ReferenceEquals(Volatile.Read(ref _latestSearch), mine) ? results : null;
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch (ObjectDisposedException)
            {
                return null;
            }
        });
    }

    /// <summary>
    /// Reads size, time and attributes of one entry from the disk now. Null when the entry is not in the index, or
    /// when the disk says it is gone: then it leaves the index. When the disk gives no clear answer (its root is
    /// away: a stick pulled out, a computer on the network that is off), the entry stays as it is and comes back as
    /// the index has it, and the root is marked as not connected.
    /// </summary>
    public SearchRow? RefreshEntry(string path)
    {
        if (string.IsNullOrEmpty(path) || _disposed) return null;
        CoreIndex.Seen? now = DiskNow.Probe(path);
        // Nothing came back. Gone, or only out of reach? Asked here, before the index is held.
        bool gone = false, rootAway = false;
        if (now is null)
        {
            if (_ix.Find(path) is not { } found) return null;
            string? rootPath = found.RootPath.Length == 0 ? null : found.RootPath;
            gone = DiskNow.ReallyGone(path, rootPath, found.IsFolder);
            rootAway = !gone && rootPath is not null && !DiskNow.Answers(rootPath);
        }
        (SearchRow? row, bool changed) = _ix.Refresh(path, now, gone, rootAway);
        if (changed) NotifyIndexChanged();
        return row;
    }

    /// <summary>
    /// Whether this folder was really read into the index, so that what the index says is in it can be taken for
    /// all of it. False for a folder that is no entry, and for one that is an entry but that the scan did not look
    /// into: behind a link or a junction, where another disk begins, only in a cloud, left out by the user, or not
    /// reached yet. Costs one look into the index, no disk.
    /// </summary>
    public bool HasFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || _disposed) return false;
        string full;
        try { full = NormalizeFolder(path); }
        catch (Exception e) when (e is ArgumentException or IOException or NotSupportedException or System.Security.SecurityException) { return false; }
        return _ix.Find(full) is { } found && (found.Flags & (F.Folder | F.Listed | F.NoEnter | F.Deleted)) == (F.Folder | F.Listed);
    }

    // ---- learning from what is opened ----

    public bool LearnFromOpened
    {
        get => _learn;
        set => _learn = value;
    }

    public void RecordOpened(string path, string? query = null)
    {
        if (!_learn || string.IsNullOrWhiteSpace(path) || _disposed) return;
        _usage.Record(path, query, DateTime.UtcNow);
        ScheduleUsageSave();
    }

    public IReadOnlyList<SearchRow> RecentlyOpened(int count)
    {
        var rows = new List<SearchRow>();
        if (count <= 0 || _disposed) return rows;
        List<string> paths = _usage.Recent(count * 2 + 8);
        if (paths.Count == 0) return rows;
        // Only what is still in the index.
        rows.AddRange(_ix.Paths(paths).Where(row => !row.IsGone).Take(count));
        return rows;
    }

    public void ForgetOpened()
    {
        _usage.Clear();
        _usage.Save();
    }

    private void ScheduleUsageSave()
    {
        if (_usageTimer is not null) return;
        var timer = new Timer(_ =>
        {
            DisposeTimer(ref _usageTimer);
            _usage.Save();
        }, null, 2000, Timeout.Infinite);
        if (Interlocked.CompareExchange(ref _usageTimer, timer, null) is not null) timer.Dispose();
    }

    // ---- roots and excludes ----

    public IReadOnlyList<string> Roots
    {
        get { lock (_gate) return [.. _settings.Roots]; }
    }

    public IReadOnlyList<string> Excludes
    {
        get { lock (_gate) return [.. _settings.Excludes]; }
    }

    internal static string NormalizeFolder(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        string full = Path.GetFullPath(folder);
        string? root = Path.GetPathRoot(full);
        if (root is not null && full.Length > root.Length) full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return full;
    }

    public bool AddRoot(string folder)
    {
        string path = NormalizeFolder(folder);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_settings.Roots.Contains(path, PathComparer)) return false;
        }
        // Already below another root and being indexed there: nothing to add.
        if (_ix.Find(path) is { } inside && (inside.Flags & (F.Folder | F.NoEnter | F.Root)) == F.Folder) return false;
        lock (_gate)
        {
            if (_settings.Roots.Contains(path, PathComparer)) return false;
            _settings.Roots.Add(path);
            _settings.Save();
        }
        _jobs?.Add(_ =>
        {
            // It may be there as an unopened folder of another root (excluded, another disk): the root replaces it.
            var changes = new CoreIndex.Changes();
            if (_ix.Find(path) is { } there && (there.Flags & F.Root) == 0) changes.Remove(there.Id);
            _ix.Do(changes.AddRoot(path));
            QueueScan(path, false, false);
        });
        return true;
    }

    public bool RemoveRoot(string folder)
    {
        string path = NormalizeFolder(folder);
        lock (_gate)
        {
            int at = _settings.Roots.FindIndex(r => PathComparer.Equals(r, path));
            if (at < 0) return false;
            _settings.Roots.RemoveAt(at);
            _settings.Save();
        }
        _feed?.Stop(path);
        _rootInfo.TryRemove(path, out _);
        void Remove(CancellationToken _)
        {
            if (_ix.Find(path) is { } found && (found.Flags & F.Root) != 0) _ix.Do(new CoreIndex.Changes().Remove(found.Id));
            NotifyIndexChanged();
        }
        WorkQueue? jobs = _jobs;
        if (jobs is not null) jobs.Add(Remove);
        return true;
    }

    public void SetExcludes(IEnumerable<string> patterns)
    {
        ArgumentNullException.ThrowIfNull(patterns);
        List<string> roots;
        lock (_gate)
        {
            _settings.Excludes.Clear();
            foreach (string pattern in patterns)
                if (!string.IsNullOrWhiteSpace(pattern) && !_settings.Excludes.Contains(pattern.Trim())) _settings.Excludes.Add(pattern.Trim());
            _settings.Save();
            roots = [.. _settings.Roots];
        }
        // Every folder is looked at again: newly excluded ones are emptied, freed ones are read.
        foreach (string root in roots) QueueScan(root, true, false);
    }

    public void Rescan(bool full = false)
    {
        List<string> roots;
        lock (_gate) roots = [.. _settings.Roots];
        foreach (string root in roots) QueueScan(root, full, false);
    }

    /// <summary>One thread that does the slow work in order: loading, scans, saves. Nothing else changes ids.</summary>
    private sealed class WorkQueue
    {
        private readonly BlockingCollection<(Action<CancellationToken> Job, bool Foreground)> _queue = new();
        private readonly Thread _thread;
        private readonly CancellationToken _ct;
        private readonly Action _drained;
        private int _pending, _foreground;

        public WorkQueue(CancellationToken ct, Action drained)
        {
            _ct = ct;
            _drained = drained;
            _thread = new Thread(Run) { IsBackground = true, Name = "OddExplorer work" };
            _thread.Start();
        }

        public int Pending => Volatile.Read(ref _pending);

        /// <summary>Foreground jobs are what the engine's state waits for; background ones tidy up afterwards.</summary>
        public void Add(Action<CancellationToken> job, bool foreground = true)
        {
            Interlocked.Increment(ref _pending);
            if (foreground) Interlocked.Increment(ref _foreground);
            try
            {
                _queue.Add((job, foreground));
            }
            catch (InvalidOperationException)
            {
                // stopped meanwhile
                Interlocked.Decrement(ref _pending);
                if (foreground) Interlocked.Decrement(ref _foreground);
            }
        }

        private void Run()
        {
            try
            {
                foreach ((Action<CancellationToken> job, bool foreground) in _queue.GetConsumingEnumerable())
                {
                    try
                    {
                        try
                        {
                            if (!_ct.IsCancellationRequested) job(_ct);
                        }
                        finally
                        {
                            if (foreground) Interlocked.Decrement(ref _foreground);
                        }
                        // Still counted as pending while the "nothing left" work runs, so waiting for idle waits for it.
                        if (Volatile.Read(ref _foreground) == 0 && !_ct.IsCancellationRequested) _drained();
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or EngineException)
                    {
                        // A job that fails is dropped; the next scan or save makes up for it.
                    }
                    finally
                    {
                        Interlocked.Decrement(ref _pending);
                    }
                }
            }
            catch (ObjectDisposedException) { }
        }

        public void Stop()
        {
            _queue.CompleteAdding();
            if (Thread.CurrentThread != _thread) _thread.Join(TimeSpan.FromSeconds(30));
        }
    }

    /// <summary>What the user chose, in a small file of its own so it survives an index that is thrown away.</summary>
    private sealed class Settings
    {
        public List<string> Roots = [];
        public List<string> Excludes = [.. EngineDefaults.Excludes];
        public List<string> ContentFolders = [];
        public bool ContentEnabled;
        private string _file = "";

        public static Settings Load(string file)
        {
            var settings = new Settings { _file = file };
            try
            {
                if (!File.Exists(file)) return settings;
                using JsonDocument document = JsonDocument.Parse(SafeFile.Read(file));
                JsonElement root = document.RootElement;
                settings.Roots = Strings(root, "roots") ?? settings.Roots;
                settings.Excludes = Strings(root, "excludes") ?? settings.Excludes;
                settings.ContentFolders = Strings(root, "contentFolders") ?? settings.ContentFolders;
                settings.ContentEnabled = root.TryGetProperty("contentEnabled", out JsonElement on) && on.ValueKind == JsonValueKind.True;
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                // Damaged settings: start with the defaults rather than not start.
                return new Settings { _file = file };
            }
            return settings;
        }

        private static List<string>? Strings(JsonElement root, string name)
        {
            if (!root.TryGetProperty(name, out JsonElement array) || array.ValueKind != JsonValueKind.Array) return null;
            var list = new List<string>();
            foreach (JsonElement item in array.EnumerateArray())
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } text) list.Add(text);
            return list;
        }

        public void Save()
        {
            try
            {
                using var stream = new MemoryStream();
                using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
                {
                    json.WriteStartObject();
                    Write(json, "roots", Roots);
                    Write(json, "excludes", Excludes);
                    Write(json, "contentFolders", ContentFolders);
                    json.WriteBoolean("contentEnabled", ContentEnabled);
                    json.WriteEndObject();
                }
                SafeFile.WriteAtomic(_file, stream.ToArray());
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        private static void Write(Utf8JsonWriter json, string name, List<string> values)
        {
            json.WriteStartArray(name);
            foreach (string value in values) json.WriteStringValue(value);
            json.WriteEndArray();
        }
    }
}
