using System.Collections.Concurrent;

namespace OddExplorer.Files;

/// <summary>
/// Names of files that are on their way: ".Report.pdf.k3f9a2c1-7.oddexplorer-part". The letters in the middle belong to one
/// job, so that a leftover is only ever removed when the journal knows that job.
/// </summary>
internal static class Parts
{
    public const string PartEnd = ".oddexplorer-part";
    /// <summary>A file of the user under a name for a moment. Never removed, only renamed back.</summary>
    public const string KeptEnd = ".oddexplorer-kept";
    /// <summary>The jobs that are running, and for some seconds the ones that just ended: news about their files can come late. The number is when it may be forgotten.</summary>
    private static readonly ConcurrentDictionary<string, long> Live = new();

    public static string NewToken()
    {
        const string letters = "abcdefghijkmnpqrstuvwxyz23456789";
        return System.Security.Cryptography.RandomNumberGenerator.GetString(letters, 10);
    }

    public static void Begin(string token) => Live[token] = long.MaxValue;
    public static void End(string token)
    {
        long now = Environment.TickCount64;
        Live[token] = now + 10_000;
        foreach (var (old, until) in Live) if (until < now) Live.TryRemove(old, out _);
    }

    public static string Name(string name, string token, int number, string end)
    {
        // The whole must fit into 255 bytes, whatever the letters.
        int keep = Math.Min(name.Length, 60);
        if (keep < name.Length && char.IsHighSurrogate(name[keep - 1])) keep--;
        string start = name[..keep].Trim('.', ' ');
        return $".{start}.{token}-{number}{end}";
    }

    /// <summary>The job that this name belongs to. null: it is not one of ours.</summary>
    public static string? Token(string name)
    {
        if (name.Length < 20 || name[0] != '.') return null;
        string end = name.EndsWith(PartEnd, StringComparison.Ordinal) ? PartEnd : name.EndsWith(KeptEnd, StringComparison.Ordinal) ? KeptEnd : "";
        if (end == "") return null;
        string rest = name[..^end.Length];
        int dash = rest.LastIndexOf('-'), dot = rest.LastIndexOf('.');
        return dot >= 0 && dash > dot && dash - dot - 1 == 10 ? rest[(dot + 1)..dash] : null;
    }

    public static bool IsLive(string name) => name.Length > 20 && name[0] == '.' && Token(name) is { } token && Live.TryGetValue(token, out long until) && until > Environment.TickCount64;
}
