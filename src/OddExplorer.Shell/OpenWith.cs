namespace OddExplorer.Shell;

/// <summary>An app that can open a file. Open starts it with the files and may be called on any thread.</summary>
public sealed record AppChoice(string Name, Pixels? Icon, bool IsDefault, Action<IReadOnlyList<string>> Open);

public static class OpenWith
{
    /// <summary>The apps for this file, the default one first. Not on the window's thread: it reads icons.</summary>
    public static IReadOnlyList<AppChoice> For(string path) =>
        string.IsNullOrEmpty(path) ? [] :
        Quiet.Try(() => OperatingSystem.IsWindows() ? WindowsOpenWith.For(path)
                      : OperatingSystem.IsMacOS() ? MacOpenWith.For(path)
                      : LinuxOpenWith.For(path), []);

    /// <summary>The system's own "How do you want to open this file?". false where there is none.</summary>
    public static bool Choose(nint ownerWindow, string path) =>
        Quiet.Try(() => OperatingSystem.IsWindows() && WindowsOpenWith.Choose(ownerWindow, path), false);
}
