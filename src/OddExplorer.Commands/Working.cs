using Odd.Commands;
using OddExplorer.Files;
using OddExplorer.Shell;

namespace OddExplorer.Commands;

/// <summary>What a command does besides its own work: read names, follow a job, and say what did not go.</summary>
internal static class Working
{
    /// <summary>The files that were typed, whole and without double ones. What is not there is said, and left out.</summary>
    public static List<string> Existing(Run run, IReadOnlyList<string>? files = null)
    {
        var all = new List<string>();
        var seen = new HashSet<string>(OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        foreach (string typed in files ?? run.Files())
        {
            string path = Whole(run, typed);
            if (path.Length == 0 || !seen.Add(path))
                continue;
            if (Look(path) is null)
                NotDone(run, path, "not-found", "There is no such file.");
            else
                all.Add(path);
        }

        return all;
    }

    /// <summary>Empty when it can't be a path at all.</summary>
    public static string Whole(Run run, string typed)
    {
        try
        {
            return Say.Full(typed);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            NotDone(run, typed, "not-found", "There is no such file.");
            return "";
        }
    }

    public static Entry? Look(string path)
    {
        // Windows takes these for a pattern and answers with the first file that fits.
        if (OperatingSystem.IsWindows() && path.AsSpan((Path.GetPathRoot(path) ?? "").Length).IndexOfAny("*?<>\"|") >= 0)
            return null;
        try
        {
            return Folder.Get(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>A folder that something goes into. It can be a new one in a folder that is there: <see cref="MakeTargetAsync"/>.</summary>
    public static string Target(Run run, string typed)
    {
        string folder = Say.Full(typed);
        if (Look(folder) is { } entry)
            return entry.IsFolder ? folder : throw new IOException($"{folder}: It is not a folder.");
        return Path.GetDirectoryName(folder) is { } parent && Look(parent) is { IsFolder: true } ? folder
            : throw new IOException($"{folder}: There is no such folder. Make it with {run.Program.Name} new-folder.");
    }

    /// <summary>One file "to" a new name.txt is what people type who want to rename it. That must not end in a folder with this name.</summary>
    public static bool IsNew(string folder, IReadOnlyList<string> files) => Look(folder) is not null ? false
        : files.Count == 1 && Path.HasExtension(folder) && Look(files[0]) is { IsFolder: false }
            ? throw new Mistake($"-o takes a folder, and there is none that is called {Path.GetFileName(folder)}. rename gives a file another name.") : true;

    public static async Task MakeTargetAsync(Run run, FileJobs jobs, string folder)
    {
        var job = jobs.NewFolder(Path.GetDirectoryName(folder)!, Path.GetFileName(folder));
        await FollowAsync(run, job).ConfigureAwait(false);
        if (Look(folder) is not { IsFolder: true })
            throw new IOException($"{folder}: The folder could not be made.");
        run.Note($"{folder} is a new folder.");
    }

    public static void NotDone(Run run, string path, string error, string message)
    {
        if (run.Has(Option.Json))
            run.Result(new DoneRow(path, null, error, message), RowJson.Rows.DoneRow, _ => "");
        run.Fail(path, message);
    }

    public static void Done(Run run, string? file, string? output) => run.Result(new DoneRow(file, output), RowJson.Rows.DoneRow, one => one.Output ?? one.File ?? "");

    /// <summary>
    /// Follows a job to its end. What it may do was asked before it began, so a question here is about something that came up since:
    /// then the file stays as it is, and that is said.
    /// </summary>
    /// <param name="ifExists">What was chosen for names that are taken.</param>
    /// <param name="isBack">It takes something back or does it again. Whether a name is taken there is only known by now, so that is asked.</param>
    /// <returns>True: somebody would have to say yes to a part of it.</returns>
    public static async Task<bool> FollowAsync(Run run, Job job, bool forever = false, Choice? ifExists = null, bool isBack = false)
    {
        bool isRefused = false;
        using var stop = run.Stop.Register(job.Cancel);
        Question? answered = null;
        for (int wait = 1; !job.IsFinished;)
        {
            if (job.Question is { } question && question != answered)
            {
                answered = question;
                isRefused |= !Answer(run, question, forever, ifExists, isBack);
                wait = 1;
                continue;
            }

            if (job.State is not JobState.Waiting)
                run.Progress(job.Bytes > 0 ? job.BytesDone : job.ItemsDone, job.Bytes > 0 ? job.Bytes : job.Items, Path.GetFileName(job.CurrentPath ?? ""));
            await Task.WhenAny(job.Completion, Task.Delay(wait)).ConfigureAwait(false);
            wait = Math.Min(wait * 2, 50);
        }

        await job.Completion.ConfigureAwait(false);
        // The copies are there, and are read back. When this program ends, nobody does that any more.
        await Task.WhenAny(job.Checked, Task.Delay(Timeout.Infinite, run.Stop)).ConfigureAwait(false);
        foreach (var problem in job.Problems)
        {
            var (error, message) = Say.Why(problem);
            if (problem.IsNote)
                run.Note($"{problem.Path}: {message}");
            else
                NotDone(run, problem.Path, error, message);
        }

        return isRefused;
    }

    /// <returns>False: it needs a yes.</returns>
    private static bool Answer(Run run, Question question, bool forever, Choice? ifExists, bool isBack)
    {
        bool yes = run.Has(Option.Yes);
        switch (question.Kind)
        {
            case QuestionKind.DeleteForever:
                question.Answer(forever ? Choice.Continue : Choice.Cancel, forAll: true);
                return true;
            case QuestionKind.CannotTrash:
                // For good is something else than to the trash, so --yes is not enough for it.
                if (!forever)
                    NotDone(run, question.SourcePath, "no-trash", $"This drive has no {Say.Trash}, or the file is too large for it. Add --forever to delete it for good.");
                question.Answer(forever ? Choice.Continue : Choice.Skip);
                return true;
            case QuestionKind.NoSpace:
                NotDone(run, question.SourcePath, "no-space", $"There is no room for it. {Say.Size(Math.Max(0, question.Bytes))} more is needed.");
                question.Answer(Choice.Skip);
                return true;
            case QuestionKind.OnlineOnly:
                if (!yes)
                    NotDone(run, question.SourcePath, "online-only", $"It is only online. Add --yes to download {Say.Size(Math.Max(0, question.Bytes))}.");
                question.Answer(yes ? Choice.Continue : Choice.Skip, forAll: yes);
                return true;
            case QuestionKind.FolderExists or QuestionKind.Exists when question.IsOurs && ifExists != Choice.Skip:
                // Replacing would take away what this command has just brought.
                run.Note($"{question.TargetPath} came just now, and there is another one with this name. Both are kept.");
                question.Answer(Choice.KeepBoth);
                return true;
            case QuestionKind.Exists when ifExists is not (Choice.KeepBoth or Choice.Skip) && (question.KindsDiffer || question.Target is { } there && Meetings.Differ(question.Source, there)):
                NotDone(run, (isBack ? question.TargetPath : null) ?? question.SourcePath, "kind-differs", Say.KindDiffers);
                question.Answer(Choice.Skip);
                return true;
            case QuestionKind.FolderExists when ifExists is not null || yes:
                question.Answer(ifExists == Choice.KeepBoth ? Choice.KeepBoth : Choice.Merge);
                return true;
            case QuestionKind.Exists when ifExists is not null || yes:
                question.Answer(ifExists ?? Choice.Replace);
                return true;
            case QuestionKind.Exists when isBack:
                try
                {
                    run.Confirm($"Replace {question.TargetPath}?");
                    question.Answer(Choice.Replace);
                    return true;
                }
                catch (Refused)
                {
                    NotDone(run, question.TargetPath!, "name-taken", "The name is taken there.");
                    question.Answer(Choice.Skip);
                    return false;
                }

            default:
                NotDone(run, question.TargetPath ?? question.SourcePath, "name-taken", "The name is taken there.");
                question.Answer(Choice.Skip);
                return true;
        }
    }

    /// <summary>What is not a file on a disk yet goes into a hidden folder first.</summary>
    /// <param name="then">Brings it from there to its place. After that the folder goes.</param>
    public static async Task ReceiveAsync(Run run, Home home, LooseSource source, string target, Func<LooseFolder, Task> then)
    {
        LooseFolder folder = null!;
        folder = new LooseFolder(target, run.Stop, () => run.Progress(folder.Bytes > 0 ? folder.BytesDone : folder.ItemsDone, folder.Bytes > 0 ? folder.Bytes : folder.Items, ""));
        string notes = Path.Combine(Path.GetDirectoryName(home.Journal)!, "arrivals"), name = Path.Combine(notes, Guid.NewGuid().ToString("N") + ".txt");
        Directory.CreateDirectory(notes);
        // If this is cut off, the app finds the note and takes the hidden folder away.
        using (var note = new FileStream(name, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
        {
            note.Write(System.Text.Encoding.UTF8.GetBytes(folder.Path));
            note.Flush(flushToDisk: true);
            try
            {
                source.Receive(folder);
                await then(folder).ConfigureAwait(false);
            }
            finally
            {
                folder.Delete();
            }
        }

        File.Delete(name);
    }

    /// <summary>What came out, each with what it was made from: in the same order, and with the same name unless that was taken.</summary>
    public static void ShowResults(Run run, IReadOnlyList<string> sources, IReadOnlyList<string> results)
    {
        int at = 0;
        foreach (string result in results)
        {
            string? source = sources.Count == results.Count ? sources[at++] : null;
            for (int i = at; source is null && i < sources.Count; i++)
                if (Path.GetFileName(result) is var name && (name.Equals(Path.GetFileName(sources[i]), StringComparison.OrdinalIgnoreCase) || name.StartsWith(Path.GetFileNameWithoutExtension(sources[i]) + " (", StringComparison.OrdinalIgnoreCase)))
                    (source, at) = (sources[i], i + 1);
            Done(run, source, result);
        }
    }
}
