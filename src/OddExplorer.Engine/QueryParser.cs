using System.Globalization;

namespace OddExplorer.Engine;

/// <summary>What a typed query means. Made by QueryParser; shown by the app as filter chips; read by the search.</summary>
public sealed class ParsedQuery
{
    public string Text { get; internal set; } = "";
    public IReadOnlyList<QueryTerm> Terms => TermList;
    public IReadOnlyList<FileKind> Kinds => KindList;
    public IReadOnlyList<string> Extensions => ExtensionList;
    /// <summary>Bytes, inclusive.</summary>
    public long? MinSize { get; internal set; }
    public long? MaxSize { get; internal set; }
    /// <summary>Inclusive.</summary>
    public DateTime? ModifiedFromUtc { get; internal set; }
    /// <summary>Exclusive.</summary>
    public DateTime? ModifiedBeforeUtc { get; internal set; }
    public IReadOnlyList<string> InFolders => InList;
    public IReadOnlyList<string> PathContains => PathList;
    public string? Content { get; internal set; }

    public bool HasFilters => KindList.Count > 0 || ExtensionList.Count > 0 || MinSize.HasValue || MaxSize.HasValue ||
                              ModifiedFromUtc.HasValue || ModifiedBeforeUtc.HasValue || InList.Count > 0 || PathList.Count > 0 ||
                              Content is not null || Impossible;
    public bool IsEmpty => TermList.Count == 0 && !HasFilters;

    internal readonly List<QueryTerm> TermList = [];
    internal readonly List<FileKind> KindList = [];
    internal readonly List<string> ExtensionList = [];
    internal readonly List<string> InList = [];
    internal readonly List<string> PathList = [];
    /// <summary>Two filters that cannot both hold (typed kind:picture with the Video button): nothing matches.</summary>
    internal bool Impossible;
}

/// <summary>
/// Reads what someone typed. It never throws and never says "syntax error": whatever is not a filter it knows is
/// searched as plain text.
/// </summary>
public static class QueryParser
{
    public static ParsedQuery Parse(string text, DateTime? now = null) => Parse(new SearchQuery { Text = text ?? "" }, now);

    internal static ParsedQuery Parse(SearchQuery query, DateTime? now = null)
    {
        DateTime clock = now ?? DateTime.Now;
        var parsed = new ParsedQuery { Text = query.Text ?? "" };
        try
        {
            ParseText(parsed, parsed.Text, clock);
            AddProperties(parsed, query);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Should not happen; if it does, the text is still searched as it is.
            parsed.TermList.Clear();
            if (parsed.Text.Trim().Length > 0) parsed.TermList.Add(new QueryTerm(parsed.Text.Trim(), TermKind.Phrase, false));
        }
        return parsed;
    }

    private static void ParseText(ParsedQuery parsed, string text, DateTime now)
    {
        int i = 0;
        while (i < text.Length)
        {
            if (char.IsWhiteSpace(text[i])) { i++; continue; }
            // A token ends at white space that is not inside quotes.
            int start = i;
            bool inQuotes = false, hadQuotes = false;
            while (i < text.Length && (inQuotes || !char.IsWhiteSpace(text[i])))
            {
                if (text[i] == '"') { inQuotes = !inQuotes; hadQuotes = true; }
                i++;
            }
            AddToken(parsed, text.AsSpan(start, i - start), hadQuotes, now);
        }
    }

    private static void AddToken(ParsedQuery parsed, ReadOnlySpan<char> token, bool hadQuotes, DateTime now)
    {
        bool negated = token.Length > 1 && token[0] == '-';
        ReadOnlySpan<char> body = negated ? token[1..] : token;

        if (body.Length > 0 && body[0] == '"')
        {
            string phrase = Unquote(body);
            if (phrase.Length > 0) parsed.TermList.Add(new QueryTerm(phrase, TermKind.Phrase, negated));
            return;
        }

        int colon = body.IndexOf(':');
        if (!negated && colon > 0 && colon < body.Length - 1)
        {
            string key = body[..colon].ToString().ToLowerInvariant();
            string value = Unquote(body[(colon + 1)..]);
            if (value.Length > 0 && TryFilter(parsed, key, value, now)) return;
        }

        string plain = hadQuotes ? Unquote(body) : body.ToString();
        if (plain.Length == 0) return;
        TermKind kind = hadQuotes ? TermKind.Phrase
            : plain.AsSpan().IndexOfAny('*', '?') >= 0 ? TermKind.Wildcard
            : plain.AsSpan().IndexOfAny('/', '\\') >= 0 ? TermKind.Path
            : TermKind.Word;
        parsed.TermList.Add(new QueryTerm(plain, kind, negated));
    }

    private static string Unquote(ReadOnlySpan<char> text) => text.ToString().Replace("\"", "").Trim();

    private static bool TryFilter(ParsedQuery parsed, string key, string value, DateTime now)
    {
        switch (key)
        {
            case "kind":
            case "type":
            {
                var kinds = new List<FileKind>();
                foreach (string part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (!Kinds.TryParseKind(part, out FileKind kind)) return false;
                    kinds.Add(kind);
                }
                if (kinds.Count == 0) return false;
                foreach (FileKind kind in kinds)
                    if (!parsed.KindList.Contains(kind)) parsed.KindList.Add(kind);
                return true;
            }
            case "ext":
            {
                var extensions = new List<string>();
                foreach (string part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    string e = Folding.FoldToString(part.TrimStart('.'));
                    if (e.Length == 0 || e.Length > 16) return false;
                    extensions.Add(e);
                }
                if (extensions.Count == 0) return false;
                foreach (string e in extensions)
                    if (!parsed.ExtensionList.Contains(e)) parsed.ExtensionList.Add(e);
                return true;
            }
            case "size":
            {
                if (!TryParseSizeRange(value, out long? min, out long? max)) return false;
                NarrowSize(parsed, min, max);
                return true;
            }
            case "date":
            case "modified":
            {
                if (!TryParseDateRange(value, now, out DateTime? from, out DateTime? before)) return false;
                NarrowDate(parsed, from?.ToUniversalTime(), before?.ToUniversalTime());
                return true;
            }
            case "in":
                parsed.InList.Add(value);
                return true;
            case "path":
                parsed.PathList.Add(value);
                return true;
            case "content":
                parsed.Content = parsed.Content is null ? value : parsed.Content + " " + value;
                return true;
        }
        return false;
    }

    private static void NarrowSize(ParsedQuery parsed, long? min, long? max)
    {
        if (min.HasValue) parsed.MinSize = parsed.MinSize.HasValue ? Math.Max(parsed.MinSize.Value, min.Value) : min;
        if (max.HasValue) parsed.MaxSize = parsed.MaxSize.HasValue ? Math.Min(parsed.MaxSize.Value, max.Value) : max;
    }

    private static void NarrowDate(ParsedQuery parsed, DateTime? fromUtc, DateTime? beforeUtc)
    {
        if (fromUtc.HasValue)
            parsed.ModifiedFromUtc = parsed.ModifiedFromUtc.HasValue && parsed.ModifiedFromUtc > fromUtc ? parsed.ModifiedFromUtc : fromUtc;
        if (beforeUtc.HasValue)
            parsed.ModifiedBeforeUtc = parsed.ModifiedBeforeUtc.HasValue && parsed.ModifiedBeforeUtc < beforeUtc ? parsed.ModifiedBeforeUtc : beforeUtc;
    }

    private static void AddProperties(ParsedQuery parsed, SearchQuery query)
    {
        if (query.Kind is FileKind kind)
        {
            if (parsed.KindList.Count > 0 && !parsed.KindList.Contains(kind)) parsed.Impossible = true;
            parsed.KindList.Clear();
            parsed.KindList.Add(kind);
        }
        if (query.Extensions is { Count: > 0 } extensions)
        {
            var wanted = new List<string>();
            foreach (string e in extensions)
            {
                string folded = Folding.FoldToString((e ?? "").Trim().TrimStart('.'));
                if (folded.Length > 0 && !wanted.Contains(folded)) wanted.Add(folded);
            }
            if (wanted.Count > 0)
            {
                if (parsed.ExtensionList.Count > 0)
                {
                    wanted.RemoveAll(e => !parsed.ExtensionList.Contains(e));
                    if (wanted.Count == 0) parsed.Impossible = true;
                }
                parsed.ExtensionList.Clear();
                parsed.ExtensionList.AddRange(wanted);
            }
        }
        NarrowSize(parsed, query.MinSize, query.MaxSize);
        NarrowDate(parsed, query.ModifiedFrom?.ToUniversalTime(), query.ModifiedBefore?.ToUniversalTime());
        if (!string.IsNullOrWhiteSpace(query.InFolder)) parsed.InList.Add(query.InFolder.Trim());
        if (!string.IsNullOrWhiteSpace(query.PathContains)) parsed.PathList.Add(query.PathContains.Trim());
        if (!string.IsNullOrWhiteSpace(query.Content))
            parsed.Content = parsed.Content is null ? query.Content.Trim() : parsed.Content + " " + query.Content.Trim();
        if (parsed.MinSize > parsed.MaxSize || parsed.ModifiedFromUtc >= parsed.ModifiedBeforeUtc) parsed.Impossible = true;
    }

    // ---- sizes ----

    internal static bool TryParseSizeRange(string value, out long? min, out long? max)
    {
        min = max = null;
        const long KB = 1024, MB = KB * 1024, GB = MB * 1024;
        switch (value.ToLowerInvariant())
        {
            case "empty": min = 0; max = 0; return true;
            case "tiny": min = 1; max = 16 * KB - 1; return true;
            case "small": min = 16 * KB; max = MB - 1; return true;
            case "medium": min = MB; max = 128 * MB - 1; return true;
            case "large": min = 128 * MB; max = GB - 1; return true;
            case "huge": case "gigantic": min = GB; return true;
        }
        int dots = value.IndexOf("..", StringComparison.Ordinal);
        if (dots >= 0)
        {
            string a = value[..dots], b = value[(dots + 2)..];
            long low = 0, high = 0;
            if (a.Length > 0 && !TryParseSize(a, out low)) return false;
            if (b.Length > 0 && !TryParseSize(b, out high)) return false;
            if (a.Length == 0 && b.Length == 0) return false;
            if (a.Length > 0) min = low;
            if (b.Length > 0) max = high;
            return true;
        }
        if (value.StartsWith(">=", StringComparison.Ordinal)) { if (!TryParseSize(value[2..], out long v)) return false; min = v; return true; }
        if (value.StartsWith("<=", StringComparison.Ordinal)) { if (!TryParseSize(value[2..], out long v)) return false; max = v; return true; }
        if (value.StartsWith('>')) { if (!TryParseSize(value[1..], out long v)) return false; min = v == long.MaxValue ? v : v + 1; return true; }
        if (value.StartsWith('<')) { if (!TryParseSize(value[1..], out long v)) return false; max = Math.Max(0, v - 1); return true; }
        if (!TryParseSize(value.TrimStart('='), out long exact)) return false;
        min = max = exact;
        return true;
    }

    internal static bool TryParseSize(string text, out long bytes)
    {
        bytes = 0;
        text = text.Trim().ToLowerInvariant();
        int digits = 0;
        while (digits < text.Length && (char.IsAsciiDigit(text[digits]) || text[digits] == '.')) digits++;
        if (digits == 0) return false;
        if (!double.TryParse(text.AsSpan(0, digits), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double number)) return false;
        double unit;
        switch (text[digits..].Trim())
        {
            case "": case "b": case "byte": case "bytes": unit = 1; break;
            case "k": case "kb": case "kib": unit = 1024; break;
            case "m": case "mb": case "mib": unit = 1024d * 1024; break;
            case "g": case "gb": case "gib": unit = 1024d * 1024 * 1024; break;
            case "t": case "tb": case "tib": unit = 1024d * 1024 * 1024 * 1024; break;
            default: return false;
        }
        double value = number * unit;
        if (double.IsNaN(value) || value < 0) return false;
        bytes = value >= long.MaxValue ? long.MaxValue : (long)value;
        return true;
    }

    // ---- dates (local time; the caller turns them into UTC) ----

    internal static bool TryParseDateRange(string value, DateTime now, out DateTime? from, out DateTime? before)
    {
        from = before = null;
        DateTime start, end;
        int dots = value.IndexOf("..", StringComparison.Ordinal);
        if (dots >= 0)
        {
            string a = value[..dots], b = value[(dots + 2)..];
            if (a.Length == 0 && b.Length == 0) return false;
            if (a.Length > 0) { if (!TryParseDate(a, now, out start, out _)) return false; from = start; }
            if (b.Length > 0) { if (!TryParseDate(b, now, out _, out end)) return false; before = end; }
            return true;
        }
        if (value.StartsWith(">=", StringComparison.Ordinal)) { if (!TryParseDate(value[2..], now, out start, out _)) return false; from = start; return true; }
        if (value.StartsWith("<=", StringComparison.Ordinal)) { if (!TryParseDate(value[2..], now, out _, out end)) return false; before = end; return true; }
        if (value.StartsWith('>')) { if (!TryParseDate(value[1..], now, out _, out end)) return false; from = end; return true; }
        if (value.StartsWith('<')) { if (!TryParseDate(value[1..], now, out start, out _)) return false; before = start; return true; }
        if (!TryParseDate(value, now, out start, out end)) return false;
        from = start;
        if (end != DateTime.MaxValue) before = end;
        return true;
    }

    // A date word or number as the span [start, end) it stands for. "week", "month" and "year" mean the last 7, 31
    // and 365 days up to now: on the first of a month "this month" would otherwise be nearly empty.
    private static bool TryParseDate(string text, DateTime now, out DateTime start, out DateTime end)
    {
        DateTime today = DateTime.SpecifyKind(now.Date, DateTimeKind.Local);
        start = end = default;
        switch (text.Trim().ToLowerInvariant())
        {
            case "today": start = today; end = today.AddDays(1); return true;
            case "yesterday": start = today.AddDays(-1); end = today; return true;
            case "week": case "thisweek": start = today.AddDays(-7); end = DateTime.MaxValue; return true;
            case "month": case "thismonth": start = today.AddDays(-31); end = DateTime.MaxValue; return true;
            case "year": case "thisyear": start = today.AddDays(-365); end = DateTime.MaxValue; return true;
        }
        string[] parts = text.Trim().Split('-', '/', '.');
        if (parts.Length is < 1 or > 3) return false;
        if (parts[0].Length != 4 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int year) || year < 1601 || year > 9000) return false;
        int month = 1, day = 1;
        if (parts.Length >= 2 && (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out month) || month < 1 || month > 12)) return false;
        if (parts.Length == 3 && (!int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out day) || day < 1 || day > DateTime.DaysInMonth(year, month))) return false;
        start = new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Local);
        end = parts.Length == 1 ? start.AddYears(1) : parts.Length == 2 ? start.AddMonths(1) : start.AddDays(1);
        return true;
    }
}
