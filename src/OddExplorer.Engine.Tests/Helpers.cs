using System.Diagnostics;

namespace OddExplorer.Engine.Tests;

/// <summary>A made-up folder under the temp folder that is removed again. Tests never touch anything else.</summary>
internal sealed class TempFolder : IDisposable
{
    public string Path { get; }

    public TempFolder(string tag = "t")
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"oddexplorer-{tag}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path);
        // Windows may hand out the temp folder in its short 8.3 form; the watcher reports long names.
        Path = new DirectoryInfo(Path).FullName;
        // macOS: the temp folder is /var/..., which is a link to /private/var/...; the system reports changes with
        // the real path, so the tests use that one from the start.
        if (OperatingSystem.IsMacOS() && Path.StartsWith("/var/", StringComparison.Ordinal) && Directory.Exists("/private" + Path)) Path = "/private" + Path;
    }

    public string Sub(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    public string File(string relative, string content = "x")
    {
        string full = System.IO.Path.Combine(Path, relative.Replace('/', System.IO.Path.DirectorySeparatorChar));
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        System.IO.File.WriteAllText(full, content);
        return full;
    }

    public string Dir(string relative)
    {
        string full = System.IO.Path.Combine(Path, relative.Replace('/', System.IO.Path.DirectorySeparatorChar));
        Directory.CreateDirectory(full);
        return full;
    }

    public void Dispose()
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (Directory.Exists(Path))
                {
                    foreach (string file in Directory.EnumerateFiles(Path, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true })) // into links it would go round and round
                    {
                        try { System.IO.File.SetAttributes(file, FileAttributes.Normal); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                    }
                    Directory.Delete(Path, true);
                }
                return;
            }
            catch (IOException) { Thread.Sleep(100); }
            catch (UnauthorizedAccessException) { Thread.Sleep(100); }
        }
    }
}

internal static class Wait
{
    /// <summary>Waits until the condition holds; watching is asynchronous by nature.</summary>
    public static async Task Until(Func<bool> condition, string what, int seconds = 20)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed.TotalSeconds < seconds)
        {
            if (condition()) return;
            await Task.Delay(50);
        }
        Assert.Fail("Timed out waiting for: " + what);
    }
}

/// <summary>Short ways to ask an index in tests.</summary>
internal static class IndexAsks
{
    /// <summary>The number of the entry with this path, or -1.</summary>
    public static int FindPath(this CoreIndex index, string path) => index.Find(path)?.Id ?? -1;

    public static int Live(this CoreIndex index) => index.Now().Live;

    /// <summary>A root with this path, and everything below it read from the disk.</summary>
    public static int ScanRoot(this CoreIndex index, string path, ScanMode mode = ScanMode.Full, int threads = 2) =>
        Scan(index, [path], mode, threads, out _, root: true);

    /// <summary>Reads these folders (that are in the index) again. Gives how many entries were read.</summary>
    public static long Scan(this CoreIndex index, string[] folders, ScanMode mode, int threads, bool[]? list = null)
    {
        Scan(index, folders, mode, threads, out CoreIndex.Scanned scanned, root: false, list);
        return scanned.Entries;
    }

    private static int Scan(CoreIndex index, string[] folders, ScanMode mode, int threads, out CoreIndex.Scanned scanned, bool root, bool[]? list = null)
    {
        var seeds = new List<(int, string, bool)>();
        for (int i = 0; i < folders.Length; i++)
        {
            int id = root ? (int)index.Do(new CoreIndex.Changes().AddRoot(folders[i]))[0] : index.FindPath(folders[i]);
            seeds.Add((id, folders[i], list?[i] ?? true));
        }
        scanned = index.Scan(seeds, mode, threads, EngineDefaults.Excludes, Volumes.MountPoints(), null, default);
        return seeds[0].Item1;
    }
}

/// <summary>An index filled by hand, for tests of searching and ranking that need no disk.</summary>
internal sealed class FakeIndex
{
    public readonly CoreIndex Index;
    public readonly bool CaseSensitive;
    public readonly string Root = OperatingSystem.IsWindows() ? @"X:\data" : "/data";
    public readonly int RootId;
    public DateTime Now = new(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);
    public UsageStore? Usage;
    // Folders that were made, so that a file in one costs one question instead of one for every folder above it.
    private readonly Dictionary<(int Parent, string Name), int> _folders = [];

    public FakeIndex(bool? caseSensitive = null)
    {
        CaseSensitive = caseSensitive ?? NameRules.DefaultCaseSensitive;
        Index = CoreIndex.New(CaseSensitive);
        RootId = (int)Index.Do(new CoreIndex.Changes().AddRoot(Root))[0];
    }

    public string Full(string relative) => System.IO.Path.Combine(Root, relative.Replace('/', System.IO.Path.DirectorySeparatorChar));

    /// <summary>The entry with this name directly in a folder, or -1.</summary>
    public int Find(int parent, string name) => (int)Index.Do(new CoreIndex.Changes().Find(parent, name))[0];

    /// <summary>Adds an entry directly, without looking whether it is there.</summary>
    public int AddIn(int parent, string name, long size, long time, ushort flags) => (int)Index.Do(new CoreIndex.Changes().Add(parent, name, size, time, flags))[0];

    /// <summary>Adds a file (or a folder when the path ends with /), making folders on the way.</summary>
    public int Add(string relative, long size = 100, DateTime? modified = null, ushort flags = 0)
    {
        bool folder = relative.EndsWith('/');
        string[] parts = relative.Trim('/').Split('/');
        int parent = RootId;
        long time = (modified ?? new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc)).Ticks;
        for (int i = 0; i < parts.Length; i++)
        {
            bool last = i == parts.Length - 1;
            bool file = last && !folder;
            if (!file && _folders.TryGetValue((parent, parts[i]), out int known))
            {
                parent = known;
                continue;
            }
            int id = Find(parent, parts[i]);
            if (id < 0)
                id = file ? AddIn(parent, parts[i], size, time, flags) : AddIn(parent, parts[i], 0, time, (ushort)(F.Folder | F.Listed | (last ? flags : 0)));
            if (!file) _folders[(parent, parts[i])] = id;
            parent = id;
        }
        return parent;
    }

    public SearchResults Run(string text, SearchOptions? options = null, SearchQuery? query = null)
    {
        ParsedQuery parsed = QueryParser.Parse(query ?? new SearchQuery { Text = text }, Now.ToLocalTime());
        return Searcher.Run(Index, parsed, options ?? new SearchOptions { Count = 1000 }, new SearchEnvironment { Threads = 4, UtcNow = Now, Usage = Usage }, default);
    }

    /// <summary>Result paths relative to the root, with forward slashes, best first.</summary>
    public List<string> Find(string text, SearchOptions? options = null, SearchQuery? query = null) =>
        Run(text, options, query).Rows.Select(Relative).ToList();

    public string Relative(SearchRow row) =>
        row.Path.Length <= Root.Length ? "" : row.Path[(Root.Length + 1)..].Replace('\\', '/');
}
