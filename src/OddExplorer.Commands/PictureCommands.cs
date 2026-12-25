using System.Text;
using Odd.Commands;
using OddExplorer.Files;
using OddExplorer.Shell;

namespace OddExplorer.Commands;

/// <summary>Turning pictures, and what the system does with files: printing them, and a picture behind the windows.</summary>
internal sealed class PictureCommands(Home home)
{
    public Command Rotate => new("rotate FILE...", "Turns pictures to the right without losing anything of them. JPEG and PNG.", RotateAsync)
    {
        Options = [new("--left", "to the left instead"), Option.DryRun, Option.FilesFrom, Option.Json, Option.Quiet],
        Examples = ["rotate photo.jpg", "rotate *.jpg --left"],
    };

    public Command Print => new("print FILE...", OperatingSystem.IsLinux() ? "Prints files on the usual printer." : "Prints files with the app that opens them.", PrintAsync)
    {
        Options = [Option.DryRun, Option.FilesFrom, Option.Json, Option.Quiet],
        Examples = ["print report.pdf"],
    };

    public Command Background => new("background FILE", "Puts a picture behind the windows of the desktop.", BackgroundAsync)
    {
        Options = [Option.DryRun, Option.Json, Option.Quiet],
        Examples = ["background Beach.jpg"],
    };

    private async Task RotateAsync(Run run)
    {
        var files = Working.Existing(run).Where(file => IsHere(run, file) && (PictureTurner.CanTurn(file) || Not(run, file, "other", "Only JPEG and PNG can be turned without losing anything."))).ToList();
        if (files.Count == 0)
            return;
        if (run.Has("--dry-run"))
        {
            files.ForEach(file => Working.Done(run, file, file));
            run.Note("Nothing was changed.");
            return;
        }

        await using var jobs = home.Jobs();
        foreach (var group in files.GroupBy(file => Path.GetDirectoryName(file)!))
        {
            var folder = new LooseFolder(group.Key, run.Stop);
            string notes = Path.Combine(Path.GetDirectoryName(home.Journal)!, "arrivals"), name = Path.Combine(notes, Guid.NewGuid().ToString("N") + ".txt");
            Directory.CreateDirectory(notes);
            // If this is cut off, the app finds the note and takes the hidden folder away.
            using (var note = new FileStream(name, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                note.Write(Encoding.UTF8.GetBytes(folder.Path));
                note.Flush(flushToDisk: true);
                try
                {
                    using (var source = new TurnedPictures([.. group], !run.Has("--left")))
                        source.Receive(folder);
                    foreach (var problem in folder.Problems)
                    {
                        var (error, message) = Say.Why(problem.Why);
                        Working.NotDone(run, Path.Combine(group.Key, problem.Name), error, message);
                    }

                    if (folder.Results.Count > 0)
                    {
                        var job = jobs.Copy(folder.Results, group.Key, new JobOptions(Choice.Replace));
                        await Working.FollowAsync(run, job, ifExists: Choice.Replace).ConfigureAwait(false);
                        foreach (string result in job.Results)
                            Working.Done(run, result, result);
                    }
                }
                finally
                {
                    folder.Delete();
                }
            }

            File.Delete(name);
        }
    }

    private Task PrintAsync(Run run)
    {
        var files = Working.Existing(run).Where(file => IsHere(run, file) && (SystemActions.CanPrint([file]) || Not(run, file, "other", "No app here prints files of this kind."))).ToList();
        if (files.Count == 0)
            return Task.CompletedTask;
        if (OperatingSystem.IsLinux() && home.Prints is null && SystemActions.Printer() is null)
            throw new IOException("There is no printer.");
        if (!run.Has("--dry-run") && !(home.Prints?.Invoke(files) ?? files.Chunk(15).All(some => SystemActions.Print(0, some))))
            throw new IOException("Printing did not begin.");
        files.ForEach(file => Working.Done(run, file, null));
        if (run.Has("--dry-run"))
            run.Note("Nothing was printed.");
        return Task.CompletedTask;
    }

    private Task BackgroundAsync(Run run)
    {
        if (Working.Existing(run) is not [var file])
            return run.Words.Count == 1 ? Task.CompletedTask : throw new Mistake("Only one picture can be the background.");
        if (!IsHere(run, file))
            return Task.CompletedTask;
        if (!SystemActions.CanBeBackground(file))
        {
            Working.NotDone(run, file, "other", "This can't be the background here.");
            return Task.CompletedTask;
        }

        if (!run.Has("--dry-run") && !(home.SetsBackground ?? SystemActions.SetBackground)(file))
            throw new IOException("The background could not be changed.");
        Working.Done(run, file, null);
        if (run.Has("--dry-run"))
            run.Note("Nothing was changed.");
        return Task.CompletedTask;
    }

    private static bool IsHere(Run run, string file) => Working.Look(file) is { } entry
        && (!entry.IsFolder || Not(run, file, "not-a-file", "It is a folder."))
        && ((entry.Flags & EntryFlags.OnlineOnly) == 0 || Not(run, file, "online-only", "It is only online. Open it once, then it is here."));

    private static bool Not(Run run, string file, string error, string message)
    {
        Working.NotDone(run, file, error, message);
        return false;
    }
}
