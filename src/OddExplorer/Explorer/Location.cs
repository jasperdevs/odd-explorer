using System.IO;
using OddExplorer.Files;
using OddExplorer.Services;
using OddExplorer.UI;

namespace OddExplorer.Explorer;

internal enum PageKind { Home, Folder, Search, Trash }

/// <summary>Where a tab is: a folder, or one of the pages that are no folder.</summary>
internal sealed record Location(PageKind Kind, string Path = "", string Query = "", Filters? Filters = null)
{
    public static readonly Location Home = new(PageKind.Home), Trash = new(PageKind.Trash);
    public static Location Folder(string path) => new(PageKind.Folder, path);

    /// <summary>
    /// As the sidebar read them last. A title is asked for all the time, and asking the system about a network drive that does not
    /// answer takes seconds.
    /// </summary>
    public static IReadOnlyList<Drive> Drives { get; set; } = [];

    public string Title => Kind switch
    {
        PageKind.Home => Words.T("Home"),
        PageKind.Trash => TrashName,
        PageKind.Search => Query.Length > 0 ? $"“{Query}”" : Words.T("Search"),
        _ => System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(Path)) is { Length: > 0 } name ? name : Drives.FirstOrDefault(drive => Finder.Same(drive.Path, Path))?.Name ?? Path
    };

    public static string TrashName => Words.T(OperatingSystem.IsWindows() ? "Recycle Bin" : "Trash");
    public Location? Parent => Kind == PageKind.Folder && System.IO.Path.GetDirectoryName(System.IO.Path.TrimEndingDirectorySeparator(Path)) is { Length: > 0 } parent ? Folder(parent) : Kind == PageKind.Home ? null : Home;

    /// <summary>The words for tabs that are opened again next time.</summary>
    public string Saved => Kind switch { PageKind.Folder => Path, PageKind.Trash => "trash:", _ => "home:" };
    public static Location FromSaved(string saved) => saved switch { "trash:" => Trash, "home:" or "" => Home, _ => Folder(saved) };

    /// <summary>
    /// What someone typed or pasted into the address bar: with quotation marks, "~", %NAMES%, doubled backslashes, a file address, or relative to
    /// the folder they are in. null when it is nothing like a path.
    /// </summary>
    public static string? Read(string typed, string from)
    {
        string text = typed.Trim().Trim('"', '\u201C', '\u201D').Trim();
        if (text.Length == 0)
            return null;
        if (text.StartsWith("file:", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(text, UriKind.Absolute, out var address) && address.IsFile)
            text = address.LocalPath;
        string home = Words.Home;
        if (text == "~" || text.StartsWith("~/", StringComparison.Ordinal) || text.StartsWith("~\\", StringComparison.Ordinal))
            text = home + text[1..];
        text = Environment.ExpandEnvironmentVariables(text);
        if (OperatingSystem.IsWindows())
        {
            bool share = text.StartsWith(@"\\", StringComparison.Ordinal) || text.StartsWith("//", StringComparison.Ordinal);
            text = text.Replace('/', '\\');
            while (text.IndexOf(@"\\", 1, StringComparison.Ordinal) is > 0 and var doubled)
                text = text.Remove(doubled, 1);
            if (share && !text.StartsWith(@"\\", StringComparison.Ordinal))
                text = "\\" + text;
            if (text.Length == 2 && text[1] == ':')
                text += "\\";
        }

        try
        {
            if (System.IO.Path.IsPathFullyQualified(text))
                return System.IO.Path.GetFullPath(text);
            // Only when it is there: otherwise it is something to search for.
            string beside = from.Length > 0 ? System.IO.Path.GetFullPath(System.IO.Path.Combine(from, text)) : "";
            return beside.Length > 0 && (Directory.Exists(beside) || File.Exists(beside)) ? beside : null;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return null;
        }
    }
}
