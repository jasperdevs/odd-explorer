using Odd.Commands;
using OddExplorer.Files;

namespace OddExplorer.Commands;

/// <summary>Everything that changes files. It goes through the same queue and the same diary as in the window, so each can be undone in either.</summary>
internal sealed class FileCommands(Home home)
{
    private static readonly Option ToFolder = new("-o, --output FOLDER", "the folder that they go into. It can be a new one"),
        Check = new("--check on|off", "read copies on another drive back and compare them. Settings says what is usual"),
        Forever = new("--forever", $"delete for good, not to the {Say.Trash}. This can't be undone");

    internal static readonly Option IfExists = new("--if-exists replace|newer|keep-both|skip", "what to do when the name is taken, instead of asking");

    public Command Copy => new("copy FILE...", "Copies files and folders into a folder.", run => BringAsync(run, moves: false))
    {
        Options = [ToFolder, IfExists, Check, Option.Yes, Option.DryRun, Option.FilesFrom, Option.Json, Option.Quiet],
        Examples = ["copy report.pdf -o Backup", "copy *.jpg -o Pictures --if-exists skip", "oddexplorer search ext:pdf --print0 | oddexplorer copy --files-from - -o PDF"],
    };

    public Command Move => new("move FILE...", "Moves files and folders into a folder.", run => BringAsync(run, moves: true))
    {
        Options = [ToFolder, IfExists, Option.Yes, Option.DryRun, Option.FilesFrom, Option.Json, Option.Quiet],
        Examples = ["move report.pdf -o Archive", "move *.pdf -o Archive --if-exists keep-both"],
    };

    public Command Duplicate => new("duplicate FILE...", "Makes a copy beside each file, with a number behind the name.", DuplicateAsync)
    {
        Options = [Option.DryRun, Option.Yes, Option.FilesFrom, Option.Json, Option.Quiet],
        Examples = ["duplicate budget.xlsx"],
    };

    public Command Rename => new("rename FILE NAME", "Gives one file or folder another name.", RenameAsync)
    {
        Options = [Option.DryRun, Option.Json, Option.Quiet],
        Examples = ["rename draft.txt final.txt"],
    };

    public Command RenameMany => new("rename-many FILE...", "Renames many files by a rule. With a name that doesn't work, none is renamed.", RenameManyAsync)
    {
        Options =
        [
            new("--find TEXT", "what to look for in the names"), new("--replace TEXT", "what comes in its place. Without it, the text goes"), new("--regex", "what to look for is a regular expression, and $1 works in --replace"), new("--match-case", "tell capitals from small letters"),
            new("--front TEXT", "text in front"), new("--end TEXT", "text at the end, before the extension"), new("--capitals lower|upper|words|sentence", "lower case, CAPITALS, Each Word, or only the first letter"),
            new("--number", "number them, in the order in which they are given"), new("--start NUMBER", "the first number"), new("--step NUMBER", "how much is between two numbers"), new("--digits NUMBER", "how many digits, so that 3 is 001"), new("--number-front", "the number stands in front"),
            new("--drop-name", "leave the old name out"), new("--date", "put the date of the file in front, as 2026-12-24"), new("--date-format FORMAT", "write the date in another way, such as yyyyMMdd"), new("--date-end", "the date stands at the end"),
            new("--cut NUMBER", "take away this many letters from the front"), new("--cut-from NUMBER", "take them away from this letter on. 1 is the first"), new("--cut-end", "count from the end"),
            new("--extension EXT", "another extension, or lower, or upper"), Option.DryRun, Option.FilesFrom, Option.Json, Option.Quiet,
        ],
        Examples = ["rename-many *.jpg --front Beach --number --drop-name --dry-run", "rename-many *.txt --find draft --replace final", @"rename-many *.mp3 --regex --find '^(\d+) - ' --replace '$1 '"],
    };

    public Command NewFolder => new("new-folder PATH...", "Makes new folders.", run => NewAsync(run, isFolder: true))
    {
        Options = [Option.DryRun, Option.Json, Option.Quiet],
        Examples = ["new-folder Holiday", "new-folder 2026/January 2026/February"],
    };

    public Command NewFile => new("new-file PATH...", "Makes new files, empty or with what comes through a pipe.", run => NewAsync(run, isFolder: false))
    {
        Options = [new("--from FILE", "what is in it. - reads a pipe"), new("--template", "begin with what the apps of this computer have for this kind of file"), Option.DryRun, Option.Json, Option.Quiet],
        Examples = ["new-file notes.txt", "echo Milk | oddexplorer new-file list.txt --from -", "new-file Letter.docx --template"],
    };

    public Command Link => new("link FILE...", "Makes a link to each file in a folder. On Windows it is a shortcut.", LinkAsync)
    {
        Options = [ToFolder, Option.DryRun, Option.FilesFrom, Option.Json, Option.Quiet],
        Examples = ["link report.pdf -o Desktop"],
    };

    public Command Delete => new("delete FILE...", $"Deletes files and folders. They go to the {Say.Trash}.", DeleteAsync)
    {
        Options = [Forever, Option.Yes, Option.DryRun, Option.FilesFrom, Option.Json, Option.Quiet],
        Examples = ["delete old.txt", "delete *.tmp --dry-run", "delete Cache --forever --yes"],
    };

    public Command Trash => new("trash [TEXT...]", $"Lists what is in the {Say.Trash}, or what has this text in its name.", TrashAsync)
    {
        Options = [new("--limit NUMBER", "at most this many, the latest first"), Option.Json, Option.Quiet],
        Examples = ["trash", "trash report"],
    };

    public Command PutBack => new("put-back FILE...", $"Puts files from the {Say.Trash} back where they were. Takes the old path, or only the name.", PutBackAsync)
    {
        Options = [new("--all", "all that fit, not only the one that was deleted last"), Option.Yes, Option.DryRun, Option.FilesFrom, Option.Json, Option.Quiet],
        Examples = ["put-back report.pdf", "put-back *.jpg --all"],
    };

    public Command EmptyTrash => new("empty-trash [FILE...]", $"Empties the {Say.Trash}, or deletes only these in it. This can't be undone.", EmptyAsync)
    {
        Options = [Option.Yes, Option.DryRun, Option.Json, Option.Quiet],
        Examples = ["empty-trash", "empty-trash old.txt --yes"],
    };

    public Command Undo => new("undo", "Takes back what was done last, here or in the window.", run => BackAsync(run, redo: false))
    {
        Options = [new("--times NUMBER", "more than one step"), Option.Yes, Option.DryRun, Option.Json, Option.Quiet],
        Examples = ["undo", "undo --dry-run"],
    };

    public Command Redo => new("redo", "Does again what was undone last.", run => BackAsync(run, redo: true))
    {
        Options = [new("--times NUMBER", "more than one step"), Option.Yes, Option.DryRun, Option.Json, Option.Quiet],
        Examples = ["redo"],
    };

    public Command Unfinished => new("unfinished [DO] [NUMBER]", "Lists what was cut off when the computer stopped. go-on does the rest, undo takes it back, leave keeps it as it is.", UnfinishedAsync)
    {
        Options = [Option.Yes, Option.Json, Option.Quiet],
        Examples = ["unfinished", "unfinished go-on 1", "unfinished leave"],
    };

    /// <summary>What was typed for names that are taken.</summary>
    internal static Choice? Chosen(Run run) => run.Value("--if-exists") switch { "replace" => Choice.Replace, "newer" => Choice.ReplaceOlder, "keep-both" => Choice.KeepBoth, "skip" => Choice.Skip, _ => null };

    private async Task BringAsync(Run run, bool moves)
    {
        string folder = Working.Target(run, run.Value("--output") ?? throw new Mistake("Where to? Add -o and a folder."));
        var files = Working.Existing(run);
        if (files.Count == 0)
            return;
        bool isNew = Working.IsNew(folder, files);
        var choice = Chosen(run);
        // Skipping and keeping both put nothing away, so there is nothing to look for before.
        var meetings = run.Has("--dry-run") || choice is null or Choice.Replace or Choice.ReplaceOlder
            ? await Task.Run(() => Meetings.Look(files, folder, choice ?? Choice.Replace, moves, run.Stop), run.Stop).ConfigureAwait(false) : [];
        if (run.Has("--dry-run"))
        {
            foreach (var one in meetings)
                Show(run, one, moves);
            run.Note("Nothing was changed.");
            return;
        }

        var taken = meetings.Where(one => one.What is Meets.Replaces or Meets.Joins).ToList();
        if (choice is null && taken.Count > 0)
        {
            foreach (var one in taken.Take(20))
                run.Note(one.What == Meets.Joins ? $"{one.To} is a folder that is there already." : $"{one.To} is there already.");
            if (taken.Count > 20)
                run.Note($"And {Say.Number(taken.Count - 20)} more.");
            int replaced = taken.Count(one => one.What == Meets.Replaces);
            run.Confirm(replaced == 0 ? "Put the folders together?" : $"Replace {Say.Count(replaced, "file", "files")} in {folder}?");
            choice = Choice.Replace;
        }

        await using var jobs = home.Jobs();
        if (isNew)
            await Working.MakeTargetAsync(run, jobs, folder).ConfigureAwait(false);
        bool verify = moves || (run.Value("--check") is { } check ? check == "on" : home.ReadSettings().Settings.Explorer.CheckCopies);
        // The job would replace a link to a folder without a question when it has the answer already.
        var options = new JobOptions(meetings.Any(one => one.What == Meets.Differs) ? null : choice, verify);
        // Into the folder where it is already: moving does nothing, and copying makes another one beside it, as in the window.
        var same = files.Where(file => Meetings.IsIn(file, folder)).ToList();
        var others = files.Except(same).ToList();
        if (same.Count > 0 && !moves)
        {
            var job = jobs.Duplicate(same);
            await Working.FollowAsync(run, job).ConfigureAwait(false);
            Working.ShowResults(run, same, job.Results);
        }
        else
        {
            foreach (string file in same)
                run.Note($"{file} is there already.");
        }

        if (others.Count > 0 && !run.Stop.IsCancellationRequested)
        {
            var job = moves ? jobs.Move(others, folder, options) : jobs.Copy(others, folder, options);
            await Working.FollowAsync(run, job, ifExists: choice).ConfigureAwait(false);
            Working.ShowResults(run, others, job.Results);
        }
    }

    /// <summary>For --dry-run: what would come out of it, and what the choice would do with what is there.</summary>
    private static void Show(Run run, Meeting one, bool moves)
    {
        if (one.IsNamed && one.Output is { } output)
            Working.Done(run, one.From, output);
        switch (one.What)
        {
            case Meets.Replaces:
                run.Note($"{one.To} would be replaced.");
                break;
            case Meets.Joins:
                run.Note($"{one.To} is there already. Both would be put together.");
                break;
            case Meets.Leaves:
                run.Note(one.From == one.To && moves ? $"{one.To} is there already." : $"{one.To} would stay, and {one.From} would be left out.");
                break;
            case Meets.Both:
                run.Note($"{one.To} is there already. Both would be kept.");
                break;
            case Meets.BothNew:
                run.Note($"{one.From} has the name of another one that comes. Both would be kept.");
                break;
            case Meets.Differs:
                Working.NotDone(run, one.From, "kind-differs", Say.KindDiffers);
                break;
        }
    }

    private async Task DuplicateAsync(Run run)
    {
        var files = Working.Existing(run);
        if (files.Count == 0)
            return;
        if (run.Has("--dry-run"))
        {
            foreach (string file in files)
                Working.Done(run, file, Path.Join(Path.GetDirectoryName(file), Names.Free(Path.GetDirectoryName(file)!, Path.GetFileName(file), Working.Look(file)?.IsFolder == true)));
            run.Note("Nothing was changed.");
            return;
        }

        await using var jobs = home.Jobs();
        var job = jobs.Duplicate(files);
        await Working.FollowAsync(run, job).ConfigureAwait(false);
        Working.ShowResults(run, files, job.Results);
    }

    private async Task RenameAsync(Run run)
    {
        string file = Working.Whole(run, run.Words[0]), name = run.Words[1];
        if (file.Length == 0 || Working.Look(file) is not { } entry)
        {
            Working.NotDone(run, file, "not-found", "There is no such file.");
            return;
        }

        string folder = Path.GetDirectoryName(file) ?? throw new Mistake("A drive can't be renamed here.");
        if (Names.Check(folder, name, itself: file) is { } problem)
        {
            var (error, message) = Say.Why(problem, folder);
            Working.NotDone(run, problem == NameProblem.Exists ? Path.Join(folder, name) : file, error, message);
            return;
        }

        await RenameAsync(run, [(file, name)]).ConfigureAwait(false);
    }

    private async Task RenameAsync(Run run, List<(string Path, string Name)> names)
    {
        if (run.Has("--dry-run"))
        {
            foreach (var (path, name) in names)
                run.Result(new DoneRow(path, Path.Join(Path.GetDirectoryName(path), name)), RowJson.Rows.DoneRow, one => $"{Path.GetFileName(one.File)}  ->  {Path.GetFileName(one.Output)}");
            run.Note("Nothing was changed.");
            return;
        }

        await using var jobs = home.Jobs();
        var job = jobs.RenameMany(names);
        await Working.FollowAsync(run, job).ConfigureAwait(false);
        var arrived = job.Results.ToHashSet();
        foreach (var (path, name) in names)
            if (Path.Join(Path.GetDirectoryName(path), name) is var now && arrived.Contains(now))
                Working.Done(run, path, now);
    }

    private async Task RenameManyAsync(Run run)
    {
        string? extension = run.Value("--extension");
        var rules = new RenameRules
        {
            Find = run.Value("--find") ?? "", Replace = run.Value("--replace") ?? "", UseRegex = run.Has("--regex"), MatchCapitals = run.Has("--match-case"),
            Before = run.Value("--front") ?? "", After = run.Value("--end") ?? "",
            Capitals = run.Value("--capitals") switch { "lower" => Capitals.Lower, "upper" => Capitals.Upper, "words" => Capitals.Title, "sentence" => Capitals.Sentence, _ => Capitals.AsIs },
            Number = run.Has("--number"), NumberStart = run.Number("--start", int.MinValue, int.MaxValue) ?? 1, NumberStep = run.Number("--step", -1_000_000, 1_000_000) ?? 1, NumberDigits = run.Number("--digits", 1, 9) ?? 1,
            NumberPlace = run.Has("--number-front") ? NamePart.Before : NamePart.After, DropOldName = run.Has("--drop-name"),
            DateFormat = run.Value("--date-format") ?? (run.Has("--date") ? "yyyy-MM-dd" : ""), DatePlace = run.Has("--date-end") ? NamePart.After : NamePart.Before,
            RemoveCount = run.Number("--cut", 1, 1000) ?? 0, RemoveFrom = (run.Number("--cut-from", 1, 1000) ?? 1) - 1, RemoveFromEnd = run.Has("--cut-end"),
            Extension = extension switch { null => ExtensionRule.Keep, "lower" => ExtensionRule.Lower, "upper" => ExtensionRule.Upper, _ => ExtensionRule.Change }, NewExtension = extension ?? "",
        };
        foreach (string needs in (string[])["--start", "--step", "--digits", "--number-front"])
            if (run.Has(needs) && !run.Has("--number"))
                throw new Mistake($"{needs} only works with --number.");
        if (run.Has("--replace") && !run.Has("--find"))
            throw new Mistake("--replace only works with --find.");
        if (rules.Mistake is { } mistake)
            throw new Mistake(mistake.TrimEnd('.') + ".");

        var files = Working.Existing(run).Select(path => (Path: path, Entry: Working.Look(path))).Where(one => one.Entry is not null).Select(one => (one.Path, one.Entry!.Value)).ToList();
        if (files.Count == 0)
            return;
        var preview = rules.Preview(files);
        var changed = preview.Where(one => one.IsChanged).ToList();
        if (changed.Count == 0)
        {
            run.Note("No name changes.");
            return;
        }

        var wrong = changed.Where(one => !one.Works).ToList();
        foreach (var one in wrong)
        {
            var (error, message) = one.IsDuplicate ? ("name-taken", "Two would have this name.") : Say.Why(one.Problem!.Value, Path.GetDirectoryName(one.Path)!);
            Working.NotDone(run, one.Path, error, $"\"{one.NewName}\" doesn't work. {message}");
        }

        if (wrong.Count > 0)
        {
            run.Note("Nothing was renamed.");
            return;
        }

        await RenameAsync(run, [.. changed.Select(one => (one.Path, one.NewName))]).ConfigureAwait(false);
    }

    private async Task NewAsync(Run run, bool isFolder)
    {
        ReadOnlyMemory<byte> content = default;
        if (!isFolder && run.Has("--template") && run.Has("--from"))
            throw new Mistake("--from and --template both say what is in it. Take one of them.");
        if (!isFolder && run.Value("--from") is { } from)
        {
            var memory = new MemoryStream();
            await using (var source = run.OpenRead(from))
                await source.CopyToAsync(memory, run.Stop).ConfigureAwait(false);
            content = memory.ToArray();
        }

        var kinds = !isFolder && run.Has("--template") ? Shell.NewFiles.Kinds() : null;
        await using var jobs = home.Jobs();
        foreach (string typed in run.Words)
        {
            string path = Working.Whole(run, typed);
            if (path.Length == 0)
                continue;
            string? folder = Path.GetDirectoryName(path);
            string name = Path.GetFileName(path);
            if (folder is null || Working.Look(folder) is not { IsFolder: true })
            {
                Working.NotDone(run, path, "not-found", $"There is no folder {folder}.");
                continue;
            }

            if (Names.Check(folder, name) is { } problem)
            {
                var (error, message) = Say.Why(problem, folder);
                Working.NotDone(run, path, error, message);
                continue;
            }

            if (kinds is not null)
            {
                if (kinds.FirstOrDefault(kind => kind.Extension.Equals(Path.GetExtension(name), StringComparison.OrdinalIgnoreCase))?.Content() is not { } template)
                {
                    Working.NotDone(run, path, "not-found", $"No app has a beginning for {(Path.GetExtension(name) is { Length: > 0 } extension ? extension + " files" : "files without an extension")}.");
                    continue;
                }

                content = template;
            }

            if (run.Has("--dry-run"))
            {
                Working.Done(run, null, path);
                continue;
            }

            var job = isFolder ? jobs.NewFolder(folder, name) : jobs.NewFile(folder, name, content);
            await Working.FollowAsync(run, job).ConfigureAwait(false);
            foreach (string result in job.Results)
                Working.Done(run, null, result);
            run.Stop.ThrowIfCancellationRequested();
        }

        if (run.Has("--dry-run"))
            run.Note("Nothing was changed.");
    }

    private async Task LinkAsync(Run run)
    {
        string folder = Working.Target(run, run.Value("--output") ?? throw new Mistake("Where to? Add -o and a folder."));
        var files = Working.Existing(run);
        if (files.Count == 0)
            return;
        bool isNew = Working.IsNew(folder, files);
        if (run.Has("--dry-run"))
        {
            foreach (string file in files)
                Working.Done(run, file, Path.Join(folder, Path.GetFileName(file)) + (OperatingSystem.IsWindows() ? ".lnk" : ""));
            run.Note("Nothing was changed.");
            return;
        }

        await using var jobs = home.Jobs();
        if (isNew)
            await Working.MakeTargetAsync(run, jobs, folder).ConfigureAwait(false);
        var job = jobs.Link(files, folder);
        await Working.FollowAsync(run, job).ConfigureAwait(false);
        Working.ShowResults(run, files, job.Results);
    }

    private async Task DeleteAsync(Run run)
    {
        var files = Working.Existing(run);
        if (files.Count == 0)
            return;
        if (files.FirstOrDefault(file => Path.GetDirectoryName(file) is null) is { } drive)
            throw new Mistake($"{drive} is a whole drive.");
        bool forever = run.Has("--forever");
        if (run.Has("--dry-run"))
        {
            foreach (string file in files)
                Working.Done(run, file, null);
            run.Note(forever ? "They would be deleted for good. Nothing was changed." : $"They would go to the {Say.Trash}. Nothing was changed.");
            return;
        }

        if (forever || home.ReadSettings().Settings.Explorer.AskBeforeDelete)
            Ask(run, files, forever ? $"Delete {Say.Count(files.Count, "file or folder", "files and folders")} forever?" : $"Delete {Say.Count(files.Count, "file or folder", "files and folders")}?");
        await DeleteAsync(run, files, forever).ConfigureAwait(false);
    }

    /// <summary>Shows first what it is about.</summary>
    internal static void Ask(Run run, IReadOnlyList<string> files, string question)
    {
        foreach (string file in files.Take(20))
            run.Note("  " + file);
        if (files.Count > 20)
            run.Note($"  and {Say.Number(files.Count - 20)} more");
        run.Confirm(question);
    }

    internal async Task DeleteAsync(Run run, IReadOnlyList<string> files, bool forever)
    {
        await using var jobs = home.Jobs();
        var job = jobs.Delete(files, forever);
        await Working.FollowAsync(run, job, forever).ConfigureAwait(false);
        foreach (string file in files)
            if (Working.Look(file) is null)
                Working.Done(run, file, null);
    }

    private Task TrashAsync(Run run) => WithTrashAsync(run, (_, items) =>
    {
        var found = items.Where(item => run.Words.All(word => (item.From is null ? item.Entry.Name : Path.GetFileName(item.From)).Contains(word, StringComparison.CurrentCultureIgnoreCase)))
            .OrderByDescending(item => item.DeletedUtc).Take(run.Number("--limit", 1, int.MaxValue) ?? int.MaxValue).ToList();
        foreach (var item in found)
            run.Result(Row(item), RowJson.Rows.TrashRow, one => one.File ?? one.Trashed);
        if (found.Count == 0)
            throw new NothingFound(items.Count == 0 ? $"The {Say.Trash} is empty." : "Nothing found.");

        return Task.CompletedTask;
    });

    private static TrashRow Row(TrashedItem item) => new(item.From, item.From is null ? item.Entry.Name : Path.GetFileName(item.From), item.Path, item.Entry.IsFolder, item.Entry.Size < 0 ? null : item.Entry.Size, Say.Moment(item.DeletedUtc));

    private async Task WithTrashAsync(Run run, Func<FileJobs, IReadOnlyList<TrashedItem>, Task> work)
    {
        await using var jobs = home.Jobs();
        await jobs.Ready.WaitAsync(run.Stop).ConfigureAwait(false);
        var items = await Task.Run(jobs.InTrash).WaitAsync(run.Stop).ConfigureAwait(false);
        await work(jobs, items).ConfigureAwait(false);
    }

    /// <summary>What was meant: the old path, a name, a pattern, or the place in the trash. The latest first.</summary>
    private static List<TrashedItem> Fitting(Run run, IReadOnlyList<TrashedItem> items, IReadOnlyList<string> names, bool all)
    {
        var chosen = new List<TrashedItem>();
        int at = 0;
        foreach (string typed in names)
        {
            bool isListed = at++ >= run.Words.Count; // that is no pattern
            string full = Working.Whole(run, typed);
            var fitting = items.Where(item => typed == item.Path || item.From is { } from && full.Length > 0 && Say.Same(from, full)).ToList();
            if (fitting.Count == 0)
                fitting = [.. items.Where(item => (item.From is null ? item.Entry.Name : Path.GetFileName(item.From)) is var name && (isListed ? typed.Equals(name, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase) : System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(typed, name, ignoreCase: !OperatingSystem.IsLinux())))];
            bool pattern = !isListed && typed.AsSpan().IndexOfAny('*', '?') >= 0;
            fitting = [.. fitting.OrderByDescending(item => item.DeletedUtc)];
            if (fitting.Count == 0)
                Working.NotDone(run, typed, "not-in-trash", $"It is not in the {Say.Trash}.");
            else if (!all && !pattern && fitting.Count > 1)
                run.Note($"{typed} is there {fitting.Count} times. This is the one that was deleted last. --all takes them all.");
            // Of two that were in the same place only the latest can go back there.
            chosen.AddRange((all ? fitting : pattern ? fitting.DistinctBy(item => item.From ?? item.Path) : fitting.Take(1)).Where(item => !chosen.Contains(item)));
        }

        return chosen;
    }

    private IReadOnlyList<string> Typed(Run run) => [.. run.Words, .. run.Listed];

    private Task PutBackAsync(Run run) => WithTrashAsync(run, async (jobs, items) =>
    {
        var chosen = Fitting(run, items, Typed(run), run.Has("--all"));
        if (chosen.Count == 0)
            return;
        if (run.Has("--dry-run"))
        {
            foreach (var item in chosen)
                Working.Done(run, item.Path, item.From);
            run.Note("Nothing was changed.");
            return;
        }

        var job = jobs.Restore(chosen);
        await Working.FollowAsync(run, job).ConfigureAwait(false);
        foreach (string result in job.Results)
            Working.Done(run, null, result);
    });

    private Task EmptyAsync(Run run) => WithTrashAsync(run, async (_, items) =>
    {
        bool everything = run.Words.Count == 0;
        var chosen = everything ? [.. items] : Fitting(run, items, run.Words, all: false);
        if (chosen.Count == 0)
        {
            if (everything)
                run.Note($"The {Say.Trash} is empty.");
            return;
        }

        var names = chosen.Select(item => item.From ?? item.Path).ToList();
        if (run.Has("--dry-run"))
        {
            foreach (string name in names)
                Working.Done(run, name, null);
            run.Note("Nothing was changed.");
            return;
        }

        Ask(run, names, $"Delete {Say.Count(chosen.Count, "file or folder", "files and folders")} forever? This can't be undone.");
        var trash = home.Trash ?? Files.Trash.System;
        await Task.Run(() =>
        {
            for (int i = 0; i < chosen.Count; i++)
            {
                run.Stop.ThrowIfCancellationRequested();
                run.Progress(i, chosen.Count, names[i]);
                try
                {
                    trash.Remove(chosen[i]);
                    Working.Done(run, names[i], null);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Working.NotDone(run, names[i], "other", ex.Message);
                }
            }
        }).ConfigureAwait(false);
    });

    private async Task BackAsync(Run run, bool redo)
    {
        await using var jobs = home.Jobs();
        await jobs.Ready.WaitAsync(run.Stop).ConfigureAwait(false);
        await Task.Run(jobs.LookNow, run.Stop).ConfigureAwait(false);
        int times = run.Number("--times", 1, 50) ?? 1;
        for (int i = 0; i < times; i++)
        {
            if (run.Has("--dry-run") && (redo ? jobs.NextRedo : jobs.NextUndo) is { } next)
            {
                run.Result(new StepRow(Say.What(next.Kind), next.Count, next.FirstName), RowJson.Rows.StepRow, Text);
                run.Note("Nothing was changed. Only the next step is shown.");
                return;
            }

            var job = await StepAsync().ConfigureAwait(false);
            bool isRefused = job is not null && await Working.FollowAsync(run, job, isBack: true).ConfigureAwait(false);
            // The app or another command was faster: what is last now is meant.
            for (int tries = 0; job is { FoundNothing: true } && tries < 200; tries++)
            {
                job = await StepAsync().ConfigureAwait(false);
                isRefused = job is not null && await Working.FollowAsync(run, job, isBack: true).ConfigureAwait(false);
            }

            // Several can do this at once, so only the job knows which step it was.
            if (job?.TakenBack is { } step)
                run.Result(new StepRow(Say.What(step.Kind), step.Count, step.FirstName, job.Results), RowJson.Rows.StepRow, Text);
            if (isRefused)
                throw new Refused("Replace what is there now? Add --yes if you want that." + (i == 0 && job!.TakenBack is null ? " Nothing was changed." : ""));
            run.Stop.ThrowIfCancellationRequested();
            if (job is not null && job.Problems.Any(problem => !problem.IsNote))
                return; // an older step on top of one that is still there would make it worse
            if (job?.TakenBack is null)
            {
                if (i == 0)
                    throw new NothingFound(redo ? "There is nothing to do again." : "There is nothing to undo.");
                run.Note("That was all.");
                return;
            }
        }

        // Null: there is none. When another one takes the step in the same moment, the next one is meant.
        async Task<Job?> StepAsync()
        {
            for (int tries = 0; ; tries++)
            {
                run.Stop.ThrowIfCancellationRequested();
                await Task.Run(jobs.LookNow, run.Stop).ConfigureAwait(false);
                if ((redo ? jobs.NextRedo : jobs.NextUndo) is null)
                    return null;
                if ((redo ? jobs.Redo() : jobs.Undo()) is { } job)
                    return job;
                if (tries == 200)
                    throw new IOException("The app or another command is just doing this. Try it again.");
                await Task.Delay(10, run.Stop).ConfigureAwait(false);
            }
        }

        static string Text(StepRow step) => $"{step.Step}: {step.Name}" + (step.Count > 1 ? $" and {Say.Number(step.Count - 1)} more" : "");
    }

    private async Task UnfinishedAsync(Run run)
    {
        await using var jobs = home.Jobs();
        await jobs.Ready.WaitAsync(run.Stop).ConfigureAwait(false);
        await Task.Run(jobs.LookNow, run.Stop).ConfigureAwait(false);
        var all = jobs.Interrupted;
        var torn = jobs.All.Where(job => job.IsReport).ToList();
        if (run.Words.Count == 0)
        {
            foreach (var problem in torn.SelectMany(job => job.Problems))
                run.Note($"{problem.Path}: {Say.Why(problem).Message}");
            for (int i = 0; i < all.Count; i++)
                run.Result(new UnfinishedRow(i + 1, Say.What(all[i].Kind), all[i].Sources, all[i].ToFolder, Say.Moment(all[i].StartedUtc), !all[i].HasFinal), RowJson.Rows.UnfinishedRow,
                    one => $"{one.Number}  {one.Step}: {Path.GetFileName(one.Files.FirstOrDefault() ?? "")}" + (one.Files.Count > 1 ? $" and {Say.Number(one.Files.Count - 1)} more" : "") + (one.ToFolder is null ? "" : $"  ->  {one.ToFolder}"));
            if (torn.Count > 0)
                run.Note("\"unfinished leave\" stops saying this.");
            else if (all.Count == 0)
                run.Note("Nothing was cut off.");
            return;
        }

        string what = run.Words[0].ToLowerInvariant();
        if (what is not ("go-on" or "undo" or "leave"))
            throw new Mistake($"unfinished can go-on, undo, or leave, not \"{run.Words[0]}\".");
        int number = run.Words.Count < 2 ? 1 : int.TryParse(run.Words[1], out int typed) ? typed : throw new Mistake($"\"{run.Words[1]}\" is no number of the list.");
        if (what == "leave" && all.Count == 0 && torn.Count > 0)
        {
            torn.ForEach(job => job.Forget());
            run.Note("The copies stay as they are.");
            return;
        }

        if (all.Count == 0)
            throw new NothingFound("Nothing was cut off.");
        if (number < 1 || number > all.Count)
            throw new Mistake($"There is no {number} in the list.");
        var chosen = all[number - 1];
        if (what == "leave")
        {
            First(() => { chosen.Forget(); return true; });
            run.Note("Everything stays as it is. What was done can still be undone.");
            return;
        }

        if (what == "undo" && chosen.HasFinal)
            run.Confirm("Some of it was deleted for good, and that can't come back. Undo the rest?");
        if (what == "go-on" && chosen.Kind == JobKind.DeleteForever)
            run.Confirm("Delete the rest for good? That can't be undone.");
        if (First(() => what == "go-on" ? chosen.Continue() : chosen.Undo()) is not { } job)
        {
            run.Note("There was nothing to take back.");
            return;
        }

        await Working.FollowAsync(run, job).ConfigureAwait(false);
        foreach (string result in job.Results)
            Working.Done(run, null, result);

        static T First<T>(Func<T> answer)
        {
            try { return answer(); } catch (InvalidOperationException) { throw new Refused("The app or another command has just answered this."); }
        }
    }
}
