using System.Collections.Concurrent;
using System.Text.Json;

namespace OddExplorer.Engine;

/// <summary>
/// The engine the app hosts: one long-lived object per data folder. It owns the index of names, keeps it current,
/// answers searches and saves itself. See docs-internal/ENGINE-API.md.
/// </summary>
public sealed partial class SearchEngine : IDisposable
{
    private readonly NameIndex _ix;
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
    private volatile Scanner? _activeScanner;
    private volatile bool _loadedFromDisk;
    private long _savedVersion = -1, _notifiedVersion = -1;
    private DateTime? _lastSaved;
    private int _watchLimit;
    private readonly ConcurrentDictionary<string, RootInfo> _rootInfo;
    private readonly HashSet<string> _queuedScans;
    private readonly Dictionary<string, string> _meta = new(StringComparer.Ordinal);

    private Timer? _progressTimer, _changedTimer, _saveTimer, _fallbackTimer, _usageTimer;
    private int _changedScheduled, _saveScheduled;
    private CancellationTokenSource? _latestSearch;
    private long _lastSearchTick;
    private volatile bool _learn;

    private sealed class RootInfo
    {
        public int Unreadable, CloudFolders;
        public DateTime? LastScanUtc;
    }

    public event Action<EngineStatus>? StatusChanged;
    public event Action? IndexChanged;

    private SearchEngine(string dataFolder, EngineOptions options)
    {
        DataFolder = dataFolder;
        _options = options;
        bool caseSensitive = options.CaseSensitiveNames ?? NameIndex.DefaultCaseSensitive;
        _ix = new NameIndex(caseSensitive);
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

    internal NameIndex Index => _ix;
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
    }

    private static void DisposeTimer(ref Timer? timer) => Interlocked.Exchange(ref timer, null)?.Dispose();

    private void LoadJob(CancellationToken ct)
    {
        _loadedFromDisk = IndexFile.TryLoad(_ix, _indexPath, out Dictionary<string, string> meta);
        lock (_meta)
        {
            _meta.Clear();
            foreach ((string key, string value) in meta) _meta[key] = value;
        }
        List<string> roots;
        lock (_gate) roots = [.. _settings.Roots];
        _ix.Lock.EnterWriteLock();
        try
        {
            // The settings say which roots there are; the saved index may be from before a change.
            foreach (string path in _ix.RootPaths.ToList())
                if (!roots.Contains(path, PathComparer)) _ix.Remove(_ix.RootIdOf(path));
            foreach (string path in roots) _ix.AddRoot(path);
            _savedVersion = _loadedFromDisk ? _ix.Version : -1;
        }
        finally
        {
            _ix.Lock.ExitWriteLock();
        }
        _usage.Load();
        if (_options.Watch)
        {
            var feed = new ChangeFeed(_ix, new Scanner(_ix, CurrentExcludes()), _options.WatcherBufferBytes, _options.BatchMilliseconds)
            {
                Missed = root => QueueScan(root, false, false),
                NewFolder = QueueSubtree,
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

    private StringComparer PathComparer => _ix.CaseSensitive ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    private ExcludeList CurrentExcludes()
    {
        lock (_gate) return new ExcludeList(_settings.Excludes, _ix.CaseSensitive);
    }

    private void StartWatching(string root)
    {
        ChangeFeed? feed = _feed;
        if (feed is null) return;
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
        int id;
        bool listed;
        _ix.Lock.EnterReadLock();
        try
        {
            id = _ix.RootIdOf(root);
            if (id < 0) return;
            listed = (_ix.Flags[id] & F.Listed) != 0;
        }
        finally
        {
            _ix.Lock.ExitReadLock();
        }
        // Watch first, then scan: what changes during the scan is then not missed.
        StartWatching(root);
        bool first = !listed;
        if (!background)
        {
            SetState(first ? EngineState.Scanning : EngineState.CatchingUp);
            StartProgress();
        }
        var scanner = new Scanner(_ix, CurrentExcludes());
        try
        {
            if (!background) _activeScanner = scanner;
            int threads = _options.ScanThreads > 0 ? _options.ScanThreads : Math.Clamp(Environment.ProcessorCount, 1, 8);
            ScanMode mode = full ? ScanMode.Full : ScanMode.CatchUp;
            scanner.ScanRoot(id, root, mode, background ? 1 : threads, background ? ThreadPriority.BelowNormal : ThreadPriority.Normal, ct);
        }
        finally
        {
            if (!background)
            {
                _activeScanner = null;
                StopProgress();
            }
        }
        if (ct.IsCancellationRequested) return;
        RootInfo info = _rootInfo.GetOrAdd(root, _ => new RootInfo());
        info.Unreadable = scanner.Unreadable;
        info.CloudFolders = scanner.CloudFoldersNotEntered;
        info.LastScanUtc = DateTime.UtcNow;
        // After a catch-up the names are right but sizes of files in unchanged folders may be old: reread
        // everything once, slowly, without getting in the way.
        if (!background && !full && !first && _options.BackgroundRefresh) QueueScan(root, true, true);
        NotifyIndexChanged();
    }

    private void QueueSubtree(string folder)
    {
        _jobs?.Add(ct =>
        {
            int id;
            _ix.Lock.EnterReadLock();
            try
            {
                id = _ix.FindPath(folder);
                if (id < 0 || (_ix.Flags[id] & (F.Folder | F.NoEnter | F.Listed)) != F.Folder) return;
            }
            finally
            {
                _ix.Lock.ExitReadLock();
            }
            new Scanner(_ix, CurrentExcludes()).Scan([(id, folder, true)], ScanMode.Full, 1, ThreadPriority.Normal, ct);
            NotifyIndexChanged();
        }, false);
    }

    // Runs on the work thread whenever it has nothing left to do.
    private void OnQueueDrained()
    {
        if (_cts.IsCancellationRequested) return;
        if (_state != EngineState.Ready)
        {
            _ix.Lock.EnterWriteLock();
            try { _ix.TrimExcess(); }
            finally { _ix.Lock.ExitWriteLock(); }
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
                    bool compacted = false;
                    _ix.Lock.EnterWriteLock();
                    try
                    {
                        // Holes from removed entries are squeezed out when they are worth it. Only here, on the
                        // work thread with no scan running, because every id changes.
                        if (_ix.Dead > Math.Max(1000, _ix.Live / 10)) compacted = _ix.Compact();
                    }
                    finally
                    {
                        _ix.Lock.ExitWriteLock();
                    }
                    if (compacted) NotifyIndexChanged();
                }
                long version = Volatile.Read(ref _ix.Version);
                if (version == _savedVersion) return;
                Dictionary<string, string> meta;
                lock (_meta) meta = new Dictionary<string, string>(_meta);
                IndexFile.Save(_ix, _indexPath, meta);
                _savedVersion = version;
                _lastSaved = DateTime.UtcNow;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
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
            if (Volatile.Read(ref _ix.Version) != Volatile.Read(ref _notifiedVersion)) NotifyIndexChanged();
        }, null, 100, 100);
        Interlocked.Exchange(ref _progressTimer, timer)?.Dispose();
    }

    private void StopProgress() => DisposeTimer(ref _progressTimer);

    // Many small changes become one event, a quarter of a second later.
    private void NotifyIndexChanged()
    {
        if (Interlocked.Exchange(ref _changedScheduled, 1) != 0) return;
        var timer = new Timer(_ =>
        {
            Volatile.Write(ref _changedScheduled, 0);
            DisposeTimer(ref _changedTimer);
            long version = Volatile.Read(ref _ix.Version);
            if (Interlocked.Exchange(ref _notifiedVersion, version) == version) return;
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
            Scanner? scanner = _activeScanner;
            ChangeFeed? feed = _feed;
            var roots = new List<RootStatus>();
            var warnings = new List<string>();
            int files, folders;
            int unreadable = scanner?.Unreadable ?? 0, cloud = scanner?.CloudFoldersNotEntered ?? 0;
            _ix.Lock.EnterReadLock();
            try
            {
                folders = _ix.FolderCount;
                files = _ix.Live - folders;
                for (int r = 0; r < _ix.Roots.Count; r++)
                {
                    string path = _ix.RootPaths[r];
                    _rootInfo.TryGetValue(path, out RootInfo? info);
                    bool offline = (_ix.Flags[_ix.Roots[r]] & F.Offline) != 0;
                    roots.Add(new RootStatus(path, offline, feed?.IsWatching(path) == true, feed?.IsPeriodic(path) == true, info?.LastScanUtc));
                    if (offline) warnings.Add($"{path} is not connected. Its files stay in the list.");
                }
            }
            finally
            {
                _ix.Lock.ExitReadLock();
            }
            foreach (RootInfo info in _rootInfo.Values)
            {
                if (scanner is null) { unreadable += info.Unreadable; cloud += info.CloudFolders; }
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
                ScannedEntries = scanner is null ? 0 : Interlocked.Read(ref scanner.Entries),
                CurrentFolder = scanner?.CurrentFolder,
                UnreadableFolders = unreadable,
                CloudFoldersNotEntered = cloud,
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
            Usage = _learn ? text => _usage.Boosts(_ix, text, DateTime.UtcNow) : null,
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
        var now = Scanner.Probe(path);
        // Nothing came back. Gone, or only out of reach? Asked here, before the index is held.
        bool gone = false, rootAway = false;
        if (now is null)
        {
            string? rootPath;
            bool wasFolder;
            _ix.Lock.EnterReadLock();
            try
            {
                int id = _ix.FindPath(path);
                if (id < 0) return null;
                rootPath = _ix.RootPathOf(_ix.RootOfEntry(id));
                wasFolder = _ix.IsFolder(id);
            }
            finally
            {
                _ix.Lock.ExitReadLock();
            }
            gone = Scanner.ReallyGone(path, rootPath, wasFolder);
            rootAway = !gone && rootPath is not null && !Scanner.Answers(rootPath);
        }
        bool changed = false;
        SearchRow? row = null;
        _ix.Lock.EnterWriteLock();
        try
        {
            int id = _ix.FindPath(path);
            if (id < 0) return null;
            long before = _ix.Version;
            bool root = (_ix.Flags[id] & F.Root) != 0;
            int rootId = _ix.RootOfEntry(id);
            if (now is null)
            {
                if (gone && !root) _ix.Remove(id);
                else
                {
                    // Kept as it is, and everything below it too. The next scan of the root says more.
                    if (rootAway) _ix.SetFlag(rootId, F.Offline, true);
                    row = RowBuilder.Make(_ix, id);
                }
            }
            else
            {
                var info = now.Value;
                if (_ix.IsFolder(id) == ((info.Flags & F.Folder) != 0))
                    _ix.SetInfo(id, info.Size, _ix.IsFolder(id) ? _ix.Mtime[id] : info.Mtime, info.Flags);
                // It answered, so its root is there again.
                _ix.SetFlag(rootId, F.Offline, false);
                row = RowBuilder.Make(_ix, id);
            }
            changed = _ix.Version != before;
        }
        finally
        {
            _ix.Lock.ExitWriteLock();
        }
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
        _ix.Lock.EnterReadLock();
        try
        {
            int id = _ix.FindPath(full);
            return id >= 0 && (_ix.Flags[id] & (F.Folder | F.Listed | F.NoEnter | F.Deleted)) == (F.Folder | F.Listed);
        }
        finally
        {
            _ix.Lock.ExitReadLock();
        }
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
        if (count <= 0) return rows;
        List<string> paths = _usage.Recent(count * 2 + 8);
        _ix.Lock.EnterReadLock();
        try
        {
            foreach (string path in paths)
            {
                int id = _ix.FindPath(path);
                if (id < 0) continue;
                rows.Add(RowBuilder.Make(_ix, id));
                if (rows.Count == count) break;
            }
        }
        finally
        {
            _ix.Lock.ExitReadLock();
        }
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
        _ix.Lock.EnterReadLock();
        try
        {
            // Already below another root and being indexed there: nothing to add.
            int inside = _ix.FindPath(path);
            if (inside >= 0 && (_ix.Flags[inside] & (F.Folder | F.NoEnter | F.Root)) == F.Folder) return false;
        }
        finally
        {
            _ix.Lock.ExitReadLock();
        }
        lock (_gate)
        {
            if (_settings.Roots.Contains(path, PathComparer)) return false;
            _settings.Roots.Add(path);
            _settings.Save();
        }
        _jobs?.Add(_ =>
        {
            _ix.Lock.EnterWriteLock();
            try
            {
                // It may be there as an unopened folder of another root (excluded, another disk): the root replaces it.
                int inside = _ix.FindPath(path);
                if (inside >= 0 && (_ix.Flags[inside] & F.Root) == 0) _ix.Remove(inside);
                _ix.AddRoot(path);
            }
            finally
            {
                _ix.Lock.ExitWriteLock();
            }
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
            _ix.Lock.EnterWriteLock();
            try
            {
                int id = _ix.RootIdOf(path);
                if (id >= 0) _ix.Remove(id);
            }
            finally
            {
                _ix.Lock.ExitWriteLock();
            }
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
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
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
                using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(file));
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
