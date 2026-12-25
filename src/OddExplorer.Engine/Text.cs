using System.Globalization;
using System.Text;

namespace OddExplorer.Engine;

/// <summary>
/// Turns a name into the bytes that are searched: lower case, and accents stripped from Latin, Greek and Cyrillic
/// letters, as UTF-8. Queries go through the same code, so "resume" finds "résumé". Other scripts keep their marks
/// (Japanese voiced kana are different letters). The output never has a zero byte: the index uses it between names.
/// </summary>
internal static class Folding
{
    private const int TableSize = 0x2000;
    private static readonly char[] s_table = BuildTable();

    /// <summary>The most bytes Fold can write for this many UTF-16 units.</summary>
    public static int MaxBytes(int chars) => chars * 3;

    private static bool InStripRange(int c) =>
        (c >= 0xC0 && c <= 0x24F) || (c >= 0x370 && c <= 0x3FF) || (c >= 0x400 && c <= 0x52F) || (c >= 0x1E00 && c <= 0x1FFF);

    private static bool IsBase(char c) => (c >= 'a' && c <= 'z') || InStripRange(c);

    private static char[] BuildTable()
    {
        var table = new char[TableSize];
        for (int c = 0; c < TableSize; c++)
        {
            char lower = char.ToLowerInvariant((char)c);
            char folded = lower;
            if (InStripRange(lower))
            {
                try
                {
                    // The system's own decomposition says which letters are a base letter plus marks.
                    string parts = lower.ToString().Normalize(NormalizationForm.FormD);
                    if (parts.Length > 1 && IsBase(parts[0]))
                    {
                        bool onlyMarks = true;
                        for (int i = 1; i < parts.Length; i++)
                            if (CharUnicodeInfo.GetUnicodeCategory(parts[i]) != UnicodeCategory.NonSpacingMark) onlyMarks = false;
                        if (onlyMarks) folded = parts[0];
                    }
                }
                catch (ArgumentException) { }
            }
            table[c] = folded;
        }
        // Letters with a stroke have no decomposition, and people type them without.
        foreach ((char from, char to) in new[] { ('ø', 'o'), ('Ø', 'o'), ('đ', 'd'), ('Đ', 'd'), ('ł', 'l'), ('Ł', 'l'),
                     ('ħ', 'h'), ('Ħ', 'h'), ('ı', 'i'), ('ς', 'σ') })
            table[from] = to;
        return table;
    }

    /// <summary>
    /// Folds <paramref name="source"/> into <paramref name="destination"/> (at least MaxBytes long) and returns the
    /// byte count. When <paramref name="map"/> is given, map[i] is the index in source that byte i came from,
    /// which is how a match in the folded bytes is shown in the real name.
    /// </summary>
    public static int Fold(ReadOnlySpan<char> source, Span<byte> destination, Span<int> map = default)
    {
        int n = 0;
        bool strip = false; // the letter before is one whose marks we drop
        bool wantMap = !map.IsEmpty;
        for (int i = 0; i < source.Length; i++)
        {
            uint c = source[i];
            if (c < 0x80)
            {
                if (c == 0) continue;
                if (c - 'A' <= 'Z' - 'A') c |= 0x20;
                if (wantMap) map[n] = i;
                destination[n++] = (byte)c;
                strip = true;
                continue;
            }
            if (c < TableSize)
            {
                if (c - 0x300 < 0x70)
                {
                    if (strip) continue; // a combining mark after a Latin, Greek or Cyrillic letter
                }
                else
                {
                    c = s_table[c];
                    strip = c < 0x80 || InStripRange((int)c);
                }
                if (c < 0x80)
                {
                    if (wantMap) map[n] = i;
                    destination[n++] = (byte)c;
                }
                else if (c < 0x800)
                {
                    if (wantMap) { map[n] = i; map[n + 1] = i; }
                    destination[n++] = (byte)(0xC0 | (c >> 6));
                    destination[n++] = (byte)(0x80 | (c & 0x3F));
                }
                else
                {
                    if (wantMap) { map[n] = i; map[n + 1] = i; map[n + 2] = i; }
                    destination[n++] = (byte)(0xE0 | (c >> 12));
                    destination[n++] = (byte)(0x80 | ((c >> 6) & 0x3F));
                    destination[n++] = (byte)(0x80 | (c & 0x3F));
                }
                continue;
            }
            strip = false;
            if (char.IsHighSurrogate((char)c) && i + 1 < source.Length && char.IsLowSurrogate(source[i + 1]))
            {
                int cp = Rune.ToLowerInvariant(new Rune((char)c, source[i + 1])).Value;
                if (wantMap) { map[n] = i; map[n + 1] = i; map[n + 2] = i; map[n + 3] = i; }
                destination[n++] = (byte)(0xF0 | (cp >> 18));
                destination[n++] = (byte)(0x80 | ((cp >> 12) & 0x3F));
                destination[n++] = (byte)(0x80 | ((cp >> 6) & 0x3F));
                destination[n++] = (byte)(0x80 | (cp & 0x3F));
                i++;
                continue;
            }
            // Half a surrogate pair cannot be written as UTF-8: it is searched as the replacement character.
            c = char.IsSurrogate((char)c) ? 0xFFFDu : char.ToLowerInvariant((char)c);
            if (wantMap) { map[n] = i; map[n + 1] = i; map[n + 2] = i; }
            destination[n++] = (byte)(0xE0 | (c >> 12));
            destination[n++] = (byte)(0x80 | ((c >> 6) & 0x3F));
            destination[n++] = (byte)(0x80 | (c & 0x3F));
        }
        return n;
    }

    public static byte[] FoldToBytes(ReadOnlySpan<char> text)
    {
        byte[] buffer = new byte[MaxBytes(text.Length)];
        int n = Fold(text, buffer);
        return buffer.AsSpan(0, n).ToArray();
    }

    public static string FoldToString(ReadOnlySpan<char> text) => Encoding.UTF8.GetString(FoldToBytes(text));
}

/// <summary>
/// Names are kept as UTF-8, but a Windows name may hold half a surrogate pair, which UTF-8 cannot say. Those are
/// written the way WTF-8 does (three bytes), so every name comes back exactly as the system gave it.
/// </summary>
internal static class Wtf8
{
    public static int MaxBytes(int chars) => chars * 3;

    public static int Encode(ReadOnlySpan<char> source, Span<byte> destination)
    {
        int n = 0;
        for (int i = 0; i < source.Length; i++)
        {
            uint c = source[i];
            if (c < 0x80) { destination[n++] = (byte)c; continue; }
            if (c < 0x800)
            {
                destination[n++] = (byte)(0xC0 | (c >> 6));
                destination[n++] = (byte)(0x80 | (c & 0x3F));
                continue;
            }
            if (char.IsHighSurrogate((char)c) && i + 1 < source.Length && char.IsLowSurrogate(source[i + 1]))
            {
                int cp = char.ConvertToUtf32((char)c, source[i + 1]);
                destination[n++] = (byte)(0xF0 | (cp >> 18));
                destination[n++] = (byte)(0x80 | ((cp >> 12) & 0x3F));
                destination[n++] = (byte)(0x80 | ((cp >> 6) & 0x3F));
                destination[n++] = (byte)(0x80 | (cp & 0x3F));
                i++;
                continue;
            }
            destination[n++] = (byte)(0xE0 | (c >> 12));
            destination[n++] = (byte)(0x80 | ((c >> 6) & 0x3F));
            destination[n++] = (byte)(0x80 | (c & 0x3F));
        }
        return n;
    }

    /// <summary>Decodes into chars (destination at least source.Length long). Bad bytes become U+FFFD, never an exception.</summary>
    public static int Decode(ReadOnlySpan<byte> source, Span<char> destination)
    {
        int n = 0;
        int i = 0;
        while (i < source.Length)
        {
            uint b = source[i];
            if (b < 0x80) { destination[n++] = (char)b; i++; continue; }
            int need = b >= 0xF0 ? 3 : b >= 0xE0 ? 2 : b >= 0xC0 ? 1 : -1;
            if (need < 0 || i + need >= source.Length)
            {
                destination[n++] = '\uFFFD';
                i++;
                continue;
            }
            uint cp = need == 1 ? b & 0x1F : need == 2 ? b & 0x0F : b & 0x07;
            bool ok = true;
            for (int k = 1; k <= need; k++)
            {
                uint next = source[i + k];
                if ((next & 0xC0) != 0x80) { ok = false; break; }
                cp = (cp << 6) | (next & 0x3F);
            }
            if (!ok || cp > 0x10FFFF)
            {
                destination[n++] = '\uFFFD';
                i++;
                continue;
            }
            i += need + 1;
            if (cp >= 0x10000)
            {
                cp -= 0x10000;
                destination[n++] = (char)(0xD800 + (cp >> 10));
                destination[n++] = (char)(0xDC00 + (cp & 0x3FF));
            }
            else destination[n++] = (char)cp;
        }
        return n;
    }

    public static string DecodeToString(ReadOnlySpan<byte> source)
    {
        if (source.Length == 0) return "";
        if (Ascii.IsValid(source)) return Encoding.ASCII.GetString(source);
        char[]? rented = source.Length > 512 ? new char[source.Length] : null;
        Span<char> chars = rented ?? stackalloc char[512];
        int n = Decode(source, chars);
        return new string(chars[..n]);
    }
}
