using System.IO.Hashing;

namespace OddExplorer.Engine;

/// <summary>
/// Finds files with the same content. Cheapest test first: same size (from the index, no disk), then a hash of the
/// first and last 64 KB, and only for files that still look the same a hash of the rest. It reports; it never
/// deletes. Empty files, cloud placeholders (their data must not be read), links and second names of one file
/// (hard links) are not duplicates.
/// </summary>
internal static class Duplicates
{
    private const int Edge = 64 * 1024;

    public static IReadOnlyList<DuplicateGroup> Find(NameIndex ix, IEnumerable<string> folders, DuplicateOptions options,
        IProgress<DuplicateProgress>? progress, CancellationToken ct)
    {
        long minSize = Math.Max(1, options.MinSize);
        var bySize = new Dictionary<long, List<string>>();
        ix.Lock.EnterReadLock();
        try
        {
            ulong[] scope = ix.NewBits();
            bool any = false;
            foreach (string folder in folders)
            {
                if (string.IsNullOrWhiteSpace(folder)) continue;
                int id = ix.FindPath(SearchEngine.NormalizeFolder(folder));
                if (id < 0 || !ix.IsFolder(id)) continue;
                scope[id >> 6] |= 1UL << id;
                any = true;
            }
            if (!any) return [];
            ix.MarkDescendants(scope);
            var ids = new Dictionary<long, List<int>>();
            for (int i = 0; i < ix.Count; i++)
            {
                if ((scope[i >> 6] & (1UL << i)) == 0) continue;
                if ((ix.Flags[i] & (F.Deleted | F.Folder | F.Link | F.Cloud)) != 0) continue;
                long size = ix.Size[i];
                if (size < minSize) continue;
                if (!ids.TryGetValue(size, out List<int>? list)) ids[size] = list = [];
                list.Add(i);
            }
            foreach ((long size, List<int> list) in ids)
            {
                if (list.Count < 2) continue;
                ct.ThrowIfCancellationRequested();
                bySize[size] = list.ConvertAll(ix.GetPath);
            }
        }
        finally
        {
            ix.Lock.ExitReadLock();
        }

        int total = bySize.Values.Sum(l => l.Count), done = 0;
        long bytes = 0;
        progress?.Report(new DuplicateProgress(DuplicateStage.Sizes, total, total, 0));

        // Stage 2: the edges. For small files that is the whole file already.
        var byEdge = new Dictionary<(long Size, UInt128 Hash), List<string>>();
        byte[] buffer = new byte[Edge * 2];
        foreach ((long _, List<string> paths) in bySize)
        {
            foreach (string path in paths)
            {
                ct.ThrowIfCancellationRequested();
                if (++done % 64 == 0) progress?.Report(new DuplicateProgress(DuplicateStage.Edges, done, total, bytes));
                if (TryHashEdges(path, buffer, out long size, out UInt128 hash, ref bytes))
                {
                    if (!byEdge.TryGetValue((size, hash), out List<string>? list)) byEdge[(size, hash)] = list = [];
                    list.Add(path);
                }
            }
        }
        progress?.Report(new DuplicateProgress(DuplicateStage.Edges, total, total, bytes));

        // Stage 3: everything between the edges, for the files that are still candidates.
        var groups = new List<DuplicateGroup>();
        total = byEdge.Where(g => g.Value.Count > 1 && g.Key.Size > Edge * 2).Sum(g => g.Value.Count);
        done = 0;
        foreach (((long size, UInt128 _), List<string> paths) in byEdge)
        {
            if (paths.Count < 2) continue;
            if (size <= Edge * 2)
            {
                Add(groups, size, paths);
                continue;
            }
            var byFull = new Dictionary<UInt128, List<string>>();
            foreach (string path in paths)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report(new DuplicateProgress(DuplicateStage.Full, ++done, total, bytes));
                if (TryHashMiddle(path, size, buffer, out UInt128 hash, ref bytes, ct))
                {
                    if (!byFull.TryGetValue(hash, out List<string>? list)) byFull[hash] = list = [];
                    list.Add(path);
                }
            }
            foreach (List<string> same in byFull.Values) Add(groups, size, same);
        }
        groups.Sort((a, b) => b.WastedBytes != a.WastedBytes ? b.WastedBytes.CompareTo(a.WastedBytes) : string.CompareOrdinal(a.Paths[0], b.Paths[0]));
        progress?.Report(new DuplicateProgress(DuplicateStage.Done, groups.Count, groups.Count, bytes));
        return groups;
    }

    private static void Add(List<DuplicateGroup> groups, long size, List<string> paths)
    {
        if (paths.Count < 2) return;
        // Two names of one file take the space once.
        var seen = new HashSet<(ulong, ulong)>();
        var distinct = new List<string>(paths.Count);
        foreach (string path in paths)
        {
            if (FileIdentity.TryGet(path, out (ulong, ulong) identity) && !seen.Add(identity)) continue;
            distinct.Add(path);
        }
        if (distinct.Count < 2) return;
        distinct.Sort(StringComparer.Ordinal);
        groups.Add(new DuplicateGroup(size, distinct));
    }

    private static FileStream? Open(string path)
    {
        try
        {
            // Asked again right before reading: the file may have become online-only since the scan.
            if (CloudFiles.IsPlaceholder(path)) return null;
            if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0) return null;
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or System.Security.SecurityException)
        {
            return null;
        }
    }

    private static bool TryHashEdges(string path, byte[] buffer, out long size, out UInt128 hash, ref long bytes)
    {
        size = 0;
        hash = default;
        try
        {
            using FileStream? stream = Open(path);
            if (stream is null) return false;
            size = stream.Length;
            if (size == 0) return false;
            int read;
            if (size > Edge * 2L)
            {
                if (!ReadAll(stream, buffer.AsSpan(0, Edge))) return false;
                stream.Position = size - Edge;
                if (!ReadAll(stream, buffer.AsSpan(Edge, Edge))) return false;
                read = Edge * 2;
            }
            else
            {
                read = (int)size;
                if (!ReadAll(stream, buffer.AsSpan(0, read))) return false;
            }
            bytes += read;
            hash = XxHash128.HashToUInt128(buffer.AsSpan(0, read));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool TryHashMiddle(string path, long expectedSize, byte[] buffer, out UInt128 hash, ref long bytes, CancellationToken ct)
    {
        hash = default;
        try
        {
            using FileStream? stream = Open(path);
            if (stream is null || stream.Length != expectedSize) return false;
            var hasher = new XxHash128();
            stream.Position = Edge;
            long left = expectedSize - Edge * 2L;
            while (left > 0)
            {
                ct.ThrowIfCancellationRequested();
                int n = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
                if (n <= 0) return false; // it shrank while we read
                hasher.Append(buffer.AsSpan(0, n));
                left -= n;
                bytes += n;
            }
            hash = hasher.GetCurrentHashAsUInt128();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool ReadAll(Stream stream, Span<byte> target)
    {
        while (target.Length > 0)
        {
            int n = stream.Read(target);
            if (n <= 0) return false;
            target = target[n..];
        }
        return true;
    }
}

/// <summary>Which file a name really is, so two hard links are seen as one file.</summary>
internal static class FileIdentity
{
    public static bool TryGet(string path, out (ulong Volume, ulong File) identity)
    {
        identity = default;
        try
        {
            if (OperatingSystem.IsWindows()) return WindowsNative.TryGetIdentity(path, out identity, out _);
            if (!Posix.TryLStat(path, out Posix.Stat stat)) return false;
            identity = ((ulong)stat.Device, (ulong)stat.Inode);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }
}
