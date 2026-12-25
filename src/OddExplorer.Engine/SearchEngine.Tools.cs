namespace OddExplorer.Engine;

// Big files, folder sizes and duplicates: answered from the index, no disk access (except hashing for duplicates).
public sealed partial class SearchEngine
{
    private long[]? _totals;
    private int[]? _fileCounts;
    private long _totalsVersion = -1;
    private readonly object _totalsGate = new();

    /// <summary>The entry with exactly this path, or null when it is not in the index. A folder's Size is the sum of everything below it.</summary>
    public SearchRow? Find(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || _disposed) return null;
        string full;
        try { full = NormalizeFolder(path); }
        catch (Exception e) when (e is ArgumentException or IOException or NotSupportedException or System.Security.SecurityException) { return null; }
        _ix.Lock.EnterReadLock();
        try
        {
            int id = _ix.FindPath(full);
            if (id < 0) return null;
            SearchRow row = RowBuilder.Make(_ix, id);
            if (!_ix.IsFolder(id)) return row;
            return new SearchRow
            {
                Name = row.Name, Folder = row.Folder, Size = Totals(CancellationToken.None).Totals[id], ModifiedUtc = row.ModifiedUtc,
                Kind = row.Kind, Flags = row.Flags,
            };
        }
        finally
        {
            _ix.Lock.ExitReadLock();
        }
    }

    /// <summary>Bytes of all files below a folder, from the index, at once. Null when the folder is not indexed.</summary>
    public long? FolderSize(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || _disposed) return null;
        string full;
        try { full = NormalizeFolder(path); }
        catch (Exception e) when (e is ArgumentException or IOException or NotSupportedException or System.Security.SecurityException) { return null; }
        _ix.Lock.EnterReadLock();
        try
        {
            int id = _ix.FindPath(full);
            if (id < 0 || !_ix.IsFolder(id)) return null;
            return Totals(CancellationToken.None).Totals[id];
        }
        finally
        {
            _ix.Lock.ExitReadLock();
        }
    }

    public IReadOnlyList<SearchRow> BiggestFiles(int count, string? folder = null, CancellationToken ct = default)
    {
        if (count <= 0) return [];
        _ix.Lock.EnterReadLock();
        try
        {
            ulong[]? scope = ScopeOf(folder, out bool missing);
            if (missing) return [];
            var best = new PriorityQueue<int, long>();
            NameIndex ix = _ix;
            for (int i = 0; i < ix.Count; i++)
            {
                if ((i & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
                if ((ix.Flags[i] & (F.Deleted | F.Folder)) != 0) continue;
                if (scope is not null && (scope[i >> 6] & (1UL << i)) == 0) continue;
                long size = ix.Size[i];
                if (best.Count < count) best.Enqueue(i, size);
                else if (best.TryPeek(out _, out long smallest) && size > smallest) best.EnqueueDequeue(i, size);
            }
            var rows = new List<SearchRow>(best.Count);
            while (best.TryDequeue(out int id, out _)) rows.Add(RowBuilder.Make(ix, id));
            rows.Sort((a, b) => b.Size != a.Size ? b.Size.CompareTo(a.Size) : string.CompareOrdinal(a.Path, b.Path));
            return rows;
        }
        finally
        {
            _ix.Lock.ExitReadLock();
        }
    }

    public IReadOnlyList<FolderSize> FolderSizes(string folder, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        _ix.Lock.EnterReadLock();
        try
        {
            NameIndex ix = _ix;
            int id = ix.FindPath(NormalizeFolder(folder));
            if (id < 0 || !ix.IsFolder(id)) return [];
            (long[] totals, int[] files) = Totals(ct);
            var children = new List<int>();
            ix.ChildrenOf(id, children);
            var list = new List<FolderSize>(children.Count);
            foreach (int child in children)
            {
                bool isFolder = ix.IsFolder(child);
                list.Add(new FolderSize(ix.GetName(child), ix.GetPath(child), isFolder ? totals[child] : ix.Size[child], isFolder ? files[child] : 1, isFolder));
            }
            list.Sort((a, b) => b.Size != a.Size ? b.Size.CompareTo(a.Size) : string.CompareOrdinal(a.Name, b.Name));
            return list;
        }
        finally
        {
            _ix.Lock.ExitReadLock();
        }
    }

    public IReadOnlyList<FolderSize> BiggestFolders(int count, string? folder = null, CancellationToken ct = default)
    {
        if (count <= 0) return [];
        _ix.Lock.EnterReadLock();
        try
        {
            NameIndex ix = _ix;
            ulong[]? scope = ScopeOf(folder, out bool missing);
            if (missing) return [];
            (long[] totals, int[] files) = Totals(ct);
            var best = new PriorityQueue<int, long>();
            for (int i = 0; i < ix.Count; i++)
            {
                if ((ix.Flags[i] & (F.Deleted | F.Folder)) != F.Folder) continue;
                if (scope is not null && (scope[i >> 6] & (1UL << i)) == 0) continue;
                if (best.Count < count) best.Enqueue(i, totals[i]);
                else if (best.TryPeek(out _, out long smallest) && totals[i] > smallest) best.EnqueueDequeue(i, totals[i]);
            }
            var list = new List<FolderSize>(best.Count);
            while (best.TryDequeue(out int id, out _)) list.Add(new FolderSize(ix.GetName(id), ix.GetPath(id), totals[id], files[id], true));
            list.Sort((a, b) => b.Size != a.Size ? b.Size.CompareTo(a.Size) : string.CompareOrdinal(a.Path, b.Path));
            return list;
        }
        finally
        {
            _ix.Lock.ExitReadLock();
        }
    }

    // Everything below a folder as a bit set; null for "everywhere". Read lock held.
    private ulong[]? ScopeOf(string? folder, out bool missing)
    {
        missing = false;
        if (string.IsNullOrWhiteSpace(folder)) return null;
        int id = _ix.FindPath(NormalizeFolder(folder));
        if (id < 0 || !_ix.IsFolder(id))
        {
            missing = true;
            return null;
        }
        ulong[] bits = _ix.NewBits();
        bits[id >> 6] |= 1UL << id;
        _ix.MarkDescendants(bits);
        bits[id >> 6] &= ~(1UL << id);
        return bits;
    }

    // The sum of everything below each folder: every file adds its size to each folder above it. Kept until the
    // index changes. Read lock held.
    private (long[] Totals, int[] Files) Totals(CancellationToken ct)
    {
        lock (_totalsGate)
        {
            NameIndex ix = _ix;
            if (_totals is not null && _fileCounts is not null && _totalsVersion == ix.Version && _totals.Length >= ix.Count) return (_totals, _fileCounts);
            long[] totals = new long[ix.Count];
            int[] files = new int[ix.Count];
            for (int i = 0; i < ix.Count; i++)
            {
                if ((i & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
                if ((ix.Flags[i] & (F.Deleted | F.Folder)) != 0) continue;
                long size = ix.Size[i];
                int guard = 0;
                for (int p = ix.Parent[i]; p >= 0 && guard < 4096; p = ix.Parent[p], guard++)
                {
                    totals[p] += size;
                    files[p]++;
                }
            }
            _totals = totals;
            _fileCounts = files;
            _totalsVersion = ix.Version;
            return (totals, files);
        }
    }

    public Task<IReadOnlyList<DuplicateGroup>> FindDuplicatesAsync(IEnumerable<string> folders, DuplicateOptions? options = null,
        IProgress<DuplicateProgress>? progress = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(folders);
        List<string> list = folders.ToList();
        return Task.Run(() => Duplicates.Find(_ix, list, options ?? new DuplicateOptions(), progress, ct), ct);
    }
}
