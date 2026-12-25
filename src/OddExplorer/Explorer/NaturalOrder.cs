using System.Globalization;

namespace OddExplorer.Explorer;

/// <summary>"Photo 9" before "Photo 10", capitals and accents where the language puts them. The order of every explorer.</summary>
internal sealed class NaturalOrder(CultureInfo culture) : IComparer<string>
{
    private readonly CompareInfo _letters = culture.CompareInfo;
    private const CompareOptions Loose = CompareOptions.IgnoreCase | CompareOptions.IgnoreWidth | CompareOptions.IgnoreKanaType;

    public int Compare(string? a, string? b)
    {
        if (ReferenceEquals(a, b))
            return 0;
        if (a is null || b is null)
            return a is null ? -1 : 1;
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            bool digits = char.IsAsciiDigit(a[i]);
            if (digits != char.IsAsciiDigit(b[j]))
            {
                // Text against a number: as the language has it, for the rest of the name.
                int mixed = _letters.Compare(a.AsSpan(i), b.AsSpan(j), Loose);
                return mixed != 0 ? mixed : string.CompareOrdinal(a, b);
            }

            int endA = End(a, i, digits), endB = End(b, j, digits);
            int order = digits ? CompareNumbers(a.AsSpan(i, endA - i), b.AsSpan(j, endB - j)) : CompareLetters(a.AsSpan(i, endA - i), b.AsSpan(j, endB - j));
            if (order != 0)
                return order;
            (i, j) = (endA, endB);
        }

        int rest = (a.Length - i).CompareTo(b.Length - j);
        return rest != 0 ? rest : string.CompareOrdinal(a, b); // never a tie, so the order stays the same every time
    }

    /// <summary>Names in one folder often start alike, and the language takes long to say that the same is the same.</summary>
    private int CompareLetters(ReadOnlySpan<char> a, ReadOnlySpan<char> b) => a.SequenceEqual(b) ? 0 : _letters.Compare(a, b, Loose);

    private static int End(string text, int from, bool digits)
    {
        while (from < text.Length && char.IsAsciiDigit(text[from]) == digits)
            from++;
        return from;
    }

    /// <summary>Of any length: some names are nothing but fifty digits.</summary>
    private static int CompareNumbers(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
    {
        a = a.TrimStart('0');
        b = b.TrimStart('0');
        return a.Length != b.Length ? a.Length.CompareTo(b.Length) : a.SequenceCompareTo(b);
    }
}
