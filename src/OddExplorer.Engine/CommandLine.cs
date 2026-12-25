using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace OddExplorer.Engine;

/// <summary>
/// Everything the `oddex` program does. It lives here so that the program, the running app (which answers through
/// the pipe) and the tests all run exactly the same code.
/// </summary>
public static class CommandLine
{
    public const string Help = """
        oddex: find files by name, fast.

          oddex <words and filters>     print matching paths, best first
              --limit N                 at most N results (default 50)
              --sort relevance|name|path|size|date     and --desc to turn it around
              --json                    one JSON array instead of lines
              -0                        a zero byte after each path instead of a new line
              --count                   only how many there are
              --                        everything after this is the search text

          oddex index                   bring the index up to date now
          oddex status                  what is indexed
          oddex roots                   the indexed folders
          oddex roots add <folder>      index a folder
          oddex roots remove <folder>   stop indexing it
          oddex big [folder]            the biggest files (--limit N, --json)
          oddex dupes <folder...>       files with the same content (--json); nothing is deleted
          oddex --help | --version

          --data <folder>               another data folder (also: ODDEXPLORER_DATA)

        Filters: kind:picture ext:pdf size:>10mb date:week in:<folder> path:<text> content:<text>
        Also: "exact phrase"  -without  *.txt  report?.doc
        Exit code: 0 found something, 1 found nothing, 2 a mistake in the command.
        """;

    public static string Version =>
        typeof(CommandLine).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? typeof(CommandLine).Assembly.GetName().Version?.ToString(3) ?? "0";

    /// <summary>The whole program: returns the exit code. Asks the running app when there is one, else opens the saved index itself.</summary>
    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        try
        {
            var rest = new List<string>();
            string? data = null;
            bool alone = false, literal = false;
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (literal) { rest.Add(arg); continue; }
                if (arg == "--") { literal = true; rest.Add(arg); }
                else if (arg == "--data")
                {
                    if (++i >= args.Length) return Mistake(error, "--data needs a folder.");
                    data = args[i];
                }
                else if (arg == "--offline") alone = true; // do not ask the app (for tests)
                else rest.Add(arg);
            }
            if (rest.Count == 0 || rest[0] is "--help" or "-h" or "help" or "/?")
            {
                output.WriteLine(Help);
                return rest.Count == 0 ? 2 : 0;
            }
            if (rest[0] is "--version" or "-v")
            {
                output.WriteLine("oddex " + Version);
                return 0;
            }
            if (string.IsNullOrWhiteSpace(data)) data = Environment.GetEnvironmentVariable("ODDEXPLORER_DATA");
            if (string.IsNullOrWhiteSpace(data)) data = EngineDefaults.DataFolder;
            data = Path.GetFullPath(data);

            // Folders typed relative to where the user stands must mean the same inside the app.
            MakePathsAbsolute(rest);

            if (!alone && PipeTalk.TryAsk(PipeTalk.NameFor(data), rest, out int exit, out string text, out string problems))
            {
                output.Write(text);
                error.Write(problems);
                return exit;
            }

            using SearchEngine engine = SearchEngine.Open(data, new EngineOptions
            {
                Watch = false, ScanOnStart = false, BackgroundRefresh = false, ContentWorker = false, SaveInterval = TimeSpan.FromDays(1),
            });
            engine.Start();
            engine.WhenIdleAsync().GetAwaiter().GetResult();
            return Execute(engine, rest, output, error, CancellationToken.None);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Mistake(error, e.Message);
        }
    }

    private static void MakePathsAbsolute(List<string> args)
    {
        if (args.Count == 0) return;
        int from = args[0] switch { "roots" => 2, "big" or "dupes" => 1, _ => -1 };
        if (from < 0) return;
        for (int i = from; i < args.Count; i++)
        {
            if (args[i].StartsWith('-')) { if (args[i] == "--limit") i++; continue; }
            try { args[i] = Path.GetFullPath(args[i]); }
            catch (Exception e) when (e is ArgumentException or IOException or NotSupportedException) { }
        }
    }

    private static int Mistake(TextWriter error, string message)
    {
        error.WriteLine("oddex: " + message);
        error.WriteLine("Try: oddex --help");
        return 2;
    }

    /// <summary>One command against an engine that is already open: the app's live one, or the one Run opened.</summary>
    internal static int Execute(SearchEngine engine, IReadOnlyList<string> args, TextWriter output, TextWriter error, CancellationToken ct)
    {
        if (args.Count == 0) return Mistake(error, "Nothing to do.");
        switch (args[0])
        {
            case "index": return Index(engine, args, output, error, ct);
            case "status": return Status(engine, args, output);
            case "roots": return Roots(engine, args, output, error, ct);
            case "big": return Big(engine, args, output, error, ct);
            case "dupes": return Dupes(engine, args, output, error, ct);
            default: return Search(engine, args, output, error, ct);
        }
    }

    private sealed class Flags
    {
        public int Limit = 50;
        public bool Json, Zero, Count, Descending;
        public SortBy Sort = SortBy.Relevance;
        public List<string> Words = [];
        public string? Error;
    }

    private static Flags ParseFlags(IReadOnlyList<string> args, int from)
    {
        var flags = new Flags();
        bool literal = false;
        for (int i = from; i < args.Count; i++)
        {
            string arg = args[i];
            if (literal) { flags.Words.Add(arg); continue; }
            switch (arg)
            {
                case "--": literal = true; break;
                case "--json": flags.Json = true; break;
                case "-0": flags.Zero = true; break;
                case "--count": flags.Count = true; break;
                case "--desc": flags.Descending = true; break;
                case "--limit":
                    if (++i >= args.Count || !int.TryParse(args[i], NumberStyles.None, CultureInfo.InvariantCulture, out flags.Limit) || flags.Limit < 1)
                        flags.Error = "--limit needs a number above 0.";
                    break;
                case "--sort":
                    if (++i >= args.Count) { flags.Error = "--sort needs relevance, name, path, size or date."; break; }
                    switch (args[i].ToLowerInvariant())
                    {
                        case "relevance": flags.Sort = SortBy.Relevance; break;
                        case "name": flags.Sort = SortBy.Name; break;
                        case "path": flags.Sort = SortBy.Path; break;
                        case "size": flags.Sort = SortBy.Size; break;
                        case "date": case "modified": flags.Sort = SortBy.Modified; break;
                        default: flags.Error = "--sort needs relevance, name, path, size or date."; break;
                    }
                    break;
                default:
                    // A query may start with a minus (-draft leaves "draft" out), so only known options are options.
                    flags.Words.Add(arg);
                    break;
            }
            if (flags.Error is not null) break;
        }
        return flags;
    }

    private static int Search(SearchEngine engine, IReadOnlyList<string> args, TextWriter output, TextWriter error, CancellationToken ct)
    {
        Flags flags = ParseFlags(args, 0);
        if (flags.Error is not null) return Mistake(error, flags.Error);
        if (flags.Words.Count == 0) return Mistake(error, "What should be found?");
        // A word with a blank in it was quoted on the command line: it stays one phrase.
        string text = string.Join(' ', flags.Words.Select(w => w.Any(char.IsWhiteSpace) && !w.Contains('"') && !w.Contains(':') ? "\"" + w + "\"" : w));
        SearchResults results = engine.Search(text, new SearchOptions { Sort = flags.Sort, Descending = flags.Descending, Count = flags.Count ? 0 : flags.Limit }, ct);
        if (results.Notice == ResultNotice.ContentNeedsThreeLetters) error.WriteLine("oddex: text inside files needs at least 3 letters.");
        else if (results.Notice == ResultNotice.ContentIndexOff) error.WriteLine("oddex: search inside files is switched off.");
        if (flags.Count)
        {
            output.WriteLine(results.Total.ToString(CultureInfo.InvariantCulture));
            return results.Total > 0 ? 0 : 1;
        }
        IReadOnlyList<SearchRow> rows = results.Rows;
        if (flags.Json) WriteRows(output, rows);
        else
        {
            foreach (SearchRow row in rows)
            {
                output.Write(row.Path);
                if (flags.Zero) output.Write('\0'); else output.WriteLine();
            }
        }
        return rows.Count > 0 ? 0 : 1;
    }

    private static void WriteRows(TextWriter output, IReadOnlyList<SearchRow> rows)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            json.WriteStartArray();
            foreach (SearchRow row in rows)
            {
                json.WriteStartObject();
                json.WriteString("path", row.Path);
                json.WriteString("name", row.Name);
                json.WriteString("folder", row.Folder);
                json.WriteNumber("size", row.Size);
                json.WriteString("modified", row.ModifiedUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));
                json.WriteString("kind", row.Kind.ToString().ToLowerInvariant());
                json.WriteBoolean("isFolder", row.IsFolder);
                json.WriteEndObject();
            }
            json.WriteEndArray();
        }
        output.WriteLine(System.Text.Encoding.UTF8.GetString(stream.ToArray()));
    }

    private static int Index(SearchEngine engine, IReadOnlyList<string> args, TextWriter output, TextWriter error, CancellationToken ct)
    {
        if (args.Count > 1 && args[1] != "--full") return Mistake(error, "index takes no words (only --full).");
        if (engine.Roots.Count == 0)
        {
            error.WriteLine("oddex: no folder is indexed yet. Add one: oddex roots add <folder>");
            return 2;
        }
        engine.Rescan(args.Count > 1);
        engine.WhenIdleAsync(ct).GetAwaiter().GetResult();
        engine.SaveNow();
        EngineStatus status = engine.Status;
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{status.Files} files, {status.Folders} folders"));
        return 0;
    }

    private static int Status(SearchEngine engine, IReadOnlyList<string> args, TextWriter output)
    {
        EngineStatus status = engine.Status;
        ContentStatus content = engine.ContentStatus;
        if (args.Contains("--json"))
        {
            using var stream = new MemoryStream();
            using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            {
                json.WriteStartObject();
                json.WriteString("state", status.State.ToString().ToLowerInvariant());
                json.WriteNumber("files", status.Files);
                json.WriteNumber("folders", status.Folders);
                json.WriteBoolean("loadedFromDisk", status.LoadedFromDisk);
                json.WriteString("data", engine.DataFolder);
                json.WriteStartArray("roots");
                foreach (RootStatus root in status.Roots)
                {
                    json.WriteStartObject();
                    json.WriteString("path", root.Path);
                    json.WriteBoolean("offline", root.Offline);
                    json.WriteBoolean("watching", root.Watching);
                    json.WriteEndObject();
                }
                json.WriteEndArray();
                json.WriteBoolean("contentEnabled", content.Enabled);
                json.WriteNumber("contentIndexed", content.Indexed);
                json.WriteStartArray("warnings");
                foreach (string warning in status.Warnings) json.WriteStringValue(warning);
                json.WriteEndArray();
                json.WriteEndObject();
            }
            output.WriteLine(System.Text.Encoding.UTF8.GetString(stream.ToArray()));
            return 0;
        }
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{status.Files} files, {status.Folders} folders ({status.State.ToString().ToLowerInvariant()})"));
        output.WriteLine("Data: " + engine.DataFolder);
        foreach (RootStatus root in status.Roots)
            output.WriteLine("Folder: " + root.Path + (root.Offline ? " (not connected)" : root.Watching ? " (watched)" : ""));
        if (status.Roots.Count == 0) output.WriteLine("No folder is indexed yet. Add one: oddex roots add <folder>");
        if (content.Enabled) output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Inside files: {content.Indexed} read, {content.Pending} waiting, {content.Skipped} skipped"));
        foreach (string warning in status.Warnings) output.WriteLine("Note: " + warning);
        return 0;
    }

    private static int Roots(SearchEngine engine, IReadOnlyList<string> args, TextWriter output, TextWriter error, CancellationToken ct)
    {
        if (args.Count == 1)
        {
            foreach (string root in engine.Roots) output.WriteLine(root);
            return engine.Roots.Count > 0 ? 0 : 1;
        }
        if (args.Count != 3 || args[1] is not ("add" or "remove")) return Mistake(error, "Use: oddex roots [add|remove <folder>]");
        string folder = args[2];
        if (args[1] == "add")
        {
            if (!Directory.Exists(folder)) return Mistake(error, "There is no folder " + folder);
            if (!engine.AddRoot(folder))
            {
                output.WriteLine("Already indexed: " + folder);
                return 0;
            }
            engine.WhenIdleAsync(ct).GetAwaiter().GetResult();
            engine.SaveNow();
            EngineStatus status = engine.Status;
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Added {folder}: {status.Files} files, {status.Folders} folders in the index"));
            return 0;
        }
        if (!engine.RemoveRoot(folder)) return Mistake(error, "Not an indexed folder: " + folder);
        engine.WhenIdleAsync(ct).GetAwaiter().GetResult();
        engine.SaveNow();
        output.WriteLine("Removed " + folder);
        return 0;
    }

    private static int Big(SearchEngine engine, IReadOnlyList<string> args, TextWriter output, TextWriter error, CancellationToken ct)
    {
        Flags flags = ParseFlags(args, 1);
        if (flags.Error is not null) return Mistake(error, flags.Error);
        if (flags.Words.Count > 1) return Mistake(error, "big takes one folder at most.");
        string? folder = flags.Words.Count == 1 ? flags.Words[0] : null;
        if (folder is not null && engine.Find(folder) is not { IsFolder: true }) return Mistake(error, "Not an indexed folder: " + folder);
        IReadOnlyList<SearchRow> rows = engine.BiggestFiles(flags.Limit, folder, ct);
        if (flags.Json) WriteRows(output, rows);
        else
        {
            foreach (SearchRow row in rows)
                output.WriteLine(row.Size.ToString(CultureInfo.InvariantCulture) + "\t" + row.Path);
        }
        return rows.Count > 0 ? 0 : 1;
    }

    private static int Dupes(SearchEngine engine, IReadOnlyList<string> args, TextWriter output, TextWriter error, CancellationToken ct)
    {
        Flags flags = ParseFlags(args, 1);
        if (flags.Error is not null) return Mistake(error, flags.Error);
        if (flags.Words.Count == 0) return Mistake(error, "dupes needs at least one folder.");
        foreach (string folder in flags.Words)
            if (engine.Find(folder) is not { IsFolder: true }) return Mistake(error, "Not an indexed folder: " + folder);
        IReadOnlyList<DuplicateGroup> groups = engine.FindDuplicatesAsync(flags.Words, null, null, ct).GetAwaiter().GetResult();
        if (flags.Json)
        {
            using var stream = new MemoryStream();
            using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            {
                json.WriteStartArray();
                foreach (DuplicateGroup group in groups)
                {
                    json.WriteStartObject();
                    json.WriteNumber("size", group.Size);
                    json.WriteNumber("wasted", group.WastedBytes);
                    json.WriteStartArray("paths");
                    foreach (string path in group.Paths) json.WriteStringValue(path);
                    json.WriteEndArray();
                    json.WriteEndObject();
                }
                json.WriteEndArray();
            }
            output.WriteLine(System.Text.Encoding.UTF8.GetString(stream.ToArray()));
        }
        else
        {
            bool first = true;
            foreach (DuplicateGroup group in groups)
            {
                if (!first) output.WriteLine();
                first = false;
                output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{group.Paths.Count} x {group.Size} bytes"));
                foreach (string path in group.Paths) output.WriteLine("  " + path);
            }
        }
        return groups.Count > 0 ? 0 : 1;
    }
}
