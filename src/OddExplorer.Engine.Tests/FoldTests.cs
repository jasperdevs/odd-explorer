using System.Text;

namespace OddExplorer.Engine.Tests;

/// <summary>
/// Names are folded for searching (small letters, accents off) in C# (Text.cs) and in Rust (core/engine/src/fold.rs).
/// Both have to give the same bytes for everything a name can hold, or a search finds other things than before.
/// Both have the same table, which is part of the program (written by `OddExplorer.Bench fold-table`), and neither
/// asks the system it runs on: so this holds on every system, whatever version of Unicode that knows.
/// </summary>
[Collection(ReadingFoldersTests.OneWay)]
public class FoldTests
{
    private static void Same(List<string> names)
    {
        byte[][] rust = Core.Fold(names);
        Assert.Equal(names.Count, rust.Length);
        for (int i = 0; i < names.Count; i++)
        {
            byte[] csharp = Folding.FoldToBytes(names[i]);
            if (!csharp.AsSpan().SequenceEqual(rust[i]))
                Assert.Fail($"{string.Join(' ', names[i].Select(unit => ((int)unit).ToString("X4")))} folds to {Convert.ToHexString(csharp)} in C# and to {Convert.ToHexString(rust[i])} in Rust.");
        }
    }

    [Fact]
    public void Every_unit_alone_and_between_others()
    {
        Assert.True(Core.Use, "odd_engine is missing beside the tests.");
        var names = new List<string>(4 * 65536);
        for (int unit = 0; unit <= 0xFFFF; unit++)
        {
            char c = (char)unit;
            names.Add(c.ToString());
            // After a letter that loses its marks, before a mark, and twice in a row.
            names.Add($"a{c}\u0301{c}{c}");
            // After a letter that keeps them, and at the end, where half a pair has no other half.
            names.Add($"\u3042{c}\u0308x{c}");
            // Before and after half a pair.
            names.Add($"\uD83D{c}\uDC4D{c}\uD83D");
        }
        Same(names);
    }

    [Fact]
    public void Every_letter_outside_of_the_first_65536()
    {
        var names = new List<string>(0x110000);
        for (int letter = 0x10000; letter <= 0x10FFFF; letter++)
        {
            string text = char.ConvertFromUtf32(letter);
            names.Add(letter % 7 == 0 ? "E" + text + "\u0301e" : text);
        }
        Same(names);
    }

    [Fact]
    public void Made_up_names_of_every_kind()
    {
        // Mostly from the ranges where the folding does something, mixed with everything else.
        (int From, int To)[] ranges =
        [
            (0x00, 0x7F), (0x20, 0x7E), (0x41, 0x5A), (0x80, 0x24F), (0x250, 0x2FF), (0x300, 0x36F), (0x370, 0x3FF), (0x400, 0x52F),
            (0x530, 0x1DFF), (0x1E00, 0x1FFF), (0x2000, 0x2FFF), (0x3040, 0x30FF), (0x4E00, 0x9FFF), (0xA000, 0xD7FF),
            (0xD800, 0xDBFF), (0xDC00, 0xDFFF), (0xE000, 0xFFFF),
        ];
        var random = new Random(20261225);
        var names = new List<string>(60_000);
        var text = new StringBuilder();
        for (int i = 0; i < 60_000; i++)
        {
            text.Clear();
            int length = random.Next(0, 40);
            (int from, int to) = ranges[random.Next(ranges.Length)];
            for (int k = 0; k < length; k++)
            {
                if (random.Next(4) == 0) (from, to) = ranges[random.Next(ranges.Length)];
                if (random.Next(12) == 0) text.Append(char.ConvertFromUtf32(random.Next(0x10000, 0x1F000)));
                else text.Append((char)random.Next(from, to + 1));
            }
            names.Add(text.ToString());
        }
        names.AddRange(["", "Résumé FINAL.PDF", "Grüße ØL Łódź", "ΑΘΉΝΑ Σίσυφος ΟΔΟΣ", "Ёлка ЙОД", "İstanbul ıi", "ẞ ß ǅ ǲ", "K Å Ω", "e\u0301\u0301\u0327", "ｆｕｌｌ ＷＩＤＴＨ"]);
        Same(names);
    }
}
