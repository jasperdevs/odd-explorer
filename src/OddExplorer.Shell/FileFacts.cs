namespace OddExplorer.Shell;

/// <summary>What a file says about itself: size of a picture, camera, length of a song.</summary>
public static class FileFacts
{
    /// <summary>
    /// Every name that Read can give, in this order. They are English and stay the same, so the window can translate them.
    /// </summary>
    public static IReadOnlyList<string> Names { get; } =
        ["Title", "Artist", "Album", "Author", "Size", "Length", "Pages", "Taken", "Camera", "Company", "Version"];

    /// <summary>Empty when there is nothing to say, for a broken file, and for a file that is only online.</summary>
    public static IReadOnlyList<(string Name, string Value)> Read(string path, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(path) || ct.IsCancellationRequested) return [];
        return Quiet.Try<IReadOnlyList<(string, string)>>(() =>
        {
            var file = new FileInfo(path);
            if (!file.Exists || Online.IsOnlyOnline(file.Attributes)) return [];
            // The start of the file first: it says the same on every system. The system knows more kinds of files.
            var facts = Quiet.Try(() => Headers.Read(path, ct), []);
            if (ct.IsCancellationRequested) return [];
            foreach (var (name, value) in OperatingSystem.IsWindows() ? WindowsFacts.Read(path, ct) : OperatingSystem.IsMacOS() ? MacFacts.Read(path) : [])
                facts.TryAdd(name, value);
            if (facts.GetValueOrDefault("Author") == facts.GetValueOrDefault("Artist")) facts.Remove("Author");
            return [.. Names.Where(name => !string.IsNullOrWhiteSpace(facts.GetValueOrDefault(name))).Select(name => (name, facts[name].Trim()))];
        }, []);
    }
}

/// <summary>How facts are written.</summary>
internal static class Words
{
    internal static string Size(long width, long height) => $"{width} × {height}";
    internal static string Date(DateTime date) => date.ToString("g");
    internal static string Length(TimeSpan length)
    {
        length = TimeSpan.FromSeconds(Math.Max(1, Math.Round(length.TotalSeconds)));
        return length.TotalHours >= 1 ? $"{(int)length.TotalHours}:{length.Minutes:00}:{length.Seconds:00}" : $"{length.Minutes}:{length.Seconds:00}";
    }
}

internal static class Online
{
    /// <summary>OneDrive and others: the name is here, the content is not. Reading it would download it.</summary>
    internal static bool IsOnlyOnline(FileAttributes attributes) =>
        ((int)attributes & (0x1000 /* offline */ | 0x400000 /* recall on data access */ | 0x40000 /* recall on open */)) != 0;
}
