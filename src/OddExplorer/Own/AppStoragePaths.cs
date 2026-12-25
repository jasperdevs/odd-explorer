using System.IO;

namespace OddSnap.Services;

/// <summary>
/// Where OddExplorer keeps its files: settings and logs in the user's AppData, the index of file names in the part of it
/// that stays on this computer. A portable copy keeps everything beside itself.
/// </summary>
internal static class AppStoragePaths
{
    private const string DataFolderName = "OddExplorer";

    /// <summary>Also when it was not made yet, like on a new Linux.</summary>
    internal static string AppData { get; } = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify);

    private static readonly Lazy<(bool Portable, string Data, string Index)> Layout = new(Resolve);

    /// <summary>For tests and pictures: everything goes there and nothing of the user's is read.</summary>
    internal static string? Override { get; set; }

    public static bool IsPortable => Override is null && Layout.Value.Portable;
    public static string DataDirectory => Override ?? Layout.Value.Data;

    /// <summary>The names of someone's files are not synced to other computers with a roaming profile.</summary>
    public static string IndexDirectory => Override is { } folder ? Path.Combine(folder, "index") : Layout.Value.Index;

    public static string SettingsPath => Path.Combine(DataDirectory, "settings.json");
    private const string JournalName = "journal";
    public static string JournalDirectory => Path.Combine(DataDirectory, JournalName);
    public static string LogDirectory => Path.Combine(DataDirectory, "logs");

    /// <summary>
    /// When OddExplorer is uninstalled: the list of somebody's files, the settings and the logs. All of it is ours and nothing in
    /// it was made by a person. The program itself is somewhere else.
    /// </summary>
    public static void RemoveAll()
    {
        if (Override is not null || IsPortable)
            return;
        foreach (string folder in new[] { Path.GetDirectoryName(IndexDirectory)!, DataDirectory }.Distinct())
            if (Path.GetFileName(folder) == DataFolderName)
                Remove(folder);
    }

    /// <summary>
    /// One file that is in use does not keep the others. What was cut off in the middle stays written down: it is the only place
    /// that tells where a half finished job left somebody's files.
    /// </summary>
    internal static void Remove(string folder)
    {
        if (!Directory.Exists(folder))
            return;
        foreach (string part in Directory.GetFileSystemEntries(folder))
        {
            try
            {
                if (part == Path.Combine(folder, JournalName) && Directory.EnumerateFiles(part).Any(file => Path.GetExtension(file) is ".job" or ".cut"))
                    continue;
                if (File.Exists(part))
                    File.Delete(part);
                else
                    Directory.Delete(part, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The rest still goes.
            }
        }

        if (!Directory.EnumerateFileSystemEntries(folder).Any())
            Directory.Delete(folder);
    }

    private static (bool, string, string) Resolve()
    {
        try
        {
            // Velopack knows whether this is the installed app or the portable zip, which runs from <folder>\current.
            if (Velopack.Locators.VelopackLocator.IsCurrentSet &&
                Velopack.Locators.VelopackLocator.Current is { CurrentlyInstalledVersion: not null, IsPortable: true } locator)
            {
                string data = Path.Combine(locator.RootAppDir ?? AppContext.BaseDirectory, DataFolderName + " Data");
                return (true, data, Path.Combine(data, "index"));
            }
        }
        catch (Exception)
        {
            // Not started through Velopack (tests, development builds).
        }

        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
        return (false, Path.Combine(AppData, DataFolderName), Path.Combine(local, DataFolderName, "index"));
    }
}
