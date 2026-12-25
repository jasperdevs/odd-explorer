using System.Diagnostics;

namespace OddExplorer.Files;

/// <summary>A copy that has its name and is complete, but that the disk itself may not have yet.</summary>
/// <param name="After">The copy, as it was when it was ready. Whoever changes it afterwards makes it a file of their own.</param>
/// <param name="Data">The parts that are no holes. null: all of it.</param>
/// <param name="Checks">Read it back and compare it with Hash. In ToCheck false means that it is known to be wrong.</param>
internal sealed record Fresh(string Source, string Target, Info After, long Read, ulong Hash, IReadOnlyList<(long Offset, long Length)>? Data, bool Checks, Item? Again)
{
    /// <summary>Since when another program keeps it for itself, so that it cannot be read back. 0: nobody does.</summary>
    public long LockedSince { get; init; }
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
    /// <summary>Something of it may not be on the disk. The diary stays for the next start.</summary>
    public bool Unsure;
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
            HandOver(late);
        }
    }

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
            if (files.Count > 0 && !_all.Contains(late)) _all.Add(late);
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
    public void HasMoved(string from, string to) { lock (_gate) if (_all.Count > 0) _moves.Add((from, to)); }
    private readonly List<(string From, string To)> _moves = [];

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
    public void WriteNow(IReadOnlyList<string> paths)
    {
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
            catch (DiskException) { }   // moved on, or in use
        }
        foreach (string path in paths) One(path, null);
        foreach (var drive in folders.Where(f => f.Value.SettlesTogether).GroupBy(f => f.Value.Id)) Disk.SettleAll(drive.First().Key);
    }

    private void Begin(Late late)
    {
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
            if (now.Count > 0) { Begin(); WriteNow(now); }
            jobs.WriteOthersCopiesOf(original, check, Begin);
        }
        finally { if (before is { } state) own.Job!.SetState(state); }

        void Wait()
        {
            lock (_gate)
            {
                if (_all.Count == 0) _moves.Clear();
                else
                {
                    var names = NamesOf(original);
                    bool Is(string source) { foreach (string name in names) if (source == name || Paths.IsInside(source, name)) return true; return false; }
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
                        now = [.. _all.SelectMany(l => l.InHand).Where(f => Is(f.Source)).Select(f => f.Target)];
                    }
                    finally { own.Waits = false; Interlocked.Decrement(ref _waiting); }
                }
            }
        }
    }

    /// <summary>How many wait for it that files are on the disk.</summary>
    private int _waiting;
    private bool IsUrgent() => _end.IsCancellationRequested || Volatile.Read(ref _waiting) > 0;

    /// <summary>Before a drive is ejected: what is only in memory is written, and nothing there is read back any more.</summary>
    public Task LetGo(string folder) => Task.Run(() =>
    {
        bool Holds(string path) => path == folder || Paths.IsInside(path, folder);
        Interlocked.Increment(ref _waiting);
        try
        {
          lock (_gate)
            while (!_end.IsCancellationRequested)
            {
                foreach (var late in _all)
                    for (int i = late.ToCheck.Count; i > 0; i--) if (late.ToCheck.Dequeue() is var file && !Holds(file.Target)) late.ToCheck.Enqueue(file);
                foreach (var late in _all) if (late.Fresh.Any(f => Holds(f.Target))) HandOver(late);
                bool isOpen = _current != null && Holds(_current);
                if (isOpen) _checking?.Cancel();
                Monitor.PulseAll(_gate);
                if (!isOpen && !_all.Any(l => l.ToSettle.Any(p => p.Files.Any(f => Holds(f.Target))))) return;
                Monitor.Wait(_gate, 50);
            }
        }
        finally { Interlocked.Decrement(ref _waiting); }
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
                    if (!jobs.IsBusy && (late = _all.Find(l => l.Ended)) != null) { check = late.ToCheck.Dequeue(); break; }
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
            catch (IOException e) { late.Unsure = true; Tell(late, files?[0].Target ?? check?.Target ?? "", e, null); }
            catch (Exception) when (jobs.Options.IsCut?.Invoke() == true) { late.Unsure = true; lock (_gate) { late.ToCheck.Clear(); late.ToSettle.Clear(); } files = null; }   // a test has ended the app
            catch (Exception e) { late.Unsure = true; late.Job?.AddLate(new Problem(check?.Target ?? "", ProblemKind.Other, null, e.ToString())); }
            lock (_gate)
            {
                if (files != null) late.ToSettle.Dequeue();
                _current = null;
                _works = false;
                _checking.Dispose(); _checking = null;
                Monitor.PulseAll(_gate);
            }
        }
    }

    private void Settle(Late late, List<Fresh> files, int parts)
    {
        var drives = new Dictionary<ulong, string>();
        var facts = new Dictionary<string, DriveFacts>();
        var locked = new List<Fresh>();
        Trail? trail = null;
        foreach (var file in files) One(file, true);
        // Somebody has these for themselves, a virus scanner for a moment, say. After some seconds the system has written them by itself.
        for (long since = Environment.TickCount64; locked.Count > 0;)
        {
            bool again = !IsUrgent() && Environment.TickCount64 - since < 10_000;
            if (again) _end.Token.WaitHandle.WaitOne(50);
            var these = locked;
            locked = [];
            foreach (var file in these) One(file, again);
        }
        foreach (string folder in drives.Values) Disk.SettleAll(folder);
        if (!late.Unsure) late.Journal?.Settled(parts);

        void One(Fresh file, bool again)
        {
            _end.Token.ThrowIfCancellationRequested();
            Flush(file, again);
            // Somebody gave it another name meanwhile, and what has this one now is not ours, or nothing.
            if (Disk.Look(file.Target) is { } there && IsTheSame(there, file.After)) return;
            foreach (string place in (trail ??= jobs.NewTrail()).From(file.Target).Skip(1))
                if (Disk.Look(place) is { } moved && IsTheSame(moved, file.After)) Flush(file with { Target = place }, again);
        }

        void Flush(Fresh file, bool again)
        {
            string folder = Paths.Parent(file.Target)!;
            try
            {
                if (!facts.TryGetValue(folder, out var drive)) facts[folder] = drive = Disk.Facts(folder);
                if (drive.SettlesTogether) drives[drive.Id] = folder;
                Disk.FlushContent(file.Target, !drive.SettlesTogether, IsUrgent);
            }
            catch (DiskException e) when (again && e.Kind == ProblemKind.Locked) { locked.Add(file); return; }
            // Somebody has it open for themselves, has moved it or taken it back: Check sees that. Or it is read-only, and was written before it had its name.
            catch (DiskException e) when (e.Kind is ProblemKind.Gone or ProblemKind.NoAccess or ProblemKind.Locked or ProblemKind.KindDiffers && Disk.LookThrough(Paths.Root(folder)) != null) { }
            catch (DiskException e) when (e.Kind is ProblemKind.WriteError or ProblemKind.NoSpace) { lock (_gate) late.ToCheck.Enqueue(file with { Checks = false }); return; }   // it is wrong. Copied again when the job is over
            if (file.Checks) lock (_gate) late.ToCheck.Enqueue(file);
        }
    }

    private void Check(Late late, Fresh file, CancellationToken ct)
    {
        if (file.Checks) try
        {
            using var back = Disk.OpenPastMemory(file.Target);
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
        catch (DiskException e) when (e.Kind != ProblemKind.ReadError) { return; }   // it is gone or in use, and with a drive that was taken away nothing can be said
        Renew(late, file, ct);
    }

    /// <summary>The number too: another file may have the name now. FAT gives new numbers now and then, and a copy there that is taken for somebody's own is only not checked.</summary>
    private static bool IsTheSame(Info now, Info then) => now.Size == then.Size && now.Modified == then.Modified && (now.Id == then.Id || now.Id == 0 || then.Id == 0);

    /// <summary>What did not arrive as it was sent gets one more chance: a cable that is not quite in, a bad block. If that fails too, the wrong copy goes.</summary>
    private void Renew(Late late, Fresh file, CancellationToken ct)
    {
        if (Disk.Look(file.Target) is not { } there || !IsTheSame(there, file.After)) return;
        Exception? error = null;
        try
        {
            var original = Disk.Look(file.Source);
            // Only what was copied then can take its place.
            if (original is { } now && now.Size == file.Read && Math.Abs(now.Modified - there.Modified) <= 2 * TimeSpan.TicksPerSecond
                && Renewal.Do(Disk, late.Journal?.Token ?? Parts.NewToken(), late.Number++, line => late.Journal?.Note(line), file.Source, file.Target, there, true, ct)) return;
            // The original is not there any more, or has changed: a doubtful copy is better than none.
            if (original == null) { late.Job?.AddLate(new Problem(file.Target, ProblemKind.CheckFailed, null, null)); return; }
        }
        catch (DiskException e) { error = e; }
        if (Disk.Look(file.Target) is { } still && IsTheSame(still, file.After))
        {
            Disk.DeleteFile(file.Target, still);
            jobs.NotThere(late.Journal?.Token, file.Target, still.Entry);
        }
        late.Job?.AddLate(new Problem(file.Source, ProblemKind.CheckFailed, null, error?.Message) { Again = file.Again });
    }

    private static void Tell(Late late, string path, IOException e, Item? again) =>
        late.Job?.AddLate(new Problem(path, (e as DiskException)?.Kind is { } kind && kind != ProblemKind.Gone ? kind : ProblemKind.WriteError, null, e.Message) { Again = again });

    private void Finish(Late late)
    {
        lock (_gate) _all.Remove(late);
        if (late.Journal is { } journal)
        {
            journal.Dispose();
            if (!late.Unsure) jobs.Drop(journal.Path);
        }
        late.Job?.EndLate();
    }

    /// <summary>The app is being closed. What is not finished needs no question at the next start.</summary>
    public void Dispose()
    {
        Thread? thread;
        lock (_gate) { _end.Cancel(); thread = _thread; Monitor.PulseAll(_gate); }
        // One wait for a slow disk cannot be cut short. The thread does not keep the app alive.
        if (thread?.Join(2000) == false) return;
        foreach (var late in _all) { late.Journal?.Dispose(); late.Job?.EndLate(); }
    }
}

/// <summary>Copies one file again and puts it in the place of a wrong copy.</summary>
internal static class Renewal
{
    private const int Block = 1 << 20;

    /// <param name="say">Writes a line of the diary, which is on the disk when this returns.</param>
    /// <param name="there">The wrong copy.</param>
    /// <returns>false: the new one is not right either. The old one is still there.</returns>
    public static bool Do(Disk disk, string token, int number, Action<string[]> say, string source, string target, Info there, bool check, CancellationToken ct)
    {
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
        if (check) using (var back = part.ReadBack()) if (!IsWhole(back, read, data, hash.Value, ct.ThrowIfCancellationRequested)) return false;
        say(["R", at, target]);
        disk.DeleteFile(target, there);
        if (!part.Place(target)) throw new DiskException(ProblemKind.Exists, 0, target);
        return true;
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
