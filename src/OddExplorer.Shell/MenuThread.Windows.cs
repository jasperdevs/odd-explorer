using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace OddExplorer.Shell;

/// <summary>
/// A thread with a message loop, where extensions are loaded and run. They may open dialogs on it, and may hang: then it is simply
/// never free again, and the next menu gets another one.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class MenuThread
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Message { public nint Window; public uint Id; public nint W, L; public uint Time; public int X, Y; public uint Private; }

    [DllImport("user32")] private static extern unsafe uint MsgWaitForMultipleObjectsEx(uint count, nint* handles, uint milliseconds, uint wake, uint flags);
    [DllImport("user32")] private static extern unsafe bool PeekMessageW(Message* message, nint window, uint first, uint last, uint remove);
    [DllImport("user32")] private static extern unsafe bool TranslateMessage(Message* message);
    [DllImport("user32")] private static extern unsafe nint DispatchMessageW(Message* message);

    private static readonly List<MenuThread> All = [];

    private readonly ConcurrentQueue<Action> _work = [];
    private readonly AutoResetEvent _wake = new(false);
    private int _open;   // what waits or runs

    /// <summary>One that has nothing to do.</summary>
    internal static MenuThread Free()
    {
        lock (All)
        {
            var free = All.Find(thread => Volatile.Read(ref thread._open) == 0);
            if (free is null) All.Add(free = new MenuThread());
            // Counted before the lock is left, or two menus could get the same one.
            Interlocked.Increment(ref free._open);
            return free;
        }
    }

    private MenuThread()
    {
        var thread = new Thread(Loop) { IsBackground = true, Name = "Menu" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    /// <summary>The other half of Free: from now on it can be given to the next one when its work is done.</summary>
    internal void Return() => Interlocked.Decrement(ref _open);

    internal void Post(Action work)
    {
        Interlocked.Increment(ref _open);
        _work.Enqueue(work);
        _wake.Set();
    }

    internal void PostAndReturn(Action work)
    {
        Post(work);
        Return();
    }

    /// <summary>The result, or IsLate after the limit. What comes later than that goes to throwAway.</summary>
    internal async Task<(T? Result, bool IsLate)> RunAsync<T>(Func<T?> work, TimeSpan limit, Action<T>? throwAway, CancellationToken ct) where T : class
    {
        var done = new TaskCompletionSource<T?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() => done.TrySetResult(Quiet.Try(work, null)));
        try { return (await done.Task.WaitAsync(limit, ct).ConfigureAwait(false), false); }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            if (throwAway is not null)
                _ = done.Task.ContinueWith(late => { if (late.Result is { } result) throwAway(result); }, TaskScheduler.Default);
            return (null, ex is TimeoutException);
        }
    }

    private unsafe void Loop()
    {
        _ = Win.OleInitialize(0);
        nint wake = _wake.SafeWaitHandle.DangerousGetHandle();
        Message message;
        while (true)
        {
            // Until there is work (the event), or a message for a window that an extension made here.
            _ = MsgWaitForMultipleObjectsEx(1, &wake, uint.MaxValue, 0x1CFF, 4);
            while (PeekMessageW(&message, 0, 0, 0, 1))
            {
                TranslateMessage(&message);
                DispatchMessageW(&message);
            }
            while (_work.TryDequeue(out var work))
            {
                Quiet.Try(work);
                Interlocked.Decrement(ref _open);
            }
        }
    }
}
