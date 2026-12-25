using System.Globalization;
using System.Text;

namespace OddExplorer.Bench;

internal static partial class Program
{
    private static bool LosesMarks(int c) =>
        (c >= 0xC0 && c <= 0x24F) || (c >= 0x370 && c <= 0x3FF) || (c >= 0x400 && c <= 0x52F) || (c >= 0x1E00 && c <= 0x1FFF);

    /// <summary>
    /// What a letter below U+2000 folds to, asked of the system this runs on: the small letter, and for Latin, Greek
    /// and Cyrillic the letter without its marks. Only for writing the table: the app itself never asks the system.
    /// </summary>
    private static char FoldedBySystem(char c)
    {
        switch (c)
        {
            // Letters with a stroke are no letter plus a mark for the system, and people type them without.
            case 'ø' or 'Ø': return 'o';
            case 'đ' or 'Đ': return 'd';
            case 'ł' or 'Ł': return 'l';
            case 'ħ' or 'Ħ': return 'h';
            case 'ı': return 'i';
            case 'ς': return 'σ';
        }
        char lower = char.ToLowerInvariant(c);
        if (!LosesMarks(lower)) return lower;
        try
        {
            // The system knows which letters are a letter plus marks.
            string parts = lower.ToString().Normalize(NormalizationForm.FormD);
            bool isBase = parts[0] is >= 'a' and <= 'z' || LosesMarks(parts[0]);
            if (parts.Length > 1 && isBase && parts.Skip(1).All(part => CharUnicodeInfo.GetUnicodeCategory(part) == UnicodeCategory.NonSpacingMark))
                return parts[0];
        }
        catch (ArgumentException)
        {
        }
        return lower;
    }

    /// <summary>
    /// Writes the one table by which names are folded for searching (small letters, accents off), twice: for Rust
    /// (core/engine/src/fold_table.rs) and for C# (src/OddExplorer.Engine/FoldTable.cs). The letters are asked of
    /// the system this runs on, once, here. The app only uses the table, so a name folds to the same bytes on every
    /// system and every version of it, and an index file fits everywhere. Running it on another system or a newer
    /// .NET can give another table: then the names in every index file have to be folded again (a new number for
    /// the file's format). FoldTests compares both sides letter by letter.
    /// </summary>
    private static void FoldTable(string file, string csharpFile)
    {
        var text = new StringBuilder();
        text.Append("//! Written by `OddExplorer.Bench fold-table`, never by hand: which letters the folding of names changes.\n");
        text.Append("//! The same table is in src/OddExplorer.Engine/FoldTable.cs for C#. The letters were asked of .NET ").Append(Environment.Version).Append(" on\n");
        text.Append("//! ").Append(OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "macOS" : "Linux")
            .Append(" once: the app never asks the system it runs on. FoldTests compares both sides.\n\n");
        var csharp = new StringBuilder();
        csharp.Append("// Written by `OddExplorer.Bench fold-table`, never by hand: which letters the folding of names changes.\n");
        csharp.Append("// The same table is in core/engine/src/fold_table.rs for Rust. See FoldTable.cs in OddExplorer.Bench.\n\n");
        csharp.Append("namespace OddExplorer.Engine;\n\ninternal static class FoldTable\n{\n");

        // Letters in one UTF-16 unit. ASCII, the marks that are dropped after a letter (U+0300 to U+036F) and halves
        // of pairs are handled in fold.rs itself.
        var pairs = new List<(int From, int To)>();
        for (int c = 0x80; c <= 0xFFFF; c++)
        {
            if (c is >= 0x300 and < 0x370 || char.IsSurrogate((char)c)) continue;
            // From U+2000 on a letter is only made small (and always written in three bytes, see fold.rs).
            char folded = c < 0x2000 ? FoldedBySystem((char)c) : char.ToLowerInvariant((char)c);
            if (folded == 0 || char.IsSurrogate(folded)) throw new InvalidOperationException($"U+{c:X4} folds to what is no letter.");
            if (folded != c) pairs.Add((c, folded));
        }
        Write(text, "ONE_UNIT", "u16", pairs, 4);
        WriteCSharp(csharp, "OneUnit", "ushort", "A letter of one UTF-16 unit and what it becomes, in turns, in the order of the letters.", pairs, 4);

        // Letters that take two units: only lower case.
        pairs.Clear();
        for (int c = 0x10000; c <= 0x10FFFF; c++)
        {
            int lower = Rune.ToLowerInvariant(new Rune(c)).Value;
            if (lower != c) pairs.Add((c, lower));
        }
        Write(text, "TWO_UNITS", "u32", pairs, 5);
        csharp.Append('\n');
        WriteCSharp(csharp, "TwoUnits", "int", "The same for letters of two units.", pairs, 5);
        csharp.Append("}\n");

        // Capitals, for comparing two names without minding them the way .NET does (OrdinalIgnoreCase), which is
        // how Windows and macOS take two names in one folder for the same.
        // Only where that comparison itself agrees: it leaves a few letters alone that have a capital elsewhere.
        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        pairs.Clear();
        for (int c = 0x80; c <= 0xFFFF; c++)
        {
            char capital = char.ToUpperInvariant((char)c);
            if (!char.IsSurrogate((char)c) && capital != c && Same(((char)c).ToString(), capital.ToString())) pairs.Add((c, capital));
        }
        Write(text, "CAPITAL_ONE_UNIT", "u16", pairs, 4);
        pairs.Clear();
        for (int c = 0x10000; c <= 0x10FFFF; c++)
        {
            int capital = Rune.ToUpperInvariant(new Rune(c)).Value;
            if (capital != c && Same(char.ConvertFromUtf32(c), char.ConvertFromUtf32(capital))) pairs.Add((c, capital));
        }
        Write(text, "CAPITAL_TWO_UNITS", "u32", pairs, 5);

        // For the search with typing mistakes (search.rs): only a letter can be one, never a digit. Which is which
        // is asked of .NET here, so that Rust says the same as the search in C# did. Letters only where a word can
        // have mistakes at all: Latin, Greek and Cyrillic. Numbers everywhere. ASCII is in search.rs itself.
        pairs.Clear();
        Ranges(pairs, 0x80, 0x1FFF, c => (c < 0x530 || c >= 0x1E00) && Rune.IsValid(c) && Rune.IsLetter(new Rune(c)));
        Write(text, "LETTERS", "u32", pairs, 4, "(the first, the last) of a row of letters, in their order.");
        pairs.Clear();
        Ranges(pairs, 0x80, 0x10FFFF, c => Rune.IsValid(c) && Rune.IsNumber(new Rune(c)));
        Write(text, "NUMBERS", "u32", pairs, 5, "(the first, the last) of a row of digits and other numbers, in their order.");
        File.WriteAllText(file, text.ToString().TrimEnd('\n') + "\n");
        File.WriteAllText(csharpFile, csharp.ToString());
        Console.WriteLine($"Written: {file} and {csharpFile}");

        static void WriteCSharp(StringBuilder text, string name, string type, string what, List<(int From, int To)> pairs, int digits)
        {
            text.Append("    /// <summary>").Append(what).Append("</summary>\n");
            text.Append($"    public static ReadOnlySpan<{type}> {name} =>\n    [\n");
            for (int i = 0; i < pairs.Count; i++)
            {
                if (i % 6 == 0) text.Append("        ");
                text.Append("0x").Append(pairs[i].From.ToString("X" + digits)).Append(", 0x").Append(pairs[i].To.ToString("X" + digits)).Append(',');
                text.Append(i % 6 == 5 || i == pairs.Count - 1 ? "\n" : " ");
            }
            text.Append("    ];\n");
        }

        static void Ranges(List<(int From, int To)> ranges, int from, int to, Func<int, bool> isOne)
        {
            for (int c = from; c <= to; c++)
            {
                if (!isOne(c)) continue;
                if (ranges.Count > 0 && ranges[^1].To == c - 1) ranges[^1] = (ranges[^1].From, c);
                else ranges.Add((c, c));
            }
        }

        static void Write(StringBuilder text, string name, string type, List<(int From, int To)> pairs, int digits,
            string what = "(the letter, what it becomes), in the order of the letters.")
        {
            text.Append("/// ").Append(what).Append("\n#[rustfmt::skip]\n");
            text.Append($"pub const {name}: &[({type}, {type})] = &[\n");
            for (int i = 0; i < pairs.Count; i++)
            {
                if (i % 6 == 0) text.Append("    ");
                text.Append("(0x").Append(pairs[i].From.ToString("X" + digits)).Append(", 0x").Append(pairs[i].To.ToString("X" + digits)).Append("),");
                text.Append(i % 6 == 5 || i == pairs.Count - 1 ? "\n" : " ");
            }
            text.Append("];\n\n");
        }
    }
}
