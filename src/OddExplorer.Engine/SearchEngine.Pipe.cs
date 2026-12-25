using System.Buffers.Binary;
using System.IO.Hashing;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace OddExplorer.Engine;

// The door for other programs, such as `oddexplorer`: a named pipe only the same user can open. A question is an
// EngineRequest, the answer one or more EngineAnswers. See Requests.cs.
public sealed partial class SearchEngine
{
    private readonly object _pipeGate = new();
    private CancellationTokenSource? _pipeCts;
    private string? _pipeName;

    public string PipeName => _pipeName ??= PipeTalk.NameFor(DataFolder);

    public void StartPipeServer()
    {
        lock (_pipeGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_pipeCts is not null) return;
            _pipeCts = new CancellationTokenSource();
            CancellationToken ct = _pipeCts.Token;
            // The first listener exists before this returns, so a client that asks right away finds it.
            NamedPipeServerStream? first = PipeTalk.Listen(PipeName);
            if (first is null)
            {
                _pipeCts.Dispose();
                _pipeCts = null;
                return;
            }
            // A thread of its own, like every answer below: the shared thread pool belongs to the app. An answer can
            // take minutes (duplicates), and a few of those at once held every pool thread, so that the next asker
            // was not let in within its two seconds and the app's own searches waited too.
            new Thread(() => PipeLoop(first, ct)) { IsBackground = true, Name = "OddExplorer pipe" }.Start();
        }
    }

    public void StopPipeServer()
    {
        CancellationTokenSource? cts;
        lock (_pipeGate)
        {
            cts = _pipeCts;
            _pipeCts = null;
        }
        if (cts is null) return;
        cts.Cancel();
        cts.Dispose();
    }

    private void PipeLoop(NamedPipeServerStream? server, CancellationToken ct)
    {
        int failures = 0;
        while (!ct.IsCancellationRequested)
        {
            // It never gives up while the app runs: the door would stay shut with nobody noticing. After a failure it
            // waits a little longer each time, up to two seconds.
            if (failures > 0 && ct.WaitHandle.WaitOne(Math.Min(failures * 100, 2000))) break;
            server ??= PipeTalk.Listen(PipeName);
            if (server is null)
            {
                failures++;
                continue;
            }
            try
            {
                server.WaitForConnectionAsync(ct).GetAwaiter().GetResult();
                failures = 0;
                NamedPipeServerStream connected = server;
                // The next one listens before this one is answered: in a moment with none, a command would take the app for closed.
                server = PipeTalk.Listen(PipeName);
                try
                {
                    new Thread(() => Serve(connected, ct)) { IsBackground = true, Name = "OddExplorer pipe answer" }.Start();
                }
                catch (Exception e) when (e is OutOfMemoryException or ThreadStartException)
                {
                    connected.Dispose(); // no thread to be had: this asker works alone
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or UnauthorizedAccessException)
            {
                // Someone connected and left at once, or is not allowed: this instance is used up.
                failures++;
                server?.Dispose();
                server = null;
            }
        }
        server?.Dispose();
    }

    private void Serve(NamedPipeServerStream pipe, CancellationToken ct)
    {
        using (pipe)
        {
            try
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(TimeSpan.FromSeconds(10)); // for the request to arrive; the work may take longer
                byte[]? request = PipeTalk.ReadAsync(pipe, limit.Token).GetAwaiter().GetResult();
                if (request is null) return;
                var question = JsonSerializer.Deserialize(request, EngineTalk.Default.EngineRequest);
                if (question is null || _disposed) return;

                // Whoever asked says nothing more. When that side closes, nobody waits for the answer any longer.
                using var gone = CancellationTokenSource.CreateLinkedTokenSource(ct);
                _ = pipe.ReadAsync(new byte[1], gone.Token).AsTask().ContinueWith(_ => { try { gone.Cancel(); } catch (ObjectDisposedException) { } }, TaskScheduler.Default);
                Answer(question, part => PipeTalk.WriteAsync(pipe, JsonSerializer.SerializeToUtf8Bytes(part, EngineTalk.Default.EngineAnswer), gone.Token).GetAwaiter().GetResult(), gone.Token);
                gone.Cancel();
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // The other side went away or sent nonsense: nothing to answer. And whatever else goes wrong in an
                // answer must not end the app, which an error on a thread of its own would do.
            }
        }
    }
}

/// <summary>The wire format of the pipe: four bytes of length, then UTF-8 JSON. The same for both directions.</summary>
internal static class PipeTalk
{
    private const int MaxMessage = 64 * 1024 * 1024;

    // The name depends on the data folder, so a test with its own folder never meets the real app.
    public static string NameFor(string dataFolder)
    {
        string key = Path.GetFullPath(dataFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!NameRules.DefaultCaseSensitive) key = key.ToUpperInvariant();
        return "oddexplorer-" + XxHash64.HashToUInt64(Encoding.UTF8.GetBytes(key)).ToString("x16");
    }

    public static NamedPipeServerStream? Listen(string name)
    {
        try
        {
            return new NamedPipeServerStream(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException or NotSupportedException)
        {
            return null; // no pipes here: whoever asks reads the saved index itself
        }
    }

    public static async Task<byte[]?> ReadAsync(Stream stream, CancellationToken ct)
    {
        byte[] head = new byte[4];
        if (!await ReadAllAsync(stream, head, ct).ConfigureAwait(false)) return null;
        int length = BinaryPrimitives.ReadInt32LittleEndian(head);
        if (length < 0 || length > MaxMessage) return null;
        byte[] body = new byte[length];
        return await ReadAllAsync(stream, body, ct).ConfigureAwait(false) ? body : null;
    }

    private static async Task<bool> ReadAllAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(read), ct).ConfigureAwait(false);
            if (n <= 0) return false;
            read += n;
        }
        return true;
    }

    public static async Task WriteAsync(Stream stream, byte[] body, CancellationToken ct)
    {
        byte[] message = new byte[body.Length + 4];
        BinaryPrimitives.WriteInt32LittleEndian(message, body.Length);
        body.CopyTo(message, 4);
        await stream.WriteAsync(message, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Whether somebody listens there. Connecting to a pipe that is not there would only wait for it.</summary>
    private static bool IsThere(string pipeName)
    {
        try
        {
            return OperatingSystem.IsWindows() ? Directory.EnumerateFiles(@"\\.\pipe\", pipeName).Any() : File.Exists(Path.Combine(Path.GetTempPath(), "CoreFxPipe_" + pipeName));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return true;
        }
    }

    /// <summary>Asks a running app. False when there is none (or it does not answer): the caller then works alone.</summary>
    public static bool Ask(string pipeName, EngineRequest request, Action<EngineAnswer> tell, CancellationToken ct)
    {
        if (!IsThere(pipeName)) return false;
        bool answered = false;
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            // Elsewhere than on Windows an app that was ended the hard way leaves its name behind, and connecting takes no time.
            pipe.Connect(OperatingSystem.IsWindows() ? 2000 : 300);
            WriteAsync(pipe, JsonSerializer.SerializeToUtf8Bytes(request, EngineTalk.Default.EngineRequest), ct).GetAwaiter().GetResult();
            while (true)
            {
                byte[]? body = ReadAsync(pipe, ct).GetAwaiter().GetResult();
                if ((body is null ? null : JsonSerializer.Deserialize(body, EngineTalk.Default.EngineAnswer)) is not { } part) break;
                answered = true;
                tell(part);
                if (part.IsEnd) return true;
            }
        }
        catch (Exception e) when (!answered && e is TimeoutException or IOException or UnauthorizedAccessException or JsonException or InvalidOperationException
                                      or PlatformNotSupportedException)
        {
            return false;
        }
        return answered ? throw new IOException("OddExplorer was closed in the middle of the answer.") : false;
    }
}
