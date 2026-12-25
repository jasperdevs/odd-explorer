using System.Text;
using OddExplorer.Engine;

namespace OddExplorer.Bench;

internal static partial class Program
{
    /// <summary>
    /// Writes core/engine/src/fold_table.rs: which letters the folding of names changes (lower case, accents off),
    /// exactly as .NET and Text.cs do it, so that Rust folds every name to the same bytes as C#. Run it again when
    /// Text.cs or the .NET version changes; FoldTests fails until then.
    /// </summary>
    private static void FoldTable(string file)
    {
        var text = new StringBuilder();
        text.Append("//! Written by `OddExplorer.Bench fold-table`, never by hand: which letters the folding of names changes.\n");
        text.Append("//! From .NET ").Append(Environment.Version).Append(" and Folding in src/OddExplorer.Engine/Text.cs. FoldTests compares both sides.\n\n");

        // Letters in one UTF-16 unit. ASCII, the marks that are dropped after a letter (U+0300 to U+036F) and halves
        // of pairs are handled in fold.rs itself.
        var pairs = new List<(int From, int To)>();
        for (int c = 0x80; c <= 0xFFFF; c++)
        {
            if (c is >= 0x300 and < 0x370 || char.IsSurrogate((char)c)) continue;
            // From U+2000 on Text.cs only makes the letter small (and always writes three bytes for it, see fold.rs).
            string folded = c < 0x2000 ? Folding.FoldToString(((char)c).ToString()) : char.ToLowerInvariant((char)c).ToString();
            if (folded.Length != 1) throw new InvalidOperationException($"U+{c:X4} folds to {folded.Length} letters.");
            if (folded[0] != c) pairs.Add((c, folded[0]));
        }
        Write(text, "ONE_UNIT", "u16", pairs, 4);

        // Letters that take two units: only lower case.
        pairs.Clear();
        for (int c = 0x10000; c <= 0x10FFFF; c++)
        {
            int lower = Rune.ToLowerInvariant(new Rune(c)).Value;
            if (lower != c) pairs.Add((c, lower));
        }
        Write(text, "TWO_UNITS", "u32", pairs, 5);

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
        File.WriteAllText(file, text.ToString().TrimEnd('\n') + "\n");
        Console.WriteLine($"Written: {file}");

        static void Write(StringBuilder text, string name, string type, List<(int From, int To)> pairs, int digits)
        {
            text.Append("/// (the letter, what it becomes), in the order of the letters.\n#[rustfmt::skip]\n");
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
