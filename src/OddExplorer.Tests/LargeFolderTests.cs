using System.Diagnostics;
using System.Text;
using OddExplorer.Explorer;
using Xunit;

namespace OddExplorer.Tests;

/// <summary>
/// One folder with very many files, in the window. 2,000 by default. With ODDEXPLORER_MEASURE=&lt;a file for the result&gt; there are
/// 100,000, everything is done five times, and the file gets the middle times for docs-internal/SPEED.md.
/// </summary>
public class LargeFolderTests
{
    private static readonly string? Result = Environment.GetEnvironmentVariable("ODDEXPLORER_MEASURE");

    [Theory]
    [InlineData(3)]
    [InlineData(4_000)]
    [InlineData(50_021)]
    public void PartsAreJoinedInOrder(int count)
    {
        var random = new Random(count);
        List<int> numbers = [.. Enumerable.Range(0, count).Select(_ => random.Next(count / 2))];
        List<int> expected = [.. numbers.Order()];
        Assert.Equal(expected, Arranger.Sorted(numbers, (a, b) => a.CompareTo(b)));
    }

    [Fact]
    public void OpensSortsAndScrolls() => AppThread.Run(() =>
    {
        int count = Result is null ? 2_000 : 100_000, rounds = Result is null ? 1 : 5;
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        using var files = new MadeUpFiles();
        string folder = Directory.CreateDirectory(Path.Combine(files.Home, "Many")).FullName;
        string[] kinds = [".txt", ".jpg", ".pdf", ".cs", ".mp3"];
        for (int i = 0; i < count; i++)
            File.Create(Path.Combine(folder, $"File {(i * 7919L) % count} of many{kinds[i % kinds.Length]}")).Dispose();

        var window = new ExplorerWindow(files.Space, [Location.Folder(files.PathOf("Documents"))]);
        window.Show();
        AppThread.Until(() => window.Active.Items.Count > 0, "The folder stayed empty.");
        var times = new Dictionary<string, List<double>>();
        void Measure(string what, Action start, Func<bool> done)
        {
            AppThread.Settle();
            var clock = Stopwatch.StartNew();
            start();
            while (!done() && clock.Elapsed < TimeSpan.FromSeconds(60))
                AppThread.Settle();
            window.UpdateLayout();
            Assert.True(done(), "Not done after a minute: " + what);
            if (!times.TryGetValue(what, out var all))
                times[what] = all = [];
            all.Add(clock.Elapsed.TotalMilliseconds);
        }

        var pane = window.Active;
        for (int round = 0; round < rounds; round++)
        {
            Measure("Open the folder, all lines there", () => pane.Go(Location.Folder(folder)), () => pane.Folder == folder && pane.Items.Count == count);
            Assert.InRange(pane.Items.Cells.Count(), 1, 200); // only what can be seen exists
            Assert.Equal("File 0 of many" + kinds[0], pane.Items.Items[0].Name);
            Measure("Sort by size", () => pane.Use(pane.Items.View with { Sort = SortKey.Size }), () => pane.Items.View.Sort == SortKey.Size);
            Measure("Sort by name again", () => pane.Use(pane.Items.View with { Sort = SortKey.Name }), () => pane.Items.View.Sort == SortKey.Name);
            Measure("Jump to the end", () => pane.Items.ScrollTo(count - 1, center: false), () => pane.Items.Place > 0);
            double step = pane.Items.Place / 100;
            for (int i = 0; i < 100; i++)
                Measure("One step of scrolling, 1,000 files on", () => pane.Items.ScrollToOffset(step * i), () => true);
            Measure("Choose all", pane.Items.SelectAll, () => pane.Items.Chosen.Count == count);
            pane.Items.SelectNone();
            Measure("Back to a small folder", () => pane.Go(Location.Folder(files.PathOf("Documents"))), () => pane.Folder == files.PathOf("Documents") && pane.Items.Count is > 0 and < 100);
        }

        window.Close();
        AppThread.Settle();
        if (Result is null)
            return;
        var lines = new StringBuilder($"{count} files, {rounds} times, {Environment.OSVersion}, {Environment.ProcessorCount} processors\n");
        foreach (var (what, all) in times)
        {
            all.Sort();
            lines.Append($"{what}: {all[all.Count / 2]:0.0} ms (most {all[^1]:0.0} ms)\n");
        }

        File.AppendAllText(Result, lines.ToString());
    }, minutes: 15); // making 100,000 files alone can take minutes
}
