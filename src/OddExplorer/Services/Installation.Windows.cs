using System.IO;
using Microsoft.Win32;

namespace OddExplorer.Services;

internal static partial class Installation
{
    private const string RunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", Name = "OddExplorer";

    /// <summary>Velopack replaces the folder "current" at an update, and keeps this program beside it, which starts the newest.</summary>
    internal static string Program => Environment.ProcessPath ?? "";

    public static void SetStartsWithSystem(bool starts)
    {
        if (IsDevelopmentCopy)
            return;
        using var key = Registry.CurrentUser.CreateSubKey(RunKey) ?? throw new IOException("Windows did not open the list of programs that start with it.");
        if (starts)
            key.SetValue(Name, $"\"{Program}\" --background");
        else if (IsOursOrGone(key.GetValue(Name) as string))
            key.DeleteValue(Name, throwOnMissingValue: false);
    }

    /// <summary>For the uninstaller: nothing may point at a program that is gone.</summary>
    public static void Forget()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        key?.DeleteValue(Name, throwOnMissingValue: false);
        if (HasCommand)
            SetCommand(false);
        Shell.DefaultForFolders.TurnOff();
    }

    /// <summary>The uninstaller of Velopack does it, after OddExplorer is closed.</summary>
    public static Task<string?> PutProgramAway(Func<string, Task> _) => Task.FromResult<string?>(null);

    public static void Uninstall()
    {
        string uninstaller = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Program)!, "..", "Update.exe"));
        if (!IsDevelopmentCopy && File.Exists(uninstaller))
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uninstaller, "--uninstall --silent") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath() })?.Dispose();
    }

    private static string CommandFolder => Path.GetDirectoryName(Program) ?? "";
    public static bool CanHaveCommand => File.Exists(Path.Combine(CommandFolder, "oddex.exe"));
    private static List<string> SearchedFolders => [.. (Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User) ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)];
    public static bool HasCommand => SearchedFolders.Contains(CommandFolder, StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether a terminal finds "oddex". Terminals that are open already learn it when they are opened again.</summary>
    public static void SetCommand(bool available)
    {
        if (IsDevelopmentCopy || HasCommand == available)
            return;
        // Read as it is written: other programs put %NAMES% there, which must not be replaced by what they stand for now.
        using var key = Registry.CurrentUser.CreateSubKey("Environment") ?? throw new IOException("Windows did not open your environment.");
        string before = key.GetValue("Path", "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
        var folders = before.Split(';', StringSplitOptions.RemoveEmptyEntries).Where(folder => !folder.Equals(CommandFolder, StringComparison.OrdinalIgnoreCase)).ToList();
        if (available)
            folders.Add(CommandFolder);
        key.SetValue("Path", string.Join(';', folders), RegistryValueKind.ExpandString);
        // Setting any value through .NET also tells the running programs. This one is gone again at once.
        Environment.SetEnvironmentVariable("ODDEXPLORER_PATH_CHANGED", null, EnvironmentVariableTarget.User);
    }

    /// <summary>The installed one makes its shortcut in the Start menu with the installer.</summary>
    public static void AddToMenu() { }

    private static bool IsOursOrGone(string? line)
    {
        if (line is null)
            return false;
        string program = line.StartsWith('"') && line.IndexOf('"', 1) is > 0 and var end ? line[1..end] : line;
        return program.Equals(Program, StringComparison.OrdinalIgnoreCase) || !File.Exists(program);
    }
}
