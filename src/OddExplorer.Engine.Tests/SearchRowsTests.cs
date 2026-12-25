namespace OddExplorer.Engine.Tests;

/// <summary>
/// The search itself is Rust's (core/engine/src/search.rs). What it finds and in which order is in SearchTests.
/// Here is what is between it and the app: rows by number, a search that is stopped, a long list.
/// </summary>
public class SearchRowsTests
{
    private static readonly DateTime s_now = new(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc);

    private static FakeIndex MadeUp(int files)
    {
        var ix = new FakeIndex(caseSensitive: false);
        string[] words = ["report", "invoice", "holiday", "letter", "budget", "notes"];
        var changes = new CoreIndex.Changes();
        var folders = new List<int>();
        for (int i = 0; i < 20; i++) folders.Add(ix.AddIn(ix.RootId, $"folder {i}", 0, 0, (ushort)(F.Folder | F.Listed)));
        for (int i = 0; i < files; i++)
            changes.Add(folders[i % folders.Count], $"{words[i % words.Length]} {words[i / 7 % words.Length]} {i}.txt", i, 1000 + i, 0);
        ix.Index.Do(changes);
        return ix;
    }

    private static string Line(SearchRow row) => $"{row.Path} | {row.Size} | {row.ModifiedUtc.Ticks} | {row.Flags} | {row.Kind}";

    [Fact]
    public void Rows_by_number_say_when_an_entry_is_gone()
    {
        FakeIndex ix = MadeUp(3000);
        using CoreIndex index = ix.Index;
        ParsedQuery parsed = QueryParser.Parse("report", s_now);
        CoreIndex.Found found = index.Search(parsed, new SearchOptions { Count = 20 }, 2, s_now);
        Assert.Equal(20, found.Rows.Length);
        Assert.DoesNotContain(found.Rows, row => row.IsGone);
        Assert.All(found.Rows, row => Assert.NotEmpty(row.NameMatches));

        // One of them leaves the index: its row says so, the others stay.
        int gone = Array.FindIndex(found.Rows, row => !row.IsFolder);
        index.Do(new CoreIndex.Changes().Remove(found.Best[gone]));
        SearchRow[] rows = index.Show(found.Epoch, found.Best.AsSpan(0, 20), CoreIndex.Needles(parsed));
        Assert.True(rows[gone].IsGone);
        Assert.Equal(found.Rows.Where((_, i) => i != gone).Select(Line), rows.Where((_, i) => i != gone).Select(Line));
        // A number that is none, and ones that are far too big.
        Assert.All(index.Show(found.Epoch, [-1, int.MaxValue, index.Now().Count]), row => Assert.True(row.IsGone));
        // After the entries got new numbers, the old numbers mean nothing.
        Assert.Equal(1, index.Do(new CoreIndex.Changes().Compact())[0]);
        Assert.All(index.Show(found.Epoch, found.Best.AsSpan(0, 20)), row => Assert.True(row.IsGone));
        CoreIndex.Found again = index.Search(parsed, new SearchOptions { Count = 20 }, 2, s_now);
        Assert.Equal(found.Total - 1, again.Total);
        Assert.NotEqual(found.Epoch, again.Epoch);
    }

    [Fact]
    public async Task A_search_that_is_stopped_gives_all_or_nothing()
    {
        FakeIndex ix = MadeUp(40_000);
        using CoreIndex index = ix.Index;
        ParsedQuery parsed = QueryParser.Parse("e", s_now);
        int all = index.Search(parsed, new SearchOptions(), 4, s_now).Total;
        Assert.True(all > 1000);
        // Stopped before it began.
        using var stopped = new CancellationTokenSource();
        stopped.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => index.Search(parsed, new SearchOptions(), 4, s_now, cancel: stopped.Token));
        // Stopped at some moment while it runs, as the next key does: it ends with everything or with nothing.
        int ended = 0, given = 0;
        for (int round = 0; round < 60; round++)
        {
            using var stop = new CancellationTokenSource();
            Task<int> search = Task.Run(() => index.Search(parsed, new SearchOptions { Sort = SortBy.Name }, 4, s_now, cancel: stop.Token).Total);
            if (round % 3 > 0) await Task.Delay(TimeSpan.FromMilliseconds(round % 7 * 0.3), TestContext.Current.CancellationToken);
            stop.Cancel();
            try
            {
                Assert.Equal(all, await search);
                given++;
            }
            catch (OperationCanceledException)
            {
                ended++;
            }
        }
        Assert.Equal(60, ended + given);
        // And the next one works as if nothing had been.
        Assert.Equal(all, index.Search(parsed, new SearchOptions(), 4, s_now).Total);
    }

    [Fact]
    public void A_long_list_gives_every_part_of_itself_in_one_order()
    {
        FakeIndex ix = MadeUp(30_000);
        using CoreIndex index = ix.Index;
        foreach (SortBy sort in new[] { SortBy.Relevance, SortBy.Name, SortBy.Size })
        {
            // The whole list at once, from a search that was asked for all of it.
            List<string> whole = ix.Run("txt", new SearchOptions { Sort = sort, Count = int.MaxValue }).Rows.Select(Line).ToList();
            Assert.Equal(30_000, whole.Count);
            Assert.Equal(30_000, whole.Distinct().Count());
            // And piece by piece, the way somebody scrolls and jumps: the beginning, the middle of the best (from
            // there on the whole order is made beside), past them, the end, and back.
            SearchResults list = ix.Run("txt", new SearchOptions { Sort = sort, Count = 50 });
            Assert.Equal(whole.Take(50), list.Rows.Select(Line));
            foreach ((int first, int count) in new[] { (0, 80), (480, 60), (900, 300), (29_990, 100), (15_000, 7), (990, 20), (0, 3), (1000, 1) })
                Assert.Equal(whole.Skip(first).Take(count), list.GetRows(first, count).Select(Line));
            // Somebody who goes straight to the end.
            SearchResults other = ix.Run("txt", new SearchOptions { Sort = sort, Count = 50 });
            Assert.Equal(whole.Skip(29_950), other.GetRows(29_950, 50).Select(Line));
            Assert.Equal(whole.Skip(100).Take(5), other.GetRows(100, 5).Select(Line));
        }
        // The entries get new numbers while a list is shown: it says of every row that it is gone, also of those
        // whose order was not made yet.
        SearchResults old = ix.Run("txt", new SearchOptions { Count = 50 });
        index.Do(new CoreIndex.Changes().Remove(ix.Find(ix.RootId, "folder 3")).Compact());
        Assert.All(old.GetRows(0, 20), row => Assert.True(row.IsGone));
        Assert.All(old.GetRows(5000, 20), row => Assert.True(row.IsGone));
        // And a list of an engine that was closed.
        SearchResults last = ix.Run("txt", new SearchOptions { Count = 50 });
        index.Dispose();
        Assert.All(last.GetRows(0, 20), row => Assert.True(row.IsGone));
        Assert.All(last.GetRows(5000, 20), row => Assert.True(row.IsGone));
        Assert.Equal(20, last.GetRows(5000, 20).Count);
    }
}
