using System.IO;
using System.Text;
using System.Windows.Threading;
using OddExplorer.Files;
using OddExplorer.Services;
using OddExplorer.Shell;

namespace OddExplorer.Explorer;

/// <summary>Files that another program is writing or giving right now, into a hidden folder beside the place where they will be.</summary>
internal sealed class Arrival
{
    private readonly CancellationTokenSource _cancel = new();
    private long _lastTold;

    internal Arrival(string folder, Action changed)
    {
        ToFolder = folder;
        Folder = new LooseFolder(folder, _cancel.Token, () =>
        {
            long now = Environment.TickCount64;
            if (now - Volatile.Read(ref _lastTold) < 40)
                return;
            Volatile.Write(ref _lastTold, now);
            changed();
            Pump?.Invoke();
        });
    }

    public Guid Id { get; } = Guid.NewGuid();
    public string ToFolder { get; }
    public LooseFolder Folder { get; }
    public bool IsFinished { get; internal set; }

    /// <summary>What is said while it lasts, when it is not another app that gives something.</summary>
    public string? Doing { get; internal init; }

    /// <summary>Everything is in the hidden folder, and the job for the rest is known.</summary>
    public Task Completion => _completion.Task;
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal void Complete() => _completion.TrySetResult();
    public bool IsCanceled => _cancel.IsCancellationRequested;

    /// <summary>Why nothing could be written there at all.</summary>
    public string? Trouble { get; internal set; }

    /// <summary>What brings the files from the hidden folder to their place. For whoever looks at it, a copy.</summary>
    public Job? Job { get; internal set; }

    public void Cancel() => _cancel.Cancel();

    /// <summary>When the window's own thread has to read: lets it paint, and Cancel be clicked, in between.</summary>
    internal Action? Pump { get; set; }

    /// <summary>Everything was received, and only the window's thread has to go on with it.</summary>
    internal volatile bool IsReceived;
    internal Action? GoOn { get; set; }
    internal FileStream? Note { get; set; }
}

/// <summary>
/// Everything that is let go or pasted without being a file on a disk. First it goes into a hidden folder in the target, and when
/// it is complete, a job gives it its name: that asks before it replaces something like any copy, and can be undone.
/// </summary>
/// <param name="notes">A folder of the app. It has a note about each hidden folder, so that the next start can clean up after a crash.</param>
internal sealed class Arrivals(FileJobs jobs, string notes) : IDisposable
{
    private readonly object _gate = new(), _tidying = new();
    private readonly List<Arrival> _all = [];
    private readonly HashSet<Job> _released = [];
    private bool _isLeaving, _isClosed, _follows;

    /// <summary>On any thread.</summary>
    public event Action? Changed;
    public IReadOnlyList<Arrival> All { get { lock (_gate) return [.. _all]; } }

    /// <summary>In the drop itself, on the window's thread. The source is closed here.</summary>
    /// <param name="arrived">On the window's thread, with the job that puts everything in its place.</param>
    public Arrival Start(LooseSource source, string folder, JobOptions options, Action<Job> arrived, string? doing = null)
    {
        var window = Dispatcher.CurrentDispatcher;
        var arrival = new Arrival(folder, () => Changed?.Invoke()) { Doing = doing };
        using (source)
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_isClosed, this);
                _all.Add(arrival);
            }

            // The note first: from here on there can be a folder.
            if (!Try(() => Remember(arrival)))
                Arrived();
            else if (source.Begin(arrival.Folder))
            {
                var thread = new Thread(() =>
                {
                    Receive();
                    if (arrival.IsCanceled)
                    {
                        End();
                        return;
                    }

                    arrival.GoOn = Arrived;
                    arrival.IsReceived = true;
                    window.BeginInvoke(Arrived);
                }) { IsBackground = true, Name = "Arrival" };
                if (OperatingSystem.IsWindows())
                    thread.SetApartmentState(ApartmentState.STA); // what other programs and extensions of the shell expect
                thread.Start();
            }
            else
            {
                // The other program waits for our answer and takes everything back after it. Its own window stands still meanwhile, ours does not.
                if (OperatingSystem.IsWindows())
                    arrival.Pump = () => window.Invoke(() => { }, DispatcherPriority.Background);
                Receive();
                arrival.Pump = null;
                Arrived();
            }
        }

        Changed?.Invoke();
        return arrival;

        void Receive() => Try(() => source.Receive(arrival.Folder));

        bool Try(Action work)
        {
            try
            {
                work();
                return true;
            }
            catch (OperationCanceledException) { arrival.Cancel(); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                AppDiagnostics.LogWarning("explorer.arrival", ex.GetType().Name);
                arrival.Trouble = ex is UnauthorizedAccessException ? Words.T("You may not change this folder") : ex is IOException ? ex.Message : Words.T("It did not work");
            }

            return false;
        }

        void Arrived()
        {
            if (arrival.IsFinished)
                return; // done already, while the app was closing
            if (!arrival.IsCanceled && arrival.Folder.Results is { Count: > 0 } results && !_isClosed)
            {
                Follow();
                arrival.Job = jobs.Arrive(results, folder, options);
                if (!_isLeaving)
                    arrived(arrival.Job);
                arrival.Job.Completion.ContinueWith(_ => TidyUp(), TaskScheduler.Default);
            }

            End();
        }

        void End()
        {
            arrival.IsFinished = true;
            TidyUp();
            Changed?.Invoke();
            arrival.Complete();
        }
    }

    /// <summary>Somebody has read what did not work.</summary>
    public void Forget(Arrival arrival)
    {
        lock (_gate)
            _all.RemoveAll(one => one == arrival && one.Note is null);
    }

    /// <summary>Somebody has read what did not work with this job, and does not want to try again.</summary>
    public void Release(Job job)
    {
        lock (_gate)
            _released.Add(job);
        TidyUp();
    }

    // The hidden folders. Each goes when nothing needs it any more.

    private void Follow()
    {
        lock (_gate)
        {
            if (_follows)
                return;
            _follows = true;
        }

        // "Try these again" starts another job with the same files.
        jobs.Changed += TidyUp;
    }

    private static bool Uses(Job job, Arrival arrival) => job.Sources.Any(path => path.StartsWith(arrival.Folder.Path + Path.DirectorySeparatorChar, StringComparison.Ordinal));

    private bool IsNeeded(Arrival arrival) => !arrival.IsFinished
        || jobs.All.LastOrDefault(job => Uses(job, arrival)) is { } last && (!last.IsFinished || last.State == JobState.DoneWithProblems && !_released.Contains(last) && last.Problems.Any(problem => !problem.IsNote));

    private void TidyUp()
    {
        lock (_gate)
            if (_isClosed || !_all.Any(arrival => arrival.Note is not null || arrival.IsFinished))
                return; // closed: the jobs are being cut off now, and the next start goes on with what is still in these folders
        Task.Run(() => TidyNow(isClosing: false)); // there can be many files in them
    }

    private void TidyNow(bool isClosing)
    {
        // The window asks for the list at every step of a job, so nothing is deleted while that is locked.
        lock (_tidying)
        {
            if (_isClosed && !isClosing)
                return;
            foreach (var arrival in All)
                if (arrival.Note is not null && !IsNeeded(arrival))
                    Remove(arrival);
            lock (_gate)
                _all.RemoveAll(arrival => arrival is { IsFinished: true, Note: null, Trouble: null } && (arrival.IsCanceled || arrival.Folder.Problems.Count == 0));
        }
    }

    private static void Remove(Arrival arrival)
    {
        try
        {
            arrival.Folder.Delete();
            string note = arrival.Note!.Name;
            arrival.Note.Dispose();
            arrival.Note = null;
            File.Delete(note);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The note stays, and the next start tries again.
        }
    }

    /// <summary>Open as long as this program lives, so that another one leaves the folder alone.</summary>
    private void Remember(Arrival arrival)
    {
        Directory.CreateDirectory(notes);
        var note = new FileStream(Path.Combine(notes, arrival.Id.ToString("N") + ".txt"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        note.Write(Encoding.UTF8.GetBytes(arrival.Folder.Path));
        note.Flush(flushToDisk: true);
        arrival.Note = note;
    }

    /// <summary>What an earlier run left behind because it was cut off. Not what a copy that was cut off still needs.</summary>
    public void CleanUp()
    {
        if (!Directory.Exists(notes))
            return;
        jobs.LookNow(); // another window can have left some
        var needed = jobs.Interrupted.SelectMany(job => job.Sources).ToList();
        foreach (string file in Directory.GetFiles(notes, "*.txt"))
        {
            try
            {
                string path;
                using (var note = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                using (var reader = new StreamReader(note))
                    path = reader.ReadToEnd();
                if (needed.Any(source => source.StartsWith(path + Path.DirectorySeparatorChar, StringComparison.Ordinal)))
                    continue;
                if (LooseFolder.IsOurs(path))
                    Directory.Delete(path, recursive: true);
                else if (Path.GetDirectoryName(path) is { } folder && !Directory.Exists(folder) && File.GetLastWriteTimeUtc(file) > DateTime.UtcNow.AddDays(-60))
                    continue; // the drive is away
                File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // Another window of the app is at work with it, or it can't be removed now.
            }
        }
    }

    /// <summary>Before the jobs end. What a job has not brought to its place yet stays, because the next start offers to go on with it.</summary>
    public void Dispose()
    {
        // What is here completely gets its job. That is cut off in a moment, and then the next start goes on with it.
        _isLeaving = true;
        foreach (var arrival in All.Where(arrival => arrival is { IsReceived: true, IsFinished: false }))
            arrival.GoOn!();
        lock (_gate)
            _isClosed = true;
        jobs.Changed -= TidyUp;
        var running = All.Where(arrival => !arrival.IsFinished).ToList();
        foreach (var arrival in running)
            arrival.Cancel();
        // One that waits for a program that does not answer is left behind. Its hidden folder goes at the next start.
        for (int i = 0; i < 100 && running.Any(arrival => !arrival.IsFinished); i++)
            Thread.Sleep(20);
        TidyNow(isClosing: true);
        // The notes about what is kept are for the next start, which has to be able to read them.
        foreach (var arrival in All)
            arrival.Note?.Dispose();
    }
}
