using System.IO;
using OddExplorer.Engine;
using OddSnap.Models;

namespace OddExplorer.Services;

/// <summary>Makes an engine follow the settings, in the app and in a command that runs without it.</summary>
internal static class EngineSettings
{
    /// <summary>What did not change costs nothing.</summary>
    public static void Apply(SearchEngine engine, AppSettings settings)
    {
        var folders = settings.Folders.Count > 0 ? settings.Folders : [.. EngineDefaults.Roots()];
        foreach (string gone in engine.Roots.Where(root => !folders.Any(folder => Same(folder, root))).ToList())
            engine.RemoveRoot(gone);
        foreach (string folder in folders.Where(folder => !engine.Roots.Any(root => Same(folder, root))))
            engine.AddRoot(folder);

        var leftOut = EngineDefaults.Excludes.Concat(settings.LeftOut).ToList();
        if (!leftOut.SequenceEqual(engine.Excludes))
            engine.SetExcludes(leftOut);

        foreach (string gone in engine.ContentFolders.Where(folder => !settings.ContentFolders.Any(wanted => Same(wanted, folder))).ToList())
            engine.RemoveContentFolder(gone);
        foreach (string folder in settings.ContentFolders.Where(wanted => !engine.ContentFolders.Any(folder => Same(wanted, folder))))
            engine.AddContentFolder(folder);
        bool reads = settings.ContentFolders.Count > 0;
        if (engine.ContentEnabled != reads)
            engine.ContentEnabled = reads;
        engine.LearnFromOpened = settings.LearnFromOpened;
    }

    public static bool Same(string one, string other) => string.Equals(
        Path.TrimEndingDirectorySeparator(one), Path.TrimEndingDirectorySeparator(other), OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
}
