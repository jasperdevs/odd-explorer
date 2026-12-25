using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Hashing;
using Microsoft.Win32.SafeHandles;

namespace OddExplorer.Engine;

/// <summary>
/// Finds files with the same content. Cheapest test first: same size (from the index, no disk), then a hash of the
/// first and last 64 KB, and only for files that still look the same the rest, in pieces that grow, until one differs
/// from all others. It reports; it never deletes. Empty files, cloud placeholders (their data must not be read), links
/// and second names of one file (hard links) are not duplicates.
/// </summary>
internal sealed class Duplicates
{
    private const int Edge = 64 * 1024, Piece = 1024 * 1024;

    // The ends are read by a few at once: opening a file is mostly waiting. The rest is one long read after the other,
    // which every kind of drive likes best.
    private static readonly int Readers = Math.Clamp(Environment.ProcessorCount / 2, 2, 8);

    private readonly IProgress<DuplicateProgress>? _progress;
    private readonly CancellationToken _ct;
    private readonly List<DuplicateGroup> _groups = [];
    private readonly Stopwatch _onEnds = new(), _onRest = new();
    private DuplicateStage _stage = DuplicateStage.Edges;
    private int _total, _endsRead, _waiting, _told;
    private long _bytes, _restRead, _restLeft, _toldAt;
    private bool _knowsRest;

    private Duplicates(IProgress<DuplicateProgress>? progress, CancellationToken ct) => (_progress, _ct) = (progress, ct);

    /// <param name="goPast">Files that are not looked at, by their path.</param>
    public static IReadOnlyList<DuplicateGroup> Find(CoreIndex ix, IReadOnlyList<string> folders, DuplicateOptions options, Func<string, bool>? goPast,
        IProgress<DuplicateProgress>? progress, CancellationToken ct) => new Duplicates(progress, ct).Run(ix, folders, options, goPast);

    private IReadOnlyList<DuplicateGroup> Run(CoreIndex ix, IReadOnlyList<string> wanted, DuplicateOptions options, Func<string, bool>? goPast)
    {
        // Stage 1: the same size, which the index knows without the disk.
        var large = new List<string>();
        var small = new List<string>();
        foreach ((long size, string[] all) in wanted.Count == 0 ? [] : ix.SameSize(wanted, Math.Max(1, options.MinSize), _ct))
        {
            _ct.ThrowIfCancellationRequested();
            string[] paths = goPast is null ? all : Array.FindAll(all, path => !goPast(path));
            if (paths.Length > 1) (size > Edge * 2 ? large : small).AddRange(paths);
        }
        _total = large.Count + small.Count;
        _progress?.Report(new DuplicateProgress(DuplicateStage.Sizes, _total, _total, 0));

        // The large ones first. They are few, and once their ends are known, so is how much there is to read.
        Compare(large);
        _knowsRest = true;
        Compare(small);
        _groups.Sort((a, b) => b.WastedBytes != a.WastedBytes ? b.WastedBytes.CompareTo(a.WastedBytes) : string.CompareOrdinal(a.Paths[0], b.Paths[0]));
        _progress?.Report(new DuplicateProgress(DuplicateStage.Done, _groups.Count, _groups.Count, _bytes) { Left = TimeSpan.Zero });
        return _groups;
    }

    private void Compare(List<string> paths)
    {
        if (paths.Count == 0) return;
        // Stage 2: the ends. For small files that is the whole file already.
        _stage = DuplicateStage.Edges;
        _onEnds.Start();
        var ends = new Ends[paths.Count]; // size 0: it could not be read
        Parallel.ForEach(Partitioner.Create(0, paths.Count, 16), new ParallelOptions { MaxDegreeOfParallelism = Readers, CancellationToken = _ct }, () => new byte[Edge * 2], (range, _, buffer) =>
        {
            for (int i = range.Item1; i < range.Item2; i++)
            {
                _ct.ThrowIfCancellationRequested();
                ends[i] = HashEnds(paths[i], buffer);
                Interlocked.Increment(ref _endsRead);
                Tell();
            }
            return buffer;
        }, _ => { });
        _onEnds.Stop();

        var same = new Dictionary<(long Size, UInt128 Hash), List<string>>();
        var names = new HashSet<(ulong, ulong)>();
        for (int i = 0; i < ends.Length; i++)
        {
            // Two names of one file take the space once.
            if (ends[i].Size == 0 || ends[i].Identity is { } identity && !names.Add(identity)) continue;
            if (!same.TryGetValue((ends[i].Size, ends[i].Hash), out List<string>? list)) same[(ends[i].Size, ends[i].Hash)] = list = [];
            list.Add(paths[i]);
        }

        // Stage 3: everything between the ends, for the files that are still candidates.
        var candidates = new List<(long Size, List<string> Paths)>();
        foreach (((long size, UInt128 _), List<string> files) in same)
        {
            if (files.Count < 2) continue;
            if (size <= Edge * 2) Add(size, files);
            else candidates.Add((size, files));
        }
        _waiting = candidates.Sum(one => one.Paths.Count);
        _restLeft = candidates.Sum(one => one.Paths.Count * (one.Size - Edge * 2));
        _stage = DuplicateStage.Full;
        _knowsRest = true;
        _onRest.Start();
        byte[] piece = candidates.Count > 0 ? new byte[Piece] : [];
        foreach ((long size, List<string> files) in candidates)
        {
            CompareRest(files, size, piece);
            _waiting -= files.Count;
        }
        _onRest.Stop();
    }

    /// <summary>Reads on in all of them together, and goes on only with those that still have a twin.</summary>
    private void CompareRest(List<string> all, long size, byte[] buffer)
    {
        var open = new Stack<(List<string> Files, long From, long Length)>();
        open.Push((all, Edge, Piece));
        long end = size - Edge;
        while (open.TryPop(out var now))
        {
            long length = Math.Min(now.Length, end - now.From), after = end - now.From - length;
            var parts = new Dictionary<UInt128, List<string>>();
            foreach (string path in now.Files)
            {
                long left = _restLeft;
                bool isRead = TryHash(path, size, now.From, length, buffer, out UInt128 hash);
                _restLeft = left - length; // also what could not be read is over
                if (!isRead)
                {
                    _restLeft -= after;
                    continue;
                }
                if (!parts.TryGetValue(hash, out List<string>? list)) parts[hash] = list = [];
                list.Add(path);
            }
            foreach (List<string> alike in parts.Values)
            {
                if (alike.Count < 2) _restLeft -= after;
                else if (after == 0) Add(size, alike);
                else open.Push((alike, now.From + length, Math.Min(now.Length * 4, 256L * Piece)));
            }
        }
    }

    /// <summary>At most five times a second, from whichever thread comes by.</summary>
    private void Tell()
    {
        if (_progress is null) return;
        long now = Environment.TickCount64, before = Interlocked.Read(ref _toldAt);
        if (now - before < 200 || Interlocked.CompareExchange(ref _toldAt, now, before) != before) return;
        int done = _told = Math.Max(_told, _endsRead - _waiting);
        _progress.Report(new DuplicateProgress(_stage, done, _total, Interlocked.Read(ref _bytes)) { Left = TimeLeft() });
    }

    /// <summary>What is still to be done, at the pace so far. Null as long as nobody can know.</summary>
    private TimeSpan? TimeLeft()
    {
        int read = _endsRead;
        double onEnds = _onEnds.Elapsed.TotalSeconds, onRest = _onRest.Elapsed.TotalSeconds;
        if (!_knowsRest || read == 0 || onEnds + onRest < 1.5) return null;
        double seconds = (_total - read) * onEnds / read;
        // 500 MB a second, until it has shown what the drive really does.
        if (_restLeft > 0) seconds += _restLeft / (_restRead > 0 && onRest > 0.5 ? _restRead / onRest : 500e6);
        return TimeSpan.FromSeconds(Math.Max(0, seconds));
    }

    private void Add(long size, List<string> paths)
    {
        paths.Sort(StringComparer.Ordinal);
        _groups.Add(new DuplicateGroup(size, paths));
    }

    private readonly record struct Ends(long Size, UInt128 Hash, (ulong Volume, ulong File)? Identity);

    private static SafeFileHandle? Open(string path, FileOptions how)
    {
        // Asked again right before reading: the file may have become online-only since the scan.
        if (CloudFiles.IsPlaceholder(path)) return null;
        if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0) return null;
        return File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, how);
    }

    private static bool IsUnreadable(Exception e) => e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or System.Security.SecurityException;

    private Ends HashEnds(string path, byte[] buffer)
    {
        try
        {
            using SafeFileHandle? file = Open(path, FileOptions.None);
            if (file is null || RandomAccess.GetLength(file) is not (> 0 and var size)) return default;
            int read = (int)Math.Min(size, Edge * 2);
            if (size <= Edge * 2)
            {
                if (!ReadAll(file, buffer.AsSpan(0, read), 0)) return default;
            }
            else if (!ReadAll(file, buffer.AsSpan(0, Edge), 0) || !ReadAll(file, buffer.AsSpan(Edge, Edge), size - Edge)) return default;
            Interlocked.Add(ref _bytes, read);
            return new Ends(size, XxHash128.HashToUInt128(buffer.AsSpan(0, read)), FileIdentity.TryGet(file, path, out var identity) ? identity : null);
        }
        catch (Exception e) when (IsUnreadable(e))
        {
            return default;
        }
    }

    private bool TryHash(string path, long size, long from, long length, byte[] buffer, out UInt128 hash)
    {
        hash = default;
        try
        {
            using SafeFileHandle? file = Open(path, FileOptions.SequentialScan);
            if (file is null || RandomAccess.GetLength(file) != size) return false;
            var hasher = new XxHash128();
            while (length > 0)
            {
                _ct.ThrowIfCancellationRequested();
                int n = RandomAccess.Read(file, buffer.AsSpan(0, (int)Math.Min(buffer.Length, length)), from);
                if (n <= 0) return false; // it shrank while we read
                hasher.Append(buffer.AsSpan(0, n));
                (from, length) = (from + n, length - n);
                Interlocked.Add(ref _bytes, n);
                _restRead += n;
                _restLeft -= n;
                Tell();
            }
            hash = hasher.GetCurrentHashAsUInt128();
            return true;
        }
        catch (Exception e) when (IsUnreadable(e))
        {
            return false;
        }
    }

    private static bool ReadAll(SafeFileHandle file, Span<byte> target, long from)
    {
        while (target.Length > 0)
        {
            int n = RandomAccess.Read(file, target, from);
            if (n <= 0) return false;
            target = target[n..];
            from += n;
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
            using SafeFileHandle file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return TryGet(file, path, out identity);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    /// <param name="file">The same file, open already: Windows tells it from that.</param>
    public static bool TryGet(SafeFileHandle file, string path, out (ulong Volume, ulong File) identity)
    {
        identity = default;
        if (OperatingSystem.IsWindows()) return WindowsNative.TryGetIdentity(file, out identity);
        if (!Posix.TryLStat(path, out Posix.Stat stat)) return false;
        identity = ((ulong)stat.Device, (ulong)stat.Inode);
        return true;
    }
}
