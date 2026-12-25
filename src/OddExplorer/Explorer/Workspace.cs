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
        jobs ??= new FileJobsOptions { JournalFolder = Path.Combine(AppStoragePaths.DataDirectory, "journal") };
        Trash = jobs.Trash;
        Jobs = new FileJobs(jobs);
    }

    public SettingsService Settings { get; }
    public ExplorerSettings Explorer => Settings.Settings.Explorer;
    public Finder Finder { get; }
    public ViewMemory Memory { get; }
    public FileJobs Jobs { get; }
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
        Jobs.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(10));
    }
}
