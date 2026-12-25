using System.Collections.Concurrent;

namespace OddExplorer.Engine;

/// <summary>
/// Keeps the index current while the engine runs. One FileSystemWatcher per root reports paths; they are collected
/// for a moment (about 200 ms) and then each touched path is compared with the disk and the index is made to
/// agree. So the kind of event hardly matters, only that something happened to a path: that survives events that
/// come late, twice or in an odd order. Nothing runs while nothing changes.
/// When the system says events were lost, the root is handed back to the engine for a catch-up scan.
/// </summary>
internal sealed class ChangeFeed : IDisposable
{
    // Named: the event was about a name (made, removed, renamed), not only about what is in the file.
    private readonly record struct Change(string Path, string? OldPath, bool Named);

    private sealed class Watch
    {
        public required string Root;
        public FileSystemWatcher? Watcher;
        public bool PeriodicRescan;
        public long LastFailure = long.MinValue / 2;
    }

    private const int TooMany = 200_000;

    private readonly CoreIndex _ix;
    private readonly bool _caseSensitive;
    private readonly Func<IReadOnlyCollection<string>> _excluded;
    private HashSet<string>? _mounts;
    private readonly int _bufferBytes, _batchMilliseconds;
    private readonly ConcurrentQueue<Change> _queue = new();
    private readonly Dictionary<string, Watch> _watches;
    private readonly Timer _timer;
    private readonly object _applyGate = new();
    private int _scheduled;
    // What was reported while folders were being read, to be looked at once more afterwards (see ReadingBegins).
    private readonly HashSet<Change> _again = [];
    private bool _tooManyAgain;
    private int _reading;
    private long _readings;
    private volatile bool _disposed;

    /// <summary>Events were lost for this root: scan it again.</summary>
    public Action<string>? Missed;
    /// <summary>A new folder appeared: read what is in it.</summary>
    public Action<string>? NewFolder;
    /// <summary>These folders are known, but something may have changed in them unreported: catch up with them.</summary>
    public Action<IReadOnlyCollection<string>>? CatchUpWith;
    /// <summary>Something in this folder changed, and only a look at all of its names tells what: read it again.</summary>
    public Action<string>? LookAgainIn;
    /// <summary>The index changed.</summary>
    public Action? Changed;
    /// <summary>Linux ran out of inotify watches: the number is the limit.</summary>
    public Action<int>? WatchLimitHit;
    /// <summary>A root cannot be watched for now: it has to be looked at every few minutes instead.</summary>
    public Action? NeedsPeriodic;

    /// <param name="excluded">The folders the user leaves out, as they are right now.</param>
    public ChangeFeed(CoreIndex ix, bool caseSensitive, Func<IReadOnlyCollection<string>> excluded, int bufferBytes, int batchMilliseconds)
    {
        _ix = ix;
        _caseSensitive = caseSensitive;
        _excluded = excluded;
        _bufferBytes = Math.Max(4096, bufferBytes);
        _batchMilliseconds = Math.Max(1, batchMilliseconds);
        _watches = new Dictionary<string, Watch>(caseSensitive ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        _timer = new Timer(_ => Apply(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public bool HasPending => !_queue.IsEmpty || Volatile.Read(ref _scheduled) != 0;

    public bool IsWatching(string root)
    {
        lock (_watches) return _watches.TryGetValue(root, out Watch? w) && w.Watcher is not null;
    }

    public bool IsPeriodic(string root)
    {
        lock (_watches) return _watches.TryGetValue(root, out Watch? w) && (w.PeriodicRescan || w.Watcher is null);
    }

    /// <summary>Starts watching a root. False when the system would not (the root is not there, no watches left).</summary>
    public bool Start(string root)
    {
        if (_disposed) return false;
        Watch watch;
        lock (_watches)
        {
            if (_watches.TryGetValue(root, out Watch? existing))
            {
                if (existing.Watcher is not null) return true;
                watch = existing;
            }
            else _watches[root] = watch = new Watch { Root = root };
        }
        FileSystemWatcher? watcher = null;
        try
        {
            watcher = new FileSystemWatcher(root)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.Attributes,
                InternalBufferSize = _bufferBytes,
            };
            watcher.Created += (_, e) => Enqueue(new Change(e.FullPath, null, true));
            watcher.Changed += (_, e) => Enqueue(new Change(e.FullPath, null, false));
            watcher.Deleted += (_, e) => Enqueue(new Change(e.FullPath, null, true));
            watcher.Renamed += (_, e) => Enqueue(new Change(e.FullPath, e.OldFullPath, true));
            watcher.Error += (_, e) => OnError(watch, e.GetException());
            watcher.EnableRaisingEvents = true;
            // On Linux that took as long as looking into every folder. Meanwhile the root may have been taken out
            // or everything closed: then nobody would ever end this one.
            bool wanted;
            lock (_watches)
            {
                wanted = !_disposed && _watches.TryGetValue(root, out Watch? now) && ReferenceEquals(now, watch);
                if (wanted) watch.Watcher = watcher;
            }
            if (!wanted) watcher.Dispose();
            return true;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException or System.ComponentModel.Win32Exception)
        {
            watcher?.Dispose();
            lock (_watches) watch.Watcher = null;
            if (IsWatchLimit(e)) NoteWatchLimit(watch);
            return false;
        }
    }

    public void Stop(string root)
    {
        Watch? watch;
        lock (_watches)
        {
            if (!_watches.Remove(root, out watch)) return;
        }
        watch.Watcher?.Dispose();
    }

    public IReadOnlyList<string> RootsNeedingPeriodicRescan()
    {
        lock (_watches) return _watches.Values.Where(w => w.PeriodicRescan || w.Watcher is null).Select(w => w.Root).ToList();
    }

    private void OnError(Watch watch, Exception? error)
    {
        if (_disposed) return;
        if (error is InternalBufferOverflowException)
        {
            Missed?.Invoke(watch.Root); // events were lost: the scan finds what they were about
            return;
        }
        // Linux and macOS report every single folder they could not watch and go on with the rest. A folder
        // without rights cannot be listed by the scan either: nothing is missed there, and nothing is to be done.
        if (!OperatingSystem.IsWindows() && error is UnauthorizedAccessException && Directory.Exists(watch.Root)) return;
        if (IsWatchLimit(error))
        {
            NoteWatchLimit(watch);
            return;
        }
        // Anything else: the watcher may be dead (root unplugged, rights changed). Drop it; the engine's scan of
        // the root starts a new one. If that fails again within a minute, stop trying at once and leave the root
        // to the look every few minutes, so a watcher that cannot live never becomes a loop of scans.
        FileSystemWatcher? dead;
        bool again;
        lock (_watches)
        {
            dead = watch.Watcher;
            watch.Watcher = null;
            long now = Environment.TickCount64;
            again = now - watch.LastFailure < 60_000;
            watch.LastFailure = now;
        }
        try { dead?.Dispose(); } catch (Exception e) when (e is IOException or InvalidOperationException) { }
        if (again) NeedsPeriodic?.Invoke();
        else Missed?.Invoke(watch.Root);
    }

    // The runtime's message names inotify; the error number (no space left, too many open files) says the same.
    private static bool IsWatchLimit(Exception? error) =>
        OperatingSystem.IsLinux() && error is IOException io &&
        (io.Message.Contains("inotify", StringComparison.OrdinalIgnoreCase) || io.HResult is 28 or 24);

    // Linux gives every watched folder one inotify watch out of a per-user budget. When it is used up the folders
    // that got none are silent, so that root is also scanned every few minutes. Every folder beyond the limit
    // reports it again: the first report is enough.
    private void NoteWatchLimit(Watch watch)
    {
        lock (_watches)
        {
            if (watch.PeriodicRescan) return;
            watch.PeriodicRescan = true;
        }
        int limit = 0;
        try
        {
            int.TryParse(File.ReadAllText("/proc/sys/fs/inotify/max_user_watches").Trim(), out limit);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        WatchLimitHit?.Invoke(Math.Max(limit, 1));
    }

    /// <summary>For tests: pretend the system reported lost events.</summary>
    internal void SimulateOverflow(string root)
    {
        Watch? watch;
        lock (_watches) _watches.TryGetValue(root, out watch);
        if (watch is not null) OnError(watch, new InternalBufferOverflowException());
    }

    /// <summary>For tests: an event as a system would report it, without anything watching.</summary>
    internal void SimulateEvent(string path, string? oldPath, bool named) => Enqueue(new Change(path, oldPath, named));

    /// <summary>
    /// Folders are being read into the index from now on. Between the moment in which a folder is read and the one
    /// in which its names go into the index, a change that is reported can be looked at and put in, and then the
    /// older names take it out again. So what is reported meanwhile counts at once, and once more afterwards.
    /// </summary>
    public void ReadingBegins()
    {
        lock (_again)
        {
            _reading++;
            _readings++;
        }
    }

    public void ReadingEnded()
    {
        lock (_again)
        {
            if (--_reading == 0) LookOnceMore();
        }
    }

    // Under the lock of _again, when nothing is being read any more.
    private void LookOnceMore()
    {
        bool all = _tooManyAgain;
        Change[] changes = all ? [] : [.. _again];
        _again.Clear();
        _tooManyAgain = false;
        foreach (Change change in changes) Enqueue(change);
        if (all) MissedEverywhere();
    }

    private void Remember(List<Change> batch)
    {
        foreach (Change change in batch)
        {
            if (_tooManyAgain) break;
            _again.Add(new Change(change.Path, null, change.Named));
            if (change.OldPath is not null) _again.Add(new Change(change.OldPath, null, true));
            _tooManyAgain = _again.Count > TooMany;
        }
        if (_tooManyAgain) _again.Clear();
        if (_reading == 0) LookOnceMore();
    }

    // Cheaper than to replay every single change: the folders are looked at again.
    private void MissedEverywhere()
    {
        List<string> roots;
        lock (_watches) roots = _watches.Keys.ToList();
        foreach (string root in roots) Missed?.Invoke(root);
    }

    private void Enqueue(Change change)
    {
        if (_disposed) return;
        _queue.Enqueue(change);
        if (Interlocked.Exchange(ref _scheduled, 1) == 0)
        {
            try { _timer.Change(_batchMilliseconds, Timeout.Infinite); }
            catch (ObjectDisposedException) { }
        }
    }

    private void Apply()
    {
        if (_disposed) return;
        lock (_applyGate)
        {
            Volatile.Write(ref _scheduled, 0);
            try
            {
                ApplyBatch();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or Odd.Core.EngineException)
            {
                // A batch that fails must not stop the feed; a later scan repairs what it missed.
            }
        }
        if (!_queue.IsEmpty && !_disposed && Interlocked.Exchange(ref _scheduled, 1) == 0)
        {
            try { _timer.Change(_batchMilliseconds, Timeout.Infinite); }
            catch (ObjectDisposedException) { }
        }
    }

    private void ApplyBatch()
    {
        if (_queue.Count > TooMany)
        {
            _queue.Clear();
            MissedEverywhere();
            return;
        }
        var batch = new List<Change>();
        while (batch.Count < 20_000 && _queue.TryDequeue(out Change change)) batch.Add(change);
        if (batch.Count == 0) return;
        bool reading;
        long readings;
        lock (_again) (reading, readings) = (_reading > 0, _readings);
        try
        {
            ApplyBatch(batch);
        }
        finally
        {
            lock (_again)
            {
                if (reading || readings != _readings) Remember(batch);
            }
        }
    }

    private void ApplyBatch(List<Change> batch)
    {
        // 1. Drop what is about places the index does not hold (excluded folders, folders not scanned yet), so
        //    a busy cache folder costs no disk access. The index is asked once, about every path of the batch.
        var known = new Dictionary<string, (int What, string Root)>(StringComparer.Ordinal);
        foreach (Change change in batch)
        {
            known.TryAdd(change.Path, default);
            if (change.OldPath is not null) known.TryAdd(change.OldPath, default);
        }
        string[] asked = [.. known.Keys];
        (int What, string Root)[] answers = _ix.Look(asked);
        for (int i = 0; i < asked.Length; i++) known[asked[i]] = answers[i];
        bool Concerns(string path) => (known[path].What & CoreIndex.Concerns) != 0;

        var steps = new List<CoreIndex.Step>();
        var inDoubt = new HashSet<CoreIndex.Step>();
        var named = new HashSet<string>(StringComparer.Ordinal);
        // Path -> its place in steps (-1: not our concern).
        var done = new Dictionary<string, int>(_caseSensitive ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        foreach (Change change in batch)
        {
            if (change.Named) named.Add(change.Path);
            if (change.OldPath is null)
            {
                if (done.TryGetValue(change.Path, out int at))
                {
                    // The same path again, but about its name or written with other capitals: look at the name.
                    if (at >= 0 && !_caseSensitive && (change.Named || !string.Equals(steps[at].Path, change.Path, StringComparison.Ordinal)))
                        inDoubt.Add(steps[at]);
                    continue;
                }
                if (!Concerns(change.Path))
                {
                    done[change.Path] = -1;
                    continue;
                }
                done[change.Path] = steps.Count;
                steps.Add(new CoreIndex.Step { Path = change.Path });
                if (NameInDoubt(change, known[change.Path].What)) inDoubt.Add(steps[^1]);
            }
            else
            {
                // After a rename the same paths may need another look.
                done.Clear();
                if (Concerns(change.Path) || Concerns(change.OldPath)) steps.Add(new CoreIndex.Step { Path = change.Path, OldPath = change.OldPath });
            }
        }
        if (steps.Count == 0) return;

        // 2. Ask the disk, with the index free.
        Spellings? spellings = null;
        Dictionary<string, bool>? answering = null;
        HashSet<string>? again = null;
        foreach (CoreIndex.Step step in steps)
        {
            step.Now = DiskNow.Probe(step.Path, out bool notThere);
            if (step.Now is null) Unclear(step.Path, ref again);
            if (notThere) step.Gone = RootAnswers(known[step.Path].Root, ref answering);
            if (step.OldPath is not null)
            {
                step.OldNow = DiskNow.Probe(step.OldPath, out notThere);
                if (step.OldNow is null) Unclear(step.OldPath, ref again);
                if (notThere) step.OldGone = RootAnswers(known[step.OldPath].Root, ref answering);
                // A rename of capitals only: which of the two spellings is the new one is for the disk to say.
                if (!_caseSensitive && step.Now is not null && string.Equals(step.OldPath, step.Path, StringComparison.OrdinalIgnoreCase))
                    step.Spelled = (spellings ??= new Spellings()).Of(step.Path);
            }
            else if (step.Now is not null && inDoubt.Contains(step)) step.Spelled = (spellings ??= new Spellings()).Of(step.Path);
        }

        // 3. Make the index agree, in one go with nobody in between (index_apply in core/engine/src/asked.rs).
        (bool changed, string[] newFolders, string[] moved) = _ix.Apply(steps, _excluded(), _mounts ??= Volumes.MountPoints());
        foreach (string folder in newFolders) NewFolder?.Invoke(folder);
        // Linux watches every folder on its own. A scan can find and read a new folder before .NET gets to watching it,
        // and what is made in it between the two is never reported. That it was made is, right after the watch is set.
        var behind = new HashSet<string>(moved, StringComparer.Ordinal);
        foreach (CoreIndex.Step step in steps)
            if (step.Now is { } now && (now.Flags & F.Folder) != 0 && named.Contains(step.Path)) behind.Add(step.Path);
        behind.ExceptWith(newFolders);
        if (behind.Count > 0) CatchUpWith?.Invoke(behind);
        foreach (string folder in again ?? []) LookAgainIn?.Invoke(folder);
        if (changed) Changed?.Invoke();
    }

    // On Linux a name can be bytes that are no text. .NET reports it with a "?" sign for them (U+FFFD), which is not
    // the name of any file: what happened is only seen by reading the names of the folder it is in.
    private static void Unclear(string path, ref HashSet<string>? folders)
    {
        if (OperatingSystem.IsWindows()) return;
        int at = path.IndexOf('\uFFFD');
        if (at <= 0) return;
        int end = path.LastIndexOf(Path.DirectorySeparatorChar, at - 1);
        if (end > 0) (folders ??= new HashSet<string>(StringComparer.Ordinal)).Add(path[..end]);
    }

    /// <summary>
    /// The system said that nothing has this path. That only counts as "gone" while the root it lies in is there:
    /// a root that is away says the same of every file on it (see DiskNow.ReallyGone). A folder that is deleted
    /// reports thousands of paths at once, so each root is asked once for a batch.
    /// </summary>
    private static bool RootAnswers(string rootPath, ref Dictionary<string, bool>? answering)
    {
        if (rootPath.Length == 0) return false;
        answering ??= new Dictionary<string, bool>(StringComparer.Ordinal);
        if (!answering.TryGetValue(rootPath, out bool answers)) answering[rootPath] = answers = DiskNow.Answers(rootPath);
        return answers;
    }

    // Where capitals do not count, a rename that only changes them leaves the old path "there": the event's path
    // finds the entry, and nothing says whether the index or the event has the spelling of the disk. Windows
    // reports such a rename as one, with both names. macOS often reports two separate events, which arrive here
    // as "made" for a file the index already has. So: an entry that exists, and an event about its name or with a
    // different spelling, means asking the disk how the name is written.
    private bool NameInDoubt(Change change, int what)
    {
        if (_caseSensitive || (what & CoreIndex.IsEntry) == 0) return false;
        return change.Named || (what & CoreIndex.SpelledDifferently) != 0;
    }

    /// <summary>
    /// How the disk spells names, for one batch. The first question about a folder reads its names and keeps only
    /// the answer; a second one about the same folder (an archive unpacked over old files asks thousands) reads
    /// them all once and answers the rest from memory.
    /// </summary>
    private sealed class Spellings
    {
        private sealed class Folder
        {
            public HashSet<string>? Exact;
            public Dictionary<string, string>? Loose;
        }

        private readonly Dictionary<string, Folder> _folders = new(StringComparer.Ordinal);

        public string? Of(string path)
        {
            string? parent = Path.GetDirectoryName(path);
            string name = Path.GetFileName(path);
            if (string.IsNullOrEmpty(parent) || name.Length == 0) return null;
            if (!_folders.TryGetValue(parent, out Folder? folder))
            {
                _folders[parent] = new Folder();
                return DiskNow.TrueName(path);
            }
            if (folder.Exact is null)
            {
                folder.Exact = new HashSet<string>(StringComparer.Ordinal);
                folder.Loose = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    foreach (string found in DiskNow.Names(parent))
                    {
                        folder.Exact.Add(found);
                        folder.Loose.TryAdd(found, found);
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException)
                {
                    // What was read so far may not hold the name: then nothing is said about it.
                }
            }
            if (folder.Exact.Contains(name)) return name;
            if (folder.Loose!.TryGetValue(name, out string? spelled)) return spelled;
            if (NameRules.NormalizationBlind)
                foreach (string found in folder.Exact)
                    if (NameRules.SameInAnyForm(found, name)) return found;
            return null;
        }
    }

    public void Dispose()
    {
        _disposed = true;
        List<Watch> all;
        lock (_watches)
        {
            all = _watches.Values.ToList();
            _watches.Clear();
        }
        foreach (Watch watch in all)
        {
            try { watch.Watcher?.Dispose(); } catch (Exception e) when (e is IOException or InvalidOperationException) { }
        }
        _timer.Dispose();
        lock (_applyGate) { } // let a running batch finish
    }
}
