namespace OddExplorer.Shell;

internal static class LinuxActions
{
    private static readonly HashSet<string> Printed = new(StringComparer.OrdinalIgnoreCase) { ".pdf", ".ps", ".txt", ".log", ".jpg", ".jpeg", ".png", ".gif", ".tif", ".tiff" };

    /// <summary>What CUPS turns into paper by itself.</summary>
    internal static bool CanPrint(string file) => Printed.Contains(Path.GetExtension(file));

    internal static string? Find(string program) => (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
        .Select(folder => Path.Combine(folder, program)).FirstOrDefault(File.Exists);

    /// <summary>"system default destination: Office". Without one there is no colon, in any language.</summary>
    internal static string? Printer(string? said) => said?.Trim() is { } line && line.LastIndexOf(':') is >= 0 and var at && line[(at + 1)..].Trim() is { Length: > 0 } name ? name : null;

    internal static bool Print(IReadOnlyList<string> files) => files.All(Path.IsPathRooted) && Programs.Run("lp", files, TimeSpan.FromSeconds(60)) is not null;

    /// <summary>Every desktop has a way of its own. Nothing: we know none for this one.</summary>
    internal static IReadOnlyList<(string Program, string[] Arguments)> Background(IReadOnlyList<string> desktops, string file)
    {
        string uri = FileClipboardFormats.ToUri(file);
        if (desktops.Contains("kde"))
            return [("plasma-apply-wallpaperimage", [file])];
        if (desktops.Contains("x-cinnamon") || desktops.Contains("cinnamon"))
            return [("gsettings", ["set", "org.cinnamon.desktop.background", "picture-uri", uri])];
        if (desktops.Contains("mate"))
            return [("gsettings", ["set", "org.mate.background", "picture-filename", file])];
        // The second is for the dark look, and older ones don't have it.
        if (desktops.Any(desktop => desktop is "gnome" or "unity" or "budgie" or "pantheon"))
            return [("gsettings", ["set", "org.gnome.desktop.background", "picture-uri", uri]), ("gsettings", ["set", "org.gnome.desktop.background", "picture-uri-dark", uri])];
        return [];
    }
}
