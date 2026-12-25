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

/// <summary>An index filled by hand, for tests of searching and ranking that need no disk.</summary>
internal sealed class FakeIndex
{
    public readonly NameIndex Index;
    public readonly string Root = OperatingSystem.IsWindows() ? @"X:\data" : "/data";
    private readonly int _root;
    public DateTime Now = new(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);
    public Func<string, UsageBoosts?>? Usage;

    public FakeIndex(bool? caseSensitive = null)
    {
        Index = new NameIndex(caseSensitive ?? NameIndex.DefaultCaseSensitive);
        _root = Index.AddRoot(Root);
    }

    public string Full(string relative) => System.IO.Path.Combine(Root, relative.Replace('/', System.IO.Path.DirectorySeparatorChar));

    /// <summary>Adds a file (or a folder when the path ends with /), making folders on the way.</summary>
    public int Add(string relative, long size = 100, DateTime? modified = null, ushort flags = 0)
    {
        bool folder = relative.EndsWith('/');
        string[] parts = relative.Trim('/').Split('/');
        int parent = _root;
        long time = (modified ?? new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc)).Ticks;
        for (int i = 0; i < parts.Length; i++)
        {
            bool last = i == parts.Length - 1;
            int id = Index.Find(parent, parts[i]);
            if (id < 0)
                id = last && !folder ? Index.Add(parent, parts[i], size, time, flags) : Index.Add(parent, parts[i], 0, time, (ushort)(F.Folder | F.Listed | (last ? flags : 0)));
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
