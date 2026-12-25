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

    public IReadOnlyList<SearchRow> BiggestFiles(int count, string? folder = null, CancellationToken ct = default)
    {
        if (count <= 0) return [];
        SearchRow[]? rows = _ix.BiggestFiles(count, string.IsNullOrWhiteSpace(folder) ? null : NormalizeFolder(folder), ct);
        if (rows is null) return [];
        Array.Sort(rows, (a, b) => b.Size != a.Size ? b.Size.CompareTo(a.Size) : string.CompareOrdinal(a.Path, b.Path));
        return rows;
    }

    public IReadOnlyList<FolderSize> FolderSizes(string folder, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        FolderSize[]? list = _ix.Inside(NormalizeFolder(folder), ct);
        if (list is null) return [];
        Array.Sort(list, (a, b) => b.Size != a.Size ? b.Size.CompareTo(a.Size) : string.CompareOrdinal(a.Name, b.Name));
        return list;
    }

    public IReadOnlyList<FolderSize> BiggestFolders(int count, string? folder = null, CancellationToken ct = default)
    {
        if (count <= 0) return [];
        FolderSize[]? list = _ix.BiggestFolders(count, string.IsNullOrWhiteSpace(folder) ? null : NormalizeFolder(folder), ct);
        if (list is null) return [];
        Array.Sort(list, (a, b) => b.Size != a.Size ? b.Size.CompareTo(a.Size) : string.CompareOrdinal(a.Path, b.Path));
        return list;
    }

    public Task<IReadOnlyList<DuplicateGroup>> FindDuplicatesAsync(IEnumerable<string> folders, DuplicateOptions? options = null,
        IProgress<DuplicateProgress>? progress = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(folders);
        List<string> list = folders.ToList();
        return Task.Run(() => Duplicates.Find(_ix, list, options ?? new DuplicateOptions(), progress, ct), ct);
    }
}
