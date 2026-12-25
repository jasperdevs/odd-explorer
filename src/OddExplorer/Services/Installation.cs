namespace OddExplorer.Services;

/// <summary>What this copy tells the system about itself: start with it, and be in its menu.</summary>
internal static partial class Installation
{
    private static string? Command => Program.Length == 0 ? null : TerminalPath.CommandOf(Program);

    /// <summary>"Use in the terminal" in Settings. Not in a copy that came without the command, as from a build folder.</summary>
    public static bool CanHaveCommand => Command is not null;
    public static bool HasCommand => Command is { } command && TerminalPath.IsOn(command);

    /// <summary>Terminals that are open already learn it when they are opened again.</summary>
    public static void SetCommand(bool available)
    {
        if (!IsDevelopmentCopy && Command is { } command)
            TerminalPath.Set(command, available);
    }

    /// <summary>
    /// On Linux and a Mac there is no setup, so the first start makes the link that terminals follow. Only once: whoever
    /// turned it off keeps it off. On Windows setup does it, and a portable copy leaves it alone.
    /// </summary>
    public static void AddCommand()
    {
        // Out of a disk image, or from the place where a Mac keeps what was just downloaded, it is not there for long.
        if (OperatingSystem.IsWindows() || IsDevelopmentCopy || Command is not { } command || command.StartsWith("/Volumes/", StringComparison.Ordinal) || command.Contains("/AppTranslocation/", StringComparison.Ordinal))
            return;
        TerminalPath.Follow(command);
        string once = System.IO.Path.Combine(AppStoragePaths.DataDirectory, "terminal");
        if (System.IO.File.Exists(once))
            return;
        System.IO.File.WriteAllText(once, "");
        TerminalPath.Set(command, true);
    }

    /// <summary>A copy from a build folder must not take over what belongs to the installed one, and neither must a test.</summary>
    internal static bool IsDevelopmentCopy
    {
        get
        {
            string program = Program.Replace('\\', '/');
            return AppStoragePaths.Override is not null || TerminalPath.IsTriedOut(program);
        }
    }
}
