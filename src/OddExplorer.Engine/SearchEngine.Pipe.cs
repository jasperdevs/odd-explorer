using System.Buffers.Binary;
using System.IO.Hashing;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace OddExplorer.Engine;

// The door for `oddex`: a named pipe only the same user can open. A request is the command line's words, the
// answer is what the command would have printed. Both sides run the same code (CommandLine.Execute).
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
            _ = Task.Run(() => PipeLoop(first, ct));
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

    private async Task PipeLoop(NamedPipeServerStream? server, CancellationToken ct)
    {
        int failures = 0;
        while (!ct.IsCancellationRequested && failures < 5)
        {
            server ??= PipeTalk.Listen(PipeName);
            if (server is null) return;
            try
            {
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                failures = 0;
                NamedPipeServerStream connected = server;
                _ = Task.Run(() => Serve(connected, ct), CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
                server.Dispose();
                return;
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or UnauthorizedAccessException)
            {
                // Someone connected and left at once, or is not allowed: this instance is used up.
                failures++;
                server.Dispose();
            }
            server = null;
        }
    }

    private async Task Serve(NamedPipeServerStream pipe, CancellationToken ct)
    {
        using (pipe)
        {
            try
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(TimeSpan.FromSeconds(10)); // for the request to arrive; the work may take longer
                byte[]? request = await PipeTalk.ReadAsync(pipe, limit.Token).ConfigureAwait(false);
                if (request is null) return;
                string[] args = PipeTalk.ParseRequest(request);
                var output = new StringWriter();
                var error = new StringWriter();
                int exit;
                try
                {
                    exit = _disposed ? 2 : CommandLine.Execute(this, args, output, error, ct);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (ObjectDisposedException)
                {
                    exit = 2;
                    error.WriteLine("The app is closing.");
                }
                await PipeTalk.WriteAsync(pipe, PipeTalk.MakeAnswer(exit, output.ToString(), error.ToString()), ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException or JsonException or InvalidOperationException)
            {
                // The other side went away or sent nonsense: nothing to answer.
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
        if (!NameIndex.DefaultCaseSensitive) key = key.ToUpperInvariant();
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
            return null; // no pipes here: `oddex` reads the saved index itself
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

    public static byte[] MakeRequest(IReadOnlyList<string> args)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteStartArray("args");
            foreach (string arg in args) json.WriteStringValue(arg);
            json.WriteEndArray();
            json.WriteEndObject();
        }
        return stream.ToArray();
    }

    public static string[] ParseRequest(byte[] body)
    {
        using JsonDocument document = JsonDocument.Parse(body);
        if (document.RootElement.ValueKind != JsonValueKind.Object ||
            !document.RootElement.TryGetProperty("args", out JsonElement args) || args.ValueKind != JsonValueKind.Array)
            throw new JsonException("no args");
        var list = new List<string>();
        foreach (JsonElement arg in args.EnumerateArray())
            if (arg.ValueKind == JsonValueKind.String) list.Add(arg.GetString() ?? "");
        return [.. list];
    }

    public static byte[] MakeAnswer(int exit, string output, string error)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteNumber("exit", exit);
            json.WriteString("out", output);
            json.WriteString("err", error);
            json.WriteEndObject();
        }
        return stream.ToArray();
    }

    /// <summary>Asks a running app. False when there is none (or it does not answer): the caller then works alone.</summary>
    public static bool TryAsk(string pipeName, IReadOnlyList<string> args, out int exit, out string output, out string error)
    {
        exit = 2;
        output = error = "";
        try
        {
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            pipe.Connect(120);
            WriteAsync(pipe, MakeRequest(args), CancellationToken.None).GetAwaiter().GetResult();
            byte[]? answer = ReadAsync(pipe, CancellationToken.None).GetAwaiter().GetResult();
            if (answer is null) return false;
            using JsonDocument document = JsonDocument.Parse(answer);
            JsonElement root = document.RootElement;
            exit = root.GetProperty("exit").GetInt32();
            output = root.GetProperty("out").GetString() ?? "";
            error = root.GetProperty("err").GetString() ?? "";
            return true;
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException or JsonException or InvalidOperationException
                                      or KeyNotFoundException or PlatformNotSupportedException or FormatException)
        {
            return false;
        }
    }
}
