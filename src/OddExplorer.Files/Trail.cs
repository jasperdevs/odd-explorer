namespace OddExplorer.Files;

/// <summary>
/// Where our own jobs, also those of other apps, have brought a file since: the papers in the journal folder say it. This only tells where to look.
/// Whoever asks has to see whether that really is the file.
/// </summary>
internal sealed class Trail(string folder)
{
    private Dictionary<string, List<string>>? _went;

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
            if (Path.GetExtension(file.Split('@')[0]) is not (".step" or ".cut" or ".job" or ".late")) continue;
            try
            {
                string to = "", from = "";
                foreach (string[] f in Journal.ReadLines(Shelf.Text(file)))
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
