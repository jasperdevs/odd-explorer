namespace OddExplorer.Shell;

/// <summary>What a file says about itself: size of a picture, camera, length of a song.</summary>
public static class FileFacts
{
    /// <summary>
    /// Every name that Read can give, in this order. They are English and stay the same, so the window can translate them.
    /// </summary>
    public static IReadOnlyList<string> Names { get; } =
        ["Title", "Artist", "Album", "Author", "Size", "Length", "Pages", "Taken", "Camera", "Company", "Version"];

    /// <summary>
    /// What a column shows. The start of the file is enough for the common kinds. Asking the system as well takes many times as long, so
    /// that is only done for a file whose start says nothing.
    /// </summary>
    public static ColumnFacts ForColumns(string path, bool askSystem, CancellationToken ct) => Quiet.Try(() =>
    {
        var file = new FileInfo(path);
        if (ct.IsCancellationRequested || !file.Exists || Online.IsOnlyOnline(file.Attributes)) return ColumnFacts.None;
        var facts = Quiet.Try(() => Headers.Read(path, ct), []);
        if (facts.Count == 0 && askSystem && !ct.IsCancellationRequested)
            facts = OperatingSystem.IsWindows() ? WindowsFacts.Read(path, ct) : OperatingSystem.IsMacOS() ? MacFacts.Read(path) : facts;
        if (facts.Count == 0) return ColumnFacts.None;
        int[] size = [.. (Text("Size") ?? "0 × 0").Split(" × ").Select(int.Parse)];
        return new ColumnFacts(Text(Words.Moment) is { } taken ? new DateTime(long.Parse(taken), DateTimeKind.Local) : null,
            (Text("Length") ?? "0").Split(':').Aggregate(0, (sum, part) => sum * 60 + int.Parse(part)), size[0], size[1], Text("Artist"), Text("Title"));

        string? Text(string name) => facts.GetValueOrDefault(name)?.Trim() is { Length: > 0 } text ? text : null;
    }, ColumnFacts.None);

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

/// <summary>What can stand in a column, as it is and not as it is written, so that it can be put in order. 0 or null: the file says nothing.</summary>
/// <param name="Taken">In the time of the camera.</param>
public sealed record ColumnFacts(DateTime? Taken, int Seconds, int Width, int Height, string? Artist, string? Title)
{
    public static readonly ColumnFacts None = new(null, 0, 0, 0, null, null);
}

/// <summary>How facts are written.</summary>
internal static class Words
{
    /// <summary>Beside "Taken", which has no seconds. It is not in <see cref="FileFacts.Names"/>, so nobody reads it.</summary>
    internal const string Moment = "Moment";

    internal static void Taken(Dictionary<string, string> facts, DateTime taken)
    {
        if (facts.TryAdd("Taken", Date(taken))) facts[Moment] = taken.Ticks.ToString();
    }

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
