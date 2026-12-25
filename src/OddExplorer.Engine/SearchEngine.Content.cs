namespace OddExplorer.Engine;

// Search inside files: which folders, the background worker that reads them, and the answers.
public sealed partial class SearchEngine
{
    private readonly object _contentGate = new();
    private ContentIndex? _content;
    private Thread? _contentThread;
    private CancellationTokenSource? _contentCts;
    private AutoResetEvent? _contentWake;
    private volatile ContentState _contentState = ContentState.Off;
    private volatile int _contentPending;

    private string ContentPath => Path.Combine(DataFolder, "content.db");

    public bool ContentEnabled
    {
        get { lock (_gate) return _settings.ContentEnabled; }
        set
        {
            bool started;
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_settings.ContentEnabled == value) return;
                _settings.ContentEnabled = value;
                _settings.Save();
                started = _started;
            }
            if (!started) return;
            if (value) ContentStart(); else ContentStop();
        }
    }

    public IReadOnlyList<string> ContentFolders
    {
        get { lock (_gate) return [.. _settings.ContentFolders]; }
    }

    public bool AddContentFolder(string folder)
    {
        string path = NormalizeFolder(folder);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_settings.ContentFolders.Contains(path, PathComparer)) return false;
            _settings.ContentFolders.Add(path);
            _settings.Save();
        }
        ContentNotifyChanged();
        return true;
    }

    public bool RemoveContentFolder(string folder)
    {
        string path = NormalizeFolder(folder);
        List<string> left;
        lock (_gate)
        {
            int at = _settings.ContentFolders.FindIndex(f => PathComparer.Equals(f, path));
            if (at < 0) return false;
            _settings.ContentFolders.RemoveAt(at);
            _settings.Save();
            left = [.. _settings.ContentFolders];
        }
        // Still covered by another chosen folder above it: the text stays.
        string prefix = path.EndsWith(Path.DirectorySeparatorChar) ? path : path + Path.DirectorySeparatorChar;
        StringComparison comparison = _ix.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        if (left.Exists(f => prefix.StartsWith(f.EndsWith(Path.DirectorySeparatorChar) ? f : f + Path.DirectorySeparatorChar, comparison))) return true;
        try
        {
            lock (_contentGate)
            {
                if (_content is not null) _content.RemoveBelow(path, _ix.CaseSensitive);
                else if (File.Exists(ContentPath))
                {
                    // Switched off, but the text of this folder is still in the file: take it out now.
                    using ContentIndex? closed = ContentIndex.Open(ContentPath);
                    closed?.RemoveBelow(path, _ix.CaseSensitive);
                }
            }
        }
        catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or IOException or InvalidOperationException) { }
        ContentNotifyChanged();
        return true;
    }

    public ContentStatus ContentStatus
    {
        get
        {
            ContentIndex? content = _content;
            return new ContentStatus
            {
                Enabled = ContentEnabled,
                State = content is null ? ContentState.Off : _contentState,
                Indexed = content?.IndexedCount ?? 0,
                Pending = content is null ? 0 : _contentPending,
                Skipped = content?.SkippedCount ?? 0,
                DatabaseBytes = content?.DatabaseBytes ?? 0,
            };
        }
    }

    public string? GetExcerpt(string path, string text, int radius = 80)
    {
        if (string.IsNullOrEmpty(path) || string.IsNullOrWhiteSpace(text) || _disposed) return null;
        radius = Math.Clamp(radius, 10, 2000);
        string? body;
        try
        {
            body = FileText.Extract(path, ContentIndex.MaxCharsPerFile, CancellationToken.None, _options.TextInPictures, false);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        if (body is null) return null;
        return Excerpt(body, text, radius);
    }

    /// <summary>The place in a text where the words are, with some of what is around it, on one line.</summary>
    internal static string? Excerpt(string body, string text, int radius)
    {
        // Found in the folded text (no case, no accents), cut out of the real one. The map says which character
        // of the real text each folded byte came from.
        byte[] folded = new byte[Folding.MaxBytes(body.Length)];
        int[] map = new int[folded.Length];
        int n = Folding.Fold(body, folded, map);
        ReadOnlySpan<byte> hay = folded.AsSpan(0, n);
        int at = -1, length = 0;
        string whole = text.Trim();
        var tries = new List<string> { whole };
        tries.AddRange(whole.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).OrderByDescending(w => w.Length));
        foreach (string attempt in tries)
        {
            byte[] needle = Folding.FoldToBytes(attempt);
            if (needle.Length == 0) continue;
            int found = hay.IndexOf(needle);
            if (found < 0) continue;
            at = map[found];
            int endByte = found + needle.Length;
            length = (endByte < n ? map[endByte] : body.Length) - at;
            break;
        }
        if (at < 0) return null;
        int start = Math.Max(0, at - radius), end = Math.Min(body.Length, at + Math.Max(length, 1) + radius);
        if (start > 0 && char.IsLowSurrogate(body[start])) start++;
        if (end < body.Length && char.IsLowSurrogate(body[end])) end--;
        var sb = new System.Text.StringBuilder(end - start + 2);
        if (start > 0) sb.Append('…');
        bool space = false;
        for (int i = start; i < end; i++)
        {
            char c = body[i];
            if (char.IsWhiteSpace(c) || char.IsControl(c)) { space = sb.Length > 0; continue; }
            if (space) sb.Append(' ');
            space = false;
            sb.Append(c);
        }
        if (end < body.Length) sb.Append('…');
        return sb.ToString();
    }

    private Func<string, (IReadOnlyList<string>? Paths, ResultNotice Notice)>? ContentSearchHook()
    {
        ContentIndex? content = _content;
        if (content is null) return null;
        return content.Search;
    }

    // ---- the worker ----

    private void ContentStart()
    {
        if (!_options.ContentWorker)
        {
            // Asking only (the command line without the app): open what is there, read nothing new.
            lock (_contentGate)
            {
                if (_content is null && ContentEnabled && File.Exists(ContentPath)) _content = ContentIndex.Open(ContentPath);
            }
            return;
        }
        lock (_contentGate)
        {
            if (_contentThread is not null || !ContentEnabled) return;
            lock (_gate)
            {
                if (!_started) return;
            }
            _content ??= ContentIndex.Open(ContentPath);
            if (_content is null) return; // the file cannot be made: stays off
            _contentCts = new CancellationTokenSource();
            _contentWake = new AutoResetEvent(true);
            _contentState = ContentState.Idle;
            CancellationToken ct = _contentCts.Token;
            AutoResetEvent wake = _contentWake;
            ContentIndex content = _content;
            _contentThread = new Thread(() => ContentLoop(content, wake, ct))
            {
                IsBackground = true,
                Name = "OddExplorer content",
                Priority = ThreadPriority.Lowest,
            };
            _contentThread.Start();
        }
    }

    private void ContentStop()
    {
        Thread? thread;
        CancellationTokenSource? cts;
        AutoResetEvent? wake;
        ContentIndex? content;
        lock (_contentGate)
        {
            thread = _contentThread;
            cts = _contentCts;
            wake = _contentWake;
            content = _content;
            _contentThread = null;
            _contentCts = null;
            _contentWake = null;
            _content = null;
            _contentState = ContentState.Off;
            _contentPending = 0;
        }
        cts?.Cancel();
        if (thread is not null && thread != Thread.CurrentThread) thread.Join(TimeSpan.FromSeconds(30));
        content?.Dispose();
        cts?.Dispose();
        wake?.Dispose();
    }

    private void ContentDispose() => ContentStop();

    private void ContentNotifyChanged()
    {
        try { _contentWake?.Set(); }
        catch (ObjectDisposedException) { }
    }

    // Sleeps until something changed, lets it settle, then brings the database in line with the index of names.
    // No timer and no polling: with nothing to do this thread waits on its event and costs nothing.
    private void ContentLoop(ContentIndex content, AutoResetEvent wake, CancellationToken ct)
    {
        WaitHandle[] handles = [wake, ct.WaitHandle];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                WaitHandle.WaitAny(handles);
                if (ct.IsCancellationRequested) break;
                // Changes come in bursts (a scan, a download): wait for a quiet moment and take them together.
                // Not for ever though: something that changes all day must not keep the rest waiting.
                long began = Environment.TickCount64;
                while (wake.WaitOne(_options.ContentIdleMilliseconds))
                {
                    if (ct.IsCancellationRequested) return;
                    if (Environment.TickCount64 - began > _options.ContentIdleMilliseconds * 10L) break;
                }
                if (ct.IsCancellationRequested) break;
                if (_state is EngineState.Loading or EngineState.Scanning) continue; // woken again when that is done
                try
                {
                    ContentPass(content, ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or IOException or InvalidOperationException or UnauthorizedAccessException)
                {
                    // Disk full, file locked by a backup program: this round is lost, the next change tries again.
                }
                finally
                {
                    try { content.Commit(); }
                    catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException) { }
                    _contentPending = 0;
                    if (!ct.IsCancellationRequested) _contentState = ContentState.Idle;
                }
            }
        }
        catch (ObjectDisposedException) { }
    }

    private void ContentPass(ContentIndex content, CancellationToken ct)
    {
        List<string> folders;
        lock (_gate) folders = [.. _settings.ContentFolders];
        var wanted = ContentCandidates(folders, ct);
        if (wanted is null)
        {
            ContentNotifyChanged(); // ids moved under us: again, a little later
            return;
        }
        var known = content.LoadFiles(PathComparer);
        var todo = new List<(string Path, long Size, long Mtime)>();
        foreach (var file in wanted)
        {
            if (known.Remove(file.Path, out var have) && have.Size == file.Size && have.Mtime == file.Mtime) continue;
            todo.Add(file);
        }
        // What is left in `known` is gone from disk, or no longer in a chosen folder.
        if (known.Count > 0)
        {
            content.Remove(known.Values.Select(v => (v.Id, v.State)).ToList());
            content.Commit();
        }
        if (todo.Count == 0) return;

        _contentPending = todo.Count;
        _contentState = ContentState.Indexing;
        long lastCommit = Environment.TickCount64;
        int sinceCommit = 0;
        for (int i = 0; i < todo.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            // The user is typing: searching comes first, reading files waits.
            while (true)
            {
                long quiet = Environment.TickCount64 - Volatile.Read(ref _lastSearchTick);
                if (quiet >= _options.ContentIdleMilliseconds) break;
                if (sinceCommit > 0) { content.Commit(); sinceCommit = 0; lastCommit = Environment.TickCount64; }
                _contentState = ContentState.Paused;
                if (ct.WaitHandle.WaitOne((int)Math.Clamp(_options.ContentIdleMilliseconds - quiet, 1, 60_000))) throw new OperationCanceledException(ct);
            }
            _contentState = ContentState.Indexing;
            (string path, long size, long mtime) = todo[i];
            string? text = FileText.Extract(path, ContentIndex.MaxCharsPerFile, ct, _options.TextInPictures, false);
            content.Put(path, size, mtime, text);
            _contentPending = todo.Count - i - 1;
            if (++sinceCommit >= 64 || Environment.TickCount64 - lastCommit > 1000)
            {
                content.Commit();
                sinceCommit = 0;
                lastCommit = Environment.TickCount64;
            }
        }
        content.Commit();
        content.Checkpoint();
    }

    // The files in the chosen folders whose kind can be read. Taken in slices so a search or a scan never waits
    // long for the lock. Null when the ids changed meanwhile (the index was compacted).
    private List<(string Path, long Size, long Mtime)>? ContentCandidates(List<string> folders, CancellationToken ct)
    {
        var list = new List<(string, long, long)>();
        if (folders.Count == 0) return list;
        NameIndex ix = _ix;
        ulong[] scope;
        bool[] readable;
        int epoch, count;
        ix.Lock.EnterReadLock();
        try
        {
            epoch = ix.Epoch;
            count = ix.Count;
            scope = ix.NewBits();
            bool any = false;
            foreach (string folder in folders)
            {
                int id = ix.FindPath(folder);
                if (id < 0 || !ix.IsFolder(id)) continue;
                scope[id >> 6] |= 1UL << id;
                any = true;
            }
            if (!any) return list;
            ix.MarkDescendants(scope);
            readable = new bool[ix.Ext.Count];
            for (int e = 0; e < readable.Length; e++) readable[e] = FileText.Handles(ix.Ext.Name(e), _options.TextInPictures);
        }
        finally
        {
            ix.Lock.ExitReadLock();
        }
        const int Slice = 16384;
        for (int from = 0; from < count; from += Slice)
        {
            ct.ThrowIfCancellationRequested();
            ix.Lock.EnterReadLock();
            try
            {
                if (ix.Epoch != epoch) return null;
                int to = Math.Min(Math.Min(count, ix.Count), from + Slice);
                for (int i = from; i < to; i++)
                {
                    if ((scope[i >> 6] & (1UL << i)) == 0) continue;
                    ushort flags = ix.Flags[i];
                    // Online-only files are left alone: reading one would download it.
                    if ((flags & (F.Deleted | F.Folder | F.Link | F.Cloud)) != 0) continue;
                    int ext = ix.ExtId[i];
                    if (ext >= readable.Length || !readable[ext] || ix.Size[i] == 0) continue;
                    list.Add((ix.GetPath(i), ix.Size[i], ix.Mtime[i]));
                }
            }
            finally
            {
                ix.Lock.ExitReadLock();
            }
        }
        return list;
    }
}
