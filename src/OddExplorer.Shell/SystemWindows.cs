namespace OddExplorer.Shell;

/// <summary>Windows that belong to the system or to other apps. false when there is no such thing here or it did not open.</summary>
public static class SystemWindows
{
    /// <summary>Not on Linux: the window there is ours, the same on every desktop.</summary>
    public static bool ShowProperties(nint ownerWindow, IReadOnlyList<string> paths) =>
        paths.Count > 0 && Quiet.Try(() => OperatingSystem.IsWindows() ? WindowsWindows.ShowProperties(ownerWindow, paths)
                                         : OperatingSystem.IsMacOS() && MacWindows.ShowInfo(paths), false);

    public static bool OpenTerminal(string folder) =>
        Directory.Exists(folder) && Quiet.Try(() => OperatingSystem.IsWindows() ? WindowsWindows.OpenTerminal(folder)
                                                  : OperatingSystem.IsMacOS() ? Programs.Start("/usr/bin/open", ["-a", "Terminal", folder])
                                                  : LinuxWindows.OpenTerminal(folder), false);

    /// <summary>Windows only: the folder behind a name like shell:startup. null: no such name, or it is no folder on a drive.</summary>
    public static string? FolderNamed(string name) =>
        Quiet.Try(() => OperatingSystem.IsWindows() ? WindowsWindows.FolderNamed(name) : null, null);

    /// <summary>Mac only: smb://server/share. The system asks for the name and the password, and the drive is there after that.</summary>
    public static bool ConnectTo(string address) =>
        Quiet.Try(() => OperatingSystem.IsMacOS() && Programs.Start("/usr/bin/open", [address]), false);

    /// <summary>Windows only. The system asks first; false when the answer was no.</summary>
    public static bool RunAsAdministrator(string path) =>
        Quiet.Try(() => OperatingSystem.IsWindows() && WindowsWindows.RunAsAdministrator(path), false);

    /// <summary>Windows only, on the window's thread: it returns when the dialog is closed, true when a drive was added.</summary>
    public static bool MapNetworkDrive(nint ownerWindow) =>
        Quiet.Try(() => OperatingSystem.IsWindows() && WindowsWindows.MapNetworkDrive(ownerWindow), false);
}
