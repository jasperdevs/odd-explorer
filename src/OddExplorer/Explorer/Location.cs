using System.IO;
using OddExplorer.Files;
using OddExplorer.Services;
using OddExplorer.UI;

namespace OddExplorer.Explorer;

internal enum PageKind { Home, Folder, Search, Trash, Zip }

/// <summary>Where a tab is: a folder, or one of the pages that are no folder.</summary>
internal sealed record Location(PageKind Kind, string Path = "", string Query = "", Filters? Filters = null)
{
    public static readonly Location Home = new(PageKind.Home), Trash = new(PageKind.Trash);
    public static Location Folder(string path) => new(PageKind.Folder, path);

    /// <summary>A folder inside a ZIP file.</summary>
    /// <param name="inside">With "/" between the names, as it stands in the file. "": all of it.</param>
    public static Location Zip(string path, string inside = "") => new(PageKind.Zip, path, inside);

    /// <summary>For an address that goes on inside a ZIP file: "C:\a.zip\b". null when it does not. Reads the disk.</summary>
    public static Location? InZip(string path)
    {
        string text = System.IO.Path.TrimEndingDirectorySeparator(path);
        for (string? at = text; at is { Length: > 0 }; at = System.IO.Path.GetDirectoryName(at))
            if (ZipFolder.IsZip(at) && File.Exists(at))
                return Zip(at, text[at.Length..].Trim(System.IO.Path.DirectorySeparatorChar).Replace(System.IO.Path.DirectorySeparatorChar, '/'));
        return null;
    }

    /// <summary>
    /// As the sidebar read them last. A title is asked for all the time, and asking the system about a network drive that does not
    /// answer takes seconds.
    /// </summary>
    public static IReadOnlyList<Drive> Drives { get; set; } = [];

    public string Title => Kind switch
    {
        PageKind.Home => Words.T("Home"),
        PageKind.Trash => TrashName,
        PageKind.Zip => System.IO.Path.GetFileName(Query.Length > 0 ? Query : Path),
        PageKind.Search => Query.Length > 0 ? $"“{Query}”" : Words.T("Search"),
        _ => System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(Path)) is { Length: > 0 } name ? name : Drives.FirstOrDefault(drive => Finder.Same(drive.Path, Path))?.Name ?? Path
    };

    public static string TrashName => Words.T(Words.OnWindows ? "Recycle Bin" : "Trash");
    public Location? Parent => Kind == PageKind.Zip ? Query.Length == 0 ? Folder(System.IO.Path.GetDirectoryName(Path)!) : Zip(Path, Query.LastIndexOf('/') is > 0 and var cut ? Query[..cut] : "") : Kind == PageKind.Folder && System.IO.Path.GetDirectoryName(System.IO.Path.TrimEndingDirectorySeparator(Path)) is { Length: > 0 } parent ? Folder(parent) : Kind == PageKind.Home ? null : Home;

    /// <summary>The words for tabs that are opened again next time.</summary>
    public string Saved => Kind switch { PageKind.Folder => Path, PageKind.Trash => "trash:", PageKind.Zip => $"zip:{Path}\n{Query}", _ => "home:" };
    public static Location FromSaved(string saved) => saved switch { "trash:" => Trash, "home:" or "" => Home, _ when saved.StartsWith("zip:", StringComparison.Ordinal) && saved.Split('\n') is [var zip, var inside] => Zip(zip[4..], inside), _ => Folder(saved) };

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
