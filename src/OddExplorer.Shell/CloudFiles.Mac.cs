namespace OddExplorer.Shell;

/// <summary>https://developer.apple.com/documentation/foundation/nsurlubiquitousitemdownloadingstatuskey. The folders of OneDrive and Dropbox answer in the same way.</summary>
internal static class MacClouds
{
    private static nint Files => Apple.Send(Apple.Class("NSFileManager", "Foundation"), "defaultManager");
    private static nint Key(string name) => Apple.Constant("NSURLUbiquitousItem" + name + "Key", "Foundation");

    internal static bool IsSynced(string folder) => folder.Contains("/Library/CloudStorage/", StringComparison.Ordinal) || folder.Contains("/Library/Mobile Documents/", StringComparison.Ordinal)
        || Apple.Pool(() => Apple.Is(Files, "isUbiquitousItemAtURL:", Apple.Url(folder)));

    internal static CloudFacts Look(string path, bool isFolder) => Apple.Pool(() =>
    {
        nint status = Key("DownloadingStatus"), loading = Key("IsDownloading"), sending = Key("IsUploading"), sent = Key("IsUploaded");
        nint said = Apple.Send(Apple.Url(path), "resourceValuesForKeys:error:", Apple.List([status, loading, sending, sent]), 0);
        return FactsOf(said == 0 ? null : Apple.Text(Apple.Send(said, "objectForKey:", status)), Yes(loading), Yes(sending), Yes(sent), isFolder);

        bool? Yes(nint key) => said == 0 || Apple.Send(said, "objectForKey:", key) is 0 ? null : (Apple.Send(Apple.Send(said, "objectForKey:", key), "boolValue") & 0xFF) != 0;
    });

    internal static CloudFacts FactsOf(string? status, bool? isLoading, bool? isSending, bool? isSent, bool isFolder)
    {
        if (status is null)
            return default;
        if (isLoading == true || isSending == true)
            return new CloudFacts(CloudState.Syncing);
        if (status.EndsWith("NotDownloaded", StringComparison.Ordinal))
            return new CloudFacts(CloudState.Online, CanDownload: true);
        return !isFolder && isSent == false ? new CloudFacts(CloudState.Syncing) : new CloudFacts(CloudState.Here, CanFree: true);
    }

    internal static bool Download(string path) => Apple.Pool(() => (Apple.Send(Files, "startDownloadingUbiquitousItemAtURL:error:", Apple.Url(path), 0) & 0xFF) != 0);

    /// <summary>The system refuses it when something of it is not in the cloud yet.</summary>
    internal static bool FreeUp(string path) => Apple.Pool(() => (Apple.Send(Files, "evictUbiquitousItemAtURL:error:", Apple.Url(path), 0) & 0xFF) != 0);
}
