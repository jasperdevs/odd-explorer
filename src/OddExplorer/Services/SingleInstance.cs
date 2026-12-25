using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace OddExplorer.Services;

/// <summary>What OddExplorer can be told from the command line.</summary>
public enum AppRequest
{
    /// <summary>A window with folders. With a path, that one.</summary>
    Open,
    Search,
    Settings,
    Quit,
}

/// <summary>
/// There is one OddExplorer per user. Started again, it tells the one that runs what is wanted, and closes. Only the same
/// user can reach it.
/// </summary>
internal static class SingleInstance
{
    private static FileStream? _lock;
    private static CancellationTokenSource? _stop;

    /// <summary>Another copy with other data, such as a test or a portable one, is another OddExplorer.</summary>
    private static string Name
    {
        get
        {
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(Environment.UserName + "|" + AppStoragePaths.DataDirectory));
            return "OddExplorer-" + Convert.ToHexString(hash, 0, 8);
        }
    }

    /// <summary>True for the first one. The lock is a file, so the system lets go of it when the app is gone, however that happened.</summary>
    public static bool TryBecomeFirst()
    {
        Directory.CreateDirectory(AppStoragePaths.IndexDirectory);
        try
        {
            _lock = new FileStream(Path.Combine(AppStoragePaths.IndexDirectory, "running.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    public static bool Tell(AppRequest request, string? query, TimeSpan timeout)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", Name, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect((int)timeout.TotalMilliseconds);
            // Windows lets only the program that was just started bring a window to the front, and that is this one.
            if (OperatingSystem.IsWindows())
                AllowSetForegroundWindow(-1);
            using var writer = new StreamWriter(pipe, new UTF8Encoding(false));
            writer.WriteLine(request + "|" + query?.ReplaceLineEndings(" "));
            return true;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
        {
            AppDiagnostics.LogWarning("single-instance.tell", ex.Message, ex);
            return false;
        }
    }

    [DllImport("user32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int process);

    public static void Listen(Action<AppRequest, string?> told)
    {
        _stop = new CancellationTokenSource();
        var token = _stop.Token;
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await using var pipe = new NamedPipeServerStream(Name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                    using var reader = new StreamReader(pipe, new UTF8Encoding(false));
                    if (Read(await reader.ReadLineAsync(token).ConfigureAwait(false)) is { } message)
                        told(message.Request, message.Query);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    AppDiagnostics.LogWarning("single-instance.listen", ex.Message, ex);
                    await Task.Delay(500, CancellationToken.None).ConfigureAwait(false);
                }
            }
        }, token);
    }

    public static void Stop()
    {
        _stop?.Cancel();
        _stop = null;
        _lock?.Dispose();
        _lock = null;
    }

    internal static (AppRequest Request, string? Query)? Read(string? message)
    {
        var parts = message?.Split('|', 2);
        return parts is not null && Enum.TryParse<AppRequest>(parts[0], out var request) && Enum.IsDefined(request)
            ? (request, parts is [_, { Length: > 0 } query] ? query : null)
            : null;
    }

    /// <summary>
    /// "OddExplorer", "OddExplorer C:\Pictures", "OddExplorer search budget 2024", "OddExplorer settings" or "OddExplorer quit".
    /// The system starts us with a folder when OddExplorer opens folders for it.
    /// </summary>
    internal static (AppRequest Request, string? Query) FromArguments(string[] arguments) => arguments switch
    {
        ["settings" or "--settings"] => (AppRequest.Settings, null),
        ["quit" or "--quit"] => (AppRequest.Quit, null),
        ["capture"] => (AppRequest.Search, null), // what the shared code for GNOME starts for our shortcut
        ["search" or "--search", .. var words] => (AppRequest.Search, string.Join(' ', words) is { Length: > 0 } query ? query : null),
        _ => (AppRequest.Open, arguments.FirstOrDefault(argument => !argument.StartsWith("--", StringComparison.Ordinal)) is { Length: > 0 } path ? FullPath(Shell.DefaultForFolders.FolderFrom(path)) : null),
    };

    /// <summary>The one that runs has another folder as its current one.</summary>
    private static string FullPath(string path)
    {
        try
        {
            return path.StartsWith("::", StringComparison.Ordinal) || path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) ? path : Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException)
        {
            return path;
        }
    }
}
