using System.IO;
using OddExplorer.Engine;

namespace OddExplorer.Services;

/// <summary>The search engine with the settings of this person. Its events come on the thread it was made on.</summary>
internal sealed class Finder : IDisposable
{
    private readonly AppSettings _settings;
    private readonly SynchronizationContext? _screen = SynchronizationContext.Current;

    public SearchEngine Engine { get; }

    /// <summary>Files came, went or changed: a search on the screen is worth repeating.</summary>
    public event Action? Changed;
    /// <summary>More words inside files can be found: a search for some is worth repeating.</summary>
    public event Action? WordsRead;
    public event Action<EngineStatus>? StatusChanged;

    public Finder(AppSettings settings, EngineOptions? options = null)
    {
        _settings = settings;
        Engine = SearchEngine.Open(AppStoragePaths.IndexDirectory, options ?? new EngineOptions { TextInPictures = PictureReader.Create(settings) });
        Engine.IndexChanged += () => OnScreen(() => Changed?.Invoke());
        Engine.ContentChanged += () => OnScreen(() => WordsRead?.Invoke());
        Engine.StatusChanged += status => OnScreen(() => StatusChanged?.Invoke(status));
        Apply();
    }

    public void Start()
    {
        Engine.Start();
        Engine.StartPipeServer();
    }

    /// <summary>Makes the engine follow the settings. What did not change costs nothing.</summary>
    public void Apply()
    {
        var folders = _settings.Folders.Count > 0 ? _settings.Folders : [.. EngineDefaults.Roots()];
        foreach (string gone in Engine.Roots.Where(root => !folders.Any(folder => Same(folder, root))).ToList())
            Engine.RemoveRoot(gone);
        foreach (string folder in folders.Where(folder => !Engine.Roots.Any(root => Same(folder, root))))
            Engine.AddRoot(folder);

        var leftOut = EngineDefaults.Excludes.Concat(_settings.LeftOut).ToList();
        if (!leftOut.SequenceEqual(Engine.Excludes))
            Engine.SetExcludes(leftOut);

        foreach (string gone in Engine.ContentFolders.Where(folder => !_settings.ContentFolders.Any(wanted => Same(wanted, folder))).ToList())
            Engine.RemoveContentFolder(gone);
        foreach (string folder in _settings.ContentFolders.Where(wanted => !Engine.ContentFolders.Any(folder => Same(wanted, folder))))
            Engine.AddContentFolder(folder);
        bool reads = _settings.ContentFolders.Count > 0;
        if (Engine.ContentEnabled != reads)
            Engine.ContentEnabled = reads;
        Engine.LearnFromOpened = _settings.LearnFromOpened;
    }

    /// <summary>Whether a folder is in the list of files, so that looking there is enough. What is behind a link or was left out is not.</summary>
    public bool Knows(string folder) => Engine.HasFolder(folder);

    public static bool Same(string one, string other) => string.Equals(
        Path.TrimEndingDirectorySeparator(one), Path.TrimEndingDirectorySeparator(other), OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    private void OnScreen(Action happened)
    {
        if (_screen is null)
            happened();
        else
            _screen.Post(_ => happened(), null);
    }

    public void Dispose() => Engine.Dispose();
}
