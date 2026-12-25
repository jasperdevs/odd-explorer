using System.IO;
using OddExplorer.Files;
using OddExplorer.Services;

namespace OddExplorer.Explorer;

/// <summary>What all windows share: the settings, the search, and the one queue for everything that changes files.</summary>
internal sealed class Workspace : IDisposable
{
    public Workspace(SettingsService settings, Finder finder, FileJobsOptions? jobs = null)
    {
        (Settings, Finder) = (settings, finder);
        Memory = new ViewMemory { Standard = Explorer.Standard };
        jobs ??= new FileJobsOptions { JournalFolder = AppStoragePaths.JournalDirectory };
        Trash = jobs.Trash;
        Jobs = new FileJobs(jobs);
        Arrivals = new Arrivals(Jobs, Path.Combine(Path.GetDirectoryName(jobs.JournalFolder)!, "arrivals"));
        Jobs.Ready.ContinueWith(_ => Arrivals.CleanUp(), TaskScheduler.Default);
    }

    public SettingsService Settings { get; }
    public ExplorerSettings Explorer => Settings.Settings.Explorer;
    public Finder Finder { get; }
    public ViewMemory Memory { get; }

    /// <summary>The first page as it was the last time.</summary>
    public Arranged? LastHome { get; set; }
    public FileJobs Jobs { get; }
    public Arrivals Arrivals { get; }

    /// <summary>Folders that were made for some files. Making them and moving the files in is one step for Undo.</summary>
    public HashSet<string> MadeForFiles { get; } = [];
    public ITrash Trash { get; }

    /// <summary>A setting that every open folder follows.</summary>
    public event Action? SettingsChanged;

    public void Changed()
    {
        Settings.Save();
        SettingsChanged?.Invoke();
    }

    public void Dispose()
    {
        Memory.Save();
        Arrivals.Dispose();
        Jobs.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(10));
    }
}
