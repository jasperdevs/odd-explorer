using System.Windows.Controls;
using OddExplorer.Engine;
using OddExplorer.Explorer;
using OddExplorer.Services;
using OddExplorer.UI;
using Xunit;

namespace OddExplorer.Tests;

/// <summary>What takes the room, and that nothing of the system is ever offered for deleting.</summary>
public sealed class SpaceTests
{
    private static void With(SpacePage page, string? folder, Action<SpaceWindow, MadeUpFiles> test) => AppThread.Run(() =>
    {
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        using var files = new MadeUpFiles();
        var before = SystemPlaces.Current;
        SystemPlaces.Current = new SystemPlaces([files.PathOf("Windows"), files.PathOf("pagefile.sys")], apps: [files.PathOf("AppData")], stays: [files.PathOf("Documents")]);
        SpaceWindow? window = null;
        try
        {
            Make("Windows/system.dll", 90_000_000);
            Make("Windows/other.dll", 90_000_000);
            Make("pagefile.sys", 95_000_000);
            Make("AppData/one.bin", 70_000);
            Make("AppData/two.bin", 70_000);
            Make("Backup/2026/All/Everything.bak", 60_000_000);
            window = new SpaceWindow(files.Start(), page, folder is null ? null : files.PathOf(folder));
            window.Show();
            test(window, files);
        }
        finally
        {
            window?.Close();
            SystemPlaces.Current = before;
            AppThread.Settle();
        }

        void Make(string path, long size)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(files.PathOf(path))!);
            using var file = File.Create(files.PathOf(path));
            file.SetLength(size);
        }
    });

    private static SearchRow[] Rows(SpaceWindow window)
    {
        AppThread.Until(() => window.List.Count > 0, "Nothing is listed.");
        window.List.Move(-window.List.Count, extend: false);
        window.List.Move(window.List.Count, extend: true);
        return [.. window.List.Chosen];
    }

    [Fact]
    public void LargeFilesAreNotThoseOfTheSystem() => With(SpacePage.Files, null, (window, _) =>
    {
        var rows = Rows(window);
        Assert.Equal("Everything.bak", rows[0].Name);
        Assert.DoesNotContain(rows, row => row.Path.Contains("Windows") || row.Name == "pagefile.sys");
        Assert.True(window.DeleteButton.IsEnabled);
        Assert.Contains(Words.Size(275_000_000) + " and is left out", window.Status);
    });

    [Fact]
    public void AFolderOfTheSystemCanOnlyBeLookedAt() => With(SpacePage.Files, "Windows", (window, _) =>
    {
        Assert.Equal(2, Rows(window).Length);
        Assert.False(window.DeleteButton.IsEnabled);
        Assert.Contains("belongs to the system", window.Status);
    });

    [Fact]
    public void FoldersInEachOtherAreThereOnce() => With(SpacePage.Folders, null, (window, files) =>
    {
        string[] names = [.. Rows(window).Select(row => row.Name)];
        Assert.Contains("All", names);
        Assert.DoesNotContain("2026", names);
        Assert.DoesNotContain("Backup", names);
        Assert.DoesNotContain("Windows", names);
        // One that has to stay is among them.
        Assert.Contains("Documents", names);
        Assert.False(window.DeleteButton.IsEnabled);
        Assert.Contains("has to stay. Choose something inside it.", window.Status);
        window.List.Move(-names.Length, extend: false);
        int all = Array.IndexOf(names, "All");
        if (all > 0)
            window.List.Move(all, extend: false);
        Assert.Equal("All", Assert.Single(window.List.Chosen).Name);
        Assert.True(window.DeleteButton.IsEnabled);
    });

    [Fact]
    public void ItLooksWhereItWasAsked() => With(SpacePage.Files, "Pictures", (window, files) =>
    {
        Assert.Equal("Pictures", window.Where.Content);
        Assert.All(Rows(window), row => Assert.StartsWith(files.PathOf("Pictures"), row.Path));
        window.Open(SpacePage.Files, null);
        Assert.Equal("Everywhere", window.Where.Content);
        AppThread.Until(() => window.List.Count > 4, "It still looks only there.");
        // A folder that nobody read: "nothing found" would be a lie.
        window.Open(SpacePage.Files, Path.Combine(files.Home, "journal"));
        Assert.Equal(System.Windows.Visibility.Collapsed, window.List.Visibility);
        Assert.Equal("", window.Status);
    });

    [Fact]
    public void TheMenuOfTheWindowAndOfAFolderSayWhere() => AppThread.Run(() =>
    {
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        using var files = new MadeUpFiles();
        var window = new ExplorerWindow(files.Space, [Location.Folder(files.PathOf("Documents"))]);
        var asked = new List<string?>();
        window.SpaceRequested += (_, folder) => asked.Add(folder);
        window.Show();
        window.ShowSpace(files.PathOf("Documents/Taxes"));
        Assert.Equal([files.PathOf("Documents/Taxes")], asked);
        window.Close();
        AppThread.Settle();
    });

    [Fact]
    public void CopiesOfTheSystemAndTheAppsAreNoneOfOurs() => With(SpacePage.Duplicates, null, (window, _) =>
    {
        var search = window.FindDuplicatesAsync();
        AppThread.Until(() => search.IsCompleted, "The search for copies did not end.");
        // The same photo in two folders. The two of the system are as much the same.
        Assert.Equal(3, window.Boxes.Count);
        Assert.All(window.Boxes, box => Assert.DoesNotContain("Windows", (string)box.ToolTip));
    });

    [Fact]
    public void CopiesInTheSystemCanNotBeTicked() => With(SpacePage.Duplicates, "Windows", (window, _) =>
    {
        var search = window.FindDuplicatesAsync();
        AppThread.Until(() => search.IsCompleted, "The search for copies did not end.");
        Assert.Empty(window.Boxes);
        Assert.False(window.DeleteButton.IsEnabled);
        Assert.Contains("belongs to the system", window.Status);
    });

    [Fact]
    public void TheTimeLeftIsSaidRoughly()
    {
        AppThread.Run(() => OddSnap.Services.LocalizationService.ApplyCurrentCulture("en"));
        Assert.Equal("less than a minute left", Words.HowLong(TimeSpan.FromSeconds(40)));
        Assert.Equal("about 3 minutes left", Words.HowLong(TimeSpan.FromSeconds(130)));
        Assert.Equal("about 2 hours left", Words.HowLong(TimeSpan.FromMinutes(110)));
    }
}
