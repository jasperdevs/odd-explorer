namespace OddExplorer.Shell;

public enum CloudState
{
    /// <summary>No cloud has it, or nobody tells.</summary>
    None,
    /// <summary>Its content is here and in the cloud. The cloud may take it away again when there is no room.</summary>
    Here,
    Online,
    /// <summary>Here for good, because somebody wanted that.</summary>
    Kept,
    /// <summary>On its way up or down, or waiting for that.</summary>
    Syncing,
}

/// <param name="CanKeep">Windows can be told to keep it here for good.</param>
/// <param name="CanDownload">A Mac can only be told to get it now.</param>
/// <param name="CanFree">Its content can be taken away here. It stays in the cloud.</param>
public readonly record struct CloudFacts(CloudState State, bool CanKeep = false, bool CanDownload = false, bool CanFree = false);

/// <summary>
/// What the system knows about files of OneDrive, iCloud, Dropbox and others: whether they are here, and how they come and go. It is
/// asked, never the program of the cloud, so nothing foreign runs. Linux has nothing of this kind.
/// </summary>
public static class CloudFiles
{
    /// <summary>Whether a cloud keeps this folder. Once for a folder is enough, and never on the window's thread.</summary>
    public static bool IsSynced(string folder) => Quiet.Try(() =>
        OperatingSystem.IsWindows() ? WindowsClouds.IsSynced(folder) : OperatingSystem.IsMacOS() && MacClouds.IsSynced(folder), false);

    /// <summary>For something in such a folder. Reads nothing of its content, so nothing is downloaded. Not on the window's thread.</summary>
    public static CloudFacts Look(string path, bool isFolder) => Quiet.Try(() =>
        OperatingSystem.IsWindows() ? WindowsClouds.Look(path, isFolder) : OperatingSystem.IsMacOS() ? MacClouds.Look(path, isFolder) : default, default);

    /// <summary>The program of the cloud does it, after this returned.</summary>
    /// <param name="on">false: the cloud may take it away again when there is no room. Nothing happens to it now.</param>
    public static bool Keep(string path, bool on = true) => Quiet.Try(() =>
        OperatingSystem.IsWindows() ? WindowsClouds.Pin(path, on ? WindowsClouds.Pinned : 0) : OperatingSystem.IsMacOS() && on && MacClouds.Download(path), false);

    /// <summary>Only what is in the cloud already is taken away, by the program of the cloud.</summary>
    public static bool FreeUp(string path) => Quiet.Try(() =>
        OperatingSystem.IsWindows() ? WindowsClouds.Pin(path, WindowsClouds.Unpinned) : OperatingSystem.IsMacOS() && MacClouds.FreeUp(path), false);
}
