using System.Collections.Concurrent;
using System.Windows.Controls;
using OddExplorer.Explorer;
using OddExplorer.Shell;
using OddExplorer.UI;
using Xunit;

namespace OddExplorer.Tests;

/// <summary>The signs of a cloud. The cloud is one of the test.</summary>
public class CloudTests
{
    private static void With(bool isSynced, Func<string, CloudFacts> look, Action<ExplorerWindow, MadeUpFiles, ConcurrentQueue<string>> test) => AppThread.Run(() =>
    {
        var asked = new ConcurrentQueue<string>();
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        ItemClouds.Forget();
        ItemClouds.IsSynced = folder => { asked.Enqueue(folder); return isSynced; };
        ItemClouds.Reader = (path, _) => { asked.Enqueue(Path.GetFileName(path)); return look(Path.GetFileName(path)); };
        ItemClouds.Pause = TimeSpan.FromMilliseconds(50);
        using var files = new MadeUpFiles();
        var window = new ExplorerWindow(files.Space, [Location.Folder(files.PathOf("Documents/Taxes"))]);
        window.Show();
        try
        {
            AppThread.Until(() => window.Active.Items.Count > 0, "The folder stayed empty.");
            test(window, files, asked);
        }
        finally
        {
            window.Close();
            (ItemClouds.IsSynced, ItemClouds.Reader, ItemClouds.Pause) = (CloudFiles.IsSynced, CloudFiles.Look, TimeSpan.FromSeconds(3));
            ItemClouds.Forget();
            AppThread.Settle();
        }
    });

    private static Item Of(ExplorerWindow window, string end) => window.Active.Items.Items.Single(item => item.Name.EndsWith(end, StringComparison.Ordinal));

    [Fact]
    public void EachStateHasItsSignAndWhatIsOnItsWayIsAskedAgain()
    {
        int left = 3;
        With(true, name => name.Contains("-02") ? new CloudFacts(CloudState.Online, CanKeep: true) : name.Contains("-03") ? new CloudFacts(Interlocked.Decrement(ref left) > 0 ? CloudState.Syncing : CloudState.Kept, CanKeep: true, CanFree: true) : new CloudFacts(CloudState.Here, CanFree: true), (window, _, asked) =>
        {
            var arrives = Of(window, "03 Lindner.txt");
            AppThread.Until(() => arrives.Cloud?.State == CloudState.Kept, "It was not asked again.");
            Assert.Equal(Icons.Check, ItemClouds.SignOf(arrives));
            Assert.Equal(Icons.Cloud, ItemClouds.SignOf(Of(window, "02 Lindner.txt")));
            Assert.Null(ItemClouds.SignOf(Of(window, ".csv")));
            Assert.Contains("Only online", ItemCell.TipOf(Of(window, "02 Lindner.txt"), folders: false));
            Assert.DoesNotContain("cloud", ItemCell.Said(Of(window, ".csv")));
            Assert.Contains("Always on this computer", ItemCell.Said(arrives));

            window.Active.Items.Select([arrives]);
            Assert.Equal((true, true, false, true), window.Commands.Cloud);
            window.Active.Items.Select([Of(window, "02 Lindner.txt")]);
            Assert.Equal((true, false, false, false), window.Commands.Cloud);

            // Nothing is on its way any more, so it is quiet.
            AppThread.Wait(200);
            int count = asked.Count;
            AppThread.Wait(400);
            Assert.Equal(count, asked.Count);
        });
    }

    [Fact]
    public void WithoutACloudOnlyTheFolderIsAskedAndOnlyOnce() => With(false, _ => throw new InvalidOperationException(), (window, files, asked) =>
    {
        AppThread.Until(() => asked.Contains(files.PathOf("Documents/Taxes")), "Nobody asked.");
        window.Active.Refresh();
        AppThread.Wait(300);
        // The test before had such a folder too, and whoever asked for it can still be at work.
        Assert.Equal([files.PathOf("Documents/Taxes")], asked.Where(path => path.StartsWith(files.Root, StringComparison.Ordinal)));
        window.Active.Items.Select([.. window.Active.Items.Items]);
        Assert.Equal(default, window.Commands.Cloud);
        Assert.All(window.Active.Items.Items, item => Assert.Equal(CloudState.None, ItemClouds.Look(item)?.State));
    });

    [Fact]
    public void LargeFoldersShowWhatIsInside() => LoosePasteTests.With("Pictures", (window, files) =>
    {
        if (OperatingSystem.IsLinux())
            return; // without a desktop there are no icons
        var trip = window.Active.Items.Items.Single(item => item.IsFolder);
        Assert.False(ItemPictures.Shared.Look(trip, 20, false).IsThumbnail);
        System.Windows.Media.ImageSource? shown = null;
        ItemPictures.Shared.Ask(trip, 144, true, () => true, (picture, isContent) => shown = isContent ? picture : shown);
        AppThread.Until(() => shown is not null, "There is no picture on the folder.");
        Assert.True(ItemPictures.Shared.Look(trip, 144, true) is { IsThumbnail: true, IsFinal: true });
    });
}
