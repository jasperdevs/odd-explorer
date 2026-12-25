namespace OddExplorer.Shell;

/// <summary>
/// Opening folders with OddExplorer by default, for this user only. Everything that is changed is written down first, and turning it off
/// puts exactly that back. Whoever removes the app calls TurnOff first.
/// </summary>
public static class DefaultForFolders
{
    /// <summary>Not on macOS: Finder keeps opening folders whatever is set there.</summary>
    public static bool IsPossible => OperatingSystem.IsWindows() || OperatingSystem.IsLinux();

    public static bool IsOn => Quiet.Try(() => OperatingSystem.IsWindows() ? WindowsFolders.ForThisUser().IsOn
                                             : OperatingSystem.IsLinux() && LinuxFolders.ForThisUser().IsOn, false);

    /// <summary>Folders, or Win+E, start this very program. Also true when another app took over a part of it since it was turned on.</summary>
    public static bool LeadsTo(string program) => Quiet.Try(() => OperatingSystem.IsWindows() ? WindowsFolders.ForThisUser().LeadsTo(program)
                                             : OperatingSystem.IsLinux() && LinuxFolders.ForThisUser().LeadsTo(program), false);

    /// <summary>program: the full path of the app, which then gets the folder as its argument. See FolderFrom. Look at IsOn to see whether it worked.</summary>
    public static void TurnOn(string program) => Quiet.Try(() =>
    {
        if (OperatingSystem.IsWindows()) WindowsFolders.ForThisUser().TurnOn(program);
        else if (OperatingSystem.IsLinux()) LinuxFolders.ForThisUser().TurnOn(program);
    });

    public static void TurnOff() => Quiet.Try(() =>
    {
        if (OperatingSystem.IsWindows()) WindowsFolders.ForThisUser().TurnOff();
        else if (OperatingSystem.IsLinux()) LinuxFolders.ForThisUser().TurnOff();
    });

    /// <summary>
    /// The folder in an argument the system started us with. Windows writes "D:\" for a drive, and \" is a quotation mark to every program,
    /// so D:" arrives. Linux gives file:// addresses.
    /// </summary>
    public static string FolderFrom(string argument) =>
        OperatingSystem.IsWindows() && argument.EndsWith('"') ? argument.TrimEnd('"') + '\\' :
        FileClipboardFormats.FromUri(argument) ?? argument;
}
