using Odd.Commands;
using OddExplorer.Files;

namespace OddExplorer.Commands;

/// <summary>Making ZIP files and taking out what is in them, through the same jobs as in the window.</summary>
internal sealed class ZipCommands(Home home)
{
    public Command Pack => new("zip FILE...", "Puts files and folders into one new ZIP file.", PackAsync)
    {
        Options = [new("-o, --output FILE", "the ZIP file, or a folder for it. Without it, it lies beside the first one and is called like that"), new("--add", "add them to the ZIP file that is there, instead of making another one"), Option.Yes, Option.DryRun, Option.FilesFrom, Option.Json, Option.Quiet],
        Examples = ["zip Holiday", "zip *.pdf -o Papers.zip", "zip more.pdf -o Papers.zip --add"],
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
        string name = (Working.Look(first)?.IsFolder == true ? Path.GetFileName(first) : Path.GetFileNameWithoutExtension(first)) + ".zip";
        string output = run.Value("--output") is { } named ? Say.Full(named) : Path.Join(Path.GetDirectoryName(first) ?? throw new Mistake("Where to? Add -o and a name for the ZIP file."), name);
        if (Working.Look(output) is { IsFolder: true })
            output = Path.Join(output, name);
        if (!ZipFolder.IsZip(output))
            output += ".zip";
        string folder = Path.GetDirectoryName(output)!;
        if (Working.Look(folder) is not { IsFolder: true })
        {
            Working.NotDone(run, folder, "not-found", "There is no such folder.");
            return;
        }

        if (run.Has("--add"))
        {
            await AddAsync(run, files, output).ConfigureAwait(false);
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

    private async Task AddAsync(Run run, IReadOnlyList<string> files, string zip)
    {
        if (Working.Look(zip) is not { IsFolder: false })
        {
            Working.NotDone(run, zip, "not-found", "There is no such ZIP file. Leave out --add to make it.");
            return;
        }

        if (run.Has("--dry-run"))
        {
            foreach (string file in files)
                Working.Done(run, file, zip);
            run.Note("Nothing was changed.");
            return;
        }

        await using var jobs = home.Jobs();
        var job = jobs.AddToZip(files, zip);
        await Working.FollowAsync(run, job, ifExists: run.Has(Option.Yes) ? Choice.Replace : null).ConfigureAwait(false);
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
