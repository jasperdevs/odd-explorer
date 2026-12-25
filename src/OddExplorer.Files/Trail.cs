namespace OddExplorer.Files;

/// <summary>
/// Where our own jobs, also those of other apps, have brought a file since: the papers in the journal folder say it. This only tells where to look.
/// Whoever asks has to see whether that really is the file.
/// </summary>
/// <param name="wasOff">Whether the power was gone since a diary was begun.</param>
internal sealed class Trail(string folder, Func<List<string[]>, bool> wasOff)
{
    private Dictionary<string, List<string>>? _went;
    private readonly List<Recovery.HalfCopy> _unproven = [];
    private readonly HashSet<string> _told = [];

    /// <summary>
    /// Where the original of a copy may be now, the best one first. A copy of a copy: when the power went away, the one in the middle can be torn too, and then it proves
    /// nothing, although its size and date are right. Its own original does. IsSure: false for one that is itself in doubt.
    /// </summary>
    public List<(string Path, long Size, long Modified, bool IsSure)> Originals(Recovery.HalfCopy copy)
    {
        var all = new List<(string, long, long, bool)>();
        var known = new HashSet<string>();
        Add(copy);
        return all;

        void Add(Recovery.HalfCopy of)
        {
            foreach (string at in From(of.Source))
            {
                if (!known.Add(at)) continue;
                var middle = _unproven.FindAll(c => c.Size == of.Size && Math.Abs(c.Modified - of.Modified) <= 2 * TimeSpan.TicksPerSecond && From(c.Target).Contains(at));
                foreach (var one in middle) Add(one);
                all.Add((at, of.Size, of.Modified, middle.Count == 0 && !_told.Contains(at)));
            }
        }
    }

    /// <summary>All places in which it may be now, its own path first.</summary>
    public List<string> From(string path)
    {
        _went ??= Read();
        var all = new List<string> { path };
        var known = new HashSet<string> { path };
        for (int i = 0; i < all.Count && all.Count < 100; i++)
        {
            string at = all[i];
            // The file itself, or a folder that it is in.
            for (string? up = at; up != null; up = Paths.Parent(up))
                if (_went.TryGetValue(up, out var places))
                    foreach (string place in places)
                        if ((up.Length == at.Length ? place : Paths.Join(place, at[up.Length..].TrimStart(Paths.Separator))) is var there && known.Add(there)) all.Add(there);
        }
        return all;
    }

    private Dictionary<string, List<string>> Read()
    {
        var went = new Dictionary<string, List<string>>();
        void Add(string from, string to)
        {
            if (from == "" || to == "" || from == to) return;
            if (!went.TryGetValue(from, out var places)) went[from] = places = [];
            if (!places.Contains(to)) places.Add(to);
        }
        string[] files;
        try { files = Directory.GetFiles(folder); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return went; }
        foreach (string file in files)
        {
            if (Path.GetExtension(file.Split('@')[0]) is not (".step" or ".cut" or ".job" or ".late" or ".report")) continue;
            try
            {
                string to = "", from = "";
                var lines = Journal.ReadLines(Shelf.Text(file));
                if (file.EndsWith(".report", StringComparison.Ordinal)) { _told.UnionWith(lines.Where(f => f[0] == nameof(ProblemKind.MayBeTorn)).Select(f => f[1])); continue; }
                if (Path.GetExtension(file.Split('@')[0]) is ".job" or ".late")
                {
                    bool isOld = wasOff(lines);
                    _unproven.AddRange(Recovery.Unsettled(lines).Where(c => c.Size >= 0 && (isOld || c.IsWrong)));
                }
                foreach (string[] f in lines)
                    switch (f[0])
                    {
                        case "A" when f[1] is nameof(Did.Moved) or nameof(Did.Renamed) or nameof(Did.Carried) or nameof(Did.Trashed) or nameof(Did.Restored): Add(f[2], f[3]); break;
                        case "I": Add(f[2], f[3]); break;
                        case "D": (to, from) = (f[1], f[2]); break;
                        // To another drive. An ordinary copy is no place where the original went, and it says more in this line.
                        case "P" when f.Length < 7: Add(Paths.Join(from, f[2]), Paths.Join(to, f[3])); break;
                    }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or IndexOutOfRangeException) { }
        }
        return went;
    }
}
