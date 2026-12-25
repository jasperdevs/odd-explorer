using System.Text;

namespace OddExplorer.Shell;

/// <summary>
/// The default app for inode/directory, in the file that "xdg-mime default" also writes. It is written here directly, because xdg-mime
/// cannot take an entry out again.
/// https://specifications.freedesktop.org/mime-apps-spec/latest/
/// </summary>
internal sealed class LinuxFolders(string configFolder, string dataFolder)
{
    private const string Section = "[Default Applications]", Kind = "inode/directory=", App = "oddexplorer-folders.desktop";

    private string List => Path.Combine(configFolder, "mimeapps.list");
    private string Record => Path.Combine(configFolder, "OddExplorer", "folders-before");
    private string AppFile => Path.Combine(dataFolder, "applications", App);

    internal static LinuxFolders ForThisUser() => new(Xdg.Config, Xdg.Data);

    internal bool IsOn => File.Exists(AppFile) && Find(ReadLines()) is (var line, _, _) && line >= 0 && Value(ReadLines()[line]).Split(';')[0] == App;

    internal bool LeadsTo(string program) => File.Exists(AppFile) && File.ReadAllText(AppFile).Contains($"Exec={Quote(program)} ", StringComparison.Ordinal);

    private List<string> ReadLines() => File.Exists(List) ? [.. File.ReadAllText(List).Split('\n')] : [];
    private static string Value(string line) => line[(line.IndexOf('=') + 1)..].Trim();

    /// <summary>Where the entry is, where its section starts, and where that ends. -1 for what is not there.</summary>
    private static (int Line, int Start, int End) Find(List<string> lines)
    {
        int start = lines.FindIndex(line => line.Trim() == Section);
        if (start < 0) return (-1, -1, -1);
        int end = lines.FindIndex(start + 1, line => line.StartsWith('['));
        if (end < 0) end = lines.Count;
        int found = lines.FindIndex(start + 1, end - start - 1, line => line.Replace(" ", "").StartsWith(Kind, StringComparison.Ordinal));
        return (found, start, end);
    }

    internal void TurnOn(string program)
    {
        if (!Path.IsPathRooted(program) || !File.Exists(program)) return;
        Write(AppFile, $"""
            [Desktop Entry]
            Type=Application
            Name=OddExplorer
            Exec={Quote(program)} %U
            Icon=com.jasperdevs.oddexplorer
            MimeType=inode/directory;
            NoDisplay=true
            StartupNotify=true

            """);
        if (IsOn) return;
        var lines = ReadLines();
        var (line, start, end) = Find(lines);
        // Written down first: "no file", "no entry", or the entry as it was.
        Write(Record, !File.Exists(List) ? "no file" : line < 0 ? start < 0 ? "no section" : "no entry" : "entry " + lines[line]);
        if (line >= 0) lines[line] = Kind + App;
        else if (start >= 0) lines.Insert(start + 1, Kind + App);
        else lines.InsertRange(0, [Section, Kind + App, ""]);
        Write(List, string.Join('\n', lines));
    }

    internal void TurnOff()
    {
        var lines = ReadLines();
        var (line, start, _) = Find(lines);
        string before = File.Exists(Record) ? File.ReadAllText(Record) : "no entry";
        // Whoever chose another app since then keeps that.
        if (line >= 0 && Value(lines[line]).TrimEnd(';') == App)
        {
            if (before.StartsWith("entry ", StringComparison.Ordinal)) lines[line] = before[6..];
            else lines.RemoveAt(line);
            if (before is "no section" or "no file" && lines[start].Trim() == Section && (start + 1 >= lines.Count || lines[start + 1].Length == 0))
                lines.RemoveRange(start, Math.Min(2, lines.Count - start));
            if (before == "no file" && lines.All(string.IsNullOrWhiteSpace)) File.Delete(List);
            else Write(List, string.Join('\n', lines));
        }
        File.Delete(AppFile);
        File.Delete(Record);
        if (Path.GetDirectoryName(Record) is { } folder && Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
    }

    /// <summary>Next to it and then moved into place, so a full disk does not leave half a list. A link to the list stays a link.</summary>
    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string target = (File.Exists(path) ? File.ResolveLinkTarget(path, true)?.FullName : null) ?? path;
        string draft = target + ".oddexplorer-new";
        File.WriteAllText(draft, text, new UTF8Encoding(false));
        File.Move(draft, target, true);
    }

    /// <summary>As the desktop entry specification wants it: in quotation marks, with \ before " ` $ \, all of that once more for the file, and %% for %.</summary>
    internal static string Quote(string program)
    {
        var quoted = new StringBuilder("\"");
        foreach (char c in program)
            quoted.Append(c switch { '\\' => @"\\\\", '"' or '`' or '$' => @"\\" + c, '%' => "%%", _ => c.ToString() });
        return quoted.Append('"').ToString();
    }
}

/// <summary>Where Linux keeps things. https://specifications.freedesktop.org/basedir-spec/latest/</summary>
internal static class Xdg
{
    internal static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    internal static string Config => Folder("XDG_CONFIG_HOME", ".config");
    internal static string Data => Folder("XDG_DATA_HOME", ".local/share");
    internal static string Cache => Folder("XDG_CACHE_HOME", ".cache");

    internal static IReadOnlyList<string> DataFolders => [Data, .. List("XDG_DATA_DIRS", "/usr/local/share:/usr/share")];
    internal static IReadOnlyList<string> ConfigFolders => [Config, .. List("XDG_CONFIG_DIRS", "/etc/xdg")];

    /// <summary>"ubuntu:GNOME" is ["ubuntu", "gnome"].</summary>
    internal static IReadOnlyList<string> Desktops => [.. List("XDG_CURRENT_DESKTOP", "").Select(name => name.ToLowerInvariant())];

    private static string Folder(string name, string otherwise) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } folder && Path.IsPathRooted(folder) ? folder : Path.Combine(Home, otherwise);

    private static string[] List(string name, string otherwise) =>
        (Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : otherwise).Split(':', StringSplitOptions.RemoveEmptyEntries);
}
