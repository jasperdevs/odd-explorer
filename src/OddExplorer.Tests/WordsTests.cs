using OddExplorer.Services;
using OddExplorer.UI;
using OddExplorer.Engine;
using OddSnap.Services;
using Xunit;

namespace OddExplorer.Tests;

public class WordsTests
{
    public WordsTests() => AppThread.Run(() => LocalizationService.ApplyCurrentCulture("en"));

    [Fact]
    public void SizesReadLikeInTheFileManager()
    {
        long step = OperatingSystem.IsWindows() ? 1024 : 1000;
        Assert.Equal("0 bytes", Words.Size(0));
        Assert.Equal("1 byte", Words.Size(1));
        Assert.Equal("999 bytes", Words.Size(999));
        Assert.Equal("1 KB", Words.Size(step));
        Assert.Equal("1.5 MB", Words.Size(step * step * 3 / 2));
        Assert.Equal("20 GB", Words.Size(step * step * step * 20));
        Assert.EndsWith("PB", Words.Size(long.MaxValue));
    }

    [Fact]
    public void DatesAreAsShortAsTheyCanBe()
    {
        var now = new DateTime(2026, 6, 15, 18, 0, 0);
        Assert.Equal("Yesterday", Words.Date(now.AddDays(-1).ToUniversalTime(), now));
        Assert.Equal("1 Mar", Words.Date(new DateTime(2026, 3, 1, 12, 0, 0).ToUniversalTime(), now));
        Assert.Equal("1 Mar 2019", Words.Date(new DateTime(2019, 3, 1, 12, 0, 0).ToUniversalTime(), now));
        Assert.Equal("", Words.Date(DateTime.MinValue, now));
        Assert.Contains(":", Words.Date(now.AddHours(-3).ToUniversalTime(), now));
    }

    [Fact]
    public void LongWaysKeepTheirBeginningAndEnd()
    {
        string place = Words.Place(string.Join(Path.DirectorySeparatorChar, "Q:", "a", "b", "c", "d", "e", "f", "g"));
        Assert.StartsWith("Q:", place);
        Assert.EndsWith("e › f › g", place);
        Assert.Contains("…", place);
    }

    [Fact]
    public void FiltersBecomeAQuery()
    {
        var now = new DateTime(2026, 6, 15, 18, 0, 0);
        var query = new Filters { Kind = FileKind.Picture, Changed = WhenChanged.Week, Size = HowBig.Medium }.ToQuery("lake", now);
        Assert.Equal(("lake", FileKind.Picture), (query.Text, query.Kind));
        Assert.Equal(new DateTime(2026, 6, 9), query.ModifiedFrom);
        Assert.Equal((1024 * 1024L, 100 * 1024 * 1024L), (query.MinSize, query.MaxSize));
        var inside = new Filters { InsideFiles = true }.ToQuery(" oak boards ", now);
        Assert.Equal(("", "oak boards"), (inside.Text, inside.Content));
        Assert.Equal(new DateTime(2025, 6, 15), new Filters { Changed = WhenChanged.Older }.ToQuery("", now).ModifiedBefore);
    }

    [Fact]
    public void NothingTypedShowsTheNewestFirst()
    {
        Assert.Equal((SortBy.Modified, true), (new Filters().ToOptions("", 10).Sort, new Filters().ToOptions("", 10).Descending));
        Assert.Equal(SortBy.Relevance, new Filters().ToOptions("a", 10).Sort);
        Assert.False(new Filters { Sort = SortBy.Name }.ToOptions("a", 10).Descending);
    }
}
