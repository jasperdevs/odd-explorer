using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32;

namespace OddExplorer.Shell;

/// <summary>https://learn.microsoft.com/windows/win32/shell/context#extending-a-new-submenu</summary>
[SupportedOSPlatform("windows")]
internal static unsafe class WindowsNewFiles
{
    // Text files we make ourselves. The others start a window that asks for more, or are no files that anybody means.
    private static readonly HashSet<string> LeftOut = new(StringComparer.OrdinalIgnoreCase) { ".txt", ".lnk", ".url", ".library-ms", ".contact", ".bfc" };

    [DllImport("shlwapi", CharSet = CharSet.Unicode)] private static extern int SHLoadIndirectString(string source, char* result, uint length, nint reserved);

    internal static IReadOnlyList<NewFileKind> ForThisUser() => In(Registry.ClassesRoot,
        [Environment.GetFolderPath(Environment.SpecialFolder.Templates), Environment.GetFolderPath(Environment.SpecialFolder.CommonTemplates), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "ShellNew")]);

    /// <param name="classes">HKEY_CLASSES_ROOT, or one of a test.</param>
    /// <param name="templates">Where a file is looked for that has no folder.</param>
    internal static IReadOnlyList<NewFileKind> In(RegistryKey classes, IReadOnlyList<string> templates)
    {
        var kinds = new List<NewFileKind>();
        foreach (string extension in classes.GetSubKeyNames())
            if (extension.Length > 1 && extension[0] == '.' && !LeftOut.Contains(extension) && Quiet.Try(() => Kind(classes, extension, templates), null) is { } kind)
                kinds.Add(kind);
        return kinds;
    }

    private static NewFileKind? Kind(RegistryKey classes, string extension, IReadOnlyList<string> templates)
    {
        using var key = classes.OpenSubKey(extension);
        if (key is null || key.SubKeyCount == 0)
            return null;
        string? app = key.GetValue(null) as string;
        string[] inner = key.GetSubKeyNames();
        // Office has one below the name of each of its programs, and the one that is in use counts.
        foreach (string place in (string[])["ShellNew", .. inner.Where(name => name.Equals(app, StringComparison.OrdinalIgnoreCase)).Concat(inner.Where(name => !name.Equals(app, StringComparison.OrdinalIgnoreCase))).Select(name => name + @"\ShellNew")])
        {
            using var start = key.OpenSubKey(place);
            if (start is null || Reader(start, templates) is not { } read)
                continue;
            string? owner = place.Contains('\\') ? place[..place.IndexOf('\\')] : app;
            return Name(classes, owner) is { } name ? new NewFileKind(name, extension, null) { Read = read } : null;
        }

        return null;
    }

    /// <summary>null for what can only be made by starting a program.</summary>
    private static Func<byte[]?>? Reader(RegistryKey start, IReadOnlyList<string> templates)
    {
        if (start.GetValue("FileName") is string { Length: > 0 } file)
        {
            string wanted = Environment.ExpandEnvironmentVariables(file.Trim('"'));
            string? path = Path.IsPathFullyQualified(wanted) ? wanted : templates.Where(folder => folder.Length > 0).Select(folder => Path.Combine(folder, wanted)).FirstOrDefault(File.Exists);
            return path is not null && File.Exists(path) ? () => NewFiles.ReadFile(path) : null;
        }

        return start.GetValue("Data") switch
        {
            byte[] data => () => data,
            string text => () => Encoding.Latin1.GetBytes(text),
            _ => start.GetValue("NullFile") is not null ? () => [] : null,
        };
    }

    private static string? Name(RegistryKey classes, string? app)
    {
        if (string.IsNullOrEmpty(app))
            return null;
        using var key = classes.OpenSubKey(app);
        string? name = key?.GetValue("FriendlyTypeName") as string;
        if (name?.StartsWith('@') == true)
        {
            const int length = 260;
            char* text = stackalloc char[length];
            name = SHLoadIndirectString(name, text, length, 0) >= 0 ? new string(text) : null;
        }

        return name is { Length: > 0 } ? name : key?.GetValue(null) is string { Length: > 0 } plain ? plain : null;
    }
}
