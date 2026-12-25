using System.IO;
using OddExplorer.Engine;

namespace OddExplorer.Services;

/// <summary>Sizes, dates and places the way people say them.</summary>
internal static class Words
{
    /// <summary>The folder that nobody needs to read in front of every place. Tests have one of their own.</summary>
    internal static string Home { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>What someone calls the thing in front of them on this system.</summary>
    public static string Here => OnWindows ? "this PC" : OnMac ? "this Mac" : "this computer";

    /// <summary>Whose words are used. Only a picture that is drawn somewhere else changes them.</summary>
    internal static bool OnWindows { get; set; } = OperatingSystem.IsWindows();
    internal static bool OnMac { get; set; } = OperatingSystem.IsMacOS();

    public static string T(string text) => LocalizationService.Translate(text);
    public static string T(string template, params object?[] values) => LocalizationService.Format(template, values);

    /// <summary>One sentence for one, and another one with the number for any other.</summary>
    public static string Count(long number, string one, string many) => number == 1 ? T(one) : T(many, Number(number));

    /// <summary>"3 files", "2 folders", and "5 items" for both together.</summary>
    /// <param name="folders">How many of them are folders. 0 also when nobody knows.</param>
    public static string Things(long count, long folders) => folders == 0 ? Count(count, "one file", "{0} files") : folders == count ? Count(count, "one folder", "{0} folders") : T("{0} items", Number(count));

    /// <summary>How long something takes yet, as roughly as anybody can know it.</summary>
    public static string HowLong(TimeSpan left) => left.TotalSeconds < 60 ? T("less than a minute left")
        : left.TotalMinutes < 90 ? Count((long)Math.Ceiling(left.TotalMinutes), "about a minute left", "about {0} minutes left")
        : Count((long)Math.Round(left.TotalHours), "about an hour left", "about {0} hours left");

    public static string Number(long number) => number.ToString("N0", LocalizationService.CurrentCulture);

    /// <summary>As the system's own file manager counts: 1024 on Windows, 1000 on a Mac and on Linux.</summary>
    public static string Size(long bytes)
    {
        double step = OperatingSystem.IsWindows() ? 1024 : 1000;
        if (bytes < step)
            return T(bytes == 1 ? "{0} byte" : "{0} bytes", bytes);
        string[] units = ["KB", "MB", "GB", "TB", "PB"];
        double size = bytes / step;
        int unit = 0;
        while (size >= step && unit < units.Length - 1)
            (size, unit) = (size / step, unit + 1);
        return size.ToString(size < 10 && unit > 0 ? "0.#" : "0", LocalizationService.CurrentCulture) + " " + units[unit];
    }

    /// <summary>Today and yesterday by name, this year without the year.</summary>
    public static string Date(DateTime utc, DateTime? now = null)
    {
        if (utc.Year < 1971)
            return "";
        var culture = LocalizationService.CurrentCulture;
        DateTime local = utc.ToLocalTime(), today = (now ?? DateTime.Now).Date;
        if (local.Date == today)
            return local.ToString("t", culture);
        if (local.Date == today.AddDays(-1))
            return T("Yesterday");
        return local.Year == today.Year ? local.ToString("d MMM", culture) : local.ToString("d MMM yyyy", culture);
    }

    /// <summary>In a list of files, where the time tells one from the other.</summary>
    public static string DateAndTime(DateTime utc, DateTime? now = null)
    {
        string date = Date(utc, now), time = utc.Year < 1971 ? "" : utc.ToLocalTime().ToString("t", LocalizationService.CurrentCulture);
        return date.Length == 0 || date == time ? date.Length == 0 ? "" : T("Today, {0}", time) : $"{date}, {time}";
    }

    public static string FullDate(DateTime utc) => utc.Year < 1971 ? "" : utc.ToLocalTime().ToString("g", LocalizationService.CurrentCulture);

    /// <summary>"Documents › Taxes › 2024": the way to a folder, without the part that is the same for everything of someone.</summary>
    public static string Place(string folder)
    {
        string shown = folder;
        if (Home.Length > 1 && folder.StartsWith(Home, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)
            && (folder.Length == Home.Length || folder[Home.Length] is '/' or '\\'))
        {
            shown = folder[Home.Length..].Trim('/', '\\');
            if (shown.Length == 0)
                return T("Your own folder");
        }

        var parts = shown.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return folder;
        // A long way keeps its beginning and its end: those two say where it is.
        if (parts.Length > 5)
            parts = [parts[0], "…", .. parts[^3..]];
        return string.Join(" › ", parts);
    }

    public static string KindGroup(FileKind kind) => T(kind switch
    {
        FileKind.Folder => "Folders",
        FileKind.Document => "Documents",
        FileKind.Picture => "Pictures",
        FileKind.Video => "Videos",
        FileKind.Audio => "Music and sound",
        FileKind.Archive => "Archives",
        FileKind.Code => "Code",
        FileKind.App => "Apps",
        _ => "Other files"
    });

    public static string Kind(FileKind kind) => T(kind switch
    {
        FileKind.Folder => "Folder",
        FileKind.Document => "Document",
        FileKind.Picture => "Picture",
        FileKind.Video => "Video",
        FileKind.Audio => "Audio",
        FileKind.Archive => "Archive",
        FileKind.Code => "Code",
        FileKind.App => "App",
        _ => "File",
    });

    /// <summary>"PDF document", "Folder", "PNG picture".</summary>
    public static string KindOf(OddExplorer.Explorer.Item item)
    {
        string end = item.Extension;
        return end.Length is 0 or > 5 ? Kind(item.Kind) : $"{end.ToUpperInvariant()} · {Kind(item.Kind)}";
    }

    public static string KindOf(SearchRow row)
    {
        string end = Path.GetExtension(row.Name).TrimStart('.');
        return row.IsFolder || end.Length is 0 or > 5 ? Kind(row.Kind) : $"{end.ToUpperInvariant()} · {Kind(row.Kind)}";
    }
}
