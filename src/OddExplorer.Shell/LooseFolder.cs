namespace OddExplorer.Shell;

public enum LooseTrouble
{
    /// <summary>The other program stopped in the middle, or gave nothing.</summary>
    BrokeOff,
    NoRoom,
    NotWritten,
    /// <summary>Kept, but the other program had said that it is larger.</summary>
    Shorter,
    /// <summary>It can't be changed without losing something of it.</summary>
    Loses,
    /// <summary>A phone that has to be unlocked first.</summary>
    Locked,
    /// <summary>The phone was pulled out.</summary>
    Away,
    NoAnswer,
}

public sealed record LooseProblem(string Name, LooseTrouble Why);

/// <summary>What a source throws when it can't give a file.</summary>
internal sealed class LooseException(LooseTrouble why) : Exception(why.ToString())
{
    internal LooseTrouble Why { get; } = why;
}

/// <summary>
/// A hidden folder inside the one where something was let go. What another program gives is written in here first, so nothing
/// half made ever stands among somebody's files, and nothing in here can lead out of it.
/// </summary>
public sealed class LooseFolder(string target, CancellationToken cancel = default, Action? changed = null)
{
    public const string End = ".oddexplorer-loose";

    private readonly StringComparer _names = OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
    private readonly object _gate = new();
    private readonly List<LooseProblem> _problems = [];
    private readonly List<string> _results = [];
    private readonly List<(string Path, DateTime When)> _dates = [];
    private Dictionary<string, string>? _folders;
    private bool _isFull;
    private long _bytes = -1, _bytesDone;
    private int _items, _itemsDone;

    public string Target { get; } = target;
    public string Path { get; } = System.IO.Path.Combine(target, $".{Guid.NewGuid():N}"[..13] + End);
    public CancellationToken Cancel { get; } = cancel;

    // For whoever shows how far it is. May be read from any thread.
    public int Items => Volatile.Read(ref _items);
    public int ItemsDone => Volatile.Read(ref _itemsDone);
    /// <summary>-1 when nobody said it.</summary>
    public long Bytes => Interlocked.Read(ref _bytes);
    public long BytesDone => Interlocked.Read(ref _bytesDone);
    public IReadOnlyList<LooseProblem> Problems { get { lock (_gate) return [.. _problems]; } }
    /// <summary>What is complete: full paths of the files and folders right in here.</summary>
    public IReadOnlyList<string> Results { get { lock (_gate) return [.. _results]; } }

    /// <summary>Only a folder that was made here, and never what a link leads to.</summary>
    public static bool IsOurs(string path)
    {
        string name = System.IO.Path.GetFileName(path);
        return name.StartsWith('.') && name.EndsWith(End, StringComparison.Ordinal) && System.IO.Path.IsPathFullyQualified(path)
            && new DirectoryInfo(path) is { Exists: true, LinkTarget: null };
    }

    public void Make()
    {
        if (Directory.Exists(Path))
            return;
        var made = Directory.CreateDirectory(Path);
        if (OperatingSystem.IsWindows())
            Quiet.Try(() => made.Attributes |= FileAttributes.Hidden);
    }

    /// <param name="bytes">-1: not known.</param>
    internal void Expect(int items, long bytes)
    {
        Volatile.Write(ref _items, items);
        Interlocked.Exchange(ref _bytes, bytes);
        if (bytes > 0 && Quiet.Try(() => new DriveInfo(System.IO.Path.GetFullPath(Target)).AvailableFreeSpace < bytes, false))
            _isFull = true;
        changed?.Invoke();
    }

    /// <summary>A folder and all above it, inside of this one.</summary>
    internal string Folder(string raw, DateTime? modified = null)
    {
        Cancel.ThrowIfCancellationRequested();
        string path = Folder(LooseNames.Parts(raw));
        if (modified is { } when)
            _dates.Add((path, when));
        return path;
    }

    private string Folder(ReadOnlySpan<string> parts)
    {
        Make();
        _folders ??= new(_names);
        string path = Path, key = "";
        foreach (string part in parts)
        {
            key += '/' + part;
            if (!_folders.TryGetValue(key, out string? known))
            {
                known = Free(path, part);
                Directory.CreateDirectory(known);
                _folders[key] = known;
                AddResult(known);
            }

            path = known;
        }

        return path;
    }

    private static string Free(string folder, string name)
    {
        string path = System.IO.Path.Combine(folder, name);
        for (int i = 2; File.Exists(path) || Directory.Exists(path); i++)
            path = System.IO.Path.Combine(folder, LooseNames.Numbered(name, i));
        return path;
    }

    private void AddResult(string path)
    {
        if (!_names.Equals(System.IO.Path.GetDirectoryName(path), Path))
            return;
        lock (_gate)
            if (!_results.Contains(path, _names))
                _results.Add(path);
    }

    /// <summary>One file. It stays only when write came to its end. Any trouble is written down, and the next file can follow.</summary>
    /// <param name="size">What the other program says. -1: nothing.</param>
    internal void Write(string raw, long size, DateTime? modified, DateTime? created, Action<Stream> write) => FileAt(raw, size, modified, created, path =>
    {
        using var file = Create(path);
        write(file);
    });

    /// <summary>Counts what is written, and stops when somebody canceled.</summary>
    internal Stream Create(string path) => new Counted(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16), this);

    /// <summary>The same for who can only write to a path. Nothing is there yet.</summary>
    internal void FileAt(string raw, long size, DateTime? modified, DateTime? created, Action<string> make)
    {
        Cancel.ThrowIfCancellationRequested();
        string[] parts = LooseNames.Parts(raw);
        string? path = null;
        bool isDone = false;
        try
        {
            if (_isFull)
                throw new LooseException(LooseTrouble.NoRoom);
            path = Free(Folder(parts.AsSpan(0, parts.Length - 1)), parts[^1]);
            make(path);
            var made = new FileInfo(path);
            if (!made.Exists || made.Length == 0 && size > 0)
                throw new LooseException(LooseTrouble.BrokeOff);
            if (size > made.Length)
                Add(new(parts[^1], LooseTrouble.Shorter));
            Quiet.Try(() => { if (created is { } first) File.SetCreationTimeUtc(path, first); });
            Quiet.Try(() => { if (modified is { } last) File.SetLastWriteTimeUtc(path, last); });
            isDone = true;
            AddResult(path);
        }
        catch (LooseException ex) { Add(new(parts[^1], ex.Why)); }
        catch (IOException ex) when (IsFull(ex)) { _isFull = true; Add(new(parts[^1], LooseTrouble.NoRoom)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException) { Add(new(parts[^1], LooseTrouble.NotWritten)); }
        finally
        {
            if (!isDone && path is not null)
                Quiet.Try(() => File.Delete(path));
            Interlocked.Increment(ref _itemsDone);
            changed?.Invoke();
        }
    }

    /// <summary>A file that the system itself has put in here.</summary>
    internal void Found(string path)
    {
        if (_names.Equals(System.IO.Path.GetDirectoryName(path), Path) && (File.Exists(path) || Directory.Exists(path)))
            AddResult(path);
        else
            Add(new(System.IO.Path.GetFileName(path), LooseTrouble.BrokeOff));
        Interlocked.Increment(ref _itemsDone);
        changed?.Invoke();
    }

    internal void Add(LooseProblem problem) { lock (_gate) _problems.Add(problem); }

    /// <summary>At the end: each file that came into a folder has changed its date.</summary>
    internal void Finish()
    {
        for (int i = _dates.Count - 1; i >= 0; i--)
        {
            var (path, when) = _dates[i];
            Quiet.Try(() => Directory.SetLastWriteTimeUtc(path, when));
        }
    }

    public void Delete()
    {
        if (!IsOurs(Path))
            return;
        Directory.Delete(Path, recursive: true); // links in it are removed, not followed
    }

    private static bool IsFull(IOException ex) => OperatingSystem.IsWindows() ? (ex.HResult & 0xFFFF) is 112 or 39 : ex.HResult is 28 or 122 or 69;

    internal void Progress(int bytes)
    {
        Interlocked.Add(ref _bytesDone, bytes);
        changed?.Invoke();
        Cancel.ThrowIfCancellationRequested();
    }

    private sealed class Counted(Stream file, LooseFolder folder) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => file.Length;
        public override long Position { get => file.Position; set => throw new NotSupportedException(); }
        public override void Flush() => file.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            file.Write(buffer);
            folder.Progress(buffer.Length);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                file.Dispose();
            base.Dispose(disposing);
        }
    }
}
