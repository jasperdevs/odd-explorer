using System.Diagnostics;

namespace OddExplorer.Files;

/// <summary>A copy that has its name and is complete, but that the disk itself may not have yet.</summary>
/// <param name="After">The copy, as it was when it was ready. Whoever changes it afterwards makes it a file of their own.</param>
/// <param name="Data">The parts that are no holes. null: all of it.</param>
/// <param name="Checks">Read it back and compare it with Hash.</param>
internal sealed record Fresh(string Source, string Target, Info After, long Read, ulong Hash, IReadOnlyList<(long Offset, long Length)>? Data, bool Checks, Item? Again)
{
    /// <summary>Since when another program keeps it for itself, so that it cannot be read back. 0: nobody does.</summary>
    public long LockedSince { get; init; }
    /// <summary>What was copied, as it was then.</summary>
    public required Info Original { get; init; }
    /// <summary>The drive that it is on: the number that the folder has.</summary>
    public ulong Drive { get; init; }
    /// <summary>Its number among the parts in the diary.</summary>
    public int Part { get; init; }
    /// <summary>Known to be wrong on the disk, whatever the memory of the system says: to be made again.</summary>
    public bool IsWrong { get; init; }
}

/// <summary>What is still to do behind one job.</summary>
/// <param name="job">null: the job of an app that is gone.</param>
/// <param name="journal">Stays until everything is on the disk: when the power goes away before that, the next start looks at the copies.</param>
internal sealed class Late(Job? job, Journal? journal)
{
    public readonly Job? Job = job;
    public readonly Journal? Journal = journal;
    /// <summary>To be written, in the order in which they were made. Parts: how many lines of the diary are settled with it.</summary>
    public readonly Queue<(List<Fresh> Files, int Parts)> ToSettle = new();
    public readonly Queue<Fresh> ToCheck = new();
    /// <summary>What the job has copied since the last time that something of it went into ToSettle.</summary>
    public List<Fresh> Fresh = [];
    public long FreshBytes;
    public int FreshParts;
    /// <summary>What the job is copying right now.</summary>
    public IReadOnlyList<(string Source, string Target)> InHand = [];
    /// <summary>The job itself waits for copies of others.</summary>
    public bool Waits;
    /// <summary>The job is over, so checking may begin.</summary>
    public bool Ended;
    /// <summary>So many parts of the diary are done with, except those in Open.</summary>
    public int Settled;
    /// <summary>
    /// By their number in the diary: copies of which nobody could prove that the disk has them. true: it is known that it does not. Every copy comes to an end in
    /// one of two ways: it is proven, or it stays here. While one is here the diary stays too, and the next start takes care of it.
    /// </summary>
    public readonly SortedDictionary<int, bool> Open = [];
    /// <summary>What these are. Some may not be open any more.</summary>
    public readonly Dictionary<int, Fresh> WereOpen = [];
    /// <summary>A test has ended the app.</summary>
    public bool IsCut;
    public int Number = 1_000_000;
    public Action? Orphan;
}

/// <summary>
/// The slow end of a copy, on one thread behind all jobs. The originals of a copy stay, so nobody has to wait: for a person it is done when every file has
/// its name. Here the disk is waited for, for many files at once, and then the copies on other drives are read back and compared. What goes wrong is
/// told as a problem of the job, though that has ended. A copy that somebody changes, moves or takes back meanwhile is left alone.
/// </summary>
internal sealed class Behind(FileJobs jobs) : IDisposable
{
    private readonly object _gate = new();
    private readonly List<Late> _all = [];
    private readonly CancellationTokenSource _end = new();
    private Thread? _thread;
    private string? _current;
    private CancellationTokenSource? _checking;
    private Disk Disk => jobs.Options.Disk;

    public void Add(Late late, bool ended)
    {
        lock (_gate)
        {
            late.Ended |= ended;
            if (!_isClosed) { HandOver(late); return; }
        }
        Close(late);
    }

    /// <summary>The app is being closed. The diary stays as it is, and the next start looks at all that it does not call proven.</summary>
    private static void Close(Late late) { late.Journal?.Dispose(); late.Job?.EndLate(); }
    /// <summary>Nothing is taken any more. A job says that it is over before it hands over what is left, so that can come after closing began.</summary>
    private bool _isClosed;

    private void HandOver(Late late)
    {
        if (late.Fresh.Count > 0) late.ToSettle.Enqueue((late.Fresh, late.FreshParts));
        (late.Fresh, late.FreshBytes) = ([], 0);
        Begin(late);
    }

    /// <summary>A job begins with these. Known here from the start, so that nobody deletes an original meanwhile.</summary>
    public void TakeInHand(Late late, IReadOnlyList<(string, string)> files)
    {
        lock (_gate)
        {
            late.InHand = files;
            if (files.Count > 0 && !_isClosed && !_all.Contains(late)) _all.Add(late);
        }
    }

    /// <summary>It is done with what it had in hand, and these have their names now.</summary>
    public void Keep(Late late, List<Fresh> files)
    {
        lock (_gate)
        {
            late.InHand = [];
            late.Fresh.AddRange(files);
            late.FreshBytes += files.Sum(f => f.Read);
            late.FreshParts = late.Journal?.PartCount ?? 0;
            // In a long copy now and then, so that not all of it is in doubt when the power goes away.
            if (late.Fresh.Count >= 10_000 || late.FreshBytes >= 1L << 30) HandOver(late);
            else if (late.Fresh.Count == 0 && late.ToSettle.Count == 0 && late.ToCheck.Count == 0) _all.Remove(late);
            Monitor.PulseAll(_gate);
        }
    }

    /// <summary>Something has another name or place now, and it may be one of the originals that are known here.</summary>
    public void HasMoved(string from, string to) { lock (_gate) if (_all.Count + _givenUp.Count > 0) _moves.Add((from, to)); else _moves.Clear(); }
    private readonly List<(string From, string To)> _moves = [];

    /// <summary>The other way round: where this has been brought since then. The papers know that too (Trail), but not when an Undo cannot be done again any more.</summary>
    private List<string> WentTo(string path)
    {
        lock (_gate)
        {
            var all = new List<string> { path };
            foreach (var (from, to) in _moves)
                for (int n = all.Count - 1; n >= 0; n--)
                    if ((all[n] == from ? to : Paths.IsInside(all[n], from) ? Paths.Join(to, all[n][from.Length..].TrimStart(Paths.Separator)) : null) is { } next && !all.Contains(next)) all.Add(next);
            return all;
        }
    }

    /// <summary>All paths that what is here now, or something in it, had since it was copied.</summary>
    private List<string> NamesOf(string path)
    {
        var all = new List<string> { path };
        for (int i = _moves.Count - 1; i >= 0; i--)
        {
            var (from, to) = _moves[i];
            for (int n = all.Count - 1; n >= 0; n--)
            {
                string? before = all[n] == to || Paths.IsInside(to, all[n]) ? from : Paths.IsInside(all[n], to) ? Paths.Join(from, all[n][to.Length..].TrimStart(Paths.Separator)) : null;
                if (before != null && !all.Contains(before)) all.Add(before);
            }
        }
        return all;
    }

    /// <summary>The diary of an app that is gone.</summary>
    public void Add(Action orphan) { lock (_gate) Begin(new Late(null, null) { Orphan = orphan, Ended = true }); }

    /// <summary>The job could not end well, because its drive is gone, say. Its diary stays as it is, and a later start looks at all of it.</summary>
    public void Abandon(Late late) { lock (_gate) _all.Remove(late); }

    /// <summary>Files and folders of which nobody knows whether who wrote them has waited for the disk: they were only renamed (Arrive), or that app is gone.</summary>
    public void Write(IReadOnlyList<string> paths) => Add(() => WriteNow(paths));

    /// <summary>The same, for who is on this thread already.</summary>
    /// <returns>What the disk did not take, or what nobody could open for that.</returns>
    public List<(string Path, ProblemKind Kind)> WriteNow(IReadOnlyList<string> paths)
    {
        var failed = new List<(string, ProblemKind)>();
        var folders = new Dictionary<string, DriveFacts>();
        void One(string path, Entry? entry)
        {
            _end.Token.ThrowIfCancellationRequested();
            try
            {
                entry ??= Disk.Look(path)?.Entry;
                if (entry is not { } it || it.IsLink) return;
                if (it.IsRealFolder) { var list = new List<Entry>(); Disk.List(path, list.Add, _end.Token); foreach (var child in list) One(Paths.Join(path, child.Name), child); return; }
                string folder = Paths.Parent(path)!;
                if (!folders.TryGetValue(folder, out var drive)) folders[folder] = drive = Disk.Facts(folder);
                Disk.FlushContent(path, !drive.SettlesTogether, IsUrgent);
            }
            catch (DiskException e) { if (e.Kind is ProblemKind.Locked or ProblemKind.WriteError or ProblemKind.NoSpace) failed.Add((path, e.Kind)); }   // or it has moved on
        }
        foreach (string path in paths) One(path, null);
        foreach (var drive in folders.Where(f => f.Value.SettlesTogether).GroupBy(f => f.Value.Id))
            try { SettleDrive(drive.Key, drive.First().Key); }
            catch (DiskException e) { failed.AddRange(paths.Select(p => (p, e.Kind))); }
        return failed;
    }

    /// <summary>
    /// The folder only stands for its drive. When that has another name since, or was taken back, the disk has refused nothing, and one above it does as well, as long as it is
    /// on the same drive: where a stick was, the folder belongs to another one.
    /// </summary>
    private void SettleDrive(ulong drive, string folder)
    {
        for (string at = folder; ;)
            try { Disk.SettleAll(at); return; }
            catch (DiskException e) when (e.Kind == ProblemKind.Gone)
            {
                if (Paths.Parent(at) is not { } up || Disk.LookThrough(up) is not null && Disk.Facts(up).Id != drive) throw;
                at = up;
            }
    }

    /// <summary>For the copy of an app that is gone, after WriteNow: whether the disk has it. null: somebody has it for himself now, or its drive is away.</summary>
    public bool? IsThere(Recovery.HalfCopy copy, Trail trail)
    {
        // Without a number only its own path is certain enough, and the date has to be right: anything else is somebody's work.
        if (trail.From(copy.Target).Find(at => Disk.Look(at) is { Entry: { IsFolder: false, IsLink: false } } there
            && (copy.Mark != "" ? Disk.Mark(there) == copy.Mark : at == copy.Target && Math.Abs(there.Modified - copy.Modified) <= 2 * TimeSpan.TicksPerSecond)) is not { } target) return Disk.IsAway(Paths.Parent(copy.Target)!) ? null : true;
        foreach (var (source, size, modified, isSure) in trail.Originals(copy))
        {
            if (!isSure || Disk.Look(source) is not { } original || original.Size != size || original.Modified != modified) continue;
            try { return Renewal.IsSame(Disk, source, target, GiveWay); }
            catch (DiskException e) when (e.Kind == ProblemKind.ReadError) { return false; }
            catch (DiskException e) when (e.Kind == ProblemKind.Locked) { return null; }
            catch (DiskException) { }
        }
        return true;   // there is nothing to compare it with, and what the disk says now is all that anybody knows
    }

    /// <summary>Comparing what an app that is gone has copied can take long, and nobody waits for it.</summary>
    private void GiveWay()
    {
        lock (_gate)
            while (true)
            {
                _end.Token.ThrowIfCancellationRequested();
                if (_waiting > 0 || _all.Any(l => l.ToSettle.Count > 0)) throw new LaterException();
                if (!jobs.IsBusy) return;
                Monitor.Wait(_gate, 50);
            }
    }
    internal sealed class LaterException : Exception;

    private void Begin(Late late)
    {
        if (_isClosed) return;
        if (!_all.Contains(late)) _all.Add(late);
        if (_thread == null && !_end.IsCancellationRequested)
        {
            // Of ordinary priority: another program may wait for a file that is open here, and one below that gets no turn for seconds when all processors are busy.
            _thread = new Thread(Run, 16 << 20) { IsBackground = true, Name = "Files behind" };
            _thread.Start();
        }
        Monitor.PulseAll(_gate);
    }

    /// <summary>For tests: nothing is left to do, or it waits until a job has ended.</summary>
    internal bool IsQuiet { get { lock (_gate) return _end.IsCancellationRequested || !_works && _all.All(l => !l.Ended || jobs.IsBusy && l.ToCheck.Count > 0 && l.ToSettle.Count == 0); } }
    private bool _works;

    /// <summary>
    /// Before an original is deleted, or goes to the trash: while its copy is only in the memory of the system, the two together would be gone with the power.
    /// To copy first and then delete by hand is how careful people move things.
    /// </summary>
    /// <remarks>Throws CopyNotSafe when the disk did not take a copy. Who tries again after that is not asked to wait for the same one, unless it is still being made again.</remarks>
    /// <param name="check">Throws when nobody wants to wait any more.</param>
    /// <param name="own">Of the job that asks. It cannot wait for itself: what it has in hand is written here and now.</param>
    public void WaitForCopiesOf(string original, Action check, Late own)
    {
        List<string> now = [];
        JobState? before = null;
        void Begin() => before ??= own.Job!.Switch(JobState.Securing);
        try
        {
            Wait();
            if (now.Count > 0)
            {
                Begin();
                for (long since = Environment.TickCount64; WriteNow(now) is { Count: > 0 } failed; Thread.Sleep(50))
                {
                    // Some systems say this once only. Who writes these files next would hear that all is well.
                    lock (_gate) _refused.UnionWith(failed.Where(f => f.Kind != ProblemKind.Locked).Select(f => f.Path));
                    if (failed.Any(f => f.Kind != ProblemKind.Locked) || Environment.TickCount64 - since > MostPatience) throw new DiskException(ProblemKind.CopyNotSafe, 0, original);
                    check();
                    now = [.. failed.Select(f => f.Path)];
                }
            }
            WriteGivenUp();
            jobs.WriteOthersCopiesOf(original, check, Begin);
        }
        finally { if (before is { } state) own.Job!.SetState(state); }

        // Once. Another program can have a copy for itself for days, and who asks again after that knows what it is about.
        void WriteGivenUp()
        {
            List<Fresh> these;
            lock (_gate)
            {
                if (_givenUp.Count == 0) return;
                var names = NamesOf(original);
                these = _givenUp.FindAll(f => names.Exists(n => f.Source == n || Paths.IsInside(f.Source, n)));
                _givenUp.RemoveAll(these.Contains);
            }
            if (these.Count == 0) return;
            Begin();
            Trail? trail = null;
            var places = these.Select(f => (f.IsWrong, At: Find(f, ref trail))).Where(p => p.At != null).ToList();
            if (WriteNow([.. places.Select(p => p.At!)]).Count > 0 || places.Any(p => p.IsWrong)) throw new DiskException(ProblemKind.CopyNotSafe, 0, original);
        }

        void Wait()
        {
            lock (_gate)
            {
                if (_all.Count + _givenUp.Count == 0) _moves.Clear();
                else
                {
                    var names = NamesOf(original);
                    bool Is(string source) { foreach (string name in names) if (source == name || Paths.IsInside(source, name)) return true; return false; }
                    // What is wrong is made again when no job is at work, so this one cannot wait for it.
                    bool IsBad() => _failed.Any(Is) || _again is { } a && Is(a.Source) || _all.Any(l => l.ToCheck.Any(f => f.IsWrong && Is(f.Source)) || l.Open.Any(o => o.Value && Is(l.WereOpen[o.Key].Source)));
                    Interlocked.Increment(ref _waiting);
                    own.Waits = true;
                    try
                    {
                        while (!_end.IsCancellationRequested)
                        {
                            foreach (var late in _all) if (late.Fresh.Any(f => Is(f.Source))) HandOver(late);
                            // One that is paused or asks something can take for ever.
                            if (!_all.Any(l => l.ToSettle.Any(p => p.Files.Any(f => Is(f.Source)))
                                || !l.Waits && l.Job?.State is JobState.Running or JobState.Counting or JobState.Checking or JobState.Finishing && l.InHand.Any(f => Is(f.Source)))) break;
                            Begin();
                            check();
                            Monitor.Wait(_gate, 50);
                        }
                        if (IsBad()) throw new DiskException(ProblemKind.CopyNotSafe, 0, original);
                        now = [.. _all.SelectMany(l => l.InHand).Where(f => Is(f.Source)).Select(f => f.Target)];
                    }
                    finally { own.Waits = false; if (Interlocked.Decrement(ref _waiting) == 0) _failed.Clear(); }
                }
            }
        }
    }

    /// <summary>Originals of copies that were given up while somebody waited for them.</summary>
    private readonly List<string> _failed = [];
    /// <summary>Copies that a job here has tried to write, and the disk did not take them.</summary>
    private readonly HashSet<string> _refused = [];
    /// <summary>Copies that could not be proven, of jobs that are done with. Their originals are not deleted without another try.</summary>
    private readonly List<Fresh> _givenUp = [];
    /// <summary>What is being made again right now.</summary>
    private Fresh? _again;
    /// <summary>So long somebody waits for a copy that another program has open for itself.</summary>
    private int MostPatience => Math.Min(3000, jobs.Options.Patience);

    /// <summary>How many wait for it that files are on the disk.</summary>
    private int _waiting;
    private bool IsUrgent() => _end.IsCancellationRequested || Volatile.Read(ref _waiting) > 0;

    /// <summary>Before a drive is ejected: what is only in memory is written, and nothing there is read back any more.</summary>
    public Task LetGo(string folder) => Task.Run(() =>
    {
        bool Holds(string path) => path == folder || Paths.IsInside(path, folder);
        Interlocked.Increment(ref _waiting);
        var bad = new List<(Late Late, Fresh File)>();
        try
        {
          lock (_gate)
            while (!_end.IsCancellationRequested)
            {
                foreach (var late in _all)
                    for (int i = late.ToCheck.Count; i > 0; i--) if (late.ToCheck.Dequeue() is var file && !Holds(file.Target)) late.ToCheck.Enqueue(file); else if (file.IsWrong) bad.Add((late, file));
                foreach (var late in _all) if (late.Fresh.Any(f => Holds(f.Target))) HandOver(late);
                bool isOpen = _current != null && Holds(_current);
                if (isOpen) _checking?.Cancel();
                Monitor.PulseAll(_gate);
                if (!isOpen && !_all.Any(l => l.ToSettle.Any(p => p.Files.Any(f => Holds(f.Target))))) return;
                Monitor.Wait(_gate, 50);
            }
        }
        finally
        {
            Interlocked.Decrement(ref _waiting);
            // There is no time to make these again. The diary has them, for the next start with this drive.
            foreach (var (late, file) in bad) late.Job?.AddLate(new Problem(file.Target, ProblemKind.MayBeTorn));
        }
    });

    private void Run()
    {
        while (true)
        {
            Late? late = null;
            Fresh? check = null;
            List<Fresh>? files = null;
            int parts = 0;
            lock (_gate)
            {
                while (true)
                {
                    if (_end.IsCancellationRequested) return;
                    if ((late = _all.Find(l => l.ToSettle.Count > 0 || l.Orphan != null)) != null) { if (late.Orphan == null) (files, parts) = late.ToSettle.Peek(); break; }
                    // Reading back is slow and nobody waits for it. A copy that somebody does wait for has the disk for itself.
                    if ((late = _all.Find(l => l.Ended && l.ToCheck.Count == 0)) != null) break;
                    if (!jobs.IsBusy && (late = _all.Find(l => l.Ended)) != null) { check = late.ToCheck.Dequeue(); _checks = (late, check); if (check.IsWrong) _again = check; break; }   // no moment in which nobody knows of it
                    Monitor.Wait(_gate, _all.Any(l => l.Ended) ? 200 : Timeout.Infinite);
                }
                _works = true;
                _current = check?.Target;
                _checking = CancellationTokenSource.CreateLinkedTokenSource(_end.Token);
            }
            try
            {
                if (late.Orphan is { } orphan) { late.Orphan = null; orphan(); }
                else if (files != null) Settle(late, files, parts);
                else if (check != null) Check(late, check, _checking.Token);
                else Finish(late);
            }
            catch (OperationCanceledException) { }
            catch (Exception) when (jobs.Options.IsCut?.Invoke() == true) { late.IsCut = true; lock (_gate) { late.ToCheck.Clear(); late.ToSettle.Clear(); } files = null; }
            catch (Exception e)
            {
                // The drive is gone, say. None of these is proven.
                foreach (var file in files ?? (check == null ? [] : [check])) IsOpen(late, file, true);
                if (files != null) late.Settled = parts;
                Say(late);
                if (e is IOException io) Tell(late, files?[0].Target ?? check?.Target ?? "", io, null); else late.Job?.AddLate(new Problem(check?.Target ?? "", ProblemKind.Other, null, e.ToString()));
            }
            lock (_gate)
            {
                if (files != null) late.ToSettle.Dequeue();
                (_current, _again, _checks) = (null, null, null);
                _works = false;
                _checking.Dispose(); _checking = null;
                Monitor.PulseAll(_gate);
            }
        }
    }

    /// <summary>Not proven, or known to be wrong. See Late.Open.</summary>
    private void IsOpen(Late late, Fresh file, bool isWrong)
    {
        lock (_gate)
        {
            late.Open[file.Part] = isWrong;
            late.WereOpen[file.Part] = file with { IsWrong = isWrong };
            if (_waiting > 0) _failed.Add(file.Source);
        }
    }

    /// <summary>To the diary: what is proven, and what is not.</summary>
    private void Say(Late late)
    {
        if (late.Journal == null) return;
        var open = new SortedDictionary<int, bool>();
        lock (_gate)
        {
            // Not compared yet. When one is, that is not written each time: at the end the diary goes, and after a cut they are all compared once more.
            foreach (var file in late.ToCheck) open[file.Part] = false;
            if (_checks is { } now && now.Late == late) open[now.File.Part] = false;
            foreach (var (part, isWrong) in late.Open) open[part] = isWrong;
        }
        late.Journal.Settled(late.Settled, open);
    }
    /// <summary>What is being compared right now.</summary>
    private (Late Late, Fresh File)? _checks;

    /// <summary>Where a copy is now: at its path, or where a job of ours has brought it since. null: nobody knows, or it is not what it was.</summary>
    private string? Find(Fresh copy, ref Trail? trail) => Find(copy.Target, copy.After, ref trail);

    /// <summary>Elsewhere than at its own path only the number of the system says that it is the same file: what was in its place before may have gone to the trash, and looks like it.</summary>
    private string? Find(string path, Info then, ref Trail? trail)
    {
        bool isIt(Info now) => now.Id == then.Id && IsTheSame(now, then);
        if (Disk.Look(path) is { } there && IsTheSame(there, then)) return path;
        if (then.Id == 0) return null;
        foreach (string place in WentTo(path).Concat((trail ??= jobs.NewTrail()).From(path)).Distinct()) if (Disk.Look(place) is { } moved && isIt(moved)) return place;
        return null;
    }

    /// <summary>The start of the path says nothing: on Linux and Mac that is always there, and on Windows a drive can be in a folder. When a drive is gone, the folder where it was belongs to another one.</summary>
    private bool IsDriveThere(Fresh file)
    {
        for (string? up = Paths.Parent(file.Target); up != null; up = Paths.Parent(up))
            try { if (Disk.LookThrough(up) is { } there) return file.Drive == 0 || there.Volume == file.Drive; }
            catch (DiskException e) when (e.Kind == ProblemKind.NoAccess) { }   // the one above it then
        return false;
    }

    private enum Outcome { Proven, Locked, Unproven, Wrong, NotThere }

    private void Settle(Late late, List<Fresh> files, int parts)
    {
        var drives = new Dictionary<ulong, string>();
        var facts = new Dictionary<string, DriveFacts>();
        var left = files;
        var proven = new List<Fresh>();
        var wrong = new List<Fresh>();
        Trail? trail = null;
        // Somebody has a few of them for themselves, a virus scanner for a moment, say.
        for (long since = Environment.TickCount64; ;)
        {
            var locked = new List<Fresh>();
            int known = wrong.Count;
            try
            {
                foreach (var file in left)
                {
                    _end.Token.ThrowIfCancellationRequested();
                    var outcome = Flush(file.Target, file);
                    // Somebody gave it another name meanwhile, and what has this one now is not ours, or nothing.
                    string? place = Find(file, ref trail);
                    if (place != null && place != file.Target) outcome = Flush(place, file);
                    if (outcome == Outcome.NotThere && place != null) outcome = Outcome.Unproven;   // it is there after all
                    if (outcome == Outcome.Locked) locked.Add(file);
                    else if (outcome == Outcome.Wrong) { wrong.Add(file); IsOpen(late, file, true); }
                    else if (outcome == Outcome.Unproven) IsOpen(late, file, false);
                    else proven.Add(file);   // or somebody has taken it away, and then it is nobody's copy any more
                }
            }
            finally { if (wrong.Count > known) Say(late); }   // at once: the app may be closed while this waits for others
            left = locked;
            if (left.Count == 0 || Environment.TickCount64 - since > (IsUrgent() ? MostPatience : jobs.Options.Patience)) break;
            _end.Token.WaitHandle.WaitOne(50);
        }
        // The system writes these by itself some time, but nobody has seen it.
        foreach (var file in left) IsOpen(late, file, false);
        try { foreach (var (drive, folder) in drives) SettleDrive(drive, folder); }
        catch (DiskException e) when (e.Kind != ProblemKind.DriveGone && files.All(IsDriveThere))
        {
            // One of them, and nobody knows which.
            foreach (var file in proven) IsOpen(late, file, true);
            wrong.AddRange(proven);
            proven.Clear();
        }
        late.Settled = parts;
        lock (_gate)
        {
            _givenUp.AddRange(files.Where(f => late.Open.TryGetValue(f.Part, out bool isWrong) && !isWrong));
            foreach (var file in proven) if (file.Checks) late.ToCheck.Enqueue(file);
            foreach (var file in wrong) late.ToCheck.Enqueue(file with { IsWrong = true });
        }
        Say(late);

        Outcome Flush(string path, Fresh file)
        {
            string folder = Paths.Parent(path)!;
            try
            {
                if (!facts.TryGetValue(folder, out var drive)) facts[folder] = drive = Disk.Facts(folder);
                if (drive.SettlesTogether) drives[drive.Id] = folder;
                Disk.FlushContent(path, !drive.SettlesTogether, IsUrgent);
                lock (_gate) return _refused.Remove(path) ? Outcome.Wrong : Outcome.Proven;
            }
            catch (DiskException e) when (e.Kind is ProblemKind.WriteError or ProblemKind.NoSpace) { return Outcome.Wrong; }
            catch (DiskException e) when (e.Kind == ProblemKind.Locked) { return Outcome.Locked; }
            catch (DiskException e) when (e.Kind is ProblemKind.Gone or ProblemKind.KindDiffers && IsDriveThere(file)) { return Outcome.NotThere; }
            // A read-only file was written before it had its name; only Windows refuses those. Linux opens none of them for this, and a Mac that may not open one has not written it.
            catch (DiskException e) when (e.Kind == ProblemKind.NoAccess && IsDriveThere(file))
            {
                return OperatingSystem.IsWindows() && (file.After.Mode & 1) != 0 ? Outcome.Proven : Outcome.Unproven;
            }
        }
    }

    private void Check(Late late, Fresh file, CancellationToken ct)
    {
        Trail? trail = null;
        if (!file.IsWrong) try
        {
            if (Find(file, ref trail) is not { } at) { if (!IsDriveThere(file)) IsOpen(late, file, false); return; }   // a drive that is gone: the next start with it looks
            using var back = Disk.OpenPastMemory(at);
            if (!IsTheSame(back.Info, file.After)) return;
            if (Renewal.IsWhole(back, file.Read, file.Data, file.Hash, ct.ThrowIfCancellationRequested)) return;
        }
        catch (DiskException e) when (e.Kind == ProblemKind.Locked && !IsUrgent())
        {
            // Somebody has it for themselves. Later then, but not for ever.
            long now = Environment.TickCount64;
            if (file.LockedSince == 0) file = file with { LockedSince = now };
            if (now - file.LockedSince > 120_000) return;
            lock (_gate) { late.ToCheck.Enqueue(file); if (late.ToCheck.Count < 20) Monitor.Wait(_gate, 50); }
            return;
        }
        catch (DiskException e) when (e.Kind != ProblemKind.ReadError) { if (e.Kind == ProblemKind.DriveGone || !IsDriveThere(file)) IsOpen(late, file, false); return; }   // or it is gone or in use
        catch (DiskException) { }   // it cannot even be read
        // Written down first: the app can be closed before the new one is there.
        if (!file.IsWrong) { lock (_gate) _again = file; IsOpen(late, file, true); Say(late); }
        if (!Renew(late, file, ref trail, ct)) return;
        lock (_gate) { late.Open.Remove(file.Part); _checks = null; }
        Say(late);
    }

    /// <summary>The number too: another file may have the name now. FAT gives new numbers now and then, and a copy there that is taken for somebody's own is only not checked.</summary>
    private static bool IsTheSame(Info now, Info then) => now.Size == then.Size && now.Modified == then.Modified && (now.Id == then.Id || now.Id == 0 || then.Id == 0);

    /// <summary>What did not arrive as it was sent gets one more chance: a cable that is not quite in, a bad block. If that fails too, the wrong copy goes. Both only through the gate (Renewal.Remove).</summary>
    /// <returns>false: it stays as it is, in doubt. The next start says so once more, until somebody has seen it.</returns>
    private bool Renew(Late late, Fresh file, ref Trail? trail, CancellationToken ct)
    {
        for (int turn = 1; ; turn++)
        {
            if (!IsDriveThere(file)) throw new DiskException(ProblemKind.DriveGone, 0, file.Target);
            if (Find(file, ref trail) is not { } target || Disk.Look(target) is not { } there)
            {
                // Somebody is just giving it another name, or has deleted it.
                if (turn > 3) return true;
                Thread.Sleep(50);
                trail = null;
                continue;
            }
            // Only what was copied then can take its place. When that is not there any more, a doubtful copy is better than none.
            if (Find(file.Source, file.Original, ref trail) is not { } source)
            {
                if (turn < 3) { Thread.Sleep(50); trail = null; continue; }
                late.Job?.AddLate(new Problem(target, ProblemKind.MayBeTorn));
                return false;
            }
            Exception? error = null;
            var result = Renewed.NotRight;
            try { result = Renewal.Do(Disk, late.Journal?.Token ?? Parts.NewToken(), late.Number++, line => late.Journal?.Note(line), source, target, there, true, ct); }
            catch (DiskException e) { error = e; }
            if (result == Renewed.Done) return true;
            _end.Token.ThrowIfCancellationRequested();   // nobody would hear of it any more. The next start does this
            if (result == Renewed.Lost || result == Renewed.NotRight && Renewal.Remove(Disk, source, target, there, _end.Token.ThrowIfCancellationRequested))
            {
                jobs.NotThere(late.Journal?.Token, target, there.Entry);
                late.Job?.AddLate(new Problem(source, ProblemKind.CheckFailed, null, error?.Message) { Again = file.Again });
                return true;
            }
            // Somebody was at it in this moment: look again. Otherwise there is something in it that is not from the original.
            if (turn <= 3 && (Disk.Look(target) is not { } still || !still.IsUnchanged(there))) continue;
            late.Job?.AddLate(new Problem(target, ProblemKind.MayBeTorn) { Again = file.Again });
            return false;
        }
    }

    private static void Tell(Late late, string path, IOException e, Item? again) =>
        late.Job?.AddLate(new Problem(path, (e as DiskException)?.Kind is { } kind && kind != ProblemKind.Gone ? kind : ProblemKind.WriteError, null, e.Message) { Again = again });

    private void Finish(Late late)
    {
        lock (_gate)
        {
            _all.Remove(late);
            _givenUp.AddRange(late.WereOpen.Where(f => late.Open.GetValueOrDefault(f.Key)).Select(f => f.Value));
        }
        if (late.Journal is { } journal)
        {
            journal.Dispose();
            if (late.Open.Count == 0 && !late.IsCut) jobs.Drop(journal.Path);
        }
        late.Job?.EndLate();
    }

    /// <summary>The app is being closed. What is not finished needs no question at the next start.</summary>
    public void Dispose()
    {
        Thread? thread;
        lock (_gate) { _end.Cancel(); thread = _thread; Monitor.PulseAll(_gate); }
        // One wait for a slow disk cannot be cut short. The thread does not keep the app alive.
        bool isBusy = thread?.Join(2000) == false;
        List<Late> left;
        lock (_gate) { _isClosed = true; if (isBusy) return; left = [.. _all]; _all.Clear(); }
        left.ForEach(Close);
    }
}

internal enum Renewed
{
    Done,
    /// <summary>The new one is not right either. The old one is still there.</summary>
    NotRight,
    /// <summary>The gate said no. Nothing has changed.</summary>
    Refused,
    /// <summary>The old one is gone, and the new one could not get its name.</summary>
    Lost,
}

/// <summary>Copies one file again and puts it in the place of a wrong copy.</summary>
internal static class Renewal
{
    private const int Block = 1 << 20;

    /// <summary>
    /// THE GATE. Every copy that is deleted, or replaced by a new one, goes through here, and nowhere else. What counts is what is in it: each part is the same as in the original at that
    /// place, or zeros, or missing at the end. Then nothing can be lost with it, whoever it belongs to. All that is known otherwise (numbers, dates) only says where to
    /// look, and makes this stricter: <paramref name="there"/> is what the caller has seen, and it must still be exactly that. By the content alone a shorter version of
    /// a text would pass for a torn copy of the longer one.
    /// </summary>
    /// <returns>false: it stays, because something else is in it.</returns>
    public static bool Remove(Disk disk, Source original, string copy, Info there, Action check) =>
        disk.DeleteWhen(copy, open => open.Info.IsUnchanged(there) && !open.Info.IsSameFile(original.Info) && IsTorn(original, open, check) != null);

    /// <summary>The same for a copy that could not be made again. A file that only looks like one is worse than none.</summary>
    public static bool Remove(Disk disk, string source, string copy, Info there, Action check)
    {
        try { using var original = disk.Open(source); return Remove(disk, original, copy, there, check); }
        catch (DiskException) { return false; }
    }

    /// <param name="say">Writes a line of the diary, which is on the disk when this returns.</param>
    /// <param name="there">The wrong copy.</param>
    public static Renewed Do(Disk disk, string token, int number, Action<string[]> say, string source, string target, Info there, bool check, CancellationToken ct)
    {
        // As it is written there. Where capitals do not count, somebody may have changed only these.
        if (disk.Get(target)?.Name is { } name && name.Equals(Paths.Name(target), StringComparison.OrdinalIgnoreCase)) target = Paths.Join(Paths.Parent(target)!, name);
        string folder = Paths.Parent(target)!, at = Paths.Join(folder, Parts.Name(Paths.Name(target), token, number, Parts.PartEnd));
        say(["D", folder, Paths.Parent(source)!]);
        say(["P", Paths.Name(at), Paths.Name(source), Paths.Name(target), "1"]);
        using var from = disk.Open(source);
        using var part = disk.Create(at, from);
        long size = from.Info.Size, read = 0;
        var data = from.Data();
        if (data != null) part.Reserve(size, true);
        var hash = new ContentHash(0);
        byte[] buffer = new byte[Block];
        foreach (var (offset, length) in data ?? [(0, long.MaxValue)])
            for (long done = 0; done < length;)
            {
                ct.ThrowIfCancellationRequested();
                int count = from.Read(offset + done, buffer.AsSpan(0, (int)Math.Min(Block, length - done)));
                if (count == 0) break;
                hash.Add(buffer.AsSpan(0, count));
                part.Write(offset + done, buffer.AsSpan(0, count));
                done += count;
                read = offset + done;
            }
        if (data != null) read = size;
        part.CopyLook(from);
        part.Flush(true);
        var now = from.Now();
        if (now.Size != size || now.Modified != from.Info.Modified || read != size) throw new DiskException(ProblemKind.Changed, 0, source);
        if (check) using (var back = part.ReadBack()) if (!IsWhole(back, read, data, hash.Value, ct.ThrowIfCancellationRequested)) return Renewed.NotRight;
        say(["R", at, target]);
        if (!Remove(disk, from, target, there, ct.ThrowIfCancellationRequested)) return Renewed.Refused;
        try { return part.Place(target) ? Renewed.Done : Renewed.Lost; } catch (DiskException) { return Renewed.Lost; }
    }

    /// <summary>What the system shows of a copy, beside its original. false: the same. true: something is missing, at the end or as zeros. null: something else is in it, and that can be somebody's work.</summary>
    public static bool? IsTorn(Disk disk, string source, string target)
    {
        using var original = disk.Open(source);
        using var copy = disk.Open(target);
        return IsTorn(original, copy, () => { });
    }

    private static bool? IsTorn(Source original, Source copy, Action check)
    {
        byte[] left = new byte[1 << 16], right = new byte[1 << 16];
        long size = copy.Info.Size;
        if (size > original.Info.Size) return null;
        bool torn = size < original.Info.Size;
        for (long at = 0; at < size;)
        {
            check();
            int n = original.Read(at, left), m = 0;
            for (int more; m < n && (more = copy.Read(at + m, right.AsSpan(m, n - m))) > 0;) m += more;
            if (n == 0 || m < n && at + m < size) return null;
            for (int i = 0; i < m; i++)
                if (left[i] != right[i]) { if (right[i] != 0) return null; torn = true; }
            at += n;
        }
        return torn;
    }

    /// <summary>Whether the disk really has what the original has. For a copy of which nobody knows any more what the disk said about it.</summary>
    public static bool IsSame(Disk disk, string source, string target, Action check)
    {
        using var original = disk.Open(source);
        using var back = disk.OpenPastMemory(target);
        long size = original.Info.Size;
        var sum = new ContentHash(0);
        var memory = Aligned.Rent(Block);
        try
        {
            for (long at = 0; at < size;)
            {
                check();
                int got = original.Read(at, memory.Span[..Block]);
                if (got <= 0) throw new DiskException(ProblemKind.Changed, 0, source);
                sum.Add(memory.Span[..got]);
                at += got;
            }
        }
        finally { Aligned.Return(memory); }
        return IsWhole(back, size, null, sum.Value, check);
    }

    /// <summary>Reads what is on the disk now and compares it with what was read from the original.</summary>
    public static bool IsWhole(Source back, long read, IReadOnlyList<(long Offset, long Length)>? data, ulong hash, Action check, Action<int>? count = null)
    {
        if (back.Info.Size != read) return false;
        var sum = new ContentHash(0);
        int size = (int)Math.Min(Block, Math.Max(4096, (read + 4095) & ~4095));
        var memory = Aligned.Rent(size);
        try
        {
            foreach (var (offset, length) in data ?? [(0, read)])
                for (long at = offset; at < offset + length;)
                {
                    check();
                    // Reading past the memory of the system works in whole sectors only, so it may read more than the part that counts.
                    long start = at & ~4095L;
                    int got = back.Read(start, memory.Span[..size]);
                    int skip = (int)(at - start), use = (int)Math.Min(got - skip, offset + length - at);
                    if (use <= 0) return false;
                    sum.Add(memory.Span.Slice(skip, use));
                    at += use;
                    count?.Invoke(use);
                }
        }
        finally { Aligned.Return(memory); }
        return sum.Value == hash;
    }
}
