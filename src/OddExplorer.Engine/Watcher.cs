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

    private readonly NameIndex _ix;
    private readonly Scanner _rules;
    private readonly int _bufferBytes, _batchMilliseconds;
    private readonly ConcurrentQueue<Change> _queue = new();
    private readonly Dictionary<string, Watch> _watches;
    private readonly Timer _timer;
    private readonly object _applyGate = new();
    private int _scheduled;
    private volatile bool _disposed;

    /// <summary>Events were lost for this root: scan it again.</summary>
    public Action<string>? Missed;
    /// <summary>A new folder appeared: read what is in it.</summary>
    public Action<string>? NewFolder;
    /// <summary>The index changed.</summary>
    public Action? Changed;
    /// <summary>Linux ran out of inotify watches: the number is the limit.</summary>
    public Action<int>? WatchLimitHit;
    /// <summary>A root cannot be watched for now: it has to be looked at every few minutes instead.</summary>
    public Action? NeedsPeriodic;

    public ChangeFeed(NameIndex ix, Scanner rules, int bufferBytes, int batchMilliseconds)
    {
        _ix = ix;
        _rules = rules;
        _bufferBytes = Math.Max(4096, bufferBytes);
        _batchMilliseconds = Math.Max(1, batchMilliseconds);
        _watches = new Dictionary<string, Watch>(ix.CaseSensitive ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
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
            lock (_watches) watch.Watcher = watcher;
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
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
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

    private struct Step
    {
        public string Path;
        public string? OldPath;
        public (long Size, long Mtime, ushort Flags, bool Enter)? Now;
        public (long Size, long Mtime, ushort Flags, bool Enter)? OldNow;
        public bool NameInDoubt;   // the index has this entry, maybe spelled differently than the disk now
        public string? TrueName;   // how the disk spells it
        public bool Gone, OldGone; // nothing came back for the path, and the disk says clearly that it is gone
    }

    private void ApplyBatch()
    {
        if (_queue.Count > TooMany)
        {
            // Cheaper to look at the folders again than to replay this.
            _queue.Clear();
            List<string> roots;
            lock (_watches) roots = _watches.Keys.ToList();
            foreach (string root in roots) Missed?.Invoke(root);
            return;
        }
        var steps = new List<Step>();
        // Path -> its place in steps (-1: not our concern).
        var done = new Dictionary<string, int>(_ix.CaseSensitive ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        var batch = new List<Change>();
        while (batch.Count < 20_000 && _queue.TryDequeue(out Change change)) batch.Add(change);
        if (batch.Count == 0) return;

        // 1. Drop what is about places the index does not hold (excluded folders, folders not scanned yet), so
        //    a busy cache folder costs no disk access.
        _ix.Lock.EnterReadLock();
        try
        {
            foreach (Change change in batch)
            {
                if (change.OldPath is null)
                {
                    if (done.TryGetValue(change.Path, out int at))
                    {
                        // The same path again, but about its name or written with other capitals: look at the name.
                        if (at >= 0 && !_ix.CaseSensitive && (change.Named || !string.Equals(steps[at].Path, change.Path, StringComparison.Ordinal)))
                            System.Runtime.InteropServices.CollectionsMarshal.AsSpan(steps)[at].NameInDoubt = true;
                        continue;
                    }
                    if (!Concerns(change.Path))
                    {
                        done[change.Path] = -1;
                        continue;
                    }
                    done[change.Path] = steps.Count;
                    steps.Add(new Step { Path = change.Path, NameInDoubt = NameInDoubt(change) });
                }
                else
                {
                    // After a rename the same paths may need another look.
                    done.Clear();
                    if (Concerns(change.Path) || Concerns(change.OldPath)) steps.Add(new Step { Path = change.Path, OldPath = change.OldPath });
                }
            }
        }
        finally
        {
            _ix.Lock.ExitReadLock();
        }
        if (steps.Count == 0) return;

        // 2. Ask the disk, without holding any lock.
        Span<Step> span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(steps);
        Spellings? spellings = null;
        Dictionary<string, bool>? answering = null;
        for (int i = 0; i < span.Length; i++)
        {
            span[i].Now = Scanner.Probe(span[i].Path, out bool notThere);
            if (notThere) span[i].Gone = RootAnswers(span[i].Path, ref answering);
            if (span[i].OldPath is not null)
            {
                span[i].OldNow = Scanner.Probe(span[i].OldPath!, out notThere);
                if (notThere) span[i].OldGone = RootAnswers(span[i].OldPath!, ref answering);
                // A rename of capitals only: which of the two spellings is the new one is for the disk to say.
                if (!_ix.CaseSensitive && span[i].Now is not null && string.Equals(span[i].OldPath, span[i].Path, StringComparison.OrdinalIgnoreCase))
                    span[i].TrueName = (spellings ??= new Spellings()).Of(span[i].Path);
            }
            else if (span[i].NameInDoubt && span[i].Now is not null) span[i].TrueName = (spellings ??= new Spellings()).Of(span[i].Path);
        }

        // 3. Make the index agree, in one short write lock.
        List<string>? newFolders = null;
        long before;
        _ix.Lock.EnterWriteLock();
        try
        {
            before = _ix.Version;
            for (int i = 0; i < span.Length; i++)
            {
                ref Step step = ref span[i];
                if (step.OldPath is not null && TryRename(ref step)) continue;
                if (step.OldPath is not null) Reconcile(step.OldPath, step.OldNow, step.OldGone, null, ref newFolders);
                Reconcile(step.Path, step.Now, step.Gone, step.TrueName, ref newFolders);
            }
            before = _ix.Version - before;
        }
        finally
        {
            _ix.Lock.ExitWriteLock();
        }
        if (newFolders is not null)
            foreach (string folder in newFolders) NewFolder?.Invoke(folder);
        if (before != 0) Changed?.Invoke();
    }

    /// <summary>
    /// The system said that nothing has this path. That only counts as "gone" while the root it lies in is there:
    /// a root that is away says the same of every file on it (see Scanner.ReallyGone). A folder that is deleted
    /// reports thousands of paths at once, so each root is asked once for a batch. No lock is held when this is called.
    /// </summary>
    private bool RootAnswers(string path, ref Dictionary<string, bool>? answering)
    {
        string? rootPath;
        _ix.Lock.EnterReadLock();
        try
        {
            int root = _ix.FindRootOf(path, out _);
            rootPath = root < 0 ? null : _ix.RootPathOf(root);
        }
        finally
        {
            _ix.Lock.ExitReadLock();
        }
        if (rootPath is null) return false;
        answering ??= new Dictionary<string, bool>(StringComparer.Ordinal);
        if (!answering.TryGetValue(rootPath, out bool answers)) answering[rootPath] = answers = Scanner.Answers(rootPath);
        return answers;
    }

    // Where capitals do not count, a rename that only changes them leaves the old path "there": the event's path
    // finds the entry, and nothing says whether the index or the event has the spelling of the disk. Windows
    // reports such a rename as one, with both names. macOS often reports two separate events, which arrive here
    // as "made" for a file the index already has. So: an entry that exists, and an event about its name or with a
    // different spelling, means asking the disk how the name is written.
    private bool NameInDoubt(Change change)
    {
        if (_ix.CaseSensitive) return false;
        int id = _ix.FindPath(change.Path);
        if (id < 0 || (_ix.Flags[id] & F.Root) != 0) return false;
        return change.Named || !string.Equals(_ix.GetName(id), Path.GetFileName(change.Path), StringComparison.Ordinal);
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
                return Scanner.TrueName(path);
            }
            if (folder.Exact is null)
            {
                folder.Exact = new HashSet<string>(StringComparer.Ordinal);
                folder.Loose = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    foreach (string found in Scanner.Names(parent))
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
            if (NameIndex.NormalizationBlind)
                foreach (string found in folder.Exact)
                    if (NameIndex.SameInAnyForm(found, name)) return found;
            return null;
        }
    }

    // Is this path in the index, or directly in a folder the index goes into?
    private bool Concerns(string path)
    {
        if (_ix.FindPath(path) >= 0) return true;
        string? parent = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(parent)) return false;
        int id = _ix.FindPath(parent);
        return id >= 0 && (_ix.Flags[id] & (F.NoEnter | F.Folder)) == F.Folder;
    }

    // A rename keeps what the index knows below a folder. Only done when the disk agrees that it happened.
    private bool TryRename(ref Step step)
    {
        if (step.Now is null) return false;
        // On a file system that ignores case, a rename that only changes case leaves the old path "there".
        bool caseOnly = !_ix.CaseSensitive && string.Equals(step.OldPath, step.Path, StringComparison.OrdinalIgnoreCase);
        if (step.OldNow is not null && !caseOnly) return false;
        NameIndex ix = _ix;
        int id = ix.FindPath(step.OldPath!);
        if (id < 0 || (ix.Flags[id] & F.Root) != 0) return false;
        var now = step.Now.Value;
        if (ix.IsFolder(id) != ((now.Flags & F.Folder) != 0)) return false;
        string? parentPath = Path.GetDirectoryName(step.Path);
        if (string.IsNullOrEmpty(parentPath)) return false;
        int parent = ix.FindPath(parentPath);
        if (parent < 0 || (ix.Flags[parent] & (F.NoEnter | F.Folder)) != F.Folder) return false;
        string name = step.TrueName ?? Path.GetFileName(step.Path);
        if (name.Length == 0) return false;
        int target = ix.Find(parent, name);
        if (target >= 0 && target != id) ix.Remove(target); // it was written over
        bool folder = ix.IsFolder(id);
        bool enter = !folder || (now.Enter && _rules.MayEnter(name, step.Path));
        if (ix.Parent[id] != parent) ix.Move(id, parent);
        if (!string.Equals(ix.GetName(id), name, StringComparison.Ordinal)) id = ix.Rename(id, name);
        ix.SetInfo(id, now.Size, folder ? ix.Mtime[id] : now.Mtime, now.Flags);
        if (folder && !enter && (ix.Flags[id] & F.NoEnter) == 0)
        {
            ix.RemoveChildren(id);
            ix.SetFlag(id, F.NoEnter, true);
            ix.SetFlag(id, F.Listed, false);
        }
        return true;
    }

    private void Reconcile(string path, (long Size, long Mtime, ushort Flags, bool Enter)? now, bool gone, string? trueName, ref List<string>? newFolders)
    {
        NameIndex ix = _ix;
        int id = ix.FindPath(path);
        if (now is null)
        {
            // Only what the disk clearly says is gone. When its root is away, everything on it gives an error.
            if (gone && id >= 0 && (ix.Flags[id] & F.Root) == 0) ix.Remove(id);
            return;
        }
        var info = now.Value;
        bool folder = (info.Flags & F.Folder) != 0;
        if (id >= 0 && (ix.Flags[id] & F.Root) != 0) return;
        if (id >= 0 && ix.IsFolder(id) != folder)
        {
            ix.Remove(id);
            id = -1;
        }
        if (id >= 0)
        {
            // Same entry, other spelling on disk (capitals; on macOS also the form of accented letters).
            if (trueName is not null && !string.Equals(ix.GetName(id), trueName, StringComparison.Ordinal) && ix.Find(ix.Parent[id], trueName) == id)
                id = ix.Rename(id, trueName);
            // A folder's stored time is the one its last listing was made against; a change event is no listing.
            ix.SetInfo(id, info.Size, folder ? ix.Mtime[id] : info.Mtime, info.Flags);
            return;
        }
        string? parentPath = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(parentPath)) return;
        int parent = ix.FindPath(parentPath);
        if (parent < 0 || (ix.Flags[parent] & (F.NoEnter | F.Folder)) != F.Folder) return;
        string name = Path.GetFileName(path);
        if (name.Length == 0 || ix.RootIdOf(path) >= 0) return;
        bool enter = folder && info.Enter && _rules.MayEnter(name, path);
        // Time 0 for a new folder: whatever happens, the next catch-up lists it.
        ix.Add(parent, name, info.Size, folder ? 0 : info.Mtime, (ushort)(info.Flags | (folder && !enter ? F.NoEnter : 0)));
        if (enter) (newFolders ??= []).Add(path);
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
