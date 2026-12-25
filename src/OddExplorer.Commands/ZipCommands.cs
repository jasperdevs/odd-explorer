using Odd.Commands;
using OddExplorer.Files;

namespace OddExplorer.Commands;

/// <summary>Making ZIP files and taking out what is in them, through the same jobs as in the window.</summary>
internal sealed class ZipCommands(Home home)
{
    public Command Pack => new("zip FILE...", "Puts files and folders into one new ZIP file.", PackAsync)
    {
        Options = [new("-o, --output FILE", "the ZIP file. Without it, it lies beside the first one and is called like that"), Option.DryRun, Option.FilesFrom, Option.Json, Option.Quiet],
        Examples = ["zip Holiday", "zip *.pdf -o Papers.zip"],
    };

    public Command Extract => new("extract ZIP...", "Takes out what is in ZIP files, each into a folder of its own.", ExtractAsync)
    {
        Options = [new("-o, --output FOLDER", "the folder that it goes into. Without it, beside the ZIP file"), new("--list", "only say what is in it"), Option.DryRun, Option.FilesFrom, Option.Json, Option.Quiet],
        Examples = ["extract Papers.zip", "extract Papers.zip -o Desktop", "extract Papers.zip --list"],
    };

    private async Task PackAsync(Run run)
    {
        var files = Working.Existing(run);
        if (files.Count == 0)
            return;
        string first = files[0];
        string output = run.Value("--output") is { } named ? Working.Target(run, named) : Path.Join(Path.GetDirectoryName(first) ?? throw new Mistake("Where to? Add -o and a name for the ZIP file."), (Working.Look(first)?.IsFolder == true ? Path.GetFileName(first) : Path.GetFileNameWithoutExtension(first)) + ".zip");
        if (!ZipFolder.IsZip(output))
            output += ".zip";
        string folder = Path.GetDirectoryName(output)!;
        if (Working.Look(folder) is not { IsFolder: true })
        {
            Working.NotDone(run, folder, "not-found", "There is no such folder.");
            return;
        }

        if (run.Has("--dry-run"))
        {
            Working.Done(run, files.Count == 1 ? first : null, Path.Join(folder, Names.Free(folder, Path.GetFileName(output), isFolder: false)));
            run.Note("Nothing was changed.");
            return;
        }

        await using var jobs = home.Jobs();
        var job = jobs.Compress(files, folder, Path.GetFileName(output));
        await Working.FollowAsync(run, job).ConfigureAwait(false);
        Working.ShowResults(run, files.Count == 1 ? files : [], job.Results);
    }

    private async Task ExtractAsync(Run run)
    {
        var files = Working.Existing(run);
        foreach (string other in files.Where(file => Working.Look(file) is not { IsFolder: false }).ToList())
        {
            Working.NotDone(run, other, "kind-differs", "That is a folder, not a ZIP file.");
            files.Remove(other);
        }

        if (files.Count == 0)
            return;
        if (run.Has("--list") || run.Has("--dry-run"))
        {
            foreach (string file in files)
                await Task.Run(() => List(run, file), run.Stop).ConfigureAwait(false);
            return;
        }

        string? folder = run.Value("--output") is { } named ? Working.Target(run, named) : null;
        await using var jobs = home.Jobs();
        if (folder is not null && Working.IsNew(folder, files))
            await Working.MakeTargetAsync(run, jobs, folder).ConfigureAwait(false);
        var job = jobs.Extract(files, folder);
        await Working.FollowAsync(run, job).ConfigureAwait(false);
        Working.ShowResults(run, files.Count == 1 ? files : [], job.Results);
    }

    private static void List(Run run, string file)
    {
        ZipFolder zip;
        try
        {
            zip = ZipFolder.Read(file, run.Stop);
        }
        catch (IOException ex)
        {
            var (error, message) = Say.Why(ZipFolder.WhyNot(ex, file));
            Working.NotDone(run, file, error, message);
            return;
        }

        Walk("");

        void Walk(string folder)
        {
            foreach (var entry in zip.In(folder)!)
            {
                run.Stop.ThrowIfCancellationRequested();
                string name = ZipFolder.Join(folder, entry.Name);
                if (entry.IsFolder)
                    Walk(name);
                else
                    Working.Done(run, file, name);
            }
        }
    }
}
