namespace OddExplorer.Engine;

// Big files, folder sizes and duplicates: answered from the index (core/engine/src/asked.rs), no disk access (except hashing for duplicates).
public sealed partial class SearchEngine
{
    private static string? Normalized(string path)
    {
        try { return NormalizeFolder(path); }
        catch (Exception e) when (e is ArgumentException or IOException or NotSupportedException or System.Security.SecurityException) { return null; }
    }

    /// <summary>The entry with exactly this path, or null when it is not in the index. A folder's Size is the sum of everything below it.</summary>
    public SearchRow? Find(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || _disposed || Normalized(path) is not { } full) return null;
        if (_ix.Find(full, CoreIndex.WithSums) is not { Row: { } row } found) return null;
        if (!found.IsFolder) return row;
        return new SearchRow
        {
            Name = row.Name, Folder = row.Folder, Size = found.BytesBelow, ModifiedUtc = row.ModifiedUtc,
            Kind = row.Kind, Flags = row.Flags,
        };
    }

    /// <summary>Bytes of all files below a folder, from the index, at once. Null when the folder is not indexed.</summary>
    public long? FolderSize(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || _disposed || Normalized(path) is not { } full) return null;
        return _ix.Find(full, CoreIndex.WithSums) is { IsFolder: true } found ? found.BytesBelow : null;
    }

    /// <param name="withSystem">Also what belongs to the system. Without it that is left out, unless the folder is one of the system itself.</param>
    public IReadOnlyList<SearchRow> BiggestFiles(int count, string? folder = null, CancellationToken ct = default, bool withSystem = true)
    {
        if (count <= 0) return [];
        string? within = string.IsNullOrWhiteSpace(folder) ? null : NormalizeFolder(folder);
        Func<string, bool>? goPast = withSystem ? null : SystemPlaces.Current.Outside(Asked(within), andApps: false);
        // Some of the biggest may be of the system, so more are asked for than are wanted, until there are enough.
        for (int asked = goPast is null ? count : More(count); ; asked = More(asked))
        {
            SearchRow[]? rows = _ix.BiggestFiles(asked, within, ct);
            if (rows is null) return [];
            bool isAll = rows.Length < asked || asked == int.MaxValue;
            if (goPast is not null) rows = Array.FindAll(rows, row => !goPast(row.Path));
            if (goPast is not null && !isAll && rows.Length < count) continue;
            Array.Sort(rows, (a, b) => b.Size != a.Size ? b.Size.CompareTo(a.Size) : string.CompareOrdinal(a.Path, b.Path));
            return rows.Length > count ? rows[..count] : rows;
        }
    }

    private static int More(int count) => (int)Math.Min(int.MaxValue, Math.Max(count, 256) * 4L);

    /// <summary>What somebody named by themselves. The folders that a computer has from the start are nobody's wish.</summary>
    private IEnumerable<string> Asked(string? folder) => folder is not null ? [folder] : Roots.Except(EngineDefaults.Roots().Select(NormalizeFolder), PathComparer);

    /// <summary>What the system takes in this folder or everywhere: what the lists without it leave out.</summary>
    public long SystemSize(string? folder = null)
    {
        if (_disposed) return 0;
        IReadOnlyList<string> within = string.IsNullOrWhiteSpace(folder) ? Roots : [NormalizeFolder(folder)];
        return SystemPlaces.Current.Below(within).Sum(path => Find(path)?.Size ?? 0);
    }

    public IReadOnlyList<FolderSize> FolderSizes(string folder, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        FolderSize[]? list = _ix.Inside(NormalizeFolder(folder), ct);
        if (list is null) return [];
        Array.Sort(list, (a, b) => b.Size != a.Size ? b.Size.CompareTo(a.Size) : string.CompareOrdinal(a.Name, b.Name));
        return list;
    }

    /// <summary>A folder that has this much of its bytes in one folder inside it says nothing that the other one does not say better.</summary>
    private const double NearlyAll = 0.9;

    /// <summary>
    /// The folders with the most below them, at any depth. Of folders in each other that take nearly the same, only the
    /// innermost is there: it says where the bytes really are.
    /// </summary>
    /// <param name="withSystem">Also what belongs to the system, and whole drives. Without it both are left out, unless the folder is one of the system itself.</param>
    public IReadOnlyList<FolderSize> BiggestFolders(int count, string? folder = null, CancellationToken ct = default, bool withSystem = true)
    {
        if (count <= 0) return [];
        string? within = string.IsNullOrWhiteSpace(folder) ? null : NormalizeFolder(folder);
        Func<string, bool> goPast = withSystem ? _ => false : SystemPlaces.Current.Outside(Asked(within), andApps: false);
        for (int asked = More(count); ; asked = More(asked))
        {
            FolderSize[]? list = _ix.BiggestFolders(asked, within, ct);
            if (list is null) return [];
            Array.Sort(list, (a, b) => b.Size != a.Size ? b.Size.CompareTo(a.Size) : string.CompareOrdinal(a.Path, b.Path));
            bool isAll = list.Length < asked || asked == int.MaxValue;
            // Of the last ones nobody knows whether a folder in them is nearly as large: it would only come after them.
            double sure = isAll ? 0 : list[^1].Size / NearlyAll;
            var inside = new Dictionary<string, long>(PathComparer);
            foreach (FolderSize one in list)
                if (Path.GetDirectoryName(one.Path) is { } above && !goPast(one.Path)) inside.TryAdd(above, one.Size); // the largest comes first
            var telling = new List<FolderSize>();
            foreach (FolderSize one in list)
            {
                if (telling.Count == count || one.Size < sure) break;
                if (one.Size > 0 && inside.TryGetValue(one.Path, out long most) && most >= one.Size * NearlyAll) continue;
                if (goPast(one.Path) || !withSystem && Path.GetPathRoot(one.Path) == one.Path) continue;
                telling.Add(one);
            }
            if (isAll || telling.Count == count) return telling;
        }
    }

    public Task<IReadOnlyList<DuplicateGroup>> FindDuplicatesAsync(IEnumerable<string> folders, DuplicateOptions? options = null,
        IProgress<DuplicateProgress>? progress = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(folders);
        List<string> list = [.. folders.Where(folder => !string.IsNullOrWhiteSpace(folder)).Select(NormalizeFolder)];
        options ??= new DuplicateOptions();
        // All that is in the index is nobody's own list of folders.
        bool isAll = list.Count == Roots.Count && !list.Except(Roots, PathComparer).Any();
        Func<string, bool>? goPast = options.Everything ? null : SystemPlaces.Current.Outside(isAll ? Asked(null) : list, andApps: true);
        return Task.Run(() => Duplicates.Find(_ix, list, options, goPast, progress, ct), ct);
    }
}
