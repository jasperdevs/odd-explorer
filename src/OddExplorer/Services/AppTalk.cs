using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OddExplorer.Services;

/// <summary>What the command line wants from the app that runs.</summary>
/// <param name="What">open, show, search, open-settings, large-files, large-folders, duplicates, quit, change, import, reset, forget-views, update, or new-window.</param>
internal sealed record AppMessage(string What, IReadOnlyList<string> Words);

/// <param name="Problem">Why it did not work, as a sentence. Null: done.</param>
internal sealed record AppReply(string? Problem);

[JsonSerializable(typeof(AppMessage))]
[JsonSerializable(typeof(AppReply))]
internal sealed partial class AppTalkJson : JsonSerializerContext;

/// <summary>
/// The way from the command line into the running app and back: one line each, over a pipe that only the same user can open. Unlike
/// the message of a second start it has an answer, so a script knows that a setting is really changed.
/// </summary>
internal static class AppTalk
{
    private const int MostLetters = 4 * 1024 * 1024;

    /// <summary>How long an answer can take. All that is asked takes a moment, except to bring a new version.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    /// <summary>Another data folder is another OddExplorer.</summary>
    internal static string NameFor(string dataFolder)
    {
        string key = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataFolder));
        if (!OperatingSystem.IsLinux())
            key = key.ToUpperInvariant();
        return "OddExplorer-ask-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Environment.UserName + "|" + key)), 0, 8);
    }

    /// <summary>Whether the app is there. Connecting would wait for one that is not.</summary>
    public static bool IsThere(string dataFolder)
    {
        string name = NameFor(dataFolder);
        try
        {
            return OperatingSystem.IsWindows() ? Directory.EnumerateFiles(@"\\.\pipe\", name).Any() : File.Exists(PipeFile(name));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string PipeFile(string name) => Path.Combine(Path.GetTempPath(), "CoreFxPipe_" + name);

    /// <returns>Null when no app is there.</returns>
    /// <exception cref="IOException">It is there and did not answer.</exception>
    public static async Task<AppReply?> AskAsync(string dataFolder, AppMessage message, CancellationToken stop)
    {
        if (!IsThere(dataFolder))
            return null;
        await using var pipe = new NamedPipeClientStream(".", NameFor(dataFolder), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await pipe.ConnectAsync(OperatingSystem.IsWindows() ? 2000 : 300, stop).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return null; // an app that was ended the hard way leaves the name of its pipe behind on Linux and macOS
        }

        byte[] line = [.. JsonSerializer.SerializeToUtf8Bytes(message, AppTalkJson.Default.AppMessage), (byte)'\n'];
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(stop);
        if (message.What != "update")
            patience.CancelAfter(Patience);
        string? answer = null;
        try
        {
            await pipe.WriteAsync(line, patience.Token).ConfigureAwait(false);
            await pipe.FlushAsync(patience.Token).ConfigureAwait(false);
            using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 1024, leaveOpen: true);
            answer = await reader.ReadLineAsync(patience.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested)
        {
            // It is said below, as when the app ended meanwhile.
        }

        return answer is null ? throw new IOException("OddExplorer is open, but it doesn't answer.") : JsonSerializer.Deserialize(answer, AppTalkJson.Default.AppReply);
    }

    /// <summary>Until <paramref name="stop"/>. <paramref name="told"/> comes on another thread, and gives the answer.</summary>
    /// <param name="log">For what went wrong with the pipe.</param>
    public static void Listen(string dataFolder, Func<AppMessage, Task<AppReply>> told, Action<Exception> log, CancellationToken stop)
    {
        string name = NameFor(dataFolder);
        _ = Task.Run(async () =>
        {
            NamedPipeServerStream? next = null;
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    next ??= New();
                    await next.WaitForConnectionAsync(stop).ConfigureAwait(false);
                    // The next one is there before this one is answered. In a moment with none, a command would think that the
                    // app is closed. Several also mean that one that says nothing does not keep the others out.
                    var pipe = next;
                    next = null;
                    try
                    {
                        next = New();
                    }
                    finally
                    {
                        _ = AnswerAsync(pipe, told, log, stop);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
                {
                    log(ex);
                    next?.Dispose();
                    next = null;
                    await Task.Delay(500, CancellationToken.None).ConfigureAwait(false);
                }
            }

            next?.Dispose();
        }, CancellationToken.None);

        NamedPipeServerStream New() => new(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
    }

    private static async Task AnswerAsync(NamedPipeServerStream pipe, Func<AppMessage, Task<AppReply>> told, Action<Exception> log, CancellationToken stop)
    {
        await using (pipe)
        {
            try
            {
                using var patience = CancellationTokenSource.CreateLinkedTokenSource(stop);
                patience.CancelAfter(TimeSpan.FromSeconds(5));
                var line = new MemoryStream();
                byte[] part = new byte[4096];
                while (true)
                {
                    int read = await pipe.ReadAsync(part, patience.Token).ConfigureAwait(false);
                    if (read == 0 || line.Length > MostLetters)
                        return;
                    line.Write(part, 0, read);
                    if (part.AsSpan(0, read).Contains((byte)'\n'))
                        break;
                }

                if (JsonSerializer.Deserialize(Encoding.UTF8.GetString(line.ToArray()), AppTalkJson.Default.AppMessage) is not { What: not null, Words: not null } message)
                    return;
                var reply = await told(message).ConfigureAwait(false);
                await pipe.WriteAsync((byte[])[.. JsonSerializer.SerializeToUtf8Bytes(reply, AppTalkJson.Default.AppReply), (byte)'\n'], CancellationToken.None).ConfigureAwait(false);
                await pipe.FlushAsync(CancellationToken.None).ConfigureAwait(false);
                if (OperatingSystem.IsWindows())
                    pipe.WaitForPipeDrain();
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or JsonException)
            {
                log(ex);
            }
        }
    }
}
