using System.IO;
using Microsoft.Win32;
using Odd.Commands;

namespace OddExplorer.Services;

/// <summary>Whether "oddexplorer" works in every new terminal of this person: "Use in the terminal" in Settings.</summary>
internal static class TerminalPath
{
    public const string Name = "oddexplorer";

    /// <summary>A copy from a build folder must not take over what belongs to the installed one.</summary>
    public static bool IsTriedOut(string program) => program.Length == 0
        || new[] { "/bin/Debug/", "/bin/Release/", "/obj/", "/artifacts/", "/dotnet" }.Any(part => program.Replace('\\', '/').Contains(part, StringComparison.OrdinalIgnoreCase));

    /// <summary>What a terminal has to find for this app: an AppImage does the commands itself, and all others have the program beside them.</summary>
    /// <param name="app">The app, or the AppImage it is in.</param>
    /// <returns>Null when this copy came without it.</returns>
    public static string? CommandOf(string app)
    {
        if (OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("APPIMAGE") is { Length: > 0 } image)
            return image;
        // An AppImage that unpacked itself for one start and did not say where it is. This folder is gone soon.
        if (app.Contains("/appimage_extracted_", StringComparison.Ordinal))
            return null;
        string program = Path.Combine(Path.GetDirectoryName(app) ?? "", "command", Name + (OperatingSystem.IsWindows() ? ".exe" : ""));
        return File.Exists(program) ? program : null;
    }

    public static bool IsOn(string program)
    {
        try
        {
            if (!OperatingSystem.IsWindows())
                return new FileInfo(Link).LinkTarget == program;
            using var key = Registry.CurrentUser.OpenSubKey("Environment");
            string folder = Path.GetDirectoryName(program)!;
            return (key?.GetValue("Path", "") as string ?? "").Split(';').Any(one => one.Trim('"').TrimEnd('\\').Equals(folder, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    /// <returns>False on a Mac or Linux when the terminal does not look into ~/.local/bin yet. See <see cref="AddToProfile"/>.</returns>
    /// <exception cref="IOException">Another program has this name there. It is not ours to replace.</exception>
    public static bool Set(string program, bool on)
    {
        if (IsOn(program) == on)
            return !on || !NeedsProfile;
        if (!on)
        {
            OnPath.Remove(Name, program);
            return true;
        }

        // A link of ours to a copy that is gone or was moved may be replaced. One to somebody else's program not.
        if (!OperatingSystem.IsWindows() && new FileInfo(Link).LinkTarget is { } other && File.Exists(other) && !IsOurs(other))
            throw new IOException($"{Link} is another program already.");
        OnPath.Add(Name, program);
        return !NeedsProfile;
    }

    /// <summary>For the start of the app: a link that leads to a copy of ours that was moved leads to this one again.</summary>
    public static void Follow(string program)
    {
        if (!OperatingSystem.IsWindows() && new FileInfo(Link).LinkTarget is { } old && old != program && IsOurs(old) && !File.Exists(old))
            Set(program, true);
    }

    private static bool IsOurs(string program) => program.Contains("OddExplorer", StringComparison.OrdinalIgnoreCase);

    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private static string Link => Path.Combine(Home, ".local", "bin", Name);
    public static string ProfileName => OperatingSystem.IsMacOS() ? "~/.zprofile" : "~/.profile";
    private static string Profile => Path.Combine(Home, ProfileName[2..]);
    private const string Mark = "# Added by OddExplorer, so that terminals find oddexplorer";

    /// <summary>A Mac does not look into ~/.local/bin by itself. An app that was not started from a terminal can't know better than the file says.</summary>
    public static bool NeedsProfile => !OperatingSystem.IsWindows()
        && !(Environment.GetEnvironmentVariable("PATH") ?? "").Split(':').Contains(Path.GetDirectoryName(Link))
        && !new[] { ".zprofile", ".zshrc", ".zshenv", ".profile", ".bash_profile", ".bashrc" }.Select(name => Path.Combine(Home, name))
            .Any(file => File.Exists(file) && File.ReadAllText(file).Contains(".local/bin", StringComparison.Ordinal));

    /// <summary>Only after the person said yes: the file is theirs.</summary>
    public static void AddToProfile()
    {
        if (NeedsProfile)
            File.AppendAllText(Profile, $"\n{Mark}\nexport PATH=\"$HOME/.local/bin:$PATH\"\n");
    }
}
