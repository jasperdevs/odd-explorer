namespace OddExplorer.Shell.Tests;

/// <summary>What the marks mean. There is no cloud here, and none is touched.</summary>
public class CloudFilesTests
{
    private const uint Normal = 0x20, Recall = 0x400000, InSync = 1 | 8;

    [Theory]
    [InlineData(Normal, InSync, CloudState.Here), InlineData(Normal | WindowsClouds.Pinned, InSync, CloudState.Kept), InlineData(Normal | WindowsClouds.Unpinned, InSync, CloudState.Here)]
    [InlineData(Normal | Recall | WindowsClouds.Unpinned, InSync, CloudState.Online), InlineData(Normal | Recall, 1u, CloudState.Online)]
    [InlineData(Normal | Recall | WindowsClouds.Pinned, InSync, CloudState.Syncing)] // coming down
    [InlineData(Normal, 1u, CloudState.Syncing), InlineData(Normal, 0u, CloudState.Syncing)] // changed, and new
    [InlineData(Normal | 2, 0u, CloudState.None)] // "~$Letter.docx" never goes up
    [InlineData(Normal, uint.MaxValue, CloudState.Here)]
    public void TheMarksOfWindows(uint attributes, uint place, CloudState expected)
    {
        if (OperatingSystem.IsWindows())
            Assert.Equal(expected, WindowsClouds.StateOf(attributes, place, isFolder: false));
    }

    [Fact]
    public void AFolderIsNeverOnItsWay()
    {
        if (!OperatingSystem.IsWindows())
            return;
        Assert.Equal(CloudState.Here, WindowsClouds.StateOf(0x10, 0, isFolder: true));
        Assert.Equal(CloudState.Kept, WindowsClouds.StateOf(0x10 | WindowsClouds.Pinned, 0, isFolder: true));
        Assert.Equal(CloudState.Online, WindowsClouds.StateOf(0x10 | Recall, 0, isFolder: true));
    }

    [Theory]
    [InlineData("NSURLUbiquitousItemDownloadingStatusNotDownloaded", false, false, true, CloudState.Online), InlineData("NSURLUbiquitousItemDownloadingStatusNotDownloaded", true, false, true, CloudState.Syncing)]
    [InlineData("NSURLUbiquitousItemDownloadingStatusCurrent", false, false, true, CloudState.Here), InlineData("NSURLUbiquitousItemDownloadingStatusCurrent", false, true, false, CloudState.Syncing)]
    [InlineData("NSURLUbiquitousItemDownloadingStatusCurrent", false, false, false, CloudState.Syncing), InlineData(null, null, null, null, CloudState.None)]
    public void TheKeysOfAMac(string? status, bool? loading, bool? sending, bool? sent, CloudState expected) => Assert.Equal(expected, MacClouds.FactsOf(status, loading, sending, sent, isFolder: false).State);

    [Fact]
    public void AnOrdinaryFolderIsOfNoCloud()
    {
        using var files = new TestFiles();
        Assert.False(CloudFiles.IsSynced(files.Folder));
        Assert.False(CloudFiles.IsSynced(Path.Combine(files.Folder, "nowhere")));
        Assert.False(CloudFiles.IsSynced(@"\\nowhere\x"));
    }

    [Fact]
    public void AMarkGoesToAllInTheFolderAndLeavesTheOthersAlone()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var files = new TestFiles();
        string deep = files.Text(Path.Combine("a", "b", "c.txt")), folder = Path.Combine(files.Folder, "a"), beside = files.Text("d.txt");
        File.SetAttributes(deep, FileAttributes.ReadOnly | FileAttributes.Hidden);
        uint Of(string path) => (uint)File.GetAttributes(path) & (WindowsClouds.Pinned | WindowsClouds.Unpinned | 3);
        Assert.True(CloudFiles.Keep(folder));
        Assert.Equal((WindowsClouds.Pinned, WindowsClouds.Pinned | 3, 0u), (Of(folder), Of(deep), Of(beside)));
        Assert.True(CloudFiles.FreeUp(folder));
        Assert.Equal((WindowsClouds.Unpinned, WindowsClouds.Unpinned | 3), (Of(folder), Of(deep)));
        Assert.True(CloudFiles.Keep(folder, on: false));
        Assert.Equal((0u, 3u), (Of(folder), Of(deep)));
        File.SetAttributes(deep, FileAttributes.Normal);
        Assert.False(CloudFiles.Keep(Path.Combine(files.Folder, "nowhere")));
        // Only a mark: without a cloud nothing happens to the content.
        Assert.Equal("Hello", File.ReadAllText(deep));
    }
}
