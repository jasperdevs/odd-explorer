using System.Diagnostics;

namespace OddExplorer.Files;

public enum JobKind
{
    Copy, Move,
    /// <summary>To the Recycle Bin or Trash.</summary>
    Delete,
    DeleteForever, Rename, New, Link, Undo, Redo,
    /// <summary>Out of the trash, to where it was.</summary>
    Restore,
    /// <summary>Into a new ZIP file.</summary>
    Compress,
    /// <summary>Out of a ZIP file.</summary>
    Extract,
    /// <summary>Into a ZIP file that is there.</summary>
    AddToZip,
}

public enum JobState
{
    /// <summary>Another job is busy with the same drive.</summary>
    Waiting,
    Counting, Running, Paused, NeedsAnswer,
    /// <summary>Everything is there; it is read back and compared, or the originals of a move are being removed.</summary>
    Checking,
    /// <summary>Something is to go whose copy is not on the disk yet: that is written first. "Making sure the copy is safe".</summary>
    Securing,
    /// <summary>All bytes of a large file are written, and the system still brings them to the disk or looks at the file. "Finishing". It can take many seconds on a slow drive.</summary>
    Finishing,
    Done,
    /// <summary>Finished, but see Problems.</summary>
    DoneWithProblems,
    /// <summary>What was complete by then stays, and can be undone. Originals that were not moved completely are still there.</summary>
    Canceled,
}

/// <param name="IfExists">What to do with files that are there already, without asking. Folders are merged then, except with KeepBoth. null: ask.</param>
/// <param name="Verify">Read back what was written and compare. When something is moved to another drive this is done in any case.</param>
public sealed record JobOptions(Choice? IfExists = null, bool Verify = true);

public enum QuestionKind
{
    /// <summary>A file with this name is there. Replace, KeepBoth, Skip, ReplaceOlder.</summary>
    Exists,
    /// <summary>A folder with this name is there. Merge, KeepBoth, Skip, Replace (the old one goes to the trash).</summary>
    FolderExists,
    /// <summary>Continue or Cancel. MoreLikeThis: how many besides Source.</summary>
    DeleteForever,
    /// <summary>This cannot go to the trash. Continue deletes it for good, Skip leaves it.</summary>
    CannotTrash,
    /// <summary>Bytes: how much is missing. Continue tries (again), Skip leaves this file out, Cancel.</summary>
    NoSpace,
    /// <summary>Bytes: how much would be downloaded. Continue downloads, Skip leaves those files out.</summary>
    OnlineOnly,
}

public enum Choice { Replace, KeepBoth, Skip, Merge, ReplaceOlder, Continue, Cancel }

/// <summary>What a job wants to know. The job waits; others go on. An answer that does not fit the question counts as Skip.</summary>
/// <param name="SameContent">null: not known, because they are large or online only.</param>
/// <param name="MoreLikeThis">How many of the same kind are still to come, for "do this for all".</param>
public sealed record Question(QuestionKind Kind, Entry Source, string SourcePath, Entry? Target, string? TargetPath, bool? SameContent, int MoreLikeThis)
{
    public long Bytes { get; init; }
    /// <summary>The name was taken by something that this same job has brought: replacing would undo a part of what was just asked for.</summary>
    public bool IsOurs { get; init; }
    /// <summary>One is a folder and the other a file, or one of them is a link to a folder. "Replace" would put away something of another kind.</summary>
    public bool KindsDiffer { get; init; }
    internal ManualResetEventSlim Answered { get; } = new();
    internal (Choice Choice, bool ForAll, string? NewName) Reply { get; private set; }

    /// <summary>Only the first answer counts. <paramref name="newName"/>: with KeepBoth, the name for the new one.</summary>
    public void Answer(Choice choice, bool forAll = false, string? newName = null)
    {
        lock (Answered)
        {
            if (Answered.IsSet) return;
            Reply = (choice, forAll, newName);
            Answered.Set();
        }
    }

    public bool Equals(Question? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);
}

/// <summary>One thing to do: this file or folder, into that folder, perhaps under another name.</summary>
internal sealed record Item(string Source, string? ToFolder = null, string? Name = null);

/// <summary>Something that is being done with files. All properties may be read from any thread at any time.</summary>
public sealed class Job
{
    private readonly FileJobs _jobs;
    private readonly object _gate = new();
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _cancel = new();
    private readonly ManualResetEventSlim _go = new(true);
    private readonly List<Problem> _problems = [];
    private readonly List<string> _results = [];
    private volatile bool _skip;
    private long _itemsDone, _bytesDone;
    private JobState _state = JobState.Waiting, _beforePause;
    private Question? _question;

    internal Job(FileJobs jobs, JobKind kind, IReadOnlyList<Item> work, JobOptions options)
    {
        _jobs = jobs; Kind = kind; Work = work; Options = options;
        FromFolder = work.Count > 0 ? Paths.Parent(work[0].Source) : null;
        ToFolder = work.Count > 0 ? work[0].ToFolder : null;
        Items = work.Count;
        Sources = kind is JobKind.Undo or JobKind.Redo ? [] : [.. work.Select(w => w.Source)];
    }

    public Guid Id { get; } = Guid.NewGuid();
    public JobKind Kind { get; }
    /// <summary>The full paths it was started with. For New what it makes, for Restore the paths in the trash; Undo and Redo have none.</summary>
    public IReadOnlyList<string> Sources { get; }
    /// <summary>Undo and Redo, when they have ended: the step they worked on, if something of it was really taken back (or done again). null: nothing was.</summary>
    public UndoStep? TakenBack { get; internal set; }
    /// <summary>
    /// Undo and Redo, when they have ended: what they were for is not there any more, or not the last one, because another app or a command was faster. Nothing was done,
    /// and NextUndo knows what is next now.
    /// </summary>
    public bool FoundNothing { get; internal set; }
    /// <summary>When it has ended: something on the disk is another way now. False when all was skipped.</summary>
    public bool HasChanged { get; internal set; }
    /// <summary>When it has ended: Undo can take something of it back.</summary>
    public bool CanUndo { get; internal set; }
    public string? ToFolder { get; internal set; }
    public string? FromFolder { get; internal set; }

    public JobState State { get { lock (_gate) return _state; } }
    /// <summary>Somebody canceled it, and it has not ended yet: one step of the system cannot be cut short.</summary>
    public bool IsStopping => _cancel.IsCancellationRequested && !IsFinished;
    public bool IsFinished => State is JobState.Done or JobState.DoneWithProblems or JobState.Canceled;

    /// <summary>Files and folders in all. Grows while it counts.</summary>
    public long Items { get; internal set; }
    public long ItemsDone => Interlocked.Read(ref _itemsDone);
    public long Bytes { get; internal set; }
    public long BytesDone => Math.Min(Interlocked.Read(ref _bytesDone), Math.Max(Bytes, 0));
    /// <summary>Of the last seconds.</summary>
    public double BytesPerSecond { get; private set; }
    private long _left = -1;
    public TimeSpan? Left => _left < 0 ? null : TimeSpan.FromTicks(_left);
    public string? CurrentPath { get; internal set; }

    /// <summary>What did not work, each with why.</summary>
    public IReadOnlyList<Problem> Problems { get { lock (_gate) return [.. _problems]; } }
    /// <summary>
    /// When it has ended: how many of the things that were chosen it has really brought, deleted or renamed, without those that were skipped or failed, and how
    /// many of these are folders. The same numbers as in the UndoStep that comes from it, and for Undo and Redo those of the step.
    /// </summary>
    public int DoneCount { get; internal set; }
    public int DoneFolders { get; internal set; }
    /// <summary>The paths that came out of it, to select them in the window: top ones only.</summary>
    public IReadOnlyList<string> Results { get { lock (_gate) return [.. _results]; } }
    public Question? Question { get { lock (_gate) return _question; } }
    /// <summary>Ends when the job has finished, however it went. Never fails.</summary>
    public Task Completion => _completion.Task;
    /// <summary>
    /// A copy that is done, and behind it the disk is still written and, on another drive, the copy is read back and compared. Nobody has to wait for that.
    /// If something is wrong with it, the job gets a problem and becomes DoneWithProblems after all.
    /// </summary>
    public bool IsChecking { get { lock (_gate) return _isChecking; } }
    private bool _isChecking;
    /// <summary>Ends when that is over too, or was given up because the app is closed. For a command that says "checked". Never fails.</summary>
    public Task Checked => _checked.Task;
    private readonly TaskCompletionSource _checked = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Pause()
    {
        lock (_gate)
        {
            if (_state is not (JobState.Running or JobState.Counting or JobState.Checking or JobState.Securing or JobState.Finishing or JobState.Waiting)) return;
            _beforePause = _state; _state = JobState.Paused;
            _go.Reset();
        }
        _jobs.Tell(this, true);
    }

    public void Resume()
    {
        lock (_gate)
        {
            if (_state != JobState.Paused) return;
            _state = _beforePause;
            _go.Set();
        }
        _jobs.Tell(this, true);
    }

    /// <summary>Stops soon. A half copied file is removed, complete ones stay.</summary>
    public void Cancel()
    {
        if (IsFinished) return;
        Stop();
    }

    /// <summary>The app is being closed: like Cancel, but the rest is offered at the next start. Not when somebody has canceled it already.</summary>
    internal void EndForNow()
    {
        if (IsFinished || _cancel.IsCancellationRequested) return;
        IsForLater = true;
        Stop();
    }
    internal bool IsForLater { get; private set; }

    private void Stop()
    {
        _cancel.Cancel();
        _go.Set();
        Question?.Answer(Choice.Cancel);
        _jobs.Tell(this, true);
    }

    /// <summary>Leaves out the file that is being copied right now.</summary>
    public void Skip() => _skip = true;

    /// <summary>
    /// Nobody asked for this job: the start of the app has found something that a person should know, and Problems says what. It has finished already, and is
    /// there again at each start until Forget.
    /// </summary>
    public bool IsReport => Report != null;
    /// <summary>The paper in the journal folder.</summary>
    internal string? Report { get; init; }

    /// <summary>The person has seen how it ended. Takes it out of FileJobs.All.</summary>
    public void Forget() => _jobs.Forget(this);

    /// <summary>A new job that does only what did not work, or after Cancel, what was not done.</summary>
    public Job Retry() => _jobs.Retry(this);

    // ---- For the worker ----

    internal IReadOnlyList<Item> Work { get; private set; }
    /// <summary>Finds out what there is to do, when that takes the disk.</summary>
    internal Func<IReadOnlyList<Item>>? FindWork { get; init; }
    internal void Prepare()
    {
        if (FindWork == null) return;
        Work = FindWork();
        ToFolder = Work.Count > 0 ? Work[0].ToFolder : null;
    }
    internal JobOptions Options { get; }
    internal CancellationToken Token => _cancel.Token;
    /// <summary>What is still to do after Cancel, or when the drive went away.</summary>
    internal List<Item> NotDone { get; set; } = [];
    /// <summary>Folders at the target that were made, or that somebody agreed to merge into, in an earlier run of the same work. true: made, with all below.</summary>
    internal Dictionary<string, bool> Accepted { get; init; } = [];
    /// <summary>What earlier runs of this work have put in its place. A file that only looks the same was there before, and is somebody's own.</summary>
    internal HashSet<string> Arrived { get; init; } = [];
    /// <summary>What an interrupted run had done already, so that Undo covers both.</summary>
    internal List<Done> Before { get; init; } = [];
    internal ReadOnlyMemory<byte>? NewContent { get; init; }
    /// <summary>A copy whose sources are only there for it: they are moved, and count as new. See FileJobs.Arrive.</summary>
    internal bool TakesOver { get; init; }
    /// <summary>For Undo and Redo: the step that is taken back.</summary>
    internal StoredStep? Step { get; set; }
    /// <summary>For Undo and Redo: the name of the step that it is going to take. null: the last one at that time.</summary>
    internal string? Wants { get; set; }
    /// <summary>What was the last one then.</summary>
    internal string? Newest { get; init; }
    /// <summary>A new try of this very step, and never another one.</summary>
    internal bool OnlyThisStep { get; init; }
    /// <summary>Undo or Redo. Its Step can still be missing: see FileJobs.Choose.</summary>
    internal bool IsStep => Kind is JobKind.Undo or JobKind.Redo;
    /// <summary>The person said yes to deleting for good; a retry does not ask twice.</summary>
    internal bool Confirmed { get; set; }
    /// <summary>A file at the target with the same content counts as copied: when an interrupted move goes on, or is taken back.</summary>
    internal bool SameIsArrived { get; init; }
    /// <summary>Source folders that an earlier job could not empty. They go when they are empty after this one.</summary>
    internal List<string> EmptyFolders { get; set; } = [];
    /// <summary>The drives it works on; null: it is one of the quick jobs, or that is not known yet.</summary>
    internal HashSet<ulong>? Drives { get; set; }
    /// <summary>For Undo and Redo: the step may not be changed any more, the work on it goes on.</summary>
    internal bool HasBegun { get; set; }
    internal long Turn { get; set; }
    internal bool HasDrives { get; set; }
    /// <summary>The interrupted job that this one takes over. Its file is claimed.</summary>
    internal StoredStep? Continues { get; init; }
    /// <summary>The next quick job need not wait for this one any longer.</summary>
    internal ManualResetEventSlim LeftLane { get; } = new();

    internal void SetState(JobState state)
    {
        lock (_gate)
        {
            if (_state == JobState.Paused) _beforePause = state;
            else _state = state;
        }
        _jobs.Tell(this, true);
    }

    /// <summary>For a while. Returns what it was.</summary>
    internal JobState Switch(JobState state)
    {
        JobState before;
        lock (_gate) before = _state == JobState.Paused ? _beforePause : _state;
        SetState(state);
        return before;
    }

    /// <summary>Called between all steps: stops here when it was canceled, waits when it is paused.</summary>
    internal void Check()
    {
        if (!_go.IsSet) { _go.Wait(); _lastTime = Stopwatch.GetTimestamp(); _lastBytes = _bytesDone; _lastItems = _itemsDone; }
        _cancel.Token.ThrowIfCancellationRequested();
    }

    internal bool TakeSkip() { if (!_skip) return false; _skip = false; return true; }

    internal (Choice Choice, bool ForAll, string? NewName) Ask(Question question)
    {
        JobState before;
        lock (_gate) { before = _state == JobState.Paused ? _beforePause : _state; _question = question; _state = JobState.NeedsAnswer; }
        LeftLane.Set();   // others do not wait for a person
        _jobs.Tell(this, true);
        if (_cancel.IsCancellationRequested) question.Answer(Choice.Cancel);
        question.Answered.Wait();
        lock (_gate) { _question = null; _state = before; _go.Set(); }
        _jobs.Tell(this, true);
        if (question.Reply.Choice == Choice.Cancel) _cancel.Cancel();
        _cancel.Token.ThrowIfCancellationRequested();
        return question.Reply;
    }

    internal void Add(Problem problem) { lock (_gate) _problems.Add(problem); _jobs.Tell(this, false); }
    internal void AddResult(string path) { lock (_gate) _results.Add(path); }
    internal void TakeResult(string path) { lock (_gate) _results.Remove(path); }

    private long _lastTime = Stopwatch.GetTimestamp(), _lastBytes, _lastItems;
    private double _bytesRate, _itemsRate;

    internal void Progress(long items, long bytes)
    {
        if (items != 0) Interlocked.Add(ref _itemsDone, items);
        if (bytes != 0) Interlocked.Add(ref _bytesDone, bytes);
        _jobs.Tell(this, false);
    }

    /// <summary>Speed and time left, from what happened since the last look. A small file costs time too, not only its bytes.</summary>
    internal void Measure()
    {
        lock (_gate)
        {
            if (_state is not (JobState.Running or JobState.Checking)) return;
            double seconds = Stopwatch.GetElapsedTime(_lastTime).TotalSeconds;
            if (seconds < 0.25) return;
            long bytes = _bytesDone, items = _itemsDone;
            double weight = _bytesRate + _itemsRate == 0 ? 1 : 1 - Math.Exp(-seconds / 3);   // forgets in about three seconds
            _bytesRate += ((bytes - _lastBytes) / seconds - _bytesRate) * weight;
            _itemsRate += ((items - _lastItems) / seconds - _itemsRate) * weight;
            _lastTime = Stopwatch.GetTimestamp(); _lastBytes = bytes; _lastItems = items;
            BytesPerSecond = _bytesRate;
            const double itemCost = 64 * 1024;
            double left = Math.Max(0, Items - items) * itemCost + Math.Max(0, Bytes - bytes), rate = _itemsRate * itemCost + _bytesRate;
            _left = rate > 0 ? (long)Math.Min(left / rate * TimeSpan.TicksPerSecond, TimeSpan.TicksPerDay * 30) : -1;
        }
    }

    /// <param name="checks">Something goes on behind it, until EndLate.</param>
    internal void Finish(JobState state, bool checks = false)
    {
        lock (_gate) { _state = state == JobState.Done && _problems.Count > 0 ? JobState.DoneWithProblems : state; _left = -1; BytesPerSecond = 0; CurrentPath = null; _isChecking = checks; }
        _jobs.Tell(this, true);
        _completion.TrySetResult();
        if (!checks) _checked.TrySetResult();
    }

    /// <summary>A problem that is found after the end.</summary>
    internal void AddLate(Problem problem)
    {
        lock (_gate)
        {
            _problems.Add(problem);
            if (_state == JobState.Done) _state = JobState.DoneWithProblems;
        }
        _jobs.ShowAgain(this);
        _jobs.Tell(this, true);
    }

    internal void EndLate()
    {
        lock (_gate) _isChecking = false;
        _jobs.Tell(this, true);
        _checked.TrySetResult();
    }
}
