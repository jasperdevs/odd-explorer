using System.Diagnostics;
using System.Windows;
using OddExplorer.Explorer;
using OddExplorer.Files;
using OddExplorer.Shell;
using Xunit;

namespace OddExplorer.Tests;

/// <summary>The columns: their width, their order, and those that need a look into the files.</summary>
public class ColumnTests
{
    private static void With(string folder, Action<ExplorerWindow, MadeUpFiles> test, Action<MadeUpFiles>? before = null) => AppThread.Run(() =>
    {
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        using var files = new MadeUpFiles();
        ItemFacts.Forget();
        before?.Invoke(files);
        var window = new ExplorerWindow(files.Space, [Location.Folder(files.PathOf(folder))]) { Width = 1300 };
        window.Show();
        try
        {
            AppThread.Until(() => window.Active.Items.Count > 0, "The folder stayed empty.");
            AppThread.Settle();
            test(window, files);
        }
        finally
        {
            window.Close();
            ItemFacts.Reader = FileFacts.ForColumns;
            AppThread.Settle();
        }
    });

    private static SortKey[] Keys(ExplorerWindow window) => [.. window.Active.Items.Header.Shown.Select(column => column.Key)];
    private static double WidthOf(ExplorerWindow window, SortKey key) => window.Active.Items.Header.Shown.First(column => column.Key == key).Width;

    [Fact]
    public void WidthsAndOrderBelongToTheFolder() => With("Documents/Taxes", (window, files) =>
    {
        var header = window.Active.Items.Header;
        header.MoveTo(SortKey.Size, 1);
        AppThread.Until(() => Keys(window) is [SortKey.Name, SortKey.Size, SortKey.Modified, SortKey.Kind], "The size is not the first one.");
        header.MoveTo(SortKey.Size, 3);
        AppThread.Until(() => Keys(window) is [SortKey.Name, SortKey.Modified, SortKey.Size, SortKey.Kind], "The size is not before the kind.");
        header.Choose(SortKey.Created);
        AppThread.Until(() => Keys(window) is [SortKey.Name, SortKey.Modified, SortKey.Created, SortKey.Size, SortKey.Kind], "The new column has the wrong place.");
        header.Choose(SortKey.Created);
        AppThread.Settle();
        double before = WidthOf(window, SortKey.Kind);
        header.FitTo([SortKey.Kind]);
        AppThread.Settle();
        double fitted = WidthOf(window, SortKey.Kind);
        Assert.NotEqual(before, fitted);
        var kept = files.Space.Memory.For(files.PathOf("Documents/Taxes"));
        Assert.Equal([SortKey.Modified, SortKey.Size, SortKey.Kind], kept.Columns);
        Assert.Equal((int)fitted, kept.Widths[SortKey.Kind]);

        window.Active.Go(Location.Folder(files.PathOf("Documents/Garden")));
        AppThread.Until(() => window.Active.Folder == files.PathOf("Documents/Garden") && window.Active.Items.Count == 1, "The other folder did not open.");
        Assert.Equal([SortKey.Name, SortKey.Modified, SortKey.Kind, SortKey.Size], Keys(window));
        window.Active.Back();
        AppThread.Until(() => Keys(window)[2] == SortKey.Size, "The order was forgotten.");
        Assert.Equal(fitted, WidthOf(window, SortKey.Kind));
    });

    [Fact]
    public void FittedColumnsShowTheirWholeText() => With("Documents/Taxes", (window, files) =>
    {
        window.Active.Items.Header.FitAll();
        AppThread.Settle();
        foreach (var key in Keys(window).Skip(1))
            foreach (var item in window.Active.Items.Items)
            {
                var text = new System.Windows.Controls.TextBlock { Text = RowCell.TextOf(item, key), FontSize = SmallText, FontFamily = window.FontFamily };
                text.Measure(new Size(1000, 100));
                Assert.True(text.DesiredSize.Width <= WidthOf(window, key) - 16 + 0.5, $"{key}: {text.Text}");
            }

        Assert.True(window.Press(System.Windows.Input.Key.Add, System.Windows.Input.ModifierKeys.Control));
    });

    private static double SmallText => OddSnap.Presentation.Sizes.SmallText;

    [Fact]
    public void ManyColumnsGetNarrowBeforeOneGoes() => With("Documents/Taxes", (window, files) =>
    {
        var header = window.Active.Items.Header;
        header.Show(new ViewSettings { Columns = [SortKey.Modified, SortKey.Kind, SortKey.Size, SortKey.Artist] }, folders: false);
        header.Fit(700);
        Assert.Equal(5, header.Shown.Count);
        Assert.InRange(header.NameWidth, 230, 240);
        header.Fit(420);
        Assert.DoesNotContain(header.Shown, column => column.Key == SortKey.Kind);
        foreach (double room in (double[])[300, 420, 555, 700, 900, 1500])
        {
            header.Fit(room);
            Assert.Equal(room, header.Shown.Sum(column => column.Width), 0.01);
            Assert.True(header.NameWidth >= OddExplorer.Explorer.ColumnHeader.LeastName);
        }
    });

    [Fact]
    public void WhatIsInsideComesWhenItIsSeen() => With("Pictures/2026 Lake trip", (window, files) =>
    {
        var asked = new List<string>();
        ItemFacts.Reader = (path, system, ct) => { lock (asked) asked.Add(path); return FileFacts.ForColumns(path, system, ct); };
        window.Active.Use(new ViewSettings());
        AppThread.Wait(200);
        Assert.Empty(asked); // nobody wants to know
        window.Active.Use(new ViewSettings { Columns = [SortKey.Pixels, SortKey.Kind] });
        AppThread.Until(() => window.Active.Items.Items.All(item => item.Facts is { Width: > 0 }), "The pixels did not come.");
        AppThread.Settle();
        var picture = window.Active.Items.Items[0];
        Assert.Equal($"{picture.Facts!.Width} × {picture.Facts.Height}", RowCell.TextOf(picture, SortKey.Pixels));
        Assert.Equal(2, asked.Count);
        string tip = ItemCell.TipOf(picture, folders: false);
        Assert.StartsWith(picture.Name + "\n", tip);
        Assert.Contains($"{picture.Facts.Width} × {picture.Facts.Height}", tip.Split('\n')[1]);
        Assert.Equal(4, tip.Split('\n').Length);
    });

    [Fact]
    public void FilesWithoutAnAnswerComeLastInBothDirections()
    {
        Arranger.Copy Song(string name, string? artist, int seconds) => new(new Item("x", new Entry(name, 1, 1, 1, 0)), new Entry(name, 1, 1, 1, 0), 1, new ColumnFacts(null, seconds, 0, 0, artist, null));
        Arranger.Copy[] all = [Song("a", null, 0), Song("b", "Moreau", 200), Song("c", "Adler", 90), Song("d", "Moreau", 100)];
        string[] By(SortKey key, bool descending) => [.. Arranger.Arrange(all, new ViewSettings { Sort = key, Descending = descending }, true, true, DateTime.UtcNow).Items.Select(item => item.Name)];
        Assert.Equal(["c", "b", "d", "a"], By(SortKey.Artist, false));
        Assert.Equal(["b", "d", "c", "a"], By(SortKey.Artist, true));
        Assert.Equal(["c", "d", "b", "a"], By(SortKey.Length, false));
        Assert.Equal(["b", "d", "c", "a"], By(SortKey.Length, true));
        Assert.True(new ViewSettings().SortBy(SortKey.Taken).Descending);
        Assert.False(new ViewSettings().SortBy(SortKey.Artist).Descending);
        Assert.Equal("1:02:09", ItemFacts.Time(3729));
        Assert.Equal("3:05", ItemFacts.Time(185));
    }

    [Fact]
    public void SortingBySlowFilesShowsHowFarItIs() => With("Documents/Taxes", (window, files) =>
    {
        ItemFacts.Reader = (path, _, _) =>
        {
            Thread.Sleep(40);
            return new ColumnFacts(null, int.Parse(Path.GetFileNameWithoutExtension(path)[5..]) % 17 + 1, 0, 0, null, null);
        };
        string folder = Directory.CreateDirectory(Path.Combine(files.Home, "Songs")).FullName;
        for (int i = 0; i < 80; i++)
            File.WriteAllText(Path.Combine(folder, $"Song {i}.mp3"), "x");
        var pane = window.Active;
        pane.Go(Location.Folder(folder));
        AppThread.Until(() => pane.Folder == folder && pane.Items.Count == 80, "The songs are not there.");
        var before = pane.Items.Items.ToArray();
        pane.Use(pane.View.SortBy(SortKey.Length));
        AppThread.Until(() => pane.FactsRead is > 0 and < 100, "Nothing says how far it is.");
        Assert.Equal(before, pane.Items.Items); // nothing jumps meanwhile
        Assert.Equal(pane.FactsRead, pane.Items.Header.Reading);
        AppThread.Until(() => pane.FactsRead is null, "It never ends.");
        AppThread.Settle();
        Assert.Equal(17, pane.Items.Items[0].Facts!.Seconds);
        Assert.Equal(pane.Items.Items.Select(item => item.Facts!.Seconds).OrderDescending(), pane.Items.Items.Select(item => item.Facts!.Seconds));

        // Leaving stops it.
        ItemFacts.Forget();
        int read = 0;
        ItemFacts.Reader = (_, _, _) => { Interlocked.Increment(ref read); Thread.Sleep(40); return ColumnFacts.None; };
        pane.Refresh();
        for (int i = 0; i < 80; i++)
            File.WriteAllText(Path.Combine(folder, $"Song {i}.mp3"), "longer now");
        AppThread.Until(() => read > 4, "The changed files were not read.");
        pane.Go(Location.Folder(files.PathOf("Documents")));
        AppThread.Wait(200);
        int then = read;
        AppThread.Wait(400);
        Assert.InRange(read, then, then + 1);
    });

    [Fact]
    public void FiftyThousandFilesDoNotFreezeTheWindow()
    {
        var output = TestContext.Current.TestOutputHelper;
        TreeTests.EveryTime(() => AppThread.Run(() => Sort50000(line => output?.WriteLine(line))));
    }

    private static void Sort50000(Action<string> say)
    {
        // The folder is made up: writing 50,000 files says nothing about the sorting.
        ItemFacts.Forget();
        ItemFacts.Reader = (path, _, _) => new ColumnFacts(null, path.GetHashCode() & 0xFFFF, 0, 0, null, null);
        try
        {
            Item[] items = [.. Enumerable.Range(0, 50_000).Select(i => new Item("x", new Entry($"Song {i}.mp3", 5, i, i, 0)))];
            var clock = Stopwatch.StartNew();
            int read = 0;
            var sorting = Arranger.ByFacts(items, new ViewSettings { Sort = SortKey.Length }, CancellationToken.None, done => Volatile.Write(ref read, done));
            long started = clock.ElapsedMilliseconds, longest = 0;
            while (!sorting.IsCompleted)
            {
                long before = clock.ElapsedMilliseconds;
                AppThread.Settle();
                longest = Math.Max(longest, clock.ElapsedMilliseconds - before);
                Thread.Sleep(2);
            }

            Assert.Equal(50_000, sorting.Result!.Items.Length);
            say($"50,000 files by length: {clock.ElapsedMilliseconds} ms, started in {started} ms, the window waited {longest} ms at most");
            Assert.InRange(started, 0, 500);
            Assert.InRange(longest, 0, 500);
        }
        finally
        {
            ItemFacts.Reader = FileFacts.ForColumns;
        }
    }

    [Fact]
    public void SearchResultsAreSortedByWhatIsInside() => With("Pictures", (window, files) =>
    {
        ItemFacts.Reader = (path, _, _) => new ColumnFacts(null, 0, Path.GetFileName(path).Length, 1, null, null);
        window.SearchBox.Text = "png";
        AppThread.Until(() => window.Active.Place.Kind == PageKind.Search && window.Active.Items.Count > 2, "Nothing was found.");
        window.Active.Use(window.Active.View with { Sort = SortKey.Pixels, Descending = false, Columns = [SortKey.Pixels] });
        AppThread.Until(() => window.Active.Items.View.Sort == SortKey.Pixels && window.Active.Items.Items.Where(item => item.Facts is { Width: > 0 }).Select(item => item.Facts!.Width).ToArray() is { Length: > 1 } widths && widths.SequenceEqual(widths.Order()), "They are not in order.");
        Assert.Equal([SortKey.Name, SortKey.Folder, SortKey.Pixels], Keys(window));
    });
}
