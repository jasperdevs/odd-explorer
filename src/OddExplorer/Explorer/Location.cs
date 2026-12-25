using System.IO;
using OddExplorer.Files;
using OddExplorer.Services;
using OddExplorer.UI;

namespace OddExplorer.Explorer;

internal enum PageKind { Home, Folder, Search, Trash, Zip, Phone }

/// <summary>Where a tab is: a folder, or one of the pages that are no folder.</summary>
internal sealed record Location(PageKind Kind, string Path = "", string Query = "", Filters? Filters = null)
{
    public static readonly Location Home = new(PageKind.Home), Trash = new(PageKind.Trash);
    public static Location Folder(string path) => new(PageKind.Folder, path);

    /// <summary>A folder inside a ZIP file.</summary>
    /// <param name="inside">With "/" between the names, as it stands in the file. "": all of it.</param>
    public static Location Zip(string path, string inside = "") => new(PageKind.Zip, path, inside);

    /// <summary>A folder on a phone or a camera.</summary>
    /// <param name="inside">With "/" between the names, from the storage on. "": all of them.</param>
    public static Location Phone(string id, string inside = "") => new(PageKind.Phone, id, inside);

    /// <summary>For an address like "Pixel 7\Internal storage". null when no phone is called that.</summary>
    public static Location? OnPhone(string text)
    {
        text = text.Trim().Trim('"');
        foreach (var phone in Phones)
            if (phone.Folder is null && PhonePlace.ShownPath(phone.Id, "") is { Length: > 0 } name && text.StartsWith(name, StringComparison.CurrentCultureIgnoreCase) && (text.Length == name.Length || text[name.Length] == System.IO.Path.DirectorySeparatorChar))
                return Phone(phone.Id, text[name.Length..].Trim(System.IO.Path.DirectorySeparatorChar).Replace(System.IO.Path.DirectorySeparatorChar, '/'));
        return null;
    }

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

    /// <summary>The same for the phones. One that was pulled out keeps its name.</summary>
    public static IReadOnlyList<Shell.Phone> Phones
    {
        get => s_phones;
        set
        {
            s_phones = value;
            foreach (var phone in value)
                PhoneNames[phone.Id] = NameOf(phone);
        }
    }

    private static IReadOnlyList<Shell.Phone> s_phones = [];
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> PhoneNames = [];
    public static string NameOf(Shell.Phone phone) => phone.Name.Length > 0 ? phone.Name : Words.T(phone.Kind == Shell.PhoneKind.Camera ? "Camera" : "Phone");
    public static string NameOfPhone(string id) => PhoneNames.GetValueOrDefault(id) ?? Words.T("Phone");

    public string Title => Kind switch
    {
        PageKind.Phone => Query.Length > 0 ? Query[(Query.LastIndexOf('/') + 1)..] : NameOfPhone(Path),
        PageKind.Home => Words.T("Home"),
        PageKind.Trash => TrashName,
        PageKind.Zip => System.IO.Path.GetFileName(Query.Length > 0 ? Query : Path),
        PageKind.Search => Query.Length > 0 ? $"“{Query}”" : Words.T("Search"),
        _ => System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(Path)) is { Length: > 0 } name ? name : Drives.FirstOrDefault(drive => Finder.Same(drive.Path, Path))?.Name ?? Path
    };

    public static string TrashName => Words.T(Words.OnWindows ? "Recycle Bin" : "Trash");
    public Location? Parent => Kind == PageKind.Phone ? Query.Length == 0 ? Home : Phone(Path, Query.LastIndexOf('/') is > 0 and var last ? Query[..last] : "") : Kind == PageKind.Zip ? Query.Length == 0 ? Folder(System.IO.Path.GetDirectoryName(Path)!) : Zip(Path, Query.LastIndexOf('/') is > 0 and var cut ? Query[..cut] : "") : Kind == PageKind.Folder && System.IO.Path.GetDirectoryName(System.IO.Path.TrimEndingDirectorySeparator(Path)) is { Length: > 0 } parent ? Folder(parent) : Kind == PageKind.Home ? null : Home;

    /// <summary>The words for tabs that are opened again next time.</summary>
    public string Saved => Kind switch { PageKind.Folder => Path, PageKind.Trash => "trash:", PageKind.Zip => $"zip:{Path}\n{Query}", PageKind.Phone => $"phone:{Path}\n{Query}", _ => "home:" };
    public static Location FromSaved(string saved) => saved switch { "trash:" => Trash, "home:" or "" => Home, _ when saved.StartsWith("zip:", StringComparison.Ordinal) && saved.Split('\n') is [var zip, var inside] => Zip(zip[4..], inside), _ when saved.StartsWith("phone:", StringComparison.Ordinal) && saved.Split('\n') is [var phone, var inside] => Phone(phone[6..], inside), _ => Folder(saved) };

    /// <summary>
    /// "Downloads" or "Recycle Bin" typed into the address bar, as the explorer of Windows knows them: the names that stand on the first page.
    /// Asks the disk.
    /// </summary>
    public static Location? Called(string typed)
    {
        bool Is(string name) => typed.Trim().Equals(name, StringComparison.CurrentCultureIgnoreCase);
        if (Is(Words.T("Home")) || Is("Home"))
            return Home;
        if (Is(TrashName) || Is("Trash") || Is("Recycle Bin"))
            return Trash;
        if (KnownPlaces.Current.Standard().Where(place => place.Kind != PlaceKind.Trash && place.Path.Length > 0)
                .FirstOrDefault(place => Is(place.Name) || Is(HomePage.NameOf(place)) || Is(place.Kind.ToString()) || Is(System.IO.Path.GetFileName(place.Path))) is { } known)
            return Folder(known.Path);
        return Drives.FirstOrDefault(drive => Is(drive.Name)) is { } drive ? Folder(drive.Path) : null;
    }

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
