using System.Diagnostics;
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
    /// <summary>For tests: when the computer was started.</summary>
    internal Func<long>? BootTime { get; init; }
    /// <summary>For how long the thread behind the jobs tries to write a copy that another program has for itself, in milliseconds.</summary>
    internal int Patience { get; init; } = 10_000;
    /// <summary>For tests: before each change in the journal folder. What it throws is as if that change had failed.</summary>
    internal Action? BeforeShelf { get; init; }
}

/// <summary>What Undo or Redo would do. Kind is the kind of the job that is taken back (or done again).</summary>
/// <param name="Count">How many things: see Job.DoneCount.</param>
public sealed record UndoStep(JobKind Kind, int Count, string FirstName)
{
    /// <summary>How many of them are folders. 0 also when that is not known.</summary>
    public int Folders { get; init; }
    /// <summary>The folder it happened in, or that things went to. null: not one folder, or not known.</summary>
    public string? Folder { get; init; }
    /// <summary>Where they came from, when that is another one.</summary>
    public string? From { get; init; }
    public DateTime StartedUtc { get; init; }
}

/// <summary>A job that was cut off when the app or the computer stopped. Nothing is lost: leftovers are removed already,
/// and every original that had not arrived is still in its old place.</summary>
public sealed class InterruptedJob
{
    internal InterruptedJob(FileJobs jobs, StoredStep step) { _jobs = jobs; Step = step; }
    private readonly FileJobs _jobs;
    internal StoredStep Step { get; set; }
    public JobKind Kind => Step.Kind;
    public string? ToFolder => Step.Work.FirstOrDefault()?.ToFolder;
    public DateTime StartedUtc => Step.StartedUtc;
    public IReadOnlyList<string> Sources => [.. Step.Work.Select(w => w.Source)];
    /// <summary>Some of it was deleted or replaced for good, or that had begun. Undo cannot bring that back.</summary>
    public bool HasFinal => Step.HasFinal || Step.Actions.Any(a => a.What == Did.Final);
    // Another app or a command can have answered first: then these three throw InvalidOperationException, and Interrupted does not have it any more.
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
/// The window calls this from its own thread, so nothing here waits for a disk, or for a lock that somebody holds while a disk works (_files). What does wait says so.
/// </summary>
public sealed class FileJobs : IAsyncDisposable
{
    private const int MostSteps = 50;
    private readonly object _gate = new();
    private readonly List<Job> _all = [];
    private readonly Shelf _shelf;
    /// <summary>Held by whoever compares the lists with the folder or changes both. Never waited for with _gate in hand, and with _gate nobody asks the disk.</summary>
    private readonly object _files = new();
    private volatile bool _isRead;
    /// <summary>Whoever holds _files is just changing something. Only read with _files.</summary>
    private bool _isInside;
    /// <summary>The names of the steps that this app has written.</summary>
    private readonly HashSet<string> _ours = [];
    // What the folder says, only the heads; and complete ones that could not be saved. The last one is the next.
    private List<StoredStep> _undo = [], _redo = [];
    private List<InterruptedJob> _interrupted = [];
    private Dictionary<string, (long Modified, long Length)> _seen = [];
    private long _stamp;
    /// <summary>Diaries of dead apps that cannot be sorted out now, because a drive is away.</summary>
    private readonly HashSet<string> _setAside = [];
    private bool _hasOthers, _othersUndo;
    private List<Shelf.Paper> _hidden = [];   // steps that do not count yet: see Refresh
    private Task _cleaning = Task.CompletedTask;
    private FolderWatcher? _watcher;
    private bool _watches;
    private readonly Timer _tell, _lookAtOthers;
    private Job? _lastInLane;
    private long _turn;
    private int _telling;
    private bool _disposed;

    public FileJobs(FileJobsOptions options)
    {
        Options = options;
        _shelf = new Shelf(options.JournalFolder, options.BeforeShelf);
        Behind = new Behind(this);
        _tell = new Timer(_ => TellNow());
        _lookAtOthers = new Timer(_ => LookAtOthers());
        // Started when everything is in its place: its thread and the clocks can be faster than this one.
        Ready = new Task(ReadJournal, TaskCreationOptions.LongRunning);
        Ready.Start(TaskScheduler.Default);
    }

    internal FileJobsOptions Options { get; }
    internal Behind Behind { get; }
    /// <summary>Somebody waits for a disk.</summary>
    internal bool IsBusy { get { lock (_gate) return _all.Any(j => j.Drives != null && j.State is JobState.Counting or JobState.Running or JobState.Checking or JobState.Securing or JobState.Finishing); } }

    /// <summary>Before a drive is ejected: ends when everything that was copied to it is written, and nothing there is read back any more. <paramref name="folder"/>: the drive, or any folder.</summary>
    public Task LetGo(string folder) => Behind.LetGo(Paths.Full(folder));

    /// <summary>It was forgotten already, but now there is something to say.</summary>
    internal void ShowAgain(Job job) { lock (_gate) if (job.IsFinished && !_all.Contains(job)) _all.Add(job); }
    internal void Drop(string file) => Changing(() => _shelf.Delete(file));

    internal Trail NewTrail() => new(Options.JournalFolder, WasOff);

    private readonly object _othersCopies = new();
    private List<(Recovery.HalfCopy Copy, bool IsAlive, bool IsMoved)> _copies = [];
    private long _copiesRead = -1_000_000;

    /// <summary>The same as Behind.WaitForCopiesOf, for what other apps have copied. Their diaries say what the disk may not have yet.</summary>
    /// <param name="begin">Called before it does something that can take a while.</param>
    internal void WriteOthersCopiesOf(string original, Action check, Action begin)
    {
        while (true)
        {
            lock (_othersCopies)
            {
                // Thousands may be deleted at once, and this folder need not be read for each.
                if (Environment.TickCount64 - _copiesRead > 1000)
                {
                    _copies.Clear();
                    foreach (string file in _shelf.OthersDiaries())
                        try
                        {
                            bool isAlive;
                            using (var held = Shelf.Hold(file)) isAlive = held == null;
                            foreach (var copy in Recovery.Unsettled(Journal.ReadLines(Shelf.Text(file)))) if (copy.Size >= 0) _copies.Add((copy, isAlive, Options.Disk.Look(copy.Source) == null));
                        }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or IndexOutOfRangeException) { }
                    _copiesRead = Environment.TickCount64;
                }
                var these = _copies.FindAll(c => c.IsMoved || c.Copy.Source == original || Paths.IsInside(c.Copy.Source, original));
                if (these.Count == 0) return;
                begin();
                // One that is just being copied: until it has its name.
                bool isOpen = these.Any(c => c is { IsAlive: true, IsMoved: false } && Options.Disk.Look(c.Copy.At) != null && Options.Disk.Look(c.Copy.Target) == null);
                if (!isOpen)
                {
                    _copies.RemoveAll(these.Contains);
                    var failed = Behind.WriteNow([.. these.Select(c => c.Copy.Target)]);
                    // Its app makes it again, or the next start does.
                    if (failed.Count > 0 || these.Any(c => c.Copy.IsWrong && !c.IsMoved)) throw new DiskException(ProblemKind.CopyNotSafe, 0, original);
                    return;
                }
                _copiesRead = -1_000_000;
            }
            check();
            Thread.Sleep(50);
        }
    }

    /// <summary>A copy turned out to be wrong and was removed, after its job had ended. Its step must not look for it.</summary>
    internal void NotThere(string? token, string path, Entry entry)
    {
        if (token == null) return;
        Changing(() =>
        {
            StoredStep? head;
            lock (_gate) head = _undo.Concat(_interrupted.Select(i => i.Step)).FirstOrDefault(s => s.Name.Contains("-" + token + "."));
            if (head == null || Whole(head) is not { } step) return 0;   // taken back just now, or by another app
            for (int i = 0; i < step.Actions.Count; i++)
            {
                if (step.Actions[i] is not { What: Did.Made } made || !IsIn(path, made.Path)) continue;
                var digest = made.Digest;
                if (path != made.Path) digest.Take(path[(made.Path.Length + 1)..].Replace(Paths.Separator, '/'), entry);
                List<Done> now = [.. step.Actions];
                if (path == made.Path) now.RemoveAt(i); else now[i] = made with { Digest = digest };
                step.Actions = now;
                if (now.Count == 0) { lock (_gate) _undo.Remove(head); _shelf.Delete(step.File); }
                else if (step.File != null) try { Journal.Save(_shelf, step.File, step); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                break;
            }
            return 0;
        });
    }

    /// <summary>All jobs of this run, oldest first, until ForgetFinished.</summary>
    public IReadOnlyList<Job> All { get { lock (_gate) return [.. _all]; } }
    /// <summary>Something about a job, NextUndo or Interrupted changed, also when another app or a command did it. Gathered, at most 10 times a second, on any thread.</summary>
    public event Action? Changed
    {
        add
        {
            lock (_gate)
            {
                _changed += value;
                if (_watches || _disposed) return;
                _watches = true;
            }
            Ready.ContinueWith(_ => Watch(), TaskScheduler.Default);
        }
        remove { lock (_gate) _changed -= value; }
    }
    private Action? _changed;
    /// <summary>Takes finished jobs out of All.</summary>
    public void ForgetFinished() { foreach (var job in All) Forget(job); }

    internal void Forget(Job job)
    {
        lock (_gate) if (!job.IsFinished || !_all.Remove(job)) return;
        if (job.Report is { } report) lock (_gate) _dropping = _dropping.ContinueWith(_ => Drop(report), TaskScheduler.Default);
        Tell(null, true);
    }
    private Task _dropping = Task.CompletedTask;
    /// <summary>Jobs that were cut off. Known when Ready has ended.</summary>
    public IReadOnlyList<InterruptedJob> Interrupted { get { LookBehind(); lock (_gate) return [.. _interrupted]; } }
    /// <summary>The journal was read and leftovers were removed. Jobs can be started before; they wait for it.</summary>
    public Task Ready { get; }

    // ---- Starting ----

    public Job Copy(IReadOnlyList<string> sources, string toFolder, JobOptions? options = null) => Start(JobKind.Copy, Into(sources, toFolder), options);
    public Job Move(IReadOnlyList<string> sources, string toFolder, JobOptions? options = null) => Start(JobKind.Move, Into(sources, toFolder), options);
    /// <summary>
    /// For files that the app itself has just written into a hidden folder in <paramref name="toFolder"/>, because another program gave their content.
    /// They get their place by a new name, not by a second copy. For everybody it is a Copy: the same questions, and Undo takes them away again.
    /// What is left out stays where it is, and so does the hidden folder: they are the caller's.
    /// </summary>
    public Job Arrive(IReadOnlyList<string> staged, string toFolder, JobOptions? options = null) =>
        Start(new Job(this, JobKind.Copy, Into(staged, toFolder), options ?? new JobOptions()) { TakesOver = true });
    /// <summary>All of them into one new ZIP file. When the name is taken it becomes "Name (2).zip": see Results.</summary>
    /// <param name="name">With ".zip".</param>
    public Job Compress(IReadOnlyList<string> sources, string toFolder, string name)
    {
        string folder = NewItem(toFolder, name).ToFolder!;
        return Start(JobKind.Compress, [.. sources.Select(s => new Item(Paths.Full(s), folder, name))]);
    }
    /// <summary>
    /// Into a ZIP file that is there. A new one is written beside it and checked, and only then the old one goes to the trash. Names that are in it
    /// already are asked about like in a copy, and Undo brings the old one back.
    /// </summary>
    public Job AddToZip(IReadOnlyList<string> sources, string zipPath, JobOptions? options = null)
    {
        zipPath = NoRoot(zipPath);
        return Start(JobKind.AddToZip, [.. sources.Select(s => new Item(Paths.Full(s), Paths.Parent(zipPath), Paths.Name(zipPath)))], options);
    }
    /// <summary>
    /// Everything in these ZIP files, each into a new folder with its name; when there is only one thing in it, that alone. A name that is taken
    /// becomes "Name (2)", unless the options say something else.
    /// </summary>
    /// <param name="toFolder">null: beside the ZIP file.</param>
    public Job Extract(IReadOnlyList<string> archives, string? toFolder = null, JobOptions? options = null) =>
        Start(JobKind.Extract, [.. archives.Select(NoRoot).Select(a => new Item(a, toFolder == null ? Paths.Parent(a) : Paths.Full(toFolder)))], options);
    /// <summary>Only these out of a ZIP file, as if they were copied out of a folder: with the same questions, and Undo takes them away again.</summary>
    /// <param name="inside">Files and folders in it, with "/" between the names.</param>
    public Job Extract(string archive, IReadOnlyList<string> inside, string toFolder, JobOptions? options = null) =>
        Start(JobKind.Extract, [.. inside.Select(name => new Item(NoRoot(archive), Paths.Full(toFolder), name))], options);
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
    public Job Restore(IReadOnlyList<TrashedItem> items)
    {
        // Folders before what was in them, so that this finds its folder and does not take its name.
        static List<Item> Work(IReadOnlyList<TrashedItem> items) => [.. items.Select(OldPlace).OrderBy(w => w.ToFolder?.Count(c => c == Paths.Separator) ?? 0)];
        // To look for the old places takes the disk, so the job does that.
        return Start(new Job(this, JobKind.Restore, Work(items), new JobOptions()) { FindWork = items.All(t => t.From != null) ? null : () => Work(WithOldPlaces(items)) });
    }

    /// <summary>
    /// What is in the trash. Like ITrash.List, and where the system does not tell the old place (Trash on a Mac), the steps for Undo often know it.
    /// Reads the disk: not for the window's own thread.
    /// </summary>
    public IReadOnlyList<TrashedItem> InTrash() => WithOldPlaces(Options.Trash.List());

    private IReadOnlyList<TrashedItem> WithOldPlaces(IReadOnlyList<TrashedItem> items)
    {
        if (items.All(t => t.From != null)) return items;
        var known = new Dictionary<string, (Done Done, DateTime When)>();
        LookNow();
        List<StoredStep> steps;
        lock (_gate) steps = [.. _redo, .. _interrupted.Select(i => i.Step), .. _undo];
        foreach (var step in steps)
            foreach (var done in Whole(step)?.Actions ?? []) if (done.What == Did.Trashed) known[done.Other!] = (done, step.StartedUtc);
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
        if (job.IsReport) return job;
        if (job.IsStep)
        {
            if (job.Step == null) return job;
            // Only what is left of this very step, never the one below it.
            return TakeStep(job.Kind, job.Step.Name) ?? job;
        }
        // What failed in an archive fails again by itself. A new try is all of it once more, under a new name.
        var work = job.Kind is JobKind.Compress or JobKind.Extract or JobKind.AddToZip ? job.Work : job.Problems.Where(p => p.Again != null).Select(p => p.Again!).Concat(job.NotDone).Distinct().ToList();
        return Start(new Job(this, job.Kind, work, job.Options)
        {
            Confirmed = job.Confirmed, SameIsArrived = true, Accepted = job.Accepted, Arrived = job.Arrived, EmptyFolders = [.. job.EmptyFolders], NewContent = job.NewContent, TakesOver = job.TakesOver,
        });
    }

    // ---- Undo ----

    /// <summary>What is known, at once. Another app may have done something meanwhile: that is looked at behind, and Changed comes when it is so. See LookNow.</summary>
    public UndoStep? NextUndo { get { LookBehind(); lock (_gate) return Next(JobKind.Undo) is { } step ? Show(step) : null; } }
    public UndoStep? NextRedo { get { LookBehind(); lock (_gate) return Next(JobKind.Redo) is { } step ? Show(step) : null; } }
    private List<StoredStep> List(JobKind kind) => kind == JobKind.Undo ? _undo : _redo;
    /// <summary>The last one that no job is going to take. Only with _gate.</summary>
    private StoredStep? Next(JobKind kind) => List(kind).FindLast(s => !_all.Any(j => j.Wants == s.Name && j.Step == null && j.Kind == kind && !j.IsFinished));
    private static UndoStep Show(StoredStep step) => new(step.Kind, step.Count, step.FirstName) { Folders = step.FolderCount, Folder = step.Folder, From = step.From, StartedUtc = step.StartedUtc };

    /// <summary>
    /// Takes back what NextUndo says, also something of another app or of the last run. When that is no longer safe the job does nothing and says why, and when
    /// somebody else has taken it meanwhile: see Job.FoundNothing. null: there is nothing.
    /// </summary>
    public Job? Undo() => TakeStep(JobKind.Undo);
    public Job? Redo() => TakeStep(JobKind.Redo);

    /// <param name="only">This one or none.</param>
    private Job? TakeStep(JobKind kind, string? only = null)
    {
        lock (_gate)
        {
            // Undo is still at work and Redo is pressed: what it means is what is being undone just now, and not what is on top of the list yet.
            bool isLater = !_isRead || _all.Any(j => j.IsStep && !j.IsFinished && (j.Kind != kind || j.Step == null && j.Wants == null));
            var next = isLater ? null : Next(kind);
            if (only != null ? next?.Name != only : next == null && !isLater) { LookBehind(); return null; }
            return Start(new Job(this, kind, [], new JobOptions()) { Wants = next?.Name, Newest = List(kind).LastOrDefault()?.Name, OnlyThisStep = only != null, SameIsArrived = true, Items = next?.Count ?? 0 });
        }
    }

    /// <summary>
    /// Another app is doing the opposite, or it has just saved a step for this list and its diary is not gone yet. That one is the last one then, and
    /// whoever took the one before it would find files that are somewhere else. Only from within Changing.
    /// </summary>
    private bool OthersGoBack(JobKind kind) =>
        _hidden.Any(p => Journal.Load(p.File, p.Name, true)?.ForRedo == (kind == JobKind.Redo)) || _othersUndo && _shelf.List()?.Any(p => p.Kind == ".step" && IsOthers(p) && (Journal.Load(p.File, p.Name, true)?.ForRedo ?? false) == (kind == JobKind.Undo)) == true;

    /// <param name="wanted">This one or none. null: the last one.</param>
    /// <param name="newest">The last one when somebody asked for it. When another app has done something since then, the one below that must stay where it is.</param>
    private StoredStep? Claim(JobKind kind, string? wanted = null, string? newest = null)
    {
        StoredStep? next;
        lock (_gate)
        {
            if (wanted != null && List(kind).Any(s => string.CompareOrdinal(s.Name, newest) > 0 && !_ours.Contains(s.Name))) return null;
            next = List(kind).FindLast(s => wanted == null || s.Name == wanted);
        }
        if (next == null) return null;
        if (next.File != null)
        {
            if (_shelf.Claim(next.File) is not { } mine) return null;
            next.File = mine;
        }
        lock (_gate) List(kind).Remove(next);   // it comes back when something of it is left
        next.Newer = _othersUndo ? TheirNewer(next) : [];
        return next;
    }

    /// <summary>
    /// Takes the step that the job is for, as soon as those before it have theirs: WaitForNewer keeps the order after that. A job that was asked for while the opposite was
    /// still at work takes the last one, when all that was asked for before has ended.
    /// </summary>
    private void Choose(Job job)
    {
        while (job.IsStep && job.Step == null)
        {
            bool isTurn = Changing(() =>
            {
                lock (_gate) if (_all.TakeWhile(j => j != job).Any(j => j.IsStep && !j.IsFinished && (job.Wants == null || j.Step == null))) return false;
                if (OthersGoBack(job.Kind)) { if (!job.OnlyThisStep) TakesTheLast(job); return false; }   // what comes of that is the last one then
                job.Step = Claim(job.Kind, job.Wants, job.Newest);
                return true;
            });
            if (isTurn) return;
            job.Check();
            job.Token.WaitHandle.WaitOne(15);
        }
    }

    /// <summary>
    /// Undo was pressed three times, for the last three steps, and now there is a newer one, which the first press takes. Then the others move up as well: whoever still took
    /// the second last would leave the last one out, and find files that are somewhere else.
    /// </summary>
    private void TakesTheLast(Job job)
    {
        lock (_gate)
            foreach (var one in _all.SkipWhile(j => j != job))
                if (one.IsStep && !one.IsFinished && one.Kind == job.Kind && one.Step == null && !one.OnlyThisStep) one.Wants = null;
    }

    /// <param name="step">Claimed, and perhaps only its head: the job reads the rest.</param>
    private Job StartStep(StoredStep step, JobKind kind, bool only = false)
    {
        try { return Start(new Job(this, kind, step.Work, new JobOptions()) { Step = step, OnlyThisStep = only, SameIsArrived = true, Items = step.Count }); }
        catch (ObjectDisposedException) { Changing(() => { GiveBack(step); return 0; }); throw; }
    }

    /// <summary>The same step with all its actions. null: it is damaged, or somebody has just taken it.</summary>
    private static StoredStep? Whole(StoredStep step) => step.File == null || step.Actions.Count > 0 ? step : Journal.Load(step.File, step.Name);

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
        if (step.Kind is JobKind.Compress or JobKind.AddToZip && step.Actions.Any(a => a.What is Did.Made or Did.Final)) left = [];
        // One that came out completely is there under one name.
        if (step.Kind == JobKind.Extract) left = [.. step.Work.Where(w => w.Name != null || !step.Actions.Any(a => a.What == Did.Made && a.From == w.Source))];
        return Start(new Job(this, step.Kind, left, new JobOptions()) { SameIsArrived = true, Accepted = step.Folders, Arrived = Targets(step.Actions), Before = step.Actions, Continues = step, TakesOver = step.TakesOver });
    }

    private static HashSet<string> Targets(IEnumerable<Done> actions) => [.. actions.Where(a => a.What is Did.Made or Did.Carried).Select(a => a.Other ?? a.Path)];

    internal Job? Undo(InterruptedJob interrupted)
    {
        var step = Take(interrupted);
        if (step.Actions.All(a => a.What is Did.Back or Did.Final)) { Changing(() => _shelf.Delete(step.File)); Tell(null, true); return null; }
        // This very step, and not whatever is the last one by then. It is ours from the start: nobody else may take it in between.
        Changing(() =>
        {
            string name = Path.ChangeExtension(step.Name, ".step");
            if (Rename(step, _shelf.Claimed(name))) step.Name = name;
            return 0;
        });
        return StartStep(step, JobKind.Undo, true);
    }

    internal void Forget(InterruptedJob interrupted)
    {
        var step = Take(interrupted);
        Changing(() => { Leave(step); return 0; });
        Tell(null, true);
    }

    /// <summary>What was done of a job that was cut off can still be undone. The rest is not offered any more.</summary>
    private void Leave(StoredStep step)
    {
        if (step.Actions.Count == 0 || step.Actions.All(a => a.What == Did.Final)) { _shelf.Delete(step.File); return; }
        Keep(step, step.Name.Split('-', '.')[1]);
    }

    /// <summary>Takes it for this app alone, as the file says it now.</summary>
    private StoredStep Take(InterruptedJob interrupted)
    {
        return Changing(() =>
        {
            InterruptedJob? one;
            lock (_gate) one = _interrupted.FirstOrDefault(i => i.Step.Name == interrupted.Step.Name);
            if (one != null && (one.Step.File == null || _shelf.Claim(one.Step.File) is { } mine && (one.Step = Journal.Load(mine, one.Step.Name) ?? one.Step) is { } step && (step.File = mine) != null))
            {
                lock (_gate) _interrupted.Remove(one);
                return one.Step;
            }
            return null;
        }) ?? throw new InvalidOperationException("This was answered already.");
    }

    // ---- The folder that all apps share ----

    /// <summary>Changes the lists and the folder together. Nobody else does it at the same time, in this app or another, and what others did is known.</summary>
    private T Changing<T>(Func<T> change)
    {
        lock (_files)
        {
            if (_isInside) return change();   // called from within
            _isInside = true;
            try
            {
                using var alone = _shelf.Lock();
                if (_shelf.Owes) _shelf.PayDebts();
                Refresh(true);
                return change();
            }
            finally { _stamp = 0; _isInside = false; if (_shelf.Owes) LookSoon(_shelf.Patience); }
        }
    }

    /// <summary>
    /// What other apps have done up to now is in NextUndo, NextRedo and Interrupted after this. For a command, which asks only once. After Ready.
    /// Reads the disk, and waits for whoever changes something: not for the window's own thread.
    /// </summary>
    public void LookNow()
    {
        if (!_isRead) return;
        lock (_files) if (!_isInside) Refresh(false);
    }

    /// <summary>The same, on another thread. Who asks while one looks has that one look once more, so a disk that hangs never holds more than one thread.</summary>
    private void LookBehind()
    {
        if (!_isRead || _disposed || Interlocked.Exchange(ref _looking, 2) != 0) return;
        Task.Run(() =>
        {
            do { Volatile.Write(ref _looking, 1); if (!_disposed) LookNow(); }
            while (Interlocked.CompareExchange(ref _looking, 0, 1) != 1);
        });
    }
    private int _looking;

    /// <summary>Makes the lists what the folder says. Only with _files.</summary>
    private void Refresh(bool always)
    {
        long stamp = _shelf.Stamp();
        if (!always && stamp != 0 && stamp == _stamp) return;
        if (_shelf.List() is not { } papers) return;

        // A step counts when the diary of its job is gone: until then the job may still be at it, or was cut off in that moment.
        // (A scanner can keep a finished diary from going away for a moment. Its last line says that all is saved.)
        var unfinished = papers.Where(p => p.Kind == ".job" && p.Owner != _shelf.Session && !_setAside.Contains(p.Name)
            && !(papers.Any(s => s.Kind == ".step" && s.Token == p.Token) && Journal.HasEnded(p.File))).Select(p => p.Token).ToHashSet();
        List<StoredStep> oldUndo, oldRedo; List<InterruptedJob> oldCut;
        lock (_gate) { oldUndo = _undo; oldRedo = _redo; oldCut = _interrupted; }
        var steps = oldUndo.Concat(oldRedo).ToDictionary(s => s.Name);
        var cuts = oldCut.ToDictionary(i => i.Step.Name);
        var now = steps.Values.Where(s => s.File == null).ToList();
        var nowCut = oldCut.Where(i => i.Step.File == null).ToList();
        var seen = new Dictionary<string, (long, long)>();
        foreach (var paper in papers)
        {
            if (paper.Owner != null || unfinished.Contains(paper.Token) || _shelf.IsGoing(paper.File)) continue;
            bool isSame = _seen.TryGetValue(paper.Name, out var look) && look == (paper.Modified, paper.Length);
            if (paper.Kind == ".step")
            {
                var step = isSame && steps.TryGetValue(paper.Name, out var known) ? known : Journal.Load(paper.File, paper.Name, true);
                if (step == null) continue;
                step.File = paper.File;
                now.Add(step);
            }
            else if (paper.Kind == ".cut")
            {
                cuts.TryGetValue(paper.Name, out var one);
                if (one == null || !isSame)
                {
                    if (Journal.Load(paper.File, paper.Name) is not { } step) continue;
                    if (one == null) one = new InterruptedJob(this, step); else one.Step = step;
                }
                nowCut.Add(one);
            }
            seen[paper.Name] = (paper.Modified, paper.Length);
        }
        foreach (var paper in papers) if (long.TryParse(paper.Name.Split('-')[0], out long number) && number < DateTime.MaxValue.Ticks) Journal.StartAfter(number);

        now.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        List<StoredStep> undo = [.. now.Where(s => !s.ForRedo)], redo = [.. now.Where(s => s.ForRedo)];
        bool isNew = !undo.Select(s => s.Name).SequenceEqual(oldUndo.Select(s => s.Name)) || !redo.Select(s => s.Name).SequenceEqual(oldRedo.Select(s => s.Name)) || !nowCut.SequenceEqual(oldCut);
        lock (_gate) { _undo = undo; _redo = redo; _interrupted = nowCut; }
        _seen = seen;
        _stamp = stamp;
        _hidden = [.. papers.Where(p => p.Kind == ".step" && p.Owner == null && unfinished.Contains(p.Token))];
        _hasOthers = papers.Any(IsOthers);
        _othersUndo = papers.Any(p => p.Kind == ".step" && IsOthers(p));
        if (_hasOthers) LookSoon(2000);
        if (isNew) Tell(null, true);
    }

    private bool IsOthers(Shelf.Paper paper) => paper.Owner != null && paper.Owner != _shelf.Session && !(paper.Kind == ".job" && _setAside.Contains(paper.Name));

    private void LookSoon(int wait)
    {
        // Not later than what was asked for before: somebody may refresh all the time.
        long at = Environment.TickCount64 + wait;
        if (_disposed || Volatile.Read(ref _lookAt) <= at) return;
        Volatile.Write(ref _lookAt, at);
        try { _lookAtOthers.Change(wait, Timeout.Infinite); } catch (ObjectDisposedException) { }
    }
    private long _lookAt = long.MaxValue;

    /// <summary>While another app is at work: is it still alive? When it is not, what it was doing is sorted out here and now.</summary>
    private void LookAtOthers()
    {
        Volatile.Write(ref _lookAt, long.MaxValue);
        if (_disposed) return;
        if (!Ready.IsCompleted) { LookSoon(200); return; }
        if (!SomebodyDied()) return;   // when others are there, Refresh has set the clock again
        lock (_gate)
        {
            if (_disposed || !_cleaning.IsCompleted) return;
            // Not in the middle of our own work. New jobs wait for it.
            if (_all.All(j => j.IsFinished || j.IsStep && !j.HasBegun)) _cleaning = Task.Factory.StartNew(SortOut, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
    }

    private bool SomebodyDied()
    {
        return Changing(() => _hasOthers && _shelf.List() is { } papers && papers.Any(p => IsOthers(p) && !(p.Kind == ".job" ? IsRunning(p) : _shelf.IsAlive(p.Owner!))));
    }

    /// <summary>A diary is held open by its job. One that has just gone away had ended well, and there is nothing to sort out.</summary>
    private static bool IsRunning(Shelf.Paper paper)
    {
        using var held = Shelf.Hold(paper.File);
        return held == null;
    }

    private void Watch()
    {
        FolderWatcher? watcher = null;
        try { watcher = new FolderWatcher(Options.JournalFolder, _ => LookBehind()); } catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { }
        lock (_gate) if (!_disposed) { _watcher = watcher; watcher = null; }
        watcher?.Dispose();
        LookBehind();   // for what another app did since the first look
    }

    // The rest of this part is only called from within Changing.

    private string NewName(string? token, string? number = null) => $"{number ?? Journal.NextNumber()}-{token ?? Parts.NewToken()}.step";

    private void Put(StoredStep step)
    {
        lock (_gate)
        {
            var list = step.ForRedo ? _redo : _undo;
            int at = list.FindIndex(s => string.CompareOrdinal(s.Name, step.Name) > 0);
            if (at < 0) list.Add(step); else list.Insert(at, step);
        }
    }

    /// <summary>Puts a step among what can be undone (or done again), in memory and in the folder.</summary>
    /// <param name="token">The job that it comes from: when its journal is still there after a cut, this file says that it had finished.</param>
    private void Keep(StoredStep step, string? token = null, string? number = null)
    {
        // Taking back something that was only deleted for good is no step at all.
        if (step.Actions.All(a => a.What == Did.Final)) { _shelf.Delete(step.File); return; }
        step.Name = NewName(token, number);
        lock (_gate) _ours.Add(step.Name);
        step.WasBack = step.IsBack;
        if (!Rename(step, Path.Combine(_shelf.Folder, step.Name))) step.File = null;   // only in memory then
        Put(step);
        List<StoredStep> gone;
        lock (_gate) { var list = step.ForRedo ? _redo : _undo; gone = list.Count > MostSteps ? list[..^MostSteps] : []; list.RemoveRange(0, gone.Count); }
        foreach (var one in gone) _shelf.Delete(one.File);
    }

    /// <summary>Writes it into a new file. The old one goes after that: cut off in between there is one too many, and FreeClaims sees it by the token. false: it could not be written.</summary>
    private bool Rename(StoredStep step, string to)
    {
        string? old = step.File;
        try { Journal.Save(_shelf, to, step); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        if (old != null && old != to) _shelf.Delete(old);
        return true;
    }

    /// <summary>A claimed step goes back to its place in the list.</summary>
    private void GiveBack(StoredStep step)
    {
        if (step.File != null) step.File = _shelf.Release(step.File);
        if (step.File?.Contains('@') != true) Put(step);
    }

    /// <summary>The app is being closed in the middle of this job, or before it began: the next start offers the rest, as after a cut.</summary>
    private bool SaveForLater(Job job, Worker? worker, string? token)
    {
        if (!job.IsForLater || job.IsStep || job.Kind == JobKind.New || job.NotDone.Count == 0) return false;
        if (worker == null && job.Continues?.File is { } old) { _shelf.Release(old); return true; }   // as if nobody had touched it
        var step = new StoredStep
        {
            Kind = job.Kind, Work = job.NotDone, Actions = worker?.Actions ?? [], Folders = job.Accepted, HasFinal = worker?.HasFinal == true, TakesOver = job.TakesOver,
            StartedUtc = Options.Clock.GetUtcNow().UtcDateTime, Count = Math.Max(1, job.Work.Count), FirstName = Paths.Name(job.Work[0].Source),
        };
        try { Journal.Save(_shelf, Path.Combine(_shelf.Folder, Path.ChangeExtension(NewName(token), ".cut")), step); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        if (step.Actions.Count > 0) EndRedo();
        return true;
    }

    /// <summary>Something new was done: what was undone before cannot be done again on top of it.</summary>
    private void EndRedo()
    {
        List<StoredStep> old;
        lock (_gate) { old = _redo; _redo = []; }
        foreach (var one in old) _shelf.Delete(one.File);
    }

    /// <summary>
    /// Something came out of the trash or went into it again. Older steps know it by its place there: they have to learn that it is back,
    /// or its new place, or their Undo would look for something that is not there. (A step that another app is just working on
    /// is not told. Its Undo says then that the thing is not in the trash.)
    /// </summary>
    /// <param name="mine">The step that was taken back or done again.</param>
    /// <param name="before">Only steps that are older than this: for a job that was cut off some time ago.</param>
    private void TellOlder(IReadOnlyList<Done> actions, IReadOnlyList<Done> undone, StoredStep? mine, string? before = null)
    {
        if (!actions.Concat(undone).Any(a => a.What == Did.Restored)) return;
        List<StoredStep> steps;
        lock (_gate)
        {
            var waiting = _all.Where(j => j.Step != null && !j.HasBegun).Select(j => j.Step!);
            var (first, second) = mine?.ForRedo == true ? (_redo, _undo) : (_undo, _redo);
            steps = [.. waiting.Concat(first.AsEnumerable().Reverse()).Concat(_interrupted.Select(i => i.Step)).Concat(second.AsEnumerable().Reverse()).Where(s => s != mine && (before == null || string.CompareOrdinal(s.Name, before) < 0))];
        }
        var read = new Dictionary<StoredStep, StoredStep?>();
        var changed = new HashSet<StoredStep>();
        foreach (var action in actions)
            if (action.What == Did.Restored) Change(a => a.What == Did.Trashed && a.Other == action.Path ? a with { What = Did.Back } : null);
        foreach (var one in undone)
            if (one.What == Did.Restored && actions.LastOrDefault(a => a.What == Did.Trashed && a.Path == one.Other) is { } again)
                Change(a => a.What == Did.Back && a.Other == one.Path ? a with { What = Did.Trashed, Other = again.Other } : null);
        foreach (var step in changed)
        {
            var whole = read[step]!;
            step.WasBack = whole.IsBack;
            if (step.File == null) continue;
            try { Journal.Save(_shelf, step.File, whole); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        // Only one step, the next one in the direction in which we go: the trash may have used the same name again.
        void Change(Func<Done, Done?> change)
        {
            foreach (var step in steps)
            {
                if (!read.TryGetValue(step, out var whole)) read[step] = whole = Whole(step);
                for (int i = (whole?.Actions.Count ?? 0) - 1; i >= 0; i--)
                {
                    if (change(whole!.Actions[i]) is not { } now) continue;
                    whole.Actions = [.. whole.Actions[..i], now, .. whole.Actions[(i + 1)..]];
                    changed.Add(step);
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
            if (_othersUndo || _all.Any(j => j != me && j.IsStep && !j.IsFinished)) return;
            foreach (var list in new[] { _undo, _redo })
                while (list.Count > 0 && list[^1].WasBack) { gone.Add(list[^1]); list.RemoveAt(list.Count - 1); }
        }
        foreach (var one in gone) _shelf.Delete(one.File);
    }

    // ---- Running ----

    private sealed class NothingLeftException : Exception;

    private void Run(Job job, Job? before)
    {
        Journal? journal = null;
        Worker? worker = null;
        List<Done> halves = [];
        var end = JobState.Done;
        bool driveIsGone = false;
        try
        {
            Ready.Wait();
            Task cleaning;
            lock (_gate) cleaning = _cleaning;
            cleaning.Wait(job.Token);
            // Quick jobs one after another, in the order they were asked for. One that takes longer, or has become a long one, lets the others by.
            before?.LeftLane.Wait(2000, job.Token);
            before = null;
            job.Prepare();
            Choose(job);
            if (job.IsStep && job.Step == null) throw new NothingLeftException();
            WaitForNewer(job);
            job.Check();
            if (job.Step is { } step && !Changing(() => { lock (_gate) job.HasBegun = true; return Fill(step); }))
            {
                job.Add(new Problem(step.FirstName, ProblemKind.Other, null, "What was written down about this step is damaged."));
                Changing(() => _shelf.Delete(step.File));
                throw new StoppedException();
            }
            Journal Begin() => new(Options.JournalFolder, job.Kind, job.Step?.Kind ?? job.Kind, job.Kind == JobKind.Undo, job.Work, job.Step?.File == null ? null : job.Step.Name, Options.IsCut, _shelf.Session, job.TakesOver, Options.BootTime?.Invoke());
            // Elsewhere a file is there for a moment before it is held, and somebody could take the job for a dead one.
            journal = OperatingSystem.IsWindows() ? Begin() : Changing(Begin);
            if (job.Step != null) journal.Undoing(job.Step.Actions.Count);
            if (job.Continues != null) journal.TakesOver(job.Continues.Name);
            worker = new Worker(this, job, journal);
            foreach (var (path, isNew) in job.Accepted) journal.Folder("", path, isNew, false);
            foreach (var done in job.Before) worker.Adopt(done);
            halves = Halves(job.Step);
            journal.Joins(halves);
            if (job.Continues != null) { Changing(() => _shelf.Delete(job.Continues.File)); journal.HasTakenOver(); }
            worker.Run();
        }
        catch (OperationCanceledException) { end = JobState.Canceled; }
        catch (NothingLeftException) { job.FoundNothing = true; }   // or the opposite did not work, so there is nothing to do
        catch (StoppedException) { driveIsGone = true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { job.Add(new Problem(job.CurrentPath ?? job.FromFolder ?? "", (e as DiskException)?.Kind ?? ProblemKind.Other, null, e.Message)); }
        catch (Exception e)
        {
            // A mistake in this library must not take the app with it, nor hide.
            job.Add(new Problem(job.CurrentPath ?? "", ProblemKind.Other, null, e.ToString()));
        }
        worker?.Dispose();
        try { if (halves.Count > 0) Join(worker!.Actions, halves, [.. job.Step!.Actions.Where((_, i) => !worker.Undone.Contains(i))]); }
        catch (Exception e) { job.Add(new Problem(job.CurrentPath ?? "", ProblemKind.Other, null, e.ToString())); }
        var late = worker?.Late;
        void Hand() { if (late != null) Behind.Add(late, true); }
        if (Options.IsCut?.Invoke() == true) { journal?.Dispose(); job.Finish(JobState.Canceled, late != null); Hand(); return; }
        bool outlives = false;
        try
        {
            if (worker != null)
            {
                job.NotDone = worker.Rest;
                // Of a folder on another drive some may be back while the rest was left out.
                if (job.Step is { } taken && (worker.Undone.Any(i => !worker.Lost.Contains(i) && taken.Actions[i].What is not (Did.Back or Did.Final)) || worker.Actions.Any(a => a.What == Did.Carried)))
                    job.TakenBack = Show(taken);
                job.HasChanged = worker.Actions.Count > 0;
                (job.DoneCount, job.DoneFolders) = job.Step is { } its ? (its.Count, its.FolderCount) : worker.Sum() is { } sum ? (sum.Count, sum.Folders) : (0, 0);
                job.CanUndo = !job.IsStep && worker.Actions.Any(a => a.What is not (Did.Back or Did.Final));
                job.EmptyFolders = worker.Leftover;
                foreach (var (path, isNew) in worker.Folders) job.Accepted[path] = isNew;
                job.Arrived.UnionWith(Targets(worker.Actions));
            }
            else job.NotDone = job.IsStep ? [] : [.. job.Work];
            Changing(() =>
            {
                if (worker != null)
                {
                    TellOlder(worker.Actions, job.Step == null ? [] : [.. worker.Undone.Select(i => job.Step.Actions[i])], job.Step);
                    if (end != JobState.Canceled || !SaveForLater(job, worker, journal!.Token)) Conclude(job, worker, journal!.Token);
                    if (job.Continues != null) _shelf.Delete(job.Continues.File);   // when that did not work before
                    DropEmpty(job);
                }
                else if (job.Step != null) { if (!driveIsGone) GiveBack(job.Step); }
                // Canceled before it could go on. What was done before the cut can still be undone.
                else if (!SaveForLater(job, null, null) && job.Continues != null) Leave(job.Continues);
                return 0;
            });
            bool clean = journal?.End(driveIsGone) != false && Options.IsCut?.Invoke() != true;   // who is dead renames and deletes nothing
            if (clean && late != null) { outlives = true; Changing(() => { journal!.Outlive(); return 0; }); }
            else
            {
                journal?.Dispose();
                if (clean && !_shelf.Delete(journal?.Path)) LookSoon(_shelf.Patience);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { journal?.Dispose(); }   // the journal stays, and the next start sorts it out
        if (end == JobState.Done && job.Problems.Count > 0) end = JobState.DoneWithProblems;
        lock (_gate) { job.Drives = null; Monitor.PulseAll(_gate); }
        job.LeftLane.Set();
        // First, so that who sees the end of the job and ejects the drive finds it there.
        if (outlives) Behind.Add(late!, false);
        job.Finish(end, outlives);
        if (outlives) Hand(); else if (late != null) Behind.Abandon(late);
        if (job is { TakesOver: true, Results.Count: > 0 }) Behind.Write(job.Results);
    }

    /// <summary>Makes the step for Undo out of what was done, and for Undo itself the one for Redo.</summary>
    private void Conclude(Job job, Worker worker, string token)
    {
        var step = job.Step;
        if (step == null)
        {
            if (worker.Actions.Count == 0) return;
            string first = worker.Actions[0].What is Did.Made or Did.Trashed or Did.Back ? worker.Actions[0].Path : worker.Actions[0].Other ?? worker.Actions[0].Path;
            var sum = worker.Sum();
            // It went on after a cut, and what was done before that is not among these.
            if (sum is { } now && job.Before.Count > 0 && now.Count < job.Work.Count) sum = null;
            Keep(new StoredStep { Kind = job.Kind, Actions = worker.Actions, StartedUtc = Options.Clock.GetUtcNow().UtcDateTime, Count = Math.Max(1, sum?.Count ?? job.Work.Count), FolderCount = sum?.Folders ?? 0, FirstName = sum?.First ?? (job.Kind == JobKind.Restore && job.Work.Count > 0 ? job.Work[0].Name ?? "" : Paths.Name(job.Work.FirstOrDefault()?.Source ?? first)), Folder = job.ToFolder ?? job.FromFolder, From = job.ToFolder == null ? null : job.FromFolder }, token);
            EndRedo();
            return;
        }
        // First the new step, then the old one goes: cut off in between there is one too many, never one too few.
        bool onlyCleanedUp = false;
        // The step that it is half of can still do it all.
        if (step.HalfOf != null && worker.Actions.All(a => a.What is Did.Carried or Did.Emptied)) lock (_gate) onlyCleanedUp = _undo.Concat(_redo).Any(s => s.Name == step.HalfOf);
        var left = step.Actions.Where((_, i) => !worker.Undone.Contains(i)).ToList();
        if (!onlyCleanedUp)
        {
            var now = new StoredStep { Kind = step.Kind, Actions = worker.Actions, StartedUtc = step.StartedUtc, Count = step.Count, FolderCount = step.FolderCount, FirstName = step.FirstName, Folder = step.Folder, From = step.From, ForRedo = job.Kind == JobKind.Undo };
            var half = Split(now, step, left);
            // The half is written first, because the token of the other one says that all is saved. But it was done last, so its number is higher.
            string number = Journal.NextNumber();
            if (half.Count > 0) KeepHalf(half, step, now.ForRedo);
            if (now.Actions.Count > 0) Keep(now, token, number);
        }
        // One that can never be taken back must not block the older ones. While a newer one is still there it may only have come too early.
        bool isNext;
        lock (_gate) isNext = !(step.ForRedo ? _redo : _undo).Any(s => string.CompareOrdinal(s.Name, step.Name) > 0);
        if (left.Count == 0 || worker.StepIsDead && isNext) { if (left.Count == 0) DropHalf(step); _shelf.Delete(step.File); return; }
        if (worker.Undone.Count > 0) Shorten(step, left);
        GiveBack(step);
    }

    /// <summary>What an Undo of this step had carried only half when it was cut off.</summary>
    /// <param name="unchanged">Only what nobody has changed since.</param>
    private List<Done> Halves(StoredStep? step, bool unchanged = true)
    {
        if (step == null) return [];
        List<StoredStep> halves = [];
        Changing(() => { lock (_gate) halves = [.. _undo.Concat(_redo).Where(s => s.HalfOf == step.Name)]; halves = [.. halves.Select(Whole).OfType<StoredStep>()]; return 0; });
        return [.. halves.SelectMany(s => s.Actions).Where(a => { if (!unchanged) return true; try { return Digest.Of(Options.Disk, a.Other!) is { } now && now.Equals(a.Digest); } catch (DiskException) { return false; } })];
    }

    /// <summary>
    /// The second try only wrote down the files that it still found at the old place. When the whole folder has arrived, that is one action for
    /// all of it, as if nothing had been cut off. Otherwise doing it again would leave behind what the first try had brought.
    /// </summary>
    /// <param name="left">What of the step is still to be taken back.</param>
    private void Join(List<Done> actions, List<Done> halves, List<Done> left)
    {
        foreach (var half in halves)
        {
            if (left.Any(a => a.Path == half.Other && a.Other == half.Path)) continue;
            try
            {
                if (Options.Disk.Look(half.Path) != null || Digest.Of(Options.Disk, half.Other!) is not { } digest) continue;
                int at = actions.FindIndex(IsPart);
                actions.RemoveAll(IsPart);
                actions.Insert(at < 0 ? actions.Count : at, half with { Digest = digest });
            }
            catch (DiskException) { }
            bool IsPart(Done a) => a.What is Did.Carried or Did.Emptied && IsIn(a.Path, half.Path) && (a.Other == null || IsIn(a.Other, half.Other!));
        }
    }

    /// <summary>
    /// For an Undo that ended too early: what was copied, but not yet removed where it was, goes out of what it did. The original step does all
    /// of that when it is taken again. The other way only cleans up: see KeepHalf.
    /// </summary>
    private List<Done> Split(StoredStep did, StoredStep? original, List<Done> left)
    {
        var half = new List<Done>();
        if (original == null) return half;
        var earlier = Halves(original, false);
        foreach (var a in left.Where(a => a.What == Did.Carried))
        {
            var parts = did.Actions.Where(b => b.What is Did.Carried or Did.Emptied && IsIn(b.Path, a.Other!) && (b.Other == null || IsIn(b.Other, a.Path))).ToList();
            // This may be the second time that it was cut off: then it is still about the whole of it, also when this time had not come so far.
            var old = earlier.Find(b => b.Path == a.Other && b.Other == a.Path);
            if (parts.Count == 0) { if (old != null) half.Add(old); continue; }
            var top = parts.Find(b => b.What == Did.Carried && b.Path == a.Other && b.Other == a.Path) ?? old;
            if (top == null) continue;
            try { if (Digest.Of(Options.Disk, a.Path) is { } digest) half.Add(top with { Digest = digest }); else continue; } catch (DiskException) { continue; }
            did.Actions = [.. did.Actions.Except(parts)];
        }
        return half;
    }

    /// <summary>In place of an earlier one, which goes when this one is there.</summary>
    private void KeepHalf(List<Done> half, StoredStep original, bool forRedo, string? number = null)
    {
        var old = HalvesOf(original);
        Keep(new StoredStep { Kind = original.Kind, Actions = half, StartedUtc = original.StartedUtc, Count = original.Count, FolderCount = original.FolderCount, FirstName = original.FirstName, Folder = original.Folder, From = original.From, ForRedo = forRedo, HalfOf = original.Name }, null, number);
        Drop(old);
    }

    private static bool IsIn(string path, string folder) => path == folder || path.StartsWith(folder + Paths.Separator, StringComparison.Ordinal);

    /// <summary>The whole is done now, so there is nothing to clean up any more. Always before the whole itself goes: cut off in between, nobody
    /// would know any more that the half can go too, and it would stand in the list with nothing to do.</summary>
    private void DropHalf(StoredStep whole) => Drop(HalvesOf(whole));

    private List<StoredStep> HalvesOf(StoredStep whole) { lock (_gate) return [.. _undo.Concat(_redo).Where(s => s.HalfOf == whole.Name)]; }

    private void Drop(List<StoredStep> gone)
    {
        lock (_gate) { _undo.RemoveAll(gone.Contains); _redo.RemoveAll(gone.Contains); }
        foreach (var one in gone) _shelf.Delete(one.File);
    }

    private void Shorten(StoredStep step, List<Done> left)
    {
        step.Actions = left;
        step.WasBack = step.IsBack;
        if (step.File == null) return;
        try { Journal.Save(_shelf, step.File, step); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Reads the actions of a claimed step. false: it is damaged.</summary>
    private static bool Fill(StoredStep step)
    {
        if (step.File == null) return true;
        if (Journal.Load(step.File, step.Name) is not { } whole) return false;
        (step.Actions, step.HasFinal) = (whole.Actions, whole.HasFinal);
        return true;
    }

    /// <summary>
    /// What was done last is taken back first, whoever has taken it. When a newer step is still at work, in this app or another, the older one
    /// waits: it would find files that are not back yet, and nothing would come of it. When that other app dies, its step is the last one again,
    /// and it is taken instead of the older one. When somebody there said no, that was the answer, and the older one goes on.
    /// </summary>
    private void WaitForNewer(Job job)
    {
        if (job.Step is not { } step) return;
        bool Newer(string name) => string.CompareOrdinal(name, step.Name) > 0;
        while (true)
        {
            var theirs = TheirNewer(step);
            foreach (var (name, owner) in theirs) step.Newer[name] = owner;
            bool ours;
            lock (_gate) ours = _all.Any(j => j.Step != null && !j.IsFinished && Newer(j.Step.Name));
            if (!ours && theirs.Count == 0)
            {
                if (step.Newer.Count == 0 || job.OnlyThisStep || !Changing(Swap)) return;
                if (job.Step is not { } next) throw new NothingLeftException();
                step = next;
                continue;
            }
            job.Check();
            job.Token.WaitHandle.WaitOne(10);
        }
        bool Swap()
        {
            List<string> owners = [];
            lock (_gate) foreach (var s in step.ForRedo ? _redo : _undo) if (step.Newer.TryGetValue(s.Name, out string? owner)) owners.Add(owner);
            if (owners.TrueForAll(_shelf.IsAlive)) return false;
            GiveBack(step);
            job.Step = Claim(job.Kind);
            return true;
        }
    }

    /// <summary>What other apps are working on, dead ones too: that is sorted out soon.</summary>
    private Dictionary<string, string> TheirNewer(StoredStep step) => step.File == null ? [] :
        (_shelf.List() ?? []).Where(p => p.Owner != null && p.Owner != _shelf.Session && p.Kind == ".step" && string.CompareOrdinal(p.Name, step.Name) > 0).DistinctBy(p => p.Name).ToDictionary(p => p.Name, p => p.Owner!);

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
        _changed?.Invoke();
    }

    /// <summary>Stops what is running or waiting, soon, and waits until every file is in a clean state. The next start offers the rest: see Interrupted.</summary>
    /// <remarks>
    /// Usually over in a moment. The disk is waited for at most 2 s behind the jobs, and 2 s for another app that has the list. But one call of the system cannot be cut
    /// short, and with a server that hangs that can take a minute. To end the app then is safe: it is what a crash is.
    /// </remarks>
    public ValueTask DisposeAsync()
    {
        lock (_gate) _disposed = true;
        foreach (var job in All) job.EndForNow();
        lock (_gate) Monitor.PulseAll(_gate);
        return new(Task.Run(CloseAsync));
    }

    private async Task CloseAsync()
    {
        FolderWatcher? watcher;
        lock (_gate) { watcher = _watcher; _watcher = null; }
        watcher?.Dispose();
        await Ready.ConfigureAwait(false);
        await _cleaning.ConfigureAwait(false);
        await Task.WhenAll(All.Select(j => j.Completion)).ConfigureAwait(false);
        Behind.Dispose();
        await _dropping.ConfigureAwait(false);
        await _lookAtOthers.DisposeAsync().ConfigureAwait(false);
        await _tell.DisposeAsync().ConfigureAwait(false);
        lock (_files) _shelf.Dispose();
    }

    // ---- After a cut ----

    private void ReadJournal()
    {
        string folder = Options.JournalFolder;
        try
        {
            if (OperatingSystem.IsWindows()) Directory.CreateDirectory(folder);
            else Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);   // it holds names of files
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
        ReadReports();
        SortOut();
        _isRead = true;
        // The system needs a moment to close the files of an app that was killed just now, and until then that looks like one that is still at
        // work. A command that is started right after has only this one look, so it takes a little longer.
        // Looks are counted, not only time: on a busy computer all of the time can pass between two of them.
        var clock = Stopwatch.StartNew();
        for (int looks = 0; _hasOthers && !_disposed && (looks < 15 || clock.ElapsedMilliseconds < 250); looks++, Thread.Sleep(10))
            if (SomebodyDied()) SortOut();
    }

    /// <summary>Brings into order what apps have left behind that do not run any more. Several apps may do this at once: each diary is held by one.</summary>
    private void SortOut()
    {
        try
        {
            foreach (var paper in _shelf.List() ?? [])
            {
                if (paper.Kind != ".job" || paper.Owner == _shelf.Session) continue;
                // On this side of the lock a new diary is held as soon as it can be seen.
                using var held = Changing(() => Shelf.Hold(paper.File));
                if (held == null) continue;   // a job of another running app
                bool? isDone = false;
                // One file that cannot be read must not hide the others. It stays where it is.
                try { isDone = Recover(paper, held); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or ArgumentException or IndexOutOfRangeException or OverflowException) { }
                lock (_files) if (isDone == false) _setAside.Add(paper.Name);
            }
            Changing(FreeClaims);
            Changing(() => { DropEmpty(null); return 0; });
            foreach (string file in _shelf.Late()) Behind.Add(() => SortOutLate(file));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        Tell(null, true);
    }

    /// <summary>Steps that a dead app had taken can be taken again. Not while its diary is still there: somebody is just sorting that out, and it says how far the app had come.</summary>
    private int FreeClaims()
    {
        if (_shelf.List() is not { } papers) return 0;
        var diaries = papers.Where(p => p.Kind == ".job" && !_setAside.Contains(p.Name)).Select(p => p.Owner).ToHashSet();
        foreach (var paper in papers)
        {
            if (paper.Kind == ".job" || paper.Owner == null || diaries.Contains(paper.Owner) || _shelf.IsAlive(paper.Owner)) continue;
            // Cut off while a ".cut" became a ".step": the step is written, and only the old file was left.
            if (paper.Kind == ".cut" && papers.Any(p => p.Kind == ".step" && p.Token == paper.Token)) _shelf.Delete(paper.File);
            else _shelf.Release(paper.File);
        }
        _shelf.Tidy(papers);
        Refresh(true);
        return 0;
    }

    private bool WasOff(List<string[]> lines) => lines.Count > 0 && Journal.WasOff(lines[0], Options.BootTime?.Invoke() ?? Journal.BootTime());

    /// <summary>
    /// Copies that a power cut may have left torn, and that cannot be mended. The person has to know which ones: they stay on a paper of their own, and are
    /// shown as a job that has ended with problems, at each start until somebody has seen it.
    /// </summary>
    private void Report(IReadOnlyList<Problem> problems, string diary)
    {
        if (problems.Count == 0) return;
        string paper = Path.ChangeExtension(diary, ".report");
        Changing(() => { _shelf.Write(paper, string.Concat(problems.Select(p => Journal.Encode(p.Kind.ToString(), p.Path)))); return 0; });
        Show(problems, paper);
    }

    private void ReadReports()
    {
        foreach (string paper in _shelf.Reports())
            try { Show([.. Journal.ReadLines(Shelf.Text(paper)).Select(f => new Problem(f[1], Enum.Parse<ProblemKind>(f[0])))], paper); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or IndexOutOfRangeException) { }
    }

    private void Show(IReadOnlyList<Problem> problems, string paper)
    {
        // Somebody may have deleted such a copy since, or made it anew.
        var job = new Job(this, JobKind.Copy, [], new JobOptions()) { Report = paper };
        foreach (var problem in problems) if (problem.Kind != ProblemKind.MayBeTorn || Folder.Get(problem.Path) != null) job.Add(problem);
        if (job.Problems.Count == 0) { Drop(paper); return; }
        job.Finish(JobState.Done);
        lock (_gate) _all.Add(job);
        Tell(job, true);
    }

    /// <summary>A copy had ended well and its app is gone, but not everything was certainly on the disk. If the power was not gone since then, the system still has it all.</summary>
    private void SortOutLate(string file)
    {
        using var held = Shelf.Hold(file);
        if (held == null) return;   // that app is alive
        var lines = Journal.ReadLines(held);
        bool wasOff = WasOff(lines);
        var open = new Dictionary<int, bool>();
        // For what follows here, and for the next start if it does not get that far.
        void Note()
        {
            string[] line = Journal.Settling(lines.Count(l => l[0] == "P"), open);
            if (lines[^1].SequenceEqual(line)) return;
            held.Write(System.Text.Encoding.UTF8.GetBytes(Journal.Encode(line)));
            held.Flush(true);
            lines.Add(line);
        }
        if (!wasOff)
        {
            var trail = NewTrail();
            var fresh = Recovery.Unsettled(lines);
            var failed = Behind.WriteNow([.. fresh.Where(p => !p.IsWrong).SelectMany(p => trail.From(p.Target))]).ToLookup(f => f.Path, f => f.Kind);
            foreach (var part in fresh)
            {
                var kinds = trail.From(part.Target).SelectMany(at => failed[at]).ToList();
                open[part.Number] = part.IsWrong || kinds.Any(k => k != ProblemKind.Locked);
            }
            Note();
            // That the disk takes it now proves nothing: it may have said no already, to an app that did not live to write that down, and some systems say it once only.
            // So what is really there is compared with the original.
            bool later = false;
            try
            {
                foreach (var part in fresh)
                    if (!open[part.Number])
                        if (Behind.IsThere(part, trail) is not { } isThere) continue;
                        else if (isThere) open.Remove(part.Number);
                        else open[part.Number] = true;
            }
            catch (Behind.LaterException) { later = true; }
            Note();
            // Somebody needs the disk now. What is done is written down, and the rest comes after that.
            if (later) { Behind.Add(() => { Thread.Sleep(50); SortOutLate(file); }); return; }
        }
        if (wasOff || open.ContainsValue(true))
        {
            var recovery = new Recovery(Options.Disk, Options.Trash, lines, held, wasOff, NewTrail());
            if (!recovery.Run()) return;
            Report(recovery.Problems, file);
            foreach (int number in open.Where(o => o.Value).Select(o => o.Key).ToList()) open.Remove(number);
        }
        // Somebody has these for themselves. The diary stays, and the next start tries again.
        if (open.Count > 0) { Note(); return; }
        Drop(file);
    }

    /// <summary>The job of a dead app is sorted out, but its copies are not certainly on the disk. That goes on behind, with a diary of its own (SortOutLate), so that nothing can come between.</summary>
    private void KeepLate(List<string[]> lines, Shelf.Paper paper)
    {
        if (Recovery.Unsettled(lines).Count == 0) return;
        string late = Path.ChangeExtension(paper.File, ".late");
        Changing(() => { _shelf.Write(late, string.Concat(lines.Append(["E"]).Select(l => Journal.Encode(l)))); return 0; });
    }

    /// <summary>false: not in this run. null: soon, another app has something of it in hand.</summary>
    private bool? Recover(Shelf.Paper paper, FileStream held)
    {
        var lines = Journal.ReadLines(held);
        // It had finished, only the file was left. Or it was just about to get its other name (Journal.Outlive).
        var loose = lines.Any(l => l[0] == "E") ? Recovery.Unsettled(lines) : null;
        if (loose != null && (loose.Count == 0 || !WasOff(lines)))
        {
            KeepLate(lines, paper);
            _shelf.Delete(paper.File);
            return true;
        }
        if (lines.FirstOrDefault(l => l[0] == "O")?[1] is { } continues)
        {
            var old = _shelf.List()?.FirstOrDefault(p => p.Name == continues);
            if (lines.Any(l => l[0] == "o")) { if (old != null) Changing(() => _shelf.Delete(old.File)); }
            else if (old != null) { _shelf.Delete(paper.File); return true; }   // it had not begun, and that file says it all
        }
        var recovery = new Recovery(Options.Disk, Options.Trash, lines, held, WasOff(lines), NewTrail());
        if (!recovery.Run()) return false;   // a drive is not there now: next time
        Report(recovery.Problems, paper.File);
        if (!WasOff(lines)) KeepLate(lines, paper);
        if (recovery.OnlyLeftovers) { _shelf.Delete(paper.File); return true; }
        var step = recovery.Step;
        string number = paper.Name.Split('-')[0];
        return Changing<bool?>(() =>
        {
            var papers = _shelf.List() ?? [];
            // The step was saved already, and only the journal was left.
            bool isSaved = papers.Any(p => p.Kind != ".job" && p.Token == paper.Token);
            if (recovery.Undoes == null)
            {
                if (!isSaved && (step.Work.Count > 0 || step.Actions.Count > 0))
                {
                    TellOlder(step.Actions, [], null, paper.Name);
                    step.Name = $"{number}-{paper.Token}.cut";
                    Journal.Save(_shelf, Path.Combine(_shelf.Folder, step.Name), step);
                }
            }
            else
            {
                // An Undo that was cut off needs no question: what was taken back can be done again, and the rest can still be undone.
                var at = papers.FirstOrDefault(p => p.Name == recovery.Undoes);
                if (at?.Owner is { } owner && _shelf.IsAlive(owner)) return null;
                var original = at == null ? null : Journal.Load(at.File, at.Name);
                List<Done> left = [];
                if (original != null)
                {
                    // The numbers are about how it was. It may be shorter already.
                    bool counts = recovery.UndoesCount < 0 || recovery.UndoesCount == original.Actions.Count;
                    // In a circle of names both are taken again, so only what was written down tells that this one is back.
                    var back = step.Actions.Where(a => a.What is Did.Renamed or Did.Moved).Select(a => (a.Other, a.Path)).ToHashSet();
                    left = [.. original.Actions.Where((a, i) => !(counts && recovery.Undone.Contains(i)) && !recovery.IsTakenBack(a) && !back.Contains((a.Path, a.Other!)))];
                }
                if (!isSaved)
                {
                    var before = Halves(original, false).Where(a => recovery.Joins.Contains((a.Path, a.Other!))).ToList();
                    var half = Split(step, original, left);
                    Join(step.Actions, before, left);
                    TellOlder(step.Actions, [.. original?.Actions.Except(left) ?? []], original, paper.Name);
                    if (original != null) (step.Count, step.FolderCount, step.FirstName, step.StartedUtc, step.Folder, step.From) = (original.Count, original.FolderCount, original.FirstName, original.StartedUtc, original.Folder, original.From);
                    else if (step.FirstName == "" && step.Actions.Count > 0) step.FirstName = Paths.Name(step.Actions[0].Path);
                    bool isOld;
                    lock (_gate) isOld = step.ForRedo && _undo.Any(s => string.CompareOrdinal(s.Name, paper.Name) > 0);   // something new was done since
                    // The half first: see Conclude.
                    if (half.Count > 0 && !isOld) KeepHalf(half, original!, step.ForRedo, (long.Parse(number, CultureInfo.InvariantCulture) + 1).ToString("d19", CultureInfo.InvariantCulture));
                    if (step.Actions.Count > 0 && !isOld) Keep(step, paper.Token, number);
                }
                if (original != null)
                {
                    if (left.Count == 0) { DropHalf(original); _shelf.Delete(original.File); } else if (left.Count < original.Actions.Count) Shorten(original, left);
                }
            }
            _shelf.Delete(paper.File);
            Refresh(true);
            return true;
        });
    }
}
