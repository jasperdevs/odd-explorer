using System.Runtime.InteropServices;

namespace OddExplorer.Engine.Tests;

internal static class HardLink
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLinkW(string newName, string existing, IntPtr security);

    [DllImport("libc", SetLastError = true)]
    private static extern int link(string existing, string newName);

    /// <summary>A second name for the same file. False where the file system has no such thing.</summary>
    public static bool TryCreate(string existing, string newName)
    {
        try { return OperatingSystem.IsWindows() ? CreateHardLinkW(newName, existing, IntPtr.Zero) : link(existing, newName) == 0; }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }
}

/// <summary>Big files, folder sizes, exact lookups and duplicates.</summary>
public class ToolsTests
{
    private static TempFolder Tree()
    {
        var tree = new TempFolder("tree");
        tree.File("a/big.bin", new string('x', 5000));
        tree.File("a/b/mid.bin", new string('x', 3000));
        tree.File("c/small.txt", new string('x', 10));
        tree.File("c/d/e/deep.bin", new string('x', 700));
        return tree;
    }

    [Fact]
    public void Kind_of_a_file_by_its_name()
    {
        Assert.Equal(FileKind.Picture, FileKinds.OfName("holiday.JPG"));
        Assert.Equal(FileKind.Document, FileKinds.OfName(@"C:\some.folder\Report.final.Pdf"));
        Assert.Equal(FileKind.Code, FileKinds.OfName("/home/me/x.d/main.rs"));
        Assert.Equal(FileKind.Archive, FileKinds.OfName("a.tar.gz"));
        Assert.Equal(FileKind.Other, FileKinds.OfName("README"));
        Assert.Equal(FileKind.Other, FileKinds.OfName(".gitignore"));
        Assert.Equal(FileKind.Other, FileKinds.OfName("folder.with.dot/README"));
        Assert.Equal(FileKind.Other, FileKinds.OfName("name."));
        Assert.Equal(FileKind.Other, FileKinds.OfName("what.isthis"));
        Assert.Equal(FileKind.Other, FileKinds.OfName(""));
        Assert.Equal(FileKind.Other, FileKinds.OfName(null!));
    }

    [Fact]
    public async Task Biggest_files_come_from_the_index()
    {
        using var data = new TempFolder("data");
        using TempFolder tree = Tree();
        using SearchEngine engine = await EngineTests.Started(data, null, tree.Path);

        Assert.Equal(["big.bin", "mid.bin"], engine.BiggestFiles(2).Select(r => r.Name));
        Assert.Equal([5000L, 3000L], engine.BiggestFiles(2).Select(r => r.Size));
        Assert.Equal(["deep.bin", "small.txt"], engine.BiggestFiles(10, tree.Sub("c")).Select(r => r.Name));
        Assert.Equal(4, engine.BiggestFiles(100).Count);
        Assert.Empty(engine.BiggestFiles(5, tree.Sub("nope")));
        Assert.Empty(engine.BiggestFiles(0));
    }

    [Fact]
    public async Task Folder_sizes_are_the_sum_of_everything_below()
    {
        using var data = new TempFolder("data");
        using TempFolder tree = Tree();
        using SearchEngine engine = await EngineTests.Started(data, null, tree.Path);

        IReadOnlyList<FolderSize> top = engine.FolderSizes(tree.Path);
        Assert.Equal(["a", "c"], top.Select(f => f.Name));
        Assert.Equal([8000L, 710L], top.Select(f => f.Size));
        Assert.Equal([2, 2], top.Select(f => f.Files));
        Assert.All(top, f => Assert.True(f.IsFolder));

        IReadOnlyList<FolderSize> inA = engine.FolderSizes(tree.Sub("a"));
        Assert.Equal(["big.bin", "b"], inA.Select(f => f.Name));
        Assert.Equal([5000L, 3000L], inA.Select(f => f.Size));
        Assert.False(inA[0].IsFolder);
        Assert.Equal(tree.Sub("a", "big.bin"), inA[0].Path);
        Assert.Empty(engine.FolderSizes(tree.Sub("nope")));

        Assert.Equal(["a", "b", "c"], engine.BiggestFolders(3, tree.Path).Select(f => f.Name)); // any depth, not only directly inside
        Assert.Equal(8710, engine.BiggestFolders(1).Single().Size); // the root itself
        Assert.Equal(["d", "e"], engine.BiggestFolders(5, tree.Sub("c")).Select(f => f.Name));
    }

    [Fact]
    public async Task Find_and_FolderSize_answer_for_an_exact_path()
    {
        using var data = new TempFolder("data");
        using TempFolder tree = Tree();
        using SearchEngine engine = await EngineTests.Started(data, null, tree.Path);

        SearchRow folder = engine.Find(tree.Sub("a"))!;
        Assert.True(folder.IsFolder);
        Assert.Equal("a", folder.Name);
        Assert.Equal(tree.Path, folder.Folder);
        Assert.Equal(8000, folder.Size);
        Assert.Equal(8000, engine.Find(tree.Sub("a") + Path.DirectorySeparatorChar)!.Size);

        SearchRow file = engine.Find(tree.Sub("a", "big.bin"))!;
        Assert.False(file.IsFolder);
        Assert.Equal(5000, file.Size);
        Assert.Equal(tree.Sub("a", "big.bin"), file.Path);

        Assert.Equal(8710, engine.Find(tree.Path)!.Size);
        Assert.Null(engine.Find(tree.Sub("nope")));
        Assert.Null(engine.Find(""));
        Assert.Null(engine.Find("\0bad"));

        Assert.Equal(8710, engine.FolderSize(tree.Path));
        Assert.Equal(3000, engine.FolderSize(tree.Sub("a", "b")));
        Assert.Equal(700, engine.FolderSize(tree.Sub("c", "d")));
        Assert.Null(engine.FolderSize(tree.Sub("a", "big.bin")));
        Assert.Null(engine.FolderSize(tree.Sub("nope")));

        // The sizes follow the index.
        tree.File("c/d/more.bin", new string('x', 300));
        engine.Rescan(true);
        await engine.WhenIdleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1000, engine.FolderSize(tree.Sub("c", "d")));
        Assert.Equal(9010, engine.Find(tree.Path)!.Size);
    }

    [Fact]
    public async Task Search_can_be_limited_to_a_folder_given_as_a_full_path()
    {
        using var data = new TempFolder("data");
        using var tree = new TempFolder("tree with blank");
        tree.File("My Folder (1)/sub dir/report.txt");
        tree.File("My Folder (1)/report-top.txt");
        tree.File("My Folder (1)/other.txt");
        tree.File("Other/report.txt");
        tree.File("My Folder (1) copy/report.txt");
        using SearchEngine engine = await EngineTests.Started(data, null, tree.Path);
        string folder = tree.Sub("My Folder (1)");
        var byPath = new SearchOptions { Sort = SortBy.Path, Count = 100 };

        List<string> Relative(SearchResults results) =>
            results.Rows.Select(r => Path.GetRelativePath(folder, r.Path).Replace('\\', '/')).OrderBy(x => x, StringComparer.Ordinal).ToList();

        Assert.Equal(["report-top.txt", "sub dir/report.txt"], Relative(engine.Search(new SearchQuery { Text = "report", InFolder = folder }, byPath)));
        Assert.Equal(["report-top.txt", "sub dir/report.txt"],
            Relative(engine.Search(new SearchQuery { Text = "report", InFolder = folder + Path.DirectorySeparatorChar }, byPath)));
        // No text at all: everything below the folder, not the folder itself.
        Assert.Equal(["other.txt", "report-top.txt", "sub dir", "sub dir/report.txt"], Relative(engine.Search(new SearchQuery { InFolder = folder }, byPath)));
        // The same typed into the box.
        Assert.Equal(["report-top.txt", "sub dir/report.txt"], Relative(engine.Search($"report in:\"{folder}\"", byPath)));
        // A folder that is not indexed gives nothing rather than everything.
        Assert.Equal(0, engine.Search(new SearchQuery { Text = "report", InFolder = tree.Sub("missing") }).Total);
        // The whole root.
        Assert.Equal(4, engine.Search(new SearchQuery { Text = "report", InFolder = tree.Path }).Total);
    }

    [Fact]
    public async Task Duplicates_are_found_by_content()
    {
        using var data = new TempFolder("data");
        using var tree = new TempFolder("tree");
        byte[] big = new byte[200_000];
        new Random(7).NextBytes(big);
        Directory.CreateDirectory(tree.Sub("one"));
        Directory.CreateDirectory(tree.Sub("two"));
        File.WriteAllBytes(tree.Sub("one", "a.bin"), big);
        File.WriteAllBytes(tree.Sub("two", "a-copy.bin"), big);
        byte[] middle = (byte[])big.Clone();
        middle[100_000] ^= 1; // same size, same first and last 64 KB
        File.WriteAllBytes(tree.Sub("two", "a-middle.bin"), middle);
        byte[] end = (byte[])big.Clone();
        end[^1] ^= 1;
        File.WriteAllBytes(tree.Sub("two", "a-end.bin"), end);
        tree.File("one/small1.txt", "hello");
        tree.File("two/small2.txt", "hello");
        tree.File("two/small3.txt", "hellp");
        tree.File("one/empty1", "");
        tree.File("two/empty2", "");
        bool linked = HardLink.TryCreate(tree.Sub("one", "a.bin"), tree.Sub("one", "a-link.bin"));
        using SearchEngine engine = await EngineTests.Started(data, null, tree.Path);

        var stages = new List<DuplicateStage>();
        var progress = new Progress(stages);
        IReadOnlyList<DuplicateGroup> groups = await engine.FindDuplicatesAsync([tree.Path], null, progress, TestContext.Current.CancellationToken);

        Assert.Equal(2, groups.Count);
        Assert.Equal(200_000, groups[0].Size); // most wasted first
        Assert.Equal(2, groups[0].Paths.Count); // the hard link is the same file, not a copy
        Assert.Contains(tree.Sub("two", "a-copy.bin"), groups[0].Paths);
        Assert.Contains(groups[0].Paths, p => p == tree.Sub("one", "a.bin") || (linked && p == tree.Sub("one", "a-link.bin")));
        Assert.Equal(200_000, groups[0].WastedBytes);
        Assert.Equal([tree.Sub("one", "small1.txt"), tree.Sub("two", "small2.txt")], groups[1].Paths);
        Assert.Equal(DuplicateStage.Done, stages[^1]);
        Assert.Contains(DuplicateStage.Sizes, stages);

        // Only one folder: its files have no twin there.
        Assert.Empty(await engine.FindDuplicatesAsync([tree.Sub("one")], null, null, TestContext.Current.CancellationToken));
        // Two folders named separately are one search.
        Assert.Equal(2, (await engine.FindDuplicatesAsync([tree.Sub("one"), tree.Sub("two")], null, null, TestContext.Current.CancellationToken)).Count);
        Assert.Single(await engine.FindDuplicatesAsync([tree.Path], new DuplicateOptions { MinSize = 1000 }, null, TestContext.Current.CancellationToken));
        Assert.Empty(await engine.FindDuplicatesAsync([tree.Sub("nope")], null, null, TestContext.Current.CancellationToken));

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => engine.FindDuplicatesAsync([tree.Path], null, null, cancelled.Token));

        // Nothing was deleted or changed.
        Assert.Equal(linked ? 10 : 9, Directory.EnumerateFiles(tree.Path, "*", SearchOption.AllDirectories).Count());
    }

    [Fact]
    public async Task A_file_that_changed_since_the_scan_is_not_called_a_duplicate()
    {
        using var data = new TempFolder("data");
        using var tree = new TempFolder("tree");
        tree.File("a.txt", "same text");
        tree.File("b.txt", "same text");
        tree.File("c.txt", "same text");
        using SearchEngine engine = await EngineTests.Started(data, null, tree.Path);
        File.WriteAllText(tree.Sub("b.txt"), "other txt"); // same length, other content; the index does not know yet
        File.Delete(tree.Sub("c.txt"));

        Assert.Empty(await engine.FindDuplicatesAsync([tree.Path], null, null, TestContext.Current.CancellationToken));
    }

    // Progress<T> posts to a thread pool; this one records at once so the test can look right away.
    private sealed class Progress(List<DuplicateStage> stages) : IProgress<DuplicateProgress>
    {
        public void Report(DuplicateProgress value)
        {
            lock (stages) stages.Add(value.Stage);
        }
    }
}
