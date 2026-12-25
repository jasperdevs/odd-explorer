using System.IO;
using System.Runtime.InteropServices;

namespace OddExplorer.Services;

/// <summary>
/// An AppImage is one file, so the link that terminals find leads to the whole app. Called by the name of the command, it
/// becomes the command: this process turns into it, so pipes, Ctrl+C, and the exit code are those of the command itself.
/// </summary>
internal static partial class CommandInImage
{
    public static void Run(string[] arguments)
    {
        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("APPIMAGE") is not { Length: > 0 } image
            || !IsCalledByName(Environment.GetEnvironmentVariable("ARGV0"), image))
            return;
        string program = Path.Combine(AppContext.BaseDirectory, "command", TerminalPath.Name);
        // Only when it can't be started does this come back.
        execv(program, [program, .. arguments, null]);
        Console.Error.WriteLine($"{TerminalPath.Name}: {program} could not be started.");
        Environment.Exit(1);
    }

    /// <summary>Somebody may have given the file itself this name. Then it is still the app.</summary>
    internal static bool IsCalledByName(string? called, string image) => Path.GetFileName(called) == TerminalPath.Name && Path.GetFileName(image) != TerminalPath.Name;

    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int execv(string program, string?[] arguments);
}
