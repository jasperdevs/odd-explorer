using System.Collections.Concurrent;

namespace OddExplorer.Shell;

/// <summary>
/// Finds the file of an icon. GTK can do this too, but only for a program that has a window of its own.
/// https://specifications.freedesktop.org/icon-theme-spec/latest/
/// </summary>
internal sealed class IconTheme(string name, IReadOnlyList<string> roots)
{
    private sealed record Part(string Folder, int Size, int Scale, string Type, int Least, int Most, int Threshold)
    {
        internal bool Fits(int size) => Scale == 1 && Type switch { "Fixed" => size == Size, "Scalable" => size >= Least && size <= Most, _ => Math.Abs(size - Size) <= Threshold };

        /// <summary>How far away its pictures are. A larger one made smaller looks better than the other way round.</summary>
        internal int Distance(int size)
        {
            int least = Type == "Scalable" ? Least : Size, most = Type == "Scalable" ? Most : Size;
            return size < least * Scale ? least * Scale - size : size > most * Scale ? (size - most * Scale) * 4 : 0;
        }
    }

    private sealed record Theme(IReadOnlyList<Part> Parts, IReadOnlyList<string> Parents);

    private static readonly Lazy<IconTheme> Mine = new(() => new IconTheme(Chosen(), [Path.Combine(Xdg.Home, ".icons"), .. Xdg.DataFolders.Select(folder => Path.Combine(folder, "icons"))]));
    internal static IconTheme Current => Mine.Value;

    private readonly ConcurrentDictionary<string, Theme?> _themes = [];
    private readonly ConcurrentDictionary<(string, int), string?> _found = [];

    internal string Name => name;

    /// <summary>The best file for the first name that any theme has.</summary>
    internal string? Find(IReadOnlyList<string> names, int size) => _found.GetOrAdd((string.Join('\n', names), size), _ =>
    {
        foreach (string icon in names)
            if (Path.IsPathRooted(icon) && File.Exists(icon)) return icon;
        foreach (string theme in Order())
            foreach (string icon in names)
                if (Find(theme, icon, size) is { } file) return file;
        foreach (string icon in names)
            foreach (string ending in (string[])[".png", ".svg"])
                if (Path.Combine("/usr/share/pixmaps", icon + ending) is var file && File.Exists(file)) return file;
        return null;
    });

    /// <summary>The theme, those it builds on, and at the end the ones that are nearly always there.</summary>
    private List<string> Order()
    {
        var order = new List<string>();
        Add(name);
        foreach (string common in (string[])["Adwaita", "breeze", "gnome", "elementary"]) Add(common);
        order.Remove("hicolor");
        order.Add("hicolor");
        return order;

        void Add(string theme)
        {
            if (order.Contains(theme) || Read(theme) is not { } read) return;
            order.Add(theme);
            foreach (string parent in read.Parents) Add(parent);
        }
    }

    private string? Find(string theme, string icon, int size)
    {
        if (Read(theme) is not { } read) return null;
        foreach (var part in read.Parts.Where(part => part.Fits(size)))
            if (FileOf(theme, part, icon) is { } file) return file;
        return read.Parts.OrderBy(part => part.Distance(size)).Select(part => FileOf(theme, part, icon)).FirstOrDefault(file => file is not null);
    }

    private string? FileOf(string theme, Part part, string icon)
    {
        foreach (string root in roots)
            foreach (string ending in (string[])[".png", ".svg"])
                if (Path.Combine(root, theme, part.Folder, icon + ending) is var file && File.Exists(file)) return file;
        return null;
    }

    private Theme? Read(string theme) => _themes.GetOrAdd(theme, _ =>
    {
        string? file = roots.Select(root => Path.Combine(root, theme, "index.theme")).FirstOrDefault(File.Exists);
        if (file is null) return null;
        var sections = KeyFile.Read(file);
        if (!sections.TryGetValue("Icon Theme", out var head)) return null;
        var parts = new List<Part>();
        foreach (string folder in List(head, "Directories").Concat(List(head, "ScaledDirectories")).Distinct())
        {
            if (!sections.TryGetValue(folder, out var section)) continue;
            int size = Number(section, "Size", 48);
            parts.Add(new Part(folder, size, Number(section, "Scale", 1), section.GetValueOrDefault("Type", "Threshold"), Number(section, "MinSize", size), Number(section, "MaxSize", size), Number(section, "Threshold", 2)));
        }
        return new Theme(parts, List(head, "Inherits"));

        static string[] List(Dictionary<string, string> section, string key) => section.GetValueOrDefault(key, "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        static int Number(Dictionary<string, string> section, string key, int otherwise) => int.TryParse(section.GetValueOrDefault(key), out int number) ? number : otherwise;
    });

    private static string Chosen()
    {
        string? kde = Quiet.Try(() => KeyFile.Read(Path.Combine(Xdg.Config, "kdeglobals")).GetValueOrDefault("Icons")?.GetValueOrDefault("Theme"), null);
        if (Xdg.Desktops.Contains("kde")) return kde ?? "breeze";
        return Quiet.Try(() => Glib.Setting("org.gnome.desktop.interface", "icon-theme"), null)
            ?? Quiet.Try(() => KeyFile.Read(Path.Combine(Xdg.Config, "gtk-3.0", "settings.ini")).GetValueOrDefault("Settings")?.GetValueOrDefault("gtk-icon-theme-name"), null)
            ?? kde ?? "Adwaita";
    }
}

/// <summary>"[Section]" and "key=value": .desktop files, themes, thumbnailers.</summary>
internal static class KeyFile
{
    internal static Dictionary<string, Dictionary<string, string>> Read(string path)
    {
        var sections = new Dictionary<string, Dictionary<string, string>>();
        if (!File.Exists(path)) return sections;
        Dictionary<string, string>? section = null;
        foreach (string raw in File.ReadLines(path))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            if (line[0] == '[' && line[^1] == ']')
            {
                if (!sections.TryGetValue(line[1..^1], out section)) sections[line[1..^1]] = section = [];
            }
            else if (section is not null && line.IndexOf('=') is > 0 and var equals) section.TryAdd(line[..equals].TrimEnd(), line[(equals + 1)..].TrimStart());
        }
        return sections;
    }

    /// <summary>"Name[de_AT]", then "Name[de]", then "Name".</summary>
    internal static string? Translated(Dictionary<string, string> section, string key)
    {
        string language = System.Globalization.CultureInfo.CurrentUICulture.Name.Replace('-', '_');
        return section.GetValueOrDefault($"{key}[{language}]") ?? section.GetValueOrDefault($"{key}[{language.Split('_')[0]}]") ?? section.GetValueOrDefault(key);
    }

    /// <summary>
    /// The program and arguments of an Exec line. %f and %u are one file, %F and %U all of them; more is given by the caller. What
    /// was not named (%i, %c, %k) is left out.
    /// </summary>
    internal static IReadOnlyList<string> Command(string exec, IReadOnlyList<string> paths, IReadOnlyDictionary<char, string>? more = null)
    {
        var words = new List<string>();
        var word = new System.Text.StringBuilder();
        bool inQuotes = false, hasWord = false;
        for (int i = 0; i < exec.Length; i++)
        {
            char c = exec[i], next = i + 1 < exec.Length ? exec[i + 1] : '\0';
            if (c == '"') { inQuotes = !inQuotes; hasWord = true; }
            else if (c == '\\' && next != '\0') { word.Append(next); hasWord = true; i++; }
            else if (c == ' ' && !inQuotes) End();
            else if (c == '%' && next != '\0')
            {
                i++;
                hasWord |= next is '%' or 'f' or 'u' || more?.ContainsKey(next) == true;
                if (next == '%') word.Append('%');
                else if (more?.TryGetValue(next, out string? value) == true) word.Append(value);
                else if (next is 'f' or 'u' && paths.Count > 0) word.Append(next == 'f' ? paths[0] : FileClipboardFormats.ToUri(paths[0]));
                else if (next is 'F' or 'U') words.AddRange(next == 'F' ? paths : paths.Select(FileClipboardFormats.ToUri));
            }
            else { word.Append(c); hasWord = true; }
        }
        End();
        return words;

        void End()
        {
            if (hasWord) words.Add(word.ToString());
            word.Clear();
            hasWord = false;
        }
    }
}
