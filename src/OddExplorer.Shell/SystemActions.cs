namespace OddExplorer.Shell;

/// <summary>What the system itself does with files: share, print, and a picture behind everything. Each is only offered where it works.</summary>
public static class SystemActions
{
    private static readonly HashSet<string> Backgrounds = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".jpe", ".jfif", ".png", ".bmp", ".gif", ".tif", ".tiff" };

    /// <summary>Windows and Mac. Linux has no such thing that every desktop knows. Only files.</summary>
    public static bool CanShare(IReadOnlyList<string> files) => files.Count is > 0 and <= 100 && Quiet.Try(() =>
#if WINDOWS
        WindowsShare.IsPossible
#else
        OperatingSystem.IsMacOS()
#endif
        , false);

    /// <summary>The window of the system with the people and apps. On the thread of the window.</summary>
    public static async Task<bool> ShareAsync(nint window, IReadOnlyList<string> files)
    {
        try
        {
#if WINDOWS
            return await WindowsShare.ShowAsync(window, files);
#else
            await Task.CompletedTask.ConfigureAwait(false);
            return OperatingSystem.IsMacOS() && MacActions.Share(window, files);
#endif
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
    }

    /// <summary>Quick enough for a menu. It says whether an app prints files of this kind, not whether there is a printer.</summary>
    public static bool CanPrint(IReadOnlyList<string> files) => files.Count is > 0 and <= 15 && Quiet.Try(() =>
        OperatingSystem.IsWindows() ? files.Select(WindowsActions.KindOf).Distinct(StringComparer.OrdinalIgnoreCase).All(WindowsActions.CanPrint)
        : OperatingSystem.IsMacOS() ? files.All(MacActions.CanPrint) : files.All(LinuxActions.CanPrint) && LinuxActions.Find("lp") is not null, false);

    /// <summary>Linux prints at once, without a window of its own, so somebody has to be asked first. null: there is no printer, or this is another system.</summary>
    public static string? Printer() => OperatingSystem.IsLinux() ? Quiet.Try(() => LinuxActions.Printer(Programs.Run("lpstat", ["-d"], TimeSpan.FromSeconds(5))), null) : null;

    /// <summary>The app of each file prints it, as in the file manager of the system. On a Mac on the thread of the window.</summary>
    public static bool Print(nint window, IReadOnlyList<string> files) => Quiet.Try(() =>
        OperatingSystem.IsWindows() ? WindowsActions.Print(window, files) : OperatingSystem.IsMacOS() ? MacActions.Print(files) : LinuxActions.Print(files), false);

    public static bool CanBeBackground(string file) => Backgrounds.Contains(Path.GetExtension(file))
        && (!OperatingSystem.IsLinux() || LinuxActions.Background(Xdg.Desktops, file).Count > 0);

    /// <summary>On a Mac on the thread of the window.</summary>
    public static bool SetBackground(string file) => File.Exists(file) && Quiet.Try(() =>
        OperatingSystem.IsWindows() ? WindowsActions.SetBackground(file) : OperatingSystem.IsMacOS() ? MacActions.SetBackground(file)
        : LinuxActions.Background(Xdg.Desktops, file) is { Count: > 0 } steps && steps.Select(step => Programs.Run(step.Program, step.Arguments, TimeSpan.FromSeconds(10)) is not null).ToList().Contains(true), false);
}
