using System.Globalization;

namespace OddExplorer.Files;

public sealed class FileJobsOptions
{
    /// <summary>A folder of the app for the journal. Two running apps may share it.</summary>
    public required string JournalFolder { get; init; }
    public ITrash Trash { get; init; } = OddExplorer.Files.Trash.System;
    /// <summary>null: .lnk files on Windows, symbolic links elsewhere.</summary>
    public IShortcuts? Shortcuts { get; init; }
    /// <summary>Check copies unless a job says otherwise.</summary>
    public bool Verify { get; init; } = true;
    public TimeProvider Clock { get; init; } = TimeProvider.System;
    internal Disk Disk { get; init; } = Disk.Real;
    /// <summary>For tests: true from the moment on in which the app is "killed". Nothing is written down after that.</summary>
    internal Func<bool>? IsCut { get; init; }
}

/// <summary>What Undo or Redo would do. Kind is the kind of the job that is taken back (or done again).</summary>
public sealed record UndoStep(JobKind Kind, int Count, string FirstName);

/// <summary>A job that was cut off when the app or the computer stopped. Nothing is lost: leftovers are removed already,
/// and every original that had not arrived is still in its old place.</summary>
public sealed class InterruptedJob
{
    internal InterruptedJob(FileJobs jobs, StoredStep step) { _jobs = jobs; Step = step; }
    private readonly FileJobs _jobs;
    internal StoredStep Step { get; }
    public JobKind Kind => Step.Kind;
    public string? ToFolder => Step.Work.FirstOrDefault()?.ToFolder;
    public DateTime StartedUtc => Step.StartedUtc;
    public IReadOnlyList<string> Sources => [.. Step.Work.Select(w => w.Source)];
    /// <summary>Some of it was deleted or replaced for good, or that had begun. Undo cannot bring that back.</summary>
    public bool HasFinal => Step.HasFinal || Step.Actions.Any(a => a.What == Did.Final);
    /// <summary>Does the rest. What has arrived is compared, not copied again.</summary>
    public Job Continue() => _jobs.Continue(this);
    /// <summary>Takes back what was done. null: there is nothing that could be taken back, and older work is not touched.</summary>
    public Job? Undo() => _jobs.Undo(this);
    /// <summary>Leaves everything as it is. What was done can still be undone later.</summary>
    public void Forget() => _jobs.Forget(this);
}

/// <summary>
/// Everything that changes files. Long jobs on the same drive run one after another, on different drives beside each other.
/// Quick things (rename, new, trash, move inside a drive) never wait behind a long copy.
/// </summary>
public sealed class FileJobs : IAsyncDisposable
{
    private const int MostSteps = 50;
    private readonly object _gate = new();
    private readonly List<Job> _all = [];
    private readonly List<StoredStep> _undo = [], _redo = [];
    private readonly List<InterruptedJob> _interrupted = [];
    private readonly Timer _tell;
    private Job? _lastInLane;
    private long _turn;
    private int _telling;
    private bool _disposed;

    public FileJobs(FileJobsOptions options)
    {
        Options = options;
        _tell = new Timer(_ => TellNow());
        Ready = Task.Factory.StartNew(ReadJournal, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    internal FileJobsOptions Options { get; }

    /// <summary>All jobs of this run, oldest first, until ForgetFinished.</summary>
    public IReadOnlyList<Job> All { get { lock (_gate) return [.. _all]; } }
    /// <summary>Something about a job or about NextUndo changed. Gathered, at most 10 times a second, on any thread.</summary>
    public event Action? Changed;
    /// <summary>Takes finished jobs out of All.</summary>
    public void ForgetFinished() { lock (_gate) _all.RemoveAll(j => j.IsFinished); Tell(null, true); }
    /// <summary>Jobs that were cut off the last time. Known when Ready has ended.</summary>
    public IReadOnlyList<InterruptedJob> Interrupted { get { lock (_gate) return [.. _interrupted]; } }
    /// <summary>The journal was read and leftovers were removed. Jobs can be started before; they wait for it.</summary>
    public Task Ready { get; }

    // ---- Starting ----

    public Job Copy(IReadOnlyList<string> sources, string toFolder, JobOptions? options = null) => Start(JobKind.Copy, Into(sources, toFolder), options);
    public Job Move(IReadOnlyList<string> sources, string toFolder, JobOptions? options = null) => Start(JobKind.Move, Into(sources, toFolder), options);
    /// <summary>A copy beside itself: "Name (2).txt".</summary>
    public Job Duplicate(IReadOnlyList<string> sources) => Start(JobKind.Copy, [.. sources.Select(s => Paths.Full(s)).Select(s => new Item(s, Paths.Parent(s) ?? throw new ArgumentException("A drive has no place beside itself.")))]);
    /// <summary>To the trash. <paramref name="forever"/>: for good, after a question (QuestionKind.DeleteForever).</summary>
    public Job Delete(IReadOnlyList<string> paths, bool forever = false) => Start(forever ? JobKind.DeleteForever : JobKind.Delete, [.. paths.Select(p => new Item(NoRoot(p)))]);
    public Job Rename(string path, string newName) => RenameMany([(path, newName)]);
    /// <summary>All at once, also swaps and circles: a → b, b → a.</summary>
    public Job RenameMany(IReadOnlyList<(string Path, string NewName)> names)
    {
        var work = names.Select(n => new Item(NoRoot(n.Path), null, n.NewName)).ToList();
        // A name with a separator in it would be a path, and the file would move away.
        foreach (var item in work) if (item.Name!.AsSpan().IndexOfAny('/', Paths.Separator, '\0') >= 0 || item.Name is "" or "." or "..") throw new ArgumentException($"Not a name: {item.Name}", nameof(names));
        return Start(JobKind.Rename, work);
    }
    /// <summary>When the name is taken it becomes "Name (2)": see Results.</summary>
    public Job NewFolder(string inFolder, string name) => Start(new Job(this, JobKind.New, [NewItem(inFolder, name)], new JobOptions()));
    public Job NewFile(string inFolder, string name, ReadOnlyMemory<byte> content = default) => Start(new Job(this, JobKind.New, [NewItem(inFolder, name)], new JobOptions()) { NewContent = content });
    /// <summary>A shortcut to each, or a symbolic link where the system has no shortcuts.</summary>
    public Job Link(IReadOnlyList<string> sources, string toFolder) => Start(JobKind.Link, Into(sources, toFolder));

    /// <summary>Out of the trash, to where it was. The folder is made again when it is gone, and when the name is taken it becomes "Name (2)": see Results.</summary>
    public Job Restore(IReadOnlyList<TrashedItem> items) =>
        // Folders before what was in them, so that this finds its folder and does not take its name.
        Start(JobKind.Restore, [.. WithOldPlaces(items).Select(OldPlace).OrderBy(w => w.ToFolder?.Count(c => c == Paths.Separator) ?? 0)]);

    /// <summary>
    /// What is in the trash. Like ITrash.List, and where the system does not tell the old place (Trash on a Mac), the steps for Undo often know it.
    /// Reads the disk: not for the window's own thread.
    /// </summary>
    public IReadOnlyList<TrashedItem> InTrash() => WithOldPlaces(Options.Trash.List());

    private IReadOnlyList<TrashedItem> WithOldPlaces(IReadOnlyList<TrashedItem> items)
    {
        if (items.All(t => t.From != null)) return items;
        var known = new Dictionary<string, (Done Done, DateTime When)>();
        lock (_gate)
            foreach (var step in _redo.Concat(_interrupted.Select(i => i.Step)).Concat(_undo))
                foreach (var done in step.Actions) if (done.What == Did.Trashed) known[done.Other!] = (done, step.StartedUtc);
        return [.. items.Select(t => t.From == null && known.TryGetValue(t.Path, out var it) && (it.Done.Time == 0 || it.Done.Time == t.Entry.ModifiedTicksUtc)
            ? t with { From = it.Done.Path, DeletedUtc = t.DeletedUtc == DateTime.MinValue ? it.When : t.DeletedUtc, Entry = t.Entry with { Name = Paths.Name(it.Done.Path) } } : t)];
    }

    private static Item OldPlace(TrashedItem item) =>
        item.From is { } from && Path.IsPathFullyQualified(from) && !from.Contains('\0') && Paths.Full(from) is var full && Paths.Parent(full) is { } folder ? new Item(item.Path, folder, Paths.Name(full)) : new Item(item.Path);

    private static List<Item> Into(IReadOnlyList<string> sources, string folder)
    {
        folder = Paths.Full(folder);
        return [.. sources.Select(s => new Item(Paths.Full(s), folder))];
    }

    private static string NoRoot(string path)
    {
        path = Paths.Full(path);
        return Paths.IsRoot(path) ? throw new ArgumentException($"A whole drive: {path}") : path;
    }

    private static Item NewItem(string folder, string name)
    {
        folder = Paths.Full(folder);
        if (name is "" or "." or ".." || name.AsSpan().IndexOfAny('/', Paths.Separator, '\0') >= 0) throw new ArgumentException($"Not a name: {name}", nameof(name));
        return new Item(Paths.Join(folder, name), folder, name);
    }

    private Job Start(JobKind kind, List<Item> work, JobOptions? options = null) => Start(new Job(this, kind, work, options ?? new JobOptions()));

    private Job Start(Job job)
    {
        Job? before;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _all.Add(job);
            before = _lastInLane;
            _lastInLane = job;
        }
        // A thread of its own: disks make it wait most of the time, and deep folders need room for calls in calls.
        new Thread(() => Run(job, before), 16 << 20) { IsBackground = true, Name = "Files " + job.Kind }.Start();
        Tell(job, true);
        return job;
    }

    internal Job Retry(Job job)
    {
        if (!job.IsFinished) throw new InvalidOperationException("The job is still running.");
        if (job.Step != null)
        {
            // Only what is left of this very step, never the one below it.
            lock (_gate) if ((job.Kind == JobKind.Undo ? _undo : _redo).LastOrDefault() != job.Step) return job;
            return (job.Kind == JobKind.Undo ? Undo() : Redo()) ?? job;
        }
        var work = job.Problems.Where(p => p.Again != null).Select(p => p.Again!).Concat(job.NotDone).Distinct().ToList();
        return Start(new Job(this, job.Kind, work, job.Options)
        {
            Confirmed = job.Confirmed, SameIsArrived = true, Accepted = job.Accepted, Arrived = job.Arrived, EmptyFolders = [.. job.EmptyFolders], NewContent = job.NewContent,
        });
    }

    // ---- Undo ----

    public UndoStep? NextUndo { get { lock (_gate) return Show(_undo); } }
    public UndoStep? NextRedo { get { lock (_gate) return Show(_redo); } }
    private static UndoStep? Show(List<StoredStep> steps) => steps.Count == 0 ? null : new UndoStep(steps[^1].Kind, steps[^1].Count, steps[^1].FirstName);

    /// <summary>Takes back the last job, also after a restart. When that is no longer safe the job does nothing and says why. null: there is nothing.</summary>
    public Job? Undo() => TakeStep(_undo, JobKind.Undo);
    public Job? Redo() => TakeStep(_redo, JobKind.Redo);

    private Job? TakeStep(List<StoredStep> from, JobKind kind)
    {
        StoredStep step;
        lock (_gate)
        {
            if (from.Count == 0) return null;
            step = from[^1];
            from.RemoveAt(from.Count - 1);   // it comes back when something of it is left
        }
        return StartStep(step, kind);
    }

    private Job StartStep(StoredStep step, JobKind kind)
    {
        return Start(new Job(this, kind, step.Work, new JobOptions()) { Step = step, SameIsArrived = true, Items = step.Actions.Count });
    }

    internal Job Continue(InterruptedJob interrupted)
    {
        var step = Take(interrupted);
        // What is done already has left its name, which may belong to another file by now.
        bool deletes = step.Kind is JobKind.Delete or JobKind.DeleteForever;
        var done = step.Actions.Where(a => a.What is Did.Renamed or Did.Moved or Did.Restored || deletes && a.What is Did.Trashed or Did.Back or Did.Final).Select(a => a.Path).ToHashSet();
        var left = step.Kind is JobKind.New ? [] : step.Work.Where(w => { try { return !done.Contains(w.Source) && Options.Disk.Look(w.Source) != null; } catch (DiskException) { return true; } }).ToList();
        // What had arrived under another name ("Name (2)") is looked for there, and not brought a second time.
        var places = new Dictionary<string, string>();
        foreach (var one in step.Actions)
            if (one.What == Did.Carried) places[one.Path] = one.Other!; else if (one is { What: Did.Made, From: { } from }) places[from] = one.Path;
        for (int i = 0; i < left.Count; i++)
            if (places.TryGetValue(left[i].Source, out string? place)) left[i] = left[i] with { ToFolder = Paths.Parent(place), Name = Paths.Name(place) };
        return Start(new Job(this, step.Kind, left, new JobOptions()) { SameIsArrived = true, Accepted = step.Folders, Arrived = Targets(step.Actions), Before = step.Actions, ContinuesFile = step.File });
    }

    private static HashSet<string> Targets(IEnumerable<Done> actions) => [.. actions.Where(a => a.What is Did.Made or Did.Carried).Select(a => a.Other ?? a.Path)];

    internal Job? Undo(InterruptedJob interrupted)
    {
        var step = Take(interrupted);
        if (step.Actions.All(a => a.What is Did.Back or Did.Final)) { Forget(step.File); Tell(null, true); return null; }
        // This very step, and not whatever is the last one by then.
        SaveStep(step, null);
        return StartStep(step, JobKind.Undo);
    }

    internal void Forget(InterruptedJob interrupted)
    {
        var step = Take(interrupted);
        if (step.Actions.Count == 0) Forget(step.File); else Keep(step);
        Tell(null, true);
    }

    private StoredStep Take(InterruptedJob interrupted)
    {
        lock (_gate) if (!_interrupted.Remove(interrupted)) throw new InvalidOperationException("This was answered already.");
        return interrupted.Step;
    }

    /// <summary>Puts a step on top of what can be undone (or done again), in memory and on the disk.</summary>
    /// <param name="token">The job that it comes from: when its journal is still there after a cut, this file says that it had finished.</param>
    private void Keep(StoredStep step, string? token = null)
    {
        // Taking back something that was only deleted for good is no step at all.
        if (step.Actions.All(a => a.What == Did.Final)) { Forget(step.File); return; }
        SaveStep(step, token);
        var gone = new List<StoredStep>();
        lock (_gate)
        {
            var list = step.ForRedo ? _redo : _undo;
            list.Add(step);
            while (list.Count > MostSteps) { gone.Add(list[0]); list.RemoveAt(0); }
        }
        foreach (var one in gone) Forget(one.File);
    }

    private void SaveStep(StoredStep step, string? token)
    {
        string? old = step.File;
        try { Journal.Save(Options.JournalFolder, step, ".step", token); } catch (IOException) { step.File = null; } catch (UnauthorizedAccessException) { step.File = null; }
        Forget(old);
    }

    /// <summary>The app is being closed in the middle of this job, or before it began: the next start offers the rest, as after a cut.</summary>
    private bool SaveForLater(Job job, Worker? worker, string? token)
    {
        if (!job.IsForLater || job.Step != null || job.Kind == JobKind.New || job.NotDone.Count == 0) return false;
        if (worker == null && job.ContinuesFile != null) return true;   // the file that it was to go on with is still there
        var step = new StoredStep
        {
            Kind = job.Kind, Work = job.NotDone, Actions = worker?.Actions ?? [], Folders = job.Accepted, HasFinal = worker?.HasFinal == true,
            StartedUtc = Options.Clock.GetUtcNow().UtcDateTime, Count = Math.Max(1, job.Work.Count), FirstName = Paths.Name(job.Work[0].Source),
        };
        try { Journal.Save(Options.JournalFolder, step, ".cut", token); return true; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>
    /// Something came out of the trash or went into it again. Older steps know it by its place there: they have to learn that it is back,
    /// or its new place, or their Undo would look for something that is not there.
    /// </summary>
    private void TellOlder(IReadOnlyList<Done> actions, IEnumerable<Done> undone, StoredStep? mine)
    {
        foreach (var action in actions)
            if (action.What == Did.Restored) Change(a => a.What == Did.Trashed && a.Other == action.Path ? a with { What = Did.Back } : null);
        foreach (var one in undone)
            if (one.What == Did.Restored && actions.LastOrDefault(a => a.What == Did.Trashed && a.Path == one.Other) is { } again)
                Change(a => a.What == Did.Back && a.Other == one.Path ? a with { What = Did.Trashed, Other = again.Other } : null);

        // Only one step, the next one in the direction in which we go: the trash may have used the same name again.
        void Change(Func<Done, Done?> change)
        {
            lock (_gate)
            {
                var waiting = _all.Where(j => j.Step != null && !j.HasBegun).Select(j => j.Step!);
                var (first, second) = mine?.ForRedo == true ? (_redo, _undo) : (_undo, _redo);
                foreach (var step in waiting.Concat(first.AsEnumerable().Reverse()).Concat(_interrupted.Select(i => i.Step)).Concat(second.AsEnumerable().Reverse()).Where(s => s != mine).ToList())
                    for (int i = step.Actions.Count - 1; i >= 0; i--)
                    {
                        if (change(step.Actions[i]) is not { } now) continue;
                        step.Actions = [.. step.Actions[..i], now, .. step.Actions[(i + 1)..]];
                        try { Journal.SaveAgain(step); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                        return;
                    }
            }
        }
    }

    /// <summary>A deletion of which everything was put back needs no Undo any more. It only waits while the putting back can be undone itself.</summary>
    private void DropEmpty(Job? me)
    {
        var gone = new List<StoredStep>();
        lock (_gate)
        {
            if (_all.Any(j => j != me && j.Step != null && !j.IsFinished)) return;
            foreach (var list in new[] { _undo, _redo })
                while (list.Count > 0 && list[^1].Actions.All(a => a.What == Did.Back)) { gone.Add(list[^1]); list.RemoveAt(list.Count - 1); }
        }
        foreach (var one in gone) Forget(one.File);
    }

    private static void Forget(string? file)
    {
        if (file == null) return;
        try { File.Delete(file); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // ---- Running ----

    private void Run(Job job, Job? before)
    {
        Journal? journal = null;
        Worker? worker = null;
        var end = JobState.Done;
        bool driveIsGone = false;
        try
        {
            Ready.Wait();
            // Quick jobs one after another, in the order they were asked for. One that takes longer, or has become a long one, lets the others by.
            before?.LeftLane.Wait(2000, job.Token);
            before = null;
            job.Check();
            string? undoes = job.Step?.File is { } file ? Path.GetFileName(file) : null;
            journal = new Journal(Options.JournalFolder, job.Kind, job.Step?.Kind ?? job.Kind, job.Kind == JobKind.Undo, job.Work, undoes, Options.IsCut);
            worker = new Worker(this, job, journal);
            foreach (var (path, isNew) in job.Accepted) journal.Folder("", path, isNew, false);
            foreach (var done in job.Before) worker.Adopt(done);
            Forget(job.ContinuesFile);
            lock (_gate) job.HasBegun = true;
            worker.Run();
        }
        catch (OperationCanceledException) { end = JobState.Canceled; }
        catch (StoppedException) { driveIsGone = true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { job.Add(new Problem(job.CurrentPath ?? job.FromFolder ?? "", (e as DiskException)?.Kind ?? ProblemKind.Other, null, e.Message)); }
        catch (Exception e)
        {
            // A mistake in this library must not take the app with it, nor hide.
            job.Add(new Problem(job.CurrentPath ?? "", ProblemKind.Other, null, e.ToString()));
        }
        worker?.Dispose();
        if (Options.IsCut?.Invoke() == true) { journal?.Dispose(); job.Finish(JobState.Canceled); return; }
        try
        {
            if (worker != null)
            {
                job.NotDone = worker.Rest;
                job.EmptyFolders = worker.Leftover;
                foreach (var (path, isNew) in worker.Folders) job.Accepted[path] = isNew;
                job.Arrived.UnionWith(Targets(worker.Actions));
                TellOlder(worker.Actions, job.Step == null ? [] : worker.Undone.Select(i => job.Step.Actions[i]), job.Step);
                if (end != JobState.Canceled || !SaveForLater(job, worker, journal!.Token)) Conclude(job, worker, journal!.Token);
                DropEmpty(job);
            }
            else if (job.Step != null) lock (_gate) (job.Kind == JobKind.Undo ? _undo : _redo).Add(job.Step);
            else
            {
                job.NotDone = [.. job.Work];
                if (!SaveForLater(job, null, null) && job.ContinuesFile != null)
                {
                    // Canceled before it could go on. What was done before the cut can still be undone.
                    var done = new StoredStep { Kind = job.Kind, Actions = job.Before, StartedUtc = Options.Clock.GetUtcNow().UtcDateTime, Count = Math.Max(1, job.Work.Count), FirstName = Paths.Name(job.Work.FirstOrDefault()?.Source ?? job.Before.FirstOrDefault()?.Path ?? ""), File = job.ContinuesFile };
                    if (done.Actions.Count > 0) Keep(done); else Forget(done.File);
                }
            }
            bool clean = journal?.End(driveIsGone) != false;
            journal?.Dispose();
            if (clean) Forget(journal?.Path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { journal?.Dispose(); }   // the journal stays, and the next start sorts it out
        if (end == JobState.Done && job.Problems.Count > 0) end = JobState.DoneWithProblems;
        lock (_gate) { job.Drives = null; Monitor.PulseAll(_gate); }
        job.LeftLane.Set();
        job.Finish(end);
    }

    /// <summary>Makes the step for Undo out of what was done, and for Undo itself the one for Redo.</summary>
    private void Conclude(Job job, Worker worker, string token)
    {
        var step = job.Step;
        if (step == null)
        {
            if (worker.Actions.Count == 0) return;
            string first = worker.Actions[0].What is Did.Made or Did.Trashed or Did.Back ? worker.Actions[0].Path : worker.Actions[0].Other ?? worker.Actions[0].Path;
            Keep(new StoredStep { Kind = job.Kind, Actions = worker.Actions, StartedUtc = Options.Clock.GetUtcNow().UtcDateTime, Count = Math.Max(1, job.Work.Count), FirstName = job.Kind == JobKind.Restore && job.Work.Count > 0 ? job.Work[0].Name ?? "" : Paths.Name(job.Work.FirstOrDefault()?.Source ?? first) }, token);
            // Something new was done: what was undone before cannot be done again on top of it.
            List<StoredStep> old;
            lock (_gate) { old = [.. _redo]; _redo.Clear(); }
            foreach (var one in old) Forget(one.File);
            return;
        }
        // First the new step, then the old one goes: cut off in between there is one too many, never one too few.
        if (worker.Actions.Count > 0) Keep(new StoredStep { Kind = step.Kind, Actions = worker.Actions, StartedUtc = step.StartedUtc, Count = step.Count, FirstName = step.FirstName, ForRedo = job.Kind == JobKind.Undo }, token);
        var left = step.Actions.Where((_, i) => !worker.Undone.Contains(i)).ToList();
        if (left.Count == 0 || worker.StepIsDead) { Forget(step.File); return; }
        if (worker.Undone.Count == 0) { lock (_gate) (step.ForRedo ? _redo : _undo).Add(step); return; }
        step.Actions = left;
        Keep(step);
    }

    /// <summary>Called by a job that turns out to be a long one. Waits until no other long job works on one of these drives.</summary>
    internal void WaitForDrives(Job job, HashSet<ulong> drives)
    {
        job.LeftLane.Set();
        bool waited = false;
        lock (_gate)
        {
            job.HasDrives = false;   // it may have others from before, and must not hold them while it waits
            job.Drives = drives;
            job.Turn = ++_turn;
            while (_all.Any(o => o != job && o.Drives != null && o.Drives.Overlaps(drives) && Holds(o, job)))
            {
                if (!waited) { waited = true; job.SetState(JobState.Waiting); }
                Monitor.Wait(_gate, 250);
                if (job.Token.IsCancellationRequested) break;
            }
            job.HasDrives = true;
        }
        job.Check();
    }

    /// <summary>A job that is paused or waits for an answer does not keep others from working.</summary>
    private static bool Holds(Job other, Job me) => other.HasDrives ? other.State is not (JobState.Paused or JobState.NeedsAnswer) && !other.IsFinished : other.Turn < me.Turn && other.State != JobState.Paused;

    // ---- Telling ----

    internal void Tell(Job? job, bool state)
    {
        if (Interlocked.Exchange(ref _telling, 1) == 0) try { _tell.Change(state ? 15 : 100, Timeout.Infinite); } catch (ObjectDisposedException) { }
    }

    private long _lastTold;

    private void TellNow()
    {
        long wait = _lastTold + 100 - Environment.TickCount64;
        if (wait > 0) { try { _tell.Change(wait, Timeout.Infinite); } catch (ObjectDisposedException) { } return; }
        _lastTold = Environment.TickCount64;
        Volatile.Write(ref _telling, 0);
        foreach (var job in All) job.Measure();
        Changed?.Invoke();
    }

    /// <summary>Stops what is running or waiting, soon, and waits until every file is in a clean state. The next start offers the rest: see Interrupted.</summary>
    public async ValueTask DisposeAsync()
    {
        lock (_gate) _disposed = true;
        foreach (var job in All) job.EndForNow();
        lock (_gate) Monitor.PulseAll(_gate);
        await Ready.ConfigureAwait(false);
        await Task.WhenAll(All.Select(j => j.Completion)).ConfigureAwait(false);
        await _tell.DisposeAsync().ConfigureAwait(false);
    }

    // ---- After a restart ----

    private void ReadJournal()
    {
        string folder = Options.JournalFolder;
        try
        {
            if (OperatingSystem.IsWindows()) Directory.CreateDirectory(folder);
            else Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);   // it holds names of files
            foreach (string path in Directory.GetFiles(folder).Order(StringComparer.Ordinal))
            {
                try
                {
                    if (long.TryParse(Path.GetFileName(path).Split('-')[0], NumberStyles.None, CultureInfo.InvariantCulture, out long number) && number < DateTime.MaxValue.Ticks) Journal.StartAfter(number);
                    switch (Path.GetExtension(path))
                    {
                        case ".step":
                            if (Journal.Load(path) is { } step) lock (_gate) (step.ForRedo ? _redo : _undo).Add(step);
                            break;
                        case ".cut":
                            if (Journal.Load(path) is { } cut) lock (_gate) _interrupted.Add(new InterruptedJob(this, cut));
                            break;
                        case ".job": Recover(path); break;
                    }
                }
                // One file that cannot be read must not hide the others. It stays where it is.
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or ArgumentException or IndexOutOfRangeException or OverflowException) { }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        DropEmpty(null);
        Tell(null, true);
    }

    private void Recover(string path)
    {
        // A job of another running app has its file open.
        try { using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { } } catch (IOException) { return; }
        if (Journal.ReadLines(path).LastOrDefault()?[0] == "E") { Forget(path); return; }   // it had finished, only the file was left
        var recovery = new Recovery(Options.Disk, Options.Trash, path);
        if (!recovery.Run()) return;   // a drive is not there now: next time
        if (recovery.OnlyLeftovers) { Forget(path); return; }
        var step = recovery.Step;
        // The step was saved already, and only the journal was left.
        bool isSaved = Directory.GetFiles(Options.JournalFolder, "*-" + Path.GetFileNameWithoutExtension(path).Split('-')[1] + ".*").Any(f => Path.GetExtension(f) is ".step" or ".cut");
        if (recovery.Undoes == null) TellOlder(step.Actions, [], null);
        else
        {
            // An Undo that was cut off needs no question: what was taken back can be done again, and the rest can still be undone.
            if (step.Actions.Count > 0 && !isSaved) Keep(step);
            StoredStep? original;
            lock (_gate) original = _undo.Concat(_redo).FirstOrDefault(s => Path.GetFileName(s.File) == recovery.Undoes);
            TellOlder(step.Actions, original?.Actions.Where((a, i) => recovery.Undone.Contains(i) || recovery.IsTakenBack(a)) ?? [], original);
            if (original != null)
            {
                lock (_gate) { _undo.Remove(original); _redo.Remove(original); }
                // In a circle of names both are taken again, so only what was written down tells that this one is back.
                var back = step.Actions.Where(a => a.What is Did.Renamed or Did.Moved).Select(a => (a.Other, a.Path)).ToHashSet();
                original.Actions = [.. original.Actions.Where((a, i) => !recovery.Undone.Contains(i) && !recovery.IsTakenBack(a) && !back.Contains((a.Path, a.Other!)))];
                if (original.Actions.Count > 0) Keep(original); else Forget(original.File);
            }
            Forget(path);
            return;
        }
        if (isSaved || step.Work.Count == 0 && step.Actions.Count == 0) { Forget(path); return; }
        Journal.Save(Options.JournalFolder, step, ".cut");
        Forget(path);
        lock (_gate) _interrupted.Add(new InterruptedJob(this, step));
    }
}
