using Odd.Commands;
using OddExplorer.Services;

namespace OddExplorer.Commands;

/// <summary>What Settings changes in the system and not in its own file: the command in every terminal, and folders of other apps.</summary>
internal static class SystemSettings
{
    public static IEnumerable<Setting> Of(Home home)
    {
        if (home.IsOther)
            yield break;
        if (Shell.DefaultForFolders.IsPossible && AppProgram.Find(home) is { } app)
            yield return new("open-folders-here", "Folders of other apps open in OddExplorer.", "on or off", _ => Shell.DefaultForFolders.IsOn ? "on" : "off", (_, value) => OnOff(value, on =>
            {
                if (on)
                    Shell.DefaultForFolders.TurnOn(app);
                else
                    Shell.DefaultForFolders.TurnOff();
            }));
        if (!AppProgram.IsTriedOut)
            yield return new("terminal", "This command works in every new terminal.", "on or off", _ => TerminalPath.IsOn(Program) ? "on" : "off", (_, value) => OnOff(value, on => TerminalPath.Set(Program, on)));
    }

    /// <summary>What the link or the path leads to. An AppImage is one file, and does the commands when it is called by their name.</summary>
    public static string Program => Environment.GetEnvironmentVariable("APPIMAGE") is { Length: > 0 } image ? image : Environment.ProcessPath!;

    private static bool OnOff(string value, Action<bool> set)
    {
        bool? on = value.ToLowerInvariant() switch { "on" or "yes" or "true" => true, "off" or "no" or "false" => false, _ => null };
        if (on is { } wanted)
            set(wanted);
        return on is not null;
    }
}
