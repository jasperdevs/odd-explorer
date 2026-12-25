using System.Text;

namespace OddExplorer.Engine.Tests;

public class FoldingTests
{
    private static string Fold(string s) => Folding.FoldToString(s);

    [Theory]
    [InlineData("Report.PDF", "report.pdf")]
    [InlineData("résumé", "resume")]
    [InlineData("RÉSUMÉ", "resume")]
    [InlineData("re\u0301sume\u0301", "resume")]         // e + combining acute
    [InlineData("Ångström", "angstrom")]
    [InlineData("Straße", "straße")]
    [InlineData("Ærø", "æro")]
    [InlineData("Łódź", "lodz")]
    [InlineData("Ελληνικά", "ελληνικα")]
    [InlineData("ΌΑΣΗΣ", "οασησ")]                        // tonos stripped, final sigma is sigma
    [InlineData("οδός", "οδοσ")]
    [InlineData("Ёжик", "ежик")]
    [InlineData("Йога", "иога")]
    [InlineData("Tiếng Việt", "tieng viet")]
    public void Latin_greek_cyrillic_lose_case_and_marks(string name, string folded) => Assert.Equal(folded, Fold(name));

    [Fact]
    public void Japanese_voiced_kana_stay_different()
    {
        Assert.NotEqual(Fold("か"), Fold("が"));
        Assert.NotEqual(Fold("ハ"), Fold("パ"));
        // Also when the mark is a separate combining character.
        Assert.NotEqual(Fold("か"), Fold("か\u3099"));
        Assert.Equal("がぎぐ", Fold("がぎぐ"));
    }

    [Fact]
    public void Other_scripts_pass_through()
    {
        Assert.Equal("文件.txt", Fold("文件.TXT"));
        Assert.Equal("مرحبا", Fold("مرحبا"));
        Assert.Equal("שלום", Fold("שלום"));
        Assert.Equal("한글", Fold("한글"));
        Assert.Equal("हिन्दी", Fold("हिन्दी")); // Devanagari marks are not Latin accents: kept
        Assert.Equal("👍🏽 ok", Fold("👍🏽 OK"));
        Assert.Equal("𐐨", Fold("𐐀")); // a letter outside the basic plane still gets lower case
    }

    [Fact]
    public void Broken_utf16_does_not_break_anything()
    {
        string lone = "a\uD800b\uDC00c";
        byte[] folded = Folding.FoldToBytes(lone);
        Assert.Equal("a\uFFFDb\uFFFDc", Encoding.UTF8.GetString(folded));
        Assert.DoesNotContain((byte)0, Folding.FoldToBytes("a\0b"));
    }

    [Fact]
    public void Map_points_back_into_the_name()
    {
        string name = "Re\u0301sumé 👍.txt";
        Span<byte> bytes = stackalloc byte[Folding.MaxBytes(name.Length)];
        Span<int> map = stackalloc int[bytes.Length];
        int n = Folding.Fold(name, bytes, map);
        Assert.Equal("resume 👍.txt", Encoding.UTF8.GetString(bytes[..n]));
        Assert.Equal(0, map[0]);
        Assert.Equal(1, map[1]);
        Assert.Equal(3, map[2]); // 's' comes after the combining mark at index 2
        for (int i = 1; i < n; i++) Assert.True(map[i] >= map[i - 1]);
    }

    [Theory]
    [InlineData("plain.txt")]
    [InlineData("résumé — übung.pdf")]
    [InlineData("日本語のファイル")]
    [InlineData("emoji 👩‍👩‍👧‍👦 family")]
    [InlineData("a\uD800b")]
    [InlineData("\uDC00\uD800")]
    public void Names_come_back_exactly(string name)
    {
        Span<byte> bytes = stackalloc byte[Wtf8.MaxBytes(name.Length)];
        int n = Wtf8.Encode(name, bytes);
        Assert.Equal(name, Wtf8.DecodeToString(bytes[..n]));
    }

    [Fact]
    public void Bad_bytes_decode_to_replacement_characters()
    {
        Assert.Equal("a\uFFFD", Wtf8.DecodeToString([(byte)'a', 0xFF]));
        Assert.Equal("\uFFFD\uFFFD", Wtf8.DecodeToString([0xE2, 0x82])); // cut in the middle of a character
        Assert.Equal("\uFFFDa", Wtf8.DecodeToString([0x80, (byte)'a']));
    }

    [Fact]
    public void The_same_name_in_two_unicode_forms()
    {
        // What macOS treats as one name: "é" as one character or as "e" with an accent after it.
        Assert.True(NameRules.SameInAnyForm("Caf\u00E9.txt", "Cafe\u0301.txt"));
        Assert.True(NameRules.SameInAnyForm("CAF\u00C9.txt", "cafe\u0301.TXT"));
        Assert.False(NameRules.SameInAnyForm("Caf\u00E9.txt", "Cafe.txt"));
        Assert.False(NameRules.SameInAnyForm("cafe.txt", "CAFE.txt")); // plain letters: the ordinary comparison decides
        Assert.False(NameRules.SameInAnyForm("a\uD800b", "a\uD800c"));
        Assert.Equal(OperatingSystem.IsMacOS(), NameRules.NormalizationBlind);
    }

    [Fact]
    public void File_identity_can_be_read_on_every_system()
    {
        // On Linux and macOS this goes through calls that are not public .NET API and check themselves: if a new
        // runtime or system changed them, hard links would be reported as duplicates and (on macOS) online-only
        // files would not be recognised. This test is the alarm for that.
        using var folder = new TempFolder("id");
        string a = folder.File("a.txt", "same"), b = folder.File("b.txt", "same");
        Assert.True(FileIdentity.TryGet(a, out var first));
        Assert.True(FileIdentity.TryGet(b, out var second));
        Assert.NotEqual(first, second);
        if (HardLink.TryCreate(a, folder.Sub("a-link.txt")))
        {
            Assert.True(FileIdentity.TryGet(folder.Sub("a-link.txt"), out var link));
            Assert.Equal(first, link);
        }
        if (!OperatingSystem.IsWindows()) Assert.True(Posix.Works);
        Assert.False(CloudFiles.IsPlaceholder(a));
        Assert.False(CloudFiles.IsPlaceholder(folder.Sub("missing.txt")));
    }
}
