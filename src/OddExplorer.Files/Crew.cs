using System.Collections.Concurrent;

namespace OddExplorer.Files;

/// <summary>
/// Some threads that help one job. Not the ones that .NET shares among all: when the app keeps those busy, a copy must not stand still.
/// </summary>
internal sealed class Crew(int size) : IDisposable
{
    private readonly BlockingCollection<Action> _work = [];
    private int _threads, _open;

    /// <summary>Does it on another thread. The result holds the exception too.</summary>
    public Task<T> Start<T>(Func<T> work)
    {
        var done = new TaskCompletionSource<T>();
        if (Interlocked.Increment(ref _open) > _threads && _threads < size)
        {
            _threads++;
            new Thread(() => { foreach (var action in _work.GetConsumingEnumerable()) action(); }, 1 << 20) { IsBackground = true, Name = "Files helper" }.Start();
        }
        _work.Add(() =>
        {
            try { done.SetResult(work()); } catch (Exception e) { done.SetException(e); } finally { Interlocked.Decrement(ref _open); }
        });
        return done.Task;
    }

    /// <summary>All of them, side by side, also on this thread. After an exception no new ones are begun, and it is thrown when nobody works any more.</summary>
    public void Each<T>(IReadOnlyList<T> items, Action<T> work)
    {
        int next = -1;
        Exception? error = null;
        bool Go()
        {
            for (int i; Volatile.Read(ref error) == null && (i = Interlocked.Increment(ref next)) < items.Count;)
                try { work(items[i]); }
                catch (Exception e) { Interlocked.CompareExchange(ref error, e, null); }
            return true;
        }
        var helpers = new List<Task>();
        for (int i = 1; i < Math.Min(size, items.Count); i++) helpers.Add(Start(Go));
        Go();
        foreach (var helper in helpers) helper.Wait();
        if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);
    }

    public void Dispose() => _work.CompleteAdding();
}
