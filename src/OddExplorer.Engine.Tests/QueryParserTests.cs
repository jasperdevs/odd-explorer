namespace OddExplorer.Engine.Tests;

public class QueryParserTests
{
    private static readonly DateTime Now = new(2026, 6, 15, 14, 30, 0, DateTimeKind.Local);
    private static ParsedQuery P(string text) => QueryParser.Parse(text, Now);
    private static DateTime Local(int y, int m, int d) => new DateTime(y, m, d, 0, 0, 0, DateTimeKind.Local).ToUniversalTime();

    [Fact]
    public void Words_phrases_excludes_wildcards_paths()
    {
        ParsedQuery q = P("report  2024 \"exact phrase\" -draft *.tmp img_????.jpg docs/tax -\"not this\"");
        Assert.Equal(
            [
                new QueryTerm("report", TermKind.Word, false), new QueryTerm("2024", TermKind.Word, false),
                new QueryTerm("exact phrase", TermKind.Phrase, false), new QueryTerm("draft", TermKind.Word, true),
                new QueryTerm("*.tmp", TermKind.Wildcard, false), new QueryTerm("img_????.jpg", TermKind.Wildcard, false),
                new QueryTerm("docs/tax", TermKind.Path, false), new QueryTerm("not this", TermKind.Phrase, true),
            ], q.Terms);
        Assert.False(q.HasFilters);
    }

    [Theory]
    [InlineData("kind:picture", FileKind.Picture)]
    [InlineData("kind:folder", FileKind.Folder)]
    [InlineData("kind:document", FileKind.Document)]
    [InlineData("kind:video", FileKind.Video)]
    [InlineData("kind:audio", FileKind.Audio)]
    [InlineData("kind:archive", FileKind.Archive)]
    [InlineData("kind:code", FileKind.Code)]
    [InlineData("kind:app", FileKind.App)]
    [InlineData("kind:other", FileKind.Other)]
    [InlineData("KIND:Pictures", FileKind.Picture)]
    public void Kind(string text, FileKind kind)
    {
        ParsedQuery q = P(text);
        Assert.Equal([kind], q.Kinds);
        Assert.Empty(q.Terms);
    }

    [Fact]
    public void Ext_takes_several()
    {
        Assert.Equal(["pdf"], P("ext:pdf").Extensions);
        Assert.Equal(["jpg", "png"], P("ext:jpg,png").Extensions);
        Assert.Equal(["jpg", "png"], P("ext:.JPG,.png").Extensions);
    }

    [Theory]
    [InlineData("size:>10mb", 10L * 1024 * 1024 + 1, null)]
    [InlineData("size:>=10mb", 10L * 1024 * 1024, null)]
    [InlineData("size:<1kb", null, 1023L)]
    [InlineData("size:<=1kb", null, 1024L)]
    [InlineData("size:1mb..2gb", 1024L * 1024, 2L * 1024 * 1024 * 1024)]
    [InlineData("size:1.5gb..", 1610612736L, null)]
    [InlineData("size:500", 500L, 500L)]
    [InlineData("size:empty", 0L, 0L)]
    [InlineData("size:tiny", 1L, 16L * 1024 - 1)]
    [InlineData("size:small", 16L * 1024, 1024L * 1024 - 1)]
    [InlineData("size:medium", 1024L * 1024, 128L * 1024 * 1024 - 1)]
    [InlineData("size:large", 128L * 1024 * 1024, 1024L * 1024 * 1024 - 1)]
    [InlineData("size:huge", 1024L * 1024 * 1024, null)]
    public void Size(string text, long? min, long? max)
    {
        ParsedQuery q = P(text);
        Assert.Equal(min, q.MinSize);
        Assert.Equal(max, q.MaxSize);
        Assert.Empty(q.Terms);
    }

    [Fact]
    public void Dates()
    {
        Assert.Equal((Local(2026, 6, 15), Local(2026, 6, 16)), (P("date:today").ModifiedFromUtc, P("date:today").ModifiedBeforeUtc));
        Assert.Equal((Local(2026, 6, 14), Local(2026, 6, 15)), (P("date:yesterday").ModifiedFromUtc, P("date:yesterday").ModifiedBeforeUtc));
        Assert.Equal(Local(2026, 6, 8), P("date:week").ModifiedFromUtc);
        Assert.Null(P("date:week").ModifiedBeforeUtc);
        Assert.Equal(Local(2026, 5, 15), P("date:month").ModifiedFromUtc);
        Assert.Equal(Local(2025, 6, 15), P("date:year").ModifiedFromUtc);
        Assert.Equal((Local(2024, 1, 1), Local(2025, 1, 1)), (P("date:2024").ModifiedFromUtc, P("date:2024").ModifiedBeforeUtc));
        Assert.Equal((Local(2024, 3, 1), Local(2024, 4, 1)), (P("date:2024-03").ModifiedFromUtc, P("date:2024-03").ModifiedBeforeUtc));
        Assert.Equal(Local(2024, 2, 1), P("date:>2024-01-31").ModifiedFromUtc);
        Assert.Null(P("date:>2024-01-31").ModifiedBeforeUtc);
        Assert.Equal(Local(2024, 1, 31), P("date:<2024-01-31").ModifiedBeforeUtc);
        ParsedQuery range = P("date:2024-01-01..2024-02-01");
        Assert.Equal(Local(2024, 1, 1), range.ModifiedFromUtc);
        Assert.Equal(Local(2024, 2, 2), range.ModifiedBeforeUtc);
    }

    [Fact]
    public void In_path_content()
    {
        ParsedQuery q = P("in:Documents path:work content:invoice in:\"My Folder/sub\" content:\"two words\"");
        Assert.Equal(["Documents", "My Folder/sub"], q.InFolders);
        Assert.Equal(["work"], q.PathContains);
        Assert.Equal("invoice two words", q.Content);
        Assert.Empty(q.Terms);
    }

    [Fact]
    public void Only_filters_is_a_query()
    {
        ParsedQuery q = P("kind:picture size:>10mb date:month");
        Assert.Empty(q.Terms);
        Assert.True(q.HasFilters);
        Assert.False(q.IsEmpty);
        Assert.True(P("   ").IsEmpty);
    }

    [Theory]
    [InlineData("foo:bar")]
    [InlineData("kind:spaceship")]
    [InlineData("size:big")]
    [InlineData("size:>")]
    [InlineData("date:someday")]
    [InlineData("date:2024-13")]
    [InlineData("date:2024-02-30")]
    [InlineData("ext:")]
    [InlineData("kind:")]
    [InlineData("http://example.com")]
    [InlineData("C:")]
    [InlineData(":")]
    [InlineData("::::")]
    public void What_is_not_understood_is_plain_text(string text)
    {
        ParsedQuery q = P(text);
        Assert.False(q.HasFilters);
        Assert.Single(q.Terms);
        Assert.Equal(text, q.Terms[0].Text);
    }

    [Theory]
    [InlineData("\"")]
    [InlineData("\"unterminated phrase")]
    [InlineData("-")]
    [InlineData("--")]
    [InlineData("-\"")]
    [InlineData("***???")]
    [InlineData("\\\\\\///")]
    [InlineData("size:..")]
    [InlineData("size:99999999999999999999999tb")]
    [InlineData("date:..")]
    [InlineData("date:9999-99-99..0000")]
    [InlineData("kind:,,,")]
    [InlineData("in:\"\"")]
    [InlineData("\0\0\0")]
    [InlineData("a\uD800b \uDC00")]
    [InlineData("content:\"")]
    [InlineData("     \t\n  ")]
    public void Broken_input_never_throws(string text)
    {
        ParsedQuery q = P(text);
        Assert.NotNull(q);
        _ = new FakeIndex().Find(text); // and can be searched
    }

    [Fact]
    public void Unterminated_phrase_takes_the_rest()
    {
        Assert.Equal([new QueryTerm("two words", TermKind.Phrase, false)], P("\"two words").Terms);
        Assert.Equal([new QueryTerm("-", TermKind.Word, false)], P("-").Terms);
    }

    [Fact]
    public void Buttons_and_typed_filters_combine()
    {
        ParsedQuery q = QueryParser.Parse(new SearchQuery
        {
            Text = "holiday size:>1mb", Kind = FileKind.Picture, Extensions = ["JPG", ".png"], MaxSize = 5_000_000,
            ModifiedFrom = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc), InFolder = "Pictures", PathContains = "2024", Content = "beach",
        }, Now);
        Assert.Equal([FileKind.Picture], q.Kinds);
        Assert.Equal(["jpg", "png"], q.Extensions);
        Assert.Equal(1024 * 1024 + 1, q.MinSize);
        Assert.Equal(5_000_000, q.MaxSize);
        Assert.Equal(new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc), q.ModifiedFromUtc);
        Assert.Equal(["Pictures"], q.InFolders);
        Assert.Equal(["2024"], q.PathContains);
        Assert.Equal("beach", q.Content);
        Assert.Single(q.Terms);
    }
}
