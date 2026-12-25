using System.Globalization;
using System.IO.Enumeration;
using Odd.Commands;
using OddExplorer.Engine;
using OddExplorer.Explorer;
using OddExplorer.Files;
using OddExplorer.Services;
using SortKey = OddExplorer.Explorer.SortKey;

namespace OddExplorer.Commands;

/// <summary>Nothing was there. It ends with 1, as a search that finds nothing.</summary>
internal sealed class NothingFound(string message = "Nothing found.") : Exception(message);

/// <summary>What asks and changes nothing: search, list, sizes, duplicates, and what is in a file.</summary>
internal sealed class FindCommands(Home home, FileCommands files)
{
    private static readonly Option Print0 = new("--print0", "a zero byte behind each path instead of a new line, for --files-from and xargs -0"),
        Details = new("--details", "also the size and the date"), Limit = new("--limit NUMBER", "at most this many"), Reverse = new("--reverse", "the other way round"),
        In = new("--in FOLDER", "only in this folder, with everything below");

    public Command Search => new("search [WORDS...]", "Finds files and folders by name, or by what is written in them. Best first.", SearchAsync)
    {
        TakesDashes = true,
        Options =
        [
            new("--kind " + Kinds.Choices, "only this kind"), new("--extension EXT...", "only with this extension. Can be there more than once"), In,
            new("--changed today|week|month|year|older", "when it was changed. older is more than a year ago"), new("--changed-after DATE", "on this day or later, such as 2026-12-24"), new("--changed-before DATE", "before this day"),
            new("--larger SIZE", "at least this large, such as 10MB"), new("--smaller SIZE", "at most this large"),
            new("--inside", "look for the words inside files, in the folders of inside-files"), new("--excerpts", "also show the words around, with --inside"),
            new("--exact", "no names that are only similar"), new("--sort best|name|folder|size|date", "in which order. The largest and the newest are first"), Reverse, Limit,
            new("--count", "only say how many there are"), Details, Print0, Option.Json, Option.Quiet,
        ],
        Examples =
        [
            "search budget 2026", "search report ext:pdf date:month -draft", "search --kind picture --larger 10MB --sort size --details", "search \"annual meeting\" --inside --excerpts",
            "search *.log --in Projects --print0 | xargs -0 grep ERROR", "search *.tmp --in Projects --print0 | oddexplorer delete --files-from -", "search holiday --json",
        ],
    };

    public Command List => new("list [FOLDER...]", "Lists what is in a folder.", ListAsync)
    {
        Options = [new("--sort name|modified|size|kind|created", "in which order. Settings says what is usual"), Reverse, new("--hidden", "also what is kept out of sight"), new("--sizes", "also how much is in each folder"), Details, Print0, Option.Json, Option.Quiet],
        Examples = ["list", "list Pictures --sort modified --details", "list Projects --sizes --sort size", "list Scans --print0 | oddexplorer copy --files-from - -o Backup"],
    };

    public Command Recent => new("recent", "Lists the files that were opened from OddExplorer last.", RecentAsync)
    {
        Options = [Limit, new("--forget", "forget them, and the order that was learned from them"), Option.Yes, Option.Json, Option.Quiet],
        Examples = ["recent", "recent --limit 5"],
    };

    public Command Sizes => new("sizes [FOLDER]", "Shows what is in a folder, with everything below, the largest first.", SizesAsync)
    {
        Options = [Limit, Option.Json, Option.Quiet],
        Examples = ["sizes", "sizes Downloads --limit 10"],
    };

    public Command Largest => new("largest [FOLDER]", "Lists the largest files, everywhere or in a folder.", LargestAsync)
    {
        Options = [new("--folders", "the largest folders instead"), Limit, Option.Json, Option.Quiet],
        Examples = ["largest", "largest Videos --limit 20", "largest --folders"],
    };

    public Command Duplicates => new("duplicates [FOLDER...]", "Finds files that are there more than once. Every byte is compared. Leaves out the system and the apps, unless you name a folder of theirs.", DuplicatesAsync)
    {
        Options =
        [
            new("--larger SIZE", "only files of at least this size. It is 1KB otherwise"), new("--delete", $"keep one of each, and move the others to the {Say.Trash}"), new("--keep first|newest|oldest|shortest", "which one stays, with --delete. shortest is the shortest path"),
            Option.Yes, Option.DryRun, Option.Json, Option.Quiet,
        ],
        Examples = ["duplicates Pictures", "duplicates Downloads --delete --keep oldest --dry-run"],
    };

    public Command Compare => new("compare FILE COPY", "Checks whether a copy is the same as the original, every byte. Works for whole folders.", CompareAsync)
    {
        Options = [new("--all", "also show what is the same"), Option.Json, Option.Quiet],
        Examples = ["compare Photos E:/Photos", "compare film.mov Backup/film.mov"],
    };

    public Command Facts => new("facts FILE...", "Shows what the window shows about a file: size, dates, length, camera, and more.", FactsAsync)
    {
        Options = [Option.FilesFrom, Option.Json, Option.Quiet],
        Examples = ["facts photo.jpg", "facts *.mp3 --json"],
    };

    public Command Text => new("text FILE...", "Writes the words that are in documents, PDF files, and other texts.", TextAsync)
    {
        Options = [Option.FilesFrom, Option.Json, Option.Quiet],
        Examples = ["text letter.docx", "text *.pdf --json"],
    };

    public Command Places => new("places", "Lists drives with free space, phones, favorites, clouds, and the network.", PlacesAsync)
    {
        Options = [new("--kind drive|phone|favorite|cloud|network|trash", "only these"), Option.Json, Option.Quiet],
        Examples = ["places", "places --kind drive --json"],
    };

    public Command Eject => new("eject DRIVE", "Makes it safe to take a drive out, or disconnects a network drive.", EjectAsync)
    {
        Options = [Option.Json, Option.Quiet],
        Examples = ["eject E:"],
    };

    /// <summary>The app that runs, or the saved list when there is none.</summary>
    /// <returns>True: it was the app.</returns>
    internal async Task<bool> AskAsync(Run run, EngineRequest request, Action<EngineAnswer> tell)
    {
        return await Task.Run(async () =>
        {
            if (RunningEngine.Ask(home.Index, request, tell, run.Stop))
                return true;
            // A question makes no folders and no files for somebody who never used the app.
            if (home.Saved is not { } time)
                throw new NothingFound($"There is no list of your files yet. {run.Program.Name} index build makes it.");
            if (DateTime.UtcNow - time > TimeSpan.FromDays(1))
                run.Note($"OddExplorer is not open, and this is the list of {Say.Date(time)}. {run.Program.Name} index build brings it up to date.");
            using var saved = SearchEngine.OpenSaved(home.Index);
            await saved.WhenIdleAsync(run.Stop).ConfigureAwait(false);
            saved.Answer(request, tell, run.Stop);
            return false;
        }, run.Stop).ConfigureAwait(false);
    }

    private async Task SearchAsync(Run run)
    {
        // What was in quotes in the terminal stays together, as if it was typed with quotes.
        string text = string.Join(' ', run.Words.Select(word => word.Any(char.IsWhiteSpace) && !word.Contains('"') && !word.Contains(':') ? $"\"{word}\"" : word));
        bool inside = run.Has("--inside");
        if (inside && text.Length == 0)
            throw new Mistake("WORDS is missing.");
        if (run.Has("--excerpts") && !inside && !text.Contains("content:", StringComparison.OrdinalIgnoreCase))
            throw new Mistake("--excerpts only works with --inside.");
        string? folder = run.Value("--in") is { } typed ? Say.Full(typed) : null;
        if (folder is not null && Working.Look(folder) is not { IsFolder: true })
            throw new IOException($"{folder}: There is no such folder.");
        var today = DateTime.Today;
        DateTime? from = run.Value("--changed") switch { "today" => today, "week" => today.AddDays(-6), "month" => today.AddMonths(-1), "year" => today.AddYears(-1), _ => null };
        var query = new SearchQuery
        {
            Text = inside ? "" : text, Content = inside ? string.Join(' ', run.Words).Trim() : null, InFolder = folder,
            Kind = run.Value("--kind") is { } kind ? Enum.Parse<FileKind>(kind, ignoreCase: true) : null,
            Extensions = run.Values("--extension") is { Count: > 0 } extensions ? [.. extensions.SelectMany(one => one.Split(',')).Select(one => one.Trim().TrimStart('*').TrimStart('.'))] : null,
            MinSize = run.Size("--larger"), MaxSize = run.Size("--smaller"),
            ModifiedFrom = Day(run, "--changed-after") ?? from, ModifiedBefore = Day(run, "--changed-before") ?? (run.Value("--changed") == "older" ? today.AddYears(-1) : null),
        };
        // With nothing typed there is no best match, and the newest are what people look for. As in the window.
        var sort = run.Value("--sort") switch { "name" => SortBy.Name, "folder" => SortBy.Path, "size" => SortBy.Size, "date" => SortBy.Modified, "best" => SortBy.Relevance, _ => text.Length == 0 ? SortBy.Modified : SortBy.Relevance };
        int limit = run.Number("--limit", 1, int.MaxValue) ?? int.MaxValue;
        bool onlyCount = run.Has("--count");
        var request = new EngineRequest(AskFor.Search)
        {
            Query = query, Excerpts = run.Has("--excerpts"),
            Options = new SearchOptions { Sort = sort, Descending = (sort is SortBy.Modified or SortBy.Size) != run.Has("--reverse"), Count = onlyCount ? 0 : limit, Typos = !run.Has("--exact") },
        };
        if (sort == SortBy.Relevance && run.Has("--reverse"))
            throw new Mistake("--reverse needs --sort with name, folder, size, or date.");

        long total = 0;
        string? elsewhere = null;
        await AskAsync(run, request, part =>
        {
            elsewhere ??= part.NotIndexed;
            if (part.Total is { } all)
            {
                total = all;
                if (part.Notice == ResultNotice.ContentNeedsThreeLetters)
                    run.Note("Words inside files need at least 3 letters.");
                else if (part.Notice == ResultNotice.ContentIndexOff)
                    run.Note($"Nothing is read inside files yet. {run.Program.Name} inside-files add FOLDER changes that.");
                else if (part.UsedTypos && all > 0)
                    run.Note("Nothing has exactly this name. These are similar.");
            }

            foreach (var row in part.Rows ?? [])
                Show(run, Row(row));
        }).ConfigureAwait(false);

        if (elsewhere is not null)
        {
            // A stick or a computer in the network that is not in the list: the window looks through it as well.
            if (inside)
                throw new IOException($"{folder}: Files there are not read. {run.Program.Name} inside-files add changes that.");
            var found = await Task.Run(() => Walk(run, folder!, query), run.Stop).ConfigureAwait(false);
            total = found.Count;
            if (!onlyCount)
                foreach (var row in Sorted(found, sort, request.Options.Descending).Take(limit))
                    Show(run, row);
        }

        if (onlyCount)
            run.Result(new CountRow(total), RowJson.Rows.CountRow, count => count.Count.ToString(CultureInfo.InvariantCulture));
        if (total == 0)
            throw new NothingFound();
    }

    private static DateTime? Day(Run run, string name) => run.Value(name) is not { } text ? null
        : DateTime.TryParseExact(text, ["yyyy-MM-dd", "yyyy-MM-dd HH:mm", "yyyy-MM-ddTHH:mm", "yyyy-MM-ddTHH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var day) ? day
        : throw new Mistake($"{name} needs a day such as 2026-12-24, not \"{text}\".");

    private static IEnumerable<FileRow> Sorted(List<FileRow> rows, SortBy sort, bool descending)
    {
        var names = new NaturalOrder(CultureInfo.CurrentCulture);
        IEnumerable<FileRow> sorted = sort switch
        {
            SortBy.Size => rows.OrderBy(row => row.Size ?? 0),
            SortBy.Modified => rows.OrderBy(row => row.Modified),
            SortBy.Path => rows.OrderBy(row => row.Path, names),
            _ => rows.OrderBy(row => row.Name, names),
        };
        return descending ? sorted.Reverse() : sorted;
    }

    /// <summary>Looks through folders one by one, with the same filters. Links are not followed: they can lead in circles.</summary>
    private static List<FileRow> Walk(Run run, string folder, SearchQuery query)
    {
        var typed = QueryParser.Parse(query.Text);
        var letters = CultureInfo.InvariantCulture.CompareInfo;
        var found = new List<FileRow>();
        var waiting = new Queue<string>([folder]);
        while (waiting.TryDequeue(out string? at))
        {
            run.Stop.ThrowIfCancellationRequested();
            run.Progress(0, 0, at);
            string here = at;
            try
            {
                Folder.Read(here, portion =>
                {
                    foreach (var entry in portion)
                    {
                        if (entry.IsFolder && !entry.IsLink && (entry.Flags & Files.EntryFlags.OnlineOnly) == 0)
                            waiting.Enqueue(Path.Join(here, entry.Name));
                        if (Fits(here, entry))
                            found.Add(Row(here, entry));
                    }
                }, run.Stop);
            }
            catch (FolderException ex)
            {
                run.Note($"{here}: {Say.Why(ex).Message}");
            }
        }

        return found;

        bool Fits(string here, Entry entry)
        {
            var kind = entry.IsFolder ? FileKind.Folder : FileKinds.OfName(entry.Name);
            string extension = entry.IsFolder ? "" : Path.GetExtension(entry.Name).TrimStart('.');
            var modified = new DateTime(entry.ModifiedTicksUtc, DateTimeKind.Utc);
            bool Has(string text) => letters.IndexOf(entry.Name, text, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;
            return typed.Terms.All(term => term.Negated != (term.Kind switch
                {
                    TermKind.Wildcard => FileSystemName.MatchesSimpleExpression(term.Text, entry.Name),
                    TermKind.Path => Path.Join(here, entry.Name).Contains(term.Text, StringComparison.OrdinalIgnoreCase),
                    _ => Has(term.Text),
                }))
                && (query.Kind is null || query.Kind == kind) && (typed.Kinds.Count == 0 || typed.Kinds.Contains(kind))
                && (query.Extensions is null || query.Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase)) && (typed.Extensions.Count == 0 || typed.Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
                && !((query.MinSize ?? typed.MinSize ?? query.MaxSize ?? typed.MaxSize) is not null && entry.IsFolder)
                && !(entry.Size < query.MinSize || entry.Size < typed.MinSize || entry.Size > query.MaxSize || entry.Size > typed.MaxSize)
                && !(modified < query.ModifiedFrom?.ToUniversalTime() || modified < typed.ModifiedFromUtc || modified >= query.ModifiedBefore?.ToUniversalTime() || modified >= typed.ModifiedBeforeUtc);
        }
    }

    private static FileRow Row(AnswerRow row)
    {
        bool isFolder = (row.Flags & Engine.EntryFlags.Folder) != 0;
        return new(row.Path, Path.GetFileName(row.Path) is { Length: > 0 } name ? name : row.Path, Path.GetDirectoryName(row.Path) ?? "", Kinds.Name(row.Kind), isFolder, isFolder ? null : row.Size, Say.Moment(row.ModifiedUtc),
            Hidden: (row.Flags & Engine.EntryFlags.Hidden) != 0 ? true : null, Link: (row.Flags & Engine.EntryFlags.Link) != 0 ? true : null, Excerpt: row.Excerpt);
    }

    internal static FileRow Row(string folder, Entry entry, long? size = null) => new(Path.Join(folder, entry.Name), entry.Name, folder, Kinds.Name(entry.IsFolder ? FileKind.Folder : FileKinds.OfName(entry.Name)), entry.IsFolder,
        size ?? (entry.Size < 0 ? null : entry.Size), Say.Moment(new DateTime(entry.ModifiedTicksUtc, DateTimeKind.Utc)), Say.Moment(new DateTime(entry.CreatedTicksUtc, DateTimeKind.Utc)),
        (entry.Flags & Files.EntryFlags.Hidden) != 0 ? true : null, entry.IsLink ? true : null);

    private static void Show(Run run, FileRow row)
    {
        if (run.Has(Print0))
            run.Out.Write(row.Path + "\0");
        else
            run.Result(row, RowJson.Rows.FileRow, one => (run.Has(Details) ? $"{(one.Size is { } size ? Say.Size(size) : ""),9}  {Say.Date(one.Modified?.UtcDateTime),16}  " : "") + one.Path
                + (one.Excerpt is null ? "" : Environment.NewLine + "    " + string.Join(' ', one.Excerpt.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))));
    }

    private async Task ListAsync(Run run)
    {
        var settings = home.ReadSettings().Settings.Explorer;
        var folders = run.Words.Count == 0 ? [Directory.GetCurrentDirectory()] : Working.Existing(run);
        string sort = run.Value("--sort") ?? (settings.Standard.Sort == SortKey.Folder ? "name" : settings.Standard.Sort.ToString().ToLowerInvariant());
        // Newest and largest first is what people look for, and names start at A. As when a column is clicked.
        bool descending = (run.Has("--sort") ? sort is "modified" or "size" or "created" : settings.Standard.Descending) != run.Has("--reverse");
        bool hidden = run.Has("--hidden") || settings.ShowHidden;
        foreach (string folder in folders)
        {
            if (Working.Look(folder) is { IsFolder: false } file)
            {
                Show(run, Row(Path.GetDirectoryName(folder)!, file));
                continue;
            }

            var entries = new List<Entry>();
            try
            {
                await Task.Run(() => Folder.Read(folder, entries.AddRange, run.Stop), run.Stop).ConfigureAwait(false);
            }
            catch (FolderException ex)
            {
                var (error, message) = Say.Why(ex);
                Working.NotDone(run, folder, error, message);
                continue;
            }

            var sizes = new Dictionary<string, long>();
            if (run.Has("--sizes"))
            {
                await AskAsync(run, new EngineRequest(AskFor.Sizes) { Folder = folder }, part =>
                {
                    foreach (var one in part.Sizes ?? [])
                        sizes[one.Name] = one.Size;
                    if (part.NotIndexed is not null)
                        run.Note($"{folder} is not in the list of your files, so nobody knows how much is in its folders.");
                }).ConfigureAwait(false);
            }

            var names = new NaturalOrder(CultureInfo.CurrentCulture);
            var rows = entries.Where(entry => hidden || (entry.Flags & (Files.EntryFlags.Hidden | Files.EntryFlags.System)) == 0)
                .Select(entry => Row(folder, entry, entry.IsFolder && sizes.TryGetValue(entry.Name, out long size) ? size : null)).ToList();
            IEnumerable<FileRow> sorted = sort switch
            {
                "modified" => rows.OrderBy(row => row.Modified).ThenBy(row => row.Name, names),
                "created" => rows.OrderBy(row => row.Created).ThenBy(row => row.Name, names),
                "size" => rows.OrderBy(row => row.Size ?? -1).ThenBy(row => row.Name, names),
                "kind" => rows.OrderBy(row => row.Kind, StringComparer.Ordinal).ThenBy(row => Path.GetExtension(row.Name), StringComparer.OrdinalIgnoreCase).ThenBy(row => row.Name, names),
                _ => rows.OrderBy(row => row.Name, names),
            };
            if (descending)
                sorted = sorted.Reverse();
            foreach (var row in settings.FoldersFirst && !(sort == "size" && sizes.Count > 0) ? sorted.OrderBy(row => !row.IsFolder) : sorted)
                Show(run, row);
        }
    }

    private async Task RecentAsync(Run run)
    {
        if (run.Has("--forget"))
        {
            run.Confirm("Forget what you opened? The order of the results starts over.");
            await AskAsync(run, new EngineRequest(AskFor.ForgetOpened), _ => { }).ConfigureAwait(false);
            return;
        }

        int count = 0;
        await AskAsync(run, new EngineRequest(AskFor.Opened) { Count = run.Number("--limit", 1, 1000) ?? 100 }, part =>
        {
            foreach (var row in part.Rows ?? [])
            {
                count++;
                Show(run, Row(row));
            }
        }).ConfigureAwait(false);
        if (count == 0)
            throw new NothingFound("Nothing was opened from OddExplorer yet.");
    }

    private static Exception NotIndexed(Run run, string folder) => new IOException($"{folder}: It is not in the list of your files. {run.Program.Name} folders add changes that.");

    private static string FolderOf(Run run, string otherwise)
    {
        string folder = run.Words.Count == 0 ? otherwise : Say.Full(run.Words[0]);
        return Working.Look(folder) is { IsFolder: true } ? folder : throw new IOException($"{folder}: There is no such folder.");
    }

    private static void Show(Run run, FolderSize one) => run.Result(new SizeRow(one.Path, one.Name, one.IsFolder, one.Size, one.Files), RowJson.Rows.SizeRow, row => $"{Say.Size(row.Size),9}  {row.Path}");

    private async Task SizesAsync(Run run)
    {
        string folder = FolderOf(run, Directory.GetCurrentDirectory());
        int limit = run.Number("--limit", 1, int.MaxValue) ?? int.MaxValue;
        await AskAsync(run, new EngineRequest(AskFor.Sizes) { Folder = folder }, part =>
        {
            if (part.NotIndexed is { } missing)
                throw NotIndexed(run, missing);
            foreach (var one in (part.Sizes ?? []).Take(limit))
                Show(run, one);
            if (part.Sizes is { } all)
                run.Note($"{Say.Size(all.Sum(one => one.Size))} in {Say.Count(all.Sum(one => (long)one.Files), "file", "files")}.");
        }).ConfigureAwait(false);
    }

    private async Task LargestAsync(Run run)
    {
        string? folder = run.Words.Count == 0 ? null : FolderOf(run, "");
        bool folders = run.Has("--folders");
        await AskAsync(run, new EngineRequest(folders ? AskFor.LargestFolders : AskFor.LargestFiles) { Folder = folder, Count = run.Number("--limit", 1, 1_000_000) ?? 50 }, part =>
        {
            if (part.NotIndexed is { } missing)
                throw NotIndexed(run, missing);
            foreach (var one in part.Sizes ?? [])
                Show(run, one);
            foreach (var row in part.Rows ?? [])
                Show(run, new FolderSize(Path.GetFileName(row.Path), row.Path, row.Size, 1, false));
            if ((part.Sizes?.Count ?? part.Rows?.Count) == 0)
                throw new NothingFound();
        }).ConfigureAwait(false);
    }

    private async Task DuplicatesAsync(Run run)
    {
        var folders = Working.Existing(run);
        if (folders.Count == 0 && run.Words.Count > 0)
            return;
        if (run.Has("--keep") && !run.Has("--delete"))
            throw new Mistake("--keep only works with --delete.");
        var groups = new List<DuplicateGroup>();
        await AskAsync(run, new EngineRequest(AskFor.Duplicates) { Folders = folders, MinSize = run.Size("--larger") ?? 1024 }, part =>
        {
            if (part.NotIndexed is { } missing)
                throw NotIndexed(run, missing);
            if (part.Progress is { } now)
                run.Progress(now.Done, now.Total, now.Stage == "sizes" ? "Looking for files of the same size" : "Comparing");
            groups.AddRange(part.Groups ?? []);
        }).ConfigureAwait(false);
        if (groups.Count == 0)
            throw new NothingFound("No file is there more than once.");
        groups = [.. groups.OrderByDescending(group => group.WastedBytes)];
        if (!run.Has("--delete"))
        {
            foreach (var group in groups)
                run.Result(new DuplicateRow(group.Size, group.WastedBytes, group.Paths), RowJson.Rows.DuplicateRow, row => $"{row.Files.Count} copies, {Say.Size(row.Size)} each" + string.Concat(row.Files.Select(file => Environment.NewLine + "  " + file)));
            run.Note($"The extra copies take {Say.Size(groups.Sum(group => group.WastedBytes))}.");
            return;
        }

        var going = new List<(string Path, string Stays, long Size)>();
        foreach (var group in groups)
        {
            // Time went by since they were compared, and in a saved list even more.
            var there = group.Paths.Where(path => new FileInfo(path) is { Exists: true } file && file.Length == group.Size).ToList();
            if (there.Count < 2)
                continue;
            string stays = run.Value("--keep") switch
            {
                "newest" => there.MaxBy(File.GetLastWriteTimeUtc)!,
                "oldest" => there.MinBy(File.GetLastWriteTimeUtc)!,
                "shortest" => there.MinBy(path => path.Length)!,
                _ => there[0],
            };
            going.AddRange(there.Where(path => path != stays).Select(path => (path, stays, group.Size)));
        }

        if (run.Has("--dry-run"))
        {
            foreach (var (path, _, _) in going)
                Working.Done(run, path, null);
            run.Note($"They would go to the {Say.Trash}. Nothing was changed.");
            return;
        }

        if (going.Count == 0)
            throw new NothingFound("No file is there more than once.");
        FileCommands.Ask(run, [.. going.Select(one => one.Path)], $"Move {Say.Count(going.Count, "extra copy", "extra copies")} to the {Say.Trash}? One of each stays.");
        var safe = going.Where(one =>
        {
            if (new FileInfo(one.Stays) is { Exists: true } stays && stays.Length == one.Size && new FileInfo(one.Path) is { Exists: true } goes && goes.Length == one.Size && Same(one.Stays, one.Path, run.Stop))
                return true;
            Working.NotDone(run, one.Path, "changed", "It was kept, because its other copy has changed since.");
            return false;
        }).Select(one => one.Path).ToList();
        if (safe.Count > 0)
            await files.DeleteAsync(run, safe, forever: false).ConfigureAwait(false);
    }

    /// <summary>Every byte. False also for one that can't be read.</summary>
    internal static bool Same(string one, string other, CancellationToken stop)
    {
        try
        {
            using var a = new FileStream(one, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
            using var b = new FileStream(other, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
            if (a.Length != b.Length)
                return false;
            byte[] left = new byte[256 * 1024], right = new byte[256 * 1024];
            while (true)
            {
                stop.ThrowIfCancellationRequested();
                int read = a.ReadAtLeast(left, left.Length, throwOnEndOfStream: false);
                if (b.ReadAtLeast(right, right.Length, throwOnEndOfStream: false) != read || !left.AsSpan(0, read).SequenceEqual(right.AsSpan(0, read)))
                    return false;
                if (read < left.Length)
                    return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private Task CompareAsync(Run run) => Task.Run(() =>
    {
        string one = Say.Full(run.Words[0]), other = Say.Full(run.Words[1]);
        foreach (string path in (string[])[one, other])
            if (Working.Look(path) is null)
                throw new IOException($"{path}: There is no such file.");
        long same = 0, wrong = 0;
        Check(one, other);
        run.Note(wrong == 0 ? $"Everything is the same: {Say.Count(same, "file", "files")}." : $"{Say.Count(wrong, "file is", "files are")} not the same.");
        if (wrong > 0)
            throw new NothingFound("They are not the same.");

        void Check(string file, string copy)
        {
            run.Stop.ThrowIfCancellationRequested();
            var (left, right) = (Working.Look(file), Working.Look(copy));
            if (left is null || right is null)
                Tell(left is null ? "extra" : "missing");
            else if (left.Value.IsLink || right.Value.IsLink)
                Tell(left.Value.IsLink && right.Value.IsLink && new FileInfo(file).LinkTarget == new FileInfo(copy).LinkTarget ? "same" : "different");
            else if (left.Value.IsFolder != right.Value.IsFolder)
                Tell("different");
            else if (!left.Value.IsFolder)
            {
                run.Progress(0, 0, file);
                Tell(left.Value.Size == right.Value.Size && Same(file, copy, run.Stop) ? "same" : "different");
            }
            else
            {
                var names = new SortedSet<string>(StringComparer.Ordinal);
                foreach (string folder in (string[])[file, copy])
                {
                    try
                    {
                        Folder.Read(folder, portion => names.UnionWith(portion.Select(entry => entry.Name)), run.Stop);
                    }
                    catch (FolderException ex)
                    {
                        var (error, message) = Say.Why(ex);
                        Working.NotDone(run, folder, error, message);
                        wrong++;
                        return;
                    }
                }

                foreach (string name in names)
                    Check(Path.Join(file, name), Path.Join(copy, name));
            }

            void Tell(string state)
            {
                if (state == "same")
                    same++;
                else
                    wrong++;
                if (state != "same" || run.Has("--all"))
                    run.Result(new CompareRow(file, copy, state), RowJson.Rows.CompareRow, row => $"{row.State,-9}  {(row.State == "extra" ? row.Copy : row.File)}");
            }
        }
    }, run.Stop);

    private Task FactsAsync(Run run) => Task.Run(() =>
    {
        bool first = true;
        foreach (string file in Working.Existing(run))
        {
            run.Stop.ThrowIfCancellationRequested();
            var row = Row(Path.GetDirectoryName(file) ?? file, Working.Look(file)!.Value);
            var facts = row.IsFolder ? new Dictionary<string, string>() : Shell.FileFacts.Read(file, run.Stop).ToDictionary(fact => fact.Name, fact => fact.Value);
            if (Files.Shortcuts.TargetOf(file) is { } target)
                facts["Leads to"] = target;
            if (CloudCommands.Look(home, file, row.IsFolder) is { } cloud)
                facts["Cloud"] = CloudCommands.Say(cloud.State);
            string before = first ? "" : Environment.NewLine;
            first = false;
            run.Result(new FactsRow(file, row.Kind, row.IsFolder, row.Size, row.Modified, row.Created, facts), RowJson.Rows.FactsRow, one => before + string.Join(Environment.NewLine,
                new (string Name, string Value)[] { ("File", one.File), ("Kind", one.Kind), ("Bytes", one.Size?.ToString(CultureInfo.InvariantCulture) ?? ""), ("Modified", Say.Date(one.Modified?.UtcDateTime)), ("Created", Say.Date(one.Created?.UtcDateTime)) }
                    .Concat(one.Facts.Select(fact => (fact.Key, fact.Value))).Where(fact => fact.Item2.Length > 0).Select(fact => $"{fact.Item1,-9} {fact.Item2}")));
        }
    }, run.Stop);

    private Task TextAsync(Run run) => Task.Run(() =>
    {
        foreach (string file in Working.Existing(run))
        {
            run.Stop.ThrowIfCancellationRequested();
            if (Working.Look(file) is { IsFolder: true })
                Working.NotDone(run, file, "not-a-file", "It is a folder.");
            else if (FileText.Read(file, 50_000_000, run.Stop) is { } text)
                run.Result(new TextRow(file, text), RowJson.Rows.TextRow, one => one.Text.TrimEnd());
            else
                Working.NotDone(run, file, "not-read", "There are no words in it, or it can't be read.");
        }
    }, run.Stop);

    private Task PlacesAsync(Run run) => Task.Run(() =>
    {
        string? only = run.Value("--kind");
        var all = new List<PlaceRow>();
        if (only is null or "favorite")
            all.AddRange(SettingCommands.Favorites(home.ReadSettings().Settings).Select(folder => new PlaceRow(Path.GetFileName(folder) is { Length: > 0 } name ? name : folder, folder, "favorite")));
        if (only is null or "drive")
            all.AddRange(Files.Places.Drives().Select(drive => new PlaceRow(drive.Name.Length > 0 ? drive.Name : drive.Path, drive.Path, "drive", drive.Total < 0 ? null : drive.Total, drive.Free < 0 ? null : drive.Free, drive.Format is { Length: > 0 } format ? format : null, drive.CanEject)));
        if (only is null or "phone")
            all.AddRange((home.Phones ?? Shell.Phones.Current).Connected().Select(phone => new PlaceRow(PhoneCommands.NameOf(phone), phone.Folder, phone.Kind == Shell.PhoneKind.Camera ? "camera" : "phone")));
        if (only is null or "cloud")
            all.AddRange(Files.Places.Cloud().Select(place => new PlaceRow(place.Name, place.Path, "cloud")));
        if (only is null or "network")
            all.AddRange(Files.Places.Network().Where(place => Shell.Phones.AtFolder(place.Path) is null).Select(place => new PlaceRow(place.Name, place.Path, "network")));
        if (only is null or "trash")
            all.Add(new PlaceRow(Say.Trash, Files.Places.Standard().FirstOrDefault(place => place.Kind == PlaceKind.Trash)?.Path is { Length: > 0 } trash ? trash : null, "trash"));
        foreach (var place in all)
            run.Result(place, RowJson.Rows.PlaceRow, one => $"{one.Kind,-8}  {one.Path ?? one.Name}" + (one.Free is { } free ? $"  {Say.Size(free)} free of {Say.Size(one.Size ?? 0)}" : ""));
        if (all.Count == 0)
            throw new NothingFound();
    }, run.Stop);

    private static Task EjectAsync(Run run) => Task.Run(() =>
    {
        string typed = run.Words[0], path = Path.TrimEndingDirectorySeparator(typed).TrimEnd('\\', '/');
        var drive = Files.Places.Drives().FirstOrDefault(one => one.Path.TrimEnd('\\', '/').Equals(path, StringComparison.OrdinalIgnoreCase) || one.Name.Equals(typed, StringComparison.OrdinalIgnoreCase));
        // Network drives have no plug: they are only disconnected.
        if (drive is null or { Kind: DriveKind.Network } && Files.Places.Network().FirstOrDefault(one => one.Path.TrimEnd('\\', '/').Equals(path, StringComparison.OrdinalIgnoreCase) || one.Name.Equals(typed, StringComparison.OrdinalIgnoreCase)) is { } place)
        {
            if (Files.Places.Disconnect(place, out string? why))
                Working.Done(run, place.Path, null);
            else
                Working.NotDone(run, place.Path, why is null ? "in-use" : "other", why ?? "Files on it are still open.");
            return;
        }

        if (drive is null)
            Working.NotDone(run, typed, "not-found", "There is no such drive.");
        else if (!drive.CanEject)
            Working.NotDone(run, drive.Path, "other", "This drive can't be taken out.");
        else if (Files.Places.Eject(drive, out string? problem))
            Working.Done(run, drive.Path, null);
        else
            Working.NotDone(run, drive.Path, "in-use", problem is { Length: > 0 } ? problem : "Something on it is still in use.");
    }, run.Stop);
}
