using System.IO;
using OddExplorer.Engine;

namespace OddExplorer.Services;

/// <summary>Words inside files are only found in the folders that were chosen for it, and not before those were read.</summary>
internal static class InsideFiles
{
    public static bool Covers(AppSettings settings, string folder) =>
        settings.ContentFolders.Any(chosen => Finder.Same(chosen, folder) || IsBelow(folder, chosen));

    /// <summary>From now on this folder is read, and stays in Settings until somebody takes it out.</summary>
    public static void Add(Finder finder, SettingsService settings, string folder)
    {
        settings.Settings.ContentFolders.RemoveAll(chosen => IsBelow(chosen, folder)); // it has those too
        settings.Settings.ContentFolders.Add(folder);
        settings.Save();
        finder.Apply();
    }

    /// <summary>How far the reading is. Null when all of it is read, so that nothing found means there is nothing.</summary>
    public static string? Reading(Finder finder)
    {
        var status = finder.Engine.ContentStatus;
        return !status.IsReading ? null
            : status.Pending > 0 ? Words.T("Reading files for the words in them: {0} to go", Words.Number(status.Pending))
            : Words.T("Reading files for the words in them");
    }

    public static bool IsAsked(string text, bool insideFiles) => insideFiles && text.Trim().Length > 0 || QueryParser.Parse(text).Content is not null;

    private static bool IsBelow(string path, string folder) => path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar,
        OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
}
