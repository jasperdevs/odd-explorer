using System.Diagnostics;
using System.Runtime.InteropServices;
using Odd.Commands;
using OddExplorer.Services;

namespace OddExplorer.Commands;

/// <summary>The app with the windows: where it is, how it is started, and how it is told something.</summary>
internal static class AppProgram
{
    /// <summary>Beside the folder of this program, or in the AppImage that it came with.</summary>
    public static string? Find(Home home)
    {
        if (home.App is not null)
            return home.App;
        if (OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("APPIMAGE") is { Length: > 0 } image)
            return image;
        string name = OperatingSystem.IsWindows() ? "OddExplorer.exe" : "OddExplorer", folder = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
        return Path.GetDirectoryName(folder) is { } above && File.Exists(Path.Combine(above, name)) ? Path.Combine(above, name) : null;
    }

    /// <summary>A copy from a build folder.</summary>
    public static bool IsTriedOut => TerminalPath.IsTriedOut(Environment.ProcessPath ?? "");

    public static string FindOr(Home home) => Find(home) ?? throw new IOException("The app OddExplorer is not beside this program.");

    /// <summary>Tells the app, and starts it when it is not open.</summary>
    public static async Task TellAsync(Run run, Home home, AppMessage message)
    {
        AllowWindow();
        if (await AppTalk.AskAsync(home.Data, message, run.Stop).ConfigureAwait(false) is not { } reply)
        {
            string app = FindOr(home);
            if (!home.ReadSettings().Settings.HasSetUp)
            {
                // The first start asks which folders it may read. Whatever was wanted comes after that.
                Start(home, app, []);
                run.Note("OddExplorer is opened for the first time, and asks a few things first.");
                return;
            }

            Start(home, app, ["--background"]);
            long until = Environment.TickCount64 + 30_000;
            while ((reply = await AppTalk.AskAsync(home.Data, message, run.Stop).ConfigureAwait(false)!) is null)
            {
                if (Environment.TickCount64 > until)
                    throw new IOException("OddExplorer was started, but it doesn't answer.");
                await Task.Delay(50, run.Stop).ConfigureAwait(false);
            }
        }

        if (reply.Problem is { } problem)
            throw new IOException(problem);
    }

    private static void Start(Home home, string app, IReadOnlyList<string> words)
    {
        if (home.IsOther)
            words = ["--data", home.Data, .. words];
        if (home.Starts is { } starts)
            starts(app, words);
        else
            Begin(app, words)?.Dispose();
    }

    /// <summary>
    /// The app goes on when the terminal is closed, and gets nothing of its pipes: whoever reads the output of this command
    /// would wait until the app is closed.
    /// </summary>
    public static Process? Begin(string app, IReadOnlyList<string> words)
    {
        // Windows gives a program that the shell starts none of our handles. The app is a window, so no console opens.
        if (OperatingSystem.IsWindows())
            return Process.Start(new ProcessStartInfo(app, words) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(app) });
        if (OperatingSystem.IsLinux() && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")) && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
            throw new IOException("There is no screen here to open a window on.");
        var start = OperatingSystem.IsMacOS() && app.IndexOf(".app/", StringComparison.Ordinal) is > 0 and var end
            ? new ProcessStartInfo("/usr/bin/open", ["-n", "-a", app[..(end + 4)], "--args", .. words])
            : new ProcessStartInfo("/bin/sh", ["-c", "nohup \"$0\" \"$@\" > /dev/null 2>&1 < /dev/null &", app, .. words]);
        start.UseShellExecute = false;
        Clean(start);
        return Process.Start(start);
    }

    /// <summary>An AppImage finds out by itself where it is. What ours was told is no longer true for the next one.</summary>
    public static void Clean(ProcessStartInfo start)
    {
        foreach (string name in (string[])["ARGV0", "APPDIR", "APPIMAGE", "OWD"])
            start.Environment.Remove(name);
    }

    /// <summary>Windows lets a program come to the front only when the one that is in front now allows it.</summary>
    private static void AllowWindow()
    {
        if (OperatingSystem.IsWindows())
            AllowSetForegroundWindow(-1);
    }

    [DllImport("user32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int process);
}
