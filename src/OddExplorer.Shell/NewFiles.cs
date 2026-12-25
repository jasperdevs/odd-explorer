namespace OddExplorer.Shell;

/// <summary>A kind of file that the system or one of its apps can start.</summary>
/// <param name="Name">What people call it: "Microsoft Word Document". On Linux the name of the template.</param>
/// <param name="Extension">With its dot.</param>
/// <param name="FileName">What the new file is called, when the system says that itself. Else null.</param>
public sealed record NewFileKind(string Name, string Extension, string? FileName)
{
    internal Func<byte[]?> Read { get; init; } = () => null;

    /// <summary>What is in a new one, or null when it can't be read any more. Not on the window's thread.</summary>
    public byte[]? Content() => Quiet.Try(Read, null);
}

/// <summary>
/// What stands under "New" in the file manager of the system: on Windows what apps have registered, on Linux what somebody has put
/// into the folder for templates. A Mac has no such thing.
/// </summary>
public static class NewFiles
{
    internal const int Largest = 64 << 20;

    /// <summary>In the order of their names. Not on the window's thread: on Windows it looks through all kinds of files.</summary>
    public static IReadOnlyList<NewFileKind> Kinds()
    {
        var kinds = Quiet.Try<IReadOnlyList<NewFileKind>>(() => OperatingSystem.IsWindows() ? WindowsNewFiles.ForThisUser() : OperatingSystem.IsLinux() ? InFolder(Templates()) : [], []);
        return [.. kinds.OrderBy(kind => kind.Name, StringComparer.CurrentCultureIgnoreCase).Take(40)];
    }

    internal static byte[]? ReadFile(string path) => new FileInfo(path) is { Exists: true, Length: <= Largest } ? File.ReadAllBytes(path) : null;

    // Linux

    /// <summary>null: there is none. Without one of its own the settings name the home folder, and that is full of other things.</summary>
    private static string? Templates()
    {
        string settings = Path.Combine(Xdg.Config, "user-dirs.dirs");
        return File.Exists(settings) ? TemplatesIn(File.ReadAllLines(settings), Xdg.Home) : Path.Combine(Xdg.Home, "Templates");
    }

    internal static string? TemplatesIn(IEnumerable<string> settings, string home)
    {
        string? said = settings.Select(line => line.Trim()).LastOrDefault(line => line.StartsWith("XDG_TEMPLATES_DIR=", StringComparison.Ordinal))?["XDG_TEMPLATES_DIR=".Length..].Trim('"');
        string folder = said is null ? home + "/Templates" : said.Replace("$HOME", home);
        return folder.TrimEnd('/') == home.TrimEnd('/') ? null : folder;
    }

    internal static IReadOnlyList<NewFileKind> InFolder(string? folder) => folder is null || !Directory.Exists(folder) ? [] :
        [.. new DirectoryInfo(folder).EnumerateFiles().Where(file => !file.Name.StartsWith('.') && !file.Name.EndsWith('~') && file.Length <= Largest)
            .Select(file => new NewFileKind(Path.GetFileNameWithoutExtension(file.Name), file.Extension, file.Name) { Read = () => ReadFile(file.FullName) })];
}
