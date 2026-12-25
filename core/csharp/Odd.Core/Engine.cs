using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Odd.Core;

/// <summary>Reads the answer of a function. The answer is only there while this runs.</summary>
public delegate T Read<out T>(ref Answer answer);

/// <summary>Takes one part of an answer that comes in parts. Runs on a thread of the engine, one part at a time.</summary>
public delegate void Take(ref Answer part);

/// <summary>How far a function is. Total is 0 as long as nobody knows it.</summary>
public readonly record struct Progress(long Done, long Total);

/// <summary>
/// Calls the functions of the Rust engine. The same in every app, so change it only in odd-suite.
/// Everything unsafe on the C# side is in this file. The other side is core/border/src/lib.rs.
/// </summary>
public static unsafe partial class Engine
{
    /// <summary>The same number as VERSION in Rust.</summary>
    private const uint Version = 1;
    private const string Library = "odd_engine";

    [StructLayout(LayoutKind.Sequential)]
    private struct Block
    {
        public byte* Start;
        public nuint Length;
        public nuint Capacity;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Signal
    {
        public uint Canceled;
        public ulong Done;
        public ulong Total;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Link
    {
        public Signal* Signal;
        public delegate* unmanaged[Cdecl]<void*, byte*, nuint, int> Take;
        public void* State;
    }

    [LibraryImport(Library, EntryPoint = "odd_version")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.ApplicationDirectory)]
    private static partial uint NativeVersion();

    [LibraryImport(Library, EntryPoint = "odd_run")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.ApplicationDirectory)]
    private static partial int NativeRun(byte* name, nuint nameLength, byte* ask, nuint askLength, Link* link, Block* result);

    [LibraryImport(Library, EntryPoint = "odd_free")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.ApplicationDirectory)]
    private static partial void NativeFree(Block block);

    private static readonly Lazy<bool> Fits = new(() => NativeVersion() == Version);

    /// <summary>Runs a function on a thread of its own, so that the window stays free. See <see cref="Run{T}"/>.</summary>
    public static Task<T> RunAsync<T>(string function, Ask? ask, Read<T> read, Take? take = null,
        IProgress<Progress>? progress = null, CancellationToken cancel = default) =>
        Task.Factory.StartNew(() => Run(function, ask, read, take, progress, cancel), cancel,
            TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);

    /// <summary>Runs a function that gives nothing back, on a thread of its own.</summary>
    public static Task RunAsync(string function, Ask? ask = null, Take? take = null,
        IProgress<Progress>? progress = null, CancellationToken cancel = default) =>
        RunAsync(function, ask, Nothing, take, progress, cancel);

    /// <summary>
    /// Runs a function and waits for it. Only for short ones, like a search in an index that is already there.
    /// </summary>
    /// <param name="function">Its name, as it stands in <c>engine!</c> in Rust.</param>
    /// <param name="ask">What it wants to know, in the order in which it reads it.</param>
    /// <param name="read">Reads the answer, in the order in which it was written.</param>
    /// <param name="take">Gets the parts, when the function gives some before it is done.</param>
    /// <param name="progress">Hears 10 times a second how far it is, and once at the end.</param>
    /// <exception cref="EngineException">The function has no answer.</exception>
    /// <exception cref="OperationCanceledException">It was canceled.</exception>
    public static T Run<T>(string function, Ask? ask, Read<T> read, Take? take = null,
        IProgress<Progress>? progress = null, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        if (!Fits.Value)
            throw new InvalidOperationException("The engine and the app don't fit together. Build both again.");

        using var watch = new Watch(progress);
        using var stop = cancel.UnsafeRegister(static w => ((Watch)w!).Cancel(), watch);
        var taker = new Taker(take);
        var handle = GCHandle.Alloc(taker);
        Block block = default;
        var held = 0;
        try
        {
            // What it asks about stays open until it is done, even when somebody disposes it now.
            for (; held < ask?.Held.Count; held++)
            {
                var added = false;
                ask.Held[held].DangerousAddRef(ref added);
            }
            int code;
            var link = new Link
            {
                Signal = watch.Signal,
                Take = take is null ? null : &TakePart,
                State = (void*)GCHandle.ToIntPtr(handle),
            };
            fixed (byte* name = Encoding.UTF8.GetBytes(function), question = ask is null ? [] : ask.Written)
                code = NativeRun(name, (nuint)Encoding.UTF8.GetByteCount(function), question, (nuint)(ask?.Written.Length ?? 0), &link, &block);

            var answer = new Answer(new ReadOnlySpan<byte>(block.Start, checked((int)block.Length)));
            taker.Error?.Throw();
            watch.Error?.Throw();
            if (code == (int)Trouble.Canceled)
                throw new OperationCanceledException(cancel);
            if (code != 0)
                throw new EngineException((Trouble)code, function, answer.Path(), answer.Text());
            watch.Report();
            var result = read(ref answer);
            answer.End();
            return result;
        }
        finally
        {
            if (block.Start is not null)
                NativeFree(block);
            handle.Free();
            while (held > 0)
                ask!.Held[--held].DangerousRelease();
        }
    }

    /// <summary>Runs a function that gives nothing back, and waits for it.</summary>
    public static void Run(string function, Ask? ask = null) => Run(function, ask, Nothing);

    private static bool Nothing(ref Answer answer) => true;

    private sealed class Taker(Take? take)
    {
        public readonly Take? Take = take;
        public ExceptionDispatchInfo? Error;
    }

    /// <summary>No exception may go through Rust. So it waits here until the function is back.</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int TakePart(void* state, byte* start, nuint length)
    {
        var taker = (Taker)GCHandle.FromIntPtr((nint)state).Target!;
        if (taker.Error is not null)
            return 0; // Other threads of the engine may still have had a part. The first exception counts.
        try
        {
            var part = new Answer(new ReadOnlySpan<byte>(start, checked((int)length)));
            taker.Take!(ref part);
            return 1;
        }
        catch (Exception e)
        {
            taker.Error = ExceptionDispatchInfo.Capture(e);
            return 0;
        }
    }

    /// <summary>The memory both sides look at, and the clock that reads the progress in it.</summary>
    private sealed class Watch : IDisposable
    {
        public readonly Signal* Signal = (Signal*)NativeMemory.AllocZeroed((nuint)sizeof(Signal));
        private readonly Lock _gate = new();
        private readonly Lock _telling = new();
        private readonly IProgress<Progress>? _progress;
        private readonly Timer? _timer;
        private Progress _last;
        private bool _gone;

        /// <summary>What the app's progress threw on the clock's thread. There it would end the whole app.</summary>
        public ExceptionDispatchInfo? Error { get; private set; }

        public Watch(IProgress<Progress>? progress)
        {
            _progress = progress;
            if (progress is not null)
                _timer = new Timer(static w => ((Watch)w!).Tick(), this, 100, 100);
        }

        public void Cancel()
        {
            lock (_gate)
                if (!_gone)
                    Volatile.Write(ref Signal->Canceled, 1);
        }

        private void Tick()
        {
            if (Error is not null || !_telling.TryEnter())
                return; // The last report is still going on.
            try
            {
                Report();
            }
            catch (Exception e)
            {
                Error = ExceptionDispatchInfo.Capture(e);
                Cancel();
            }
            finally
            {
                _telling.Exit();
            }
        }

        public void Report()
        {
            if (_progress is null)
                return;
            lock (_telling)
            {
                Progress now;
                lock (_gate)
                {
                    if (_gone)
                        return;
                    now = new Progress((long)Volatile.Read(ref Signal->Done), (long)Volatile.Read(ref Signal->Total));
                }
                if (now == _last)
                    return;
                _last = now;
                _progress.Report(now); // outside of _gate: it may wait for the window while the window cancels
            }
        }

        public void Dispose()
        {
            _timer?.Dispose();
            lock (_gate)
            {
                _gone = true;
                NativeMemory.Free(Signal);
            }
        }
    }
}
