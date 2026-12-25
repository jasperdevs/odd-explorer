using System.Collections.Concurrent;
using System.Runtime.Versioning;

namespace OddExplorer.Shell;

/// <summary>
/// A few threads that ask the shell for pictures. Shell extensions expect a thread of the "single apartment" kind, which .NET's own
/// background threads are not, and some hang: a thread that is stuck is given up and another takes its place.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class ShellThreads(string name, int count, TimeSpan limit)
{
    private sealed class Job(Action work)
    {
        internal readonly Action Work = work;
        internal readonly ManualResetEventSlim Done = new();
        internal volatile bool IsCanceled;
    }

    private sealed class Worker
    {
        internal long BusySince;   // 0 when it waits for work
        internal volatile bool IsGivenUp;
    }

    private readonly BlockingCollection<Job> _jobs = [];
    private readonly List<Worker> _workers = [];

    internal int Threads { get { lock (_workers) return _workers.Count; } }

    /// <summary>Waits for the result. The default when canceled, or when it hangs.</summary>
    internal T? Run<T>(Func<T?> work, CancellationToken ct = default)
    {
        T? result = default;
        var job = new Job(() => result = work());
        _jobs.Add(job, CancellationToken.None);
        try
        {
            do Look();
            while (!job.Done.Wait(500, ct) && !job.IsCanceled);
        }
        catch (OperationCanceledException) { job.IsCanceled = true; return default; }
        return job.IsCanceled ? default : result;
    }

    /// <summary>Gives up threads that are stuck and starts new ones while there is work for them.</summary>
    private void Look()
    {
        lock (_workers)
        {
            long now = Environment.TickCount64;
            foreach (var worker in _workers.Where(w => Volatile.Read(ref w.BusySince) is > 0 and var since && now - since > limit.TotalMilliseconds).ToArray())
            {
                worker.IsGivenUp = true;
                _workers.Remove(worker);
                if (_current.TryRemove(worker, out var stuck)) stuck.IsCanceled = true;
            }
            int waiting = _workers.Count(w => Volatile.Read(ref w.BusySince) == 0);
            if (_jobs.Count <= waiting || _workers.Count >= count) return;
            var fresh = new Worker();
            _workers.Add(fresh);
            var thread = new Thread(() => Loop(fresh)) { IsBackground = true, Name = name, Priority = ThreadPriority.BelowNormal };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }
    }

    private readonly ConcurrentDictionary<Worker, Job> _current = [];

    private void Loop(Worker worker)
    {
        while (!worker.IsGivenUp)
        {
            // Without work for a while the thread ends, and what the extensions hold for it is freed.
            if (!_jobs.TryTake(out var job, 20_000))
            {
                lock (_workers)
                {
                    if (_jobs.Count > 0) continue;
                    _workers.Remove(worker);
                    return;
                }
            }
            if (job.IsCanceled) continue;
            _current[worker] = job;
            Volatile.Write(ref worker.BusySince, Environment.TickCount64);
            Quiet.Try(job.Work);
            Volatile.Write(ref worker.BusySince, 0);
            _current.TryRemove(worker, out _);
            job.Done.Set();
        }
    }
}
