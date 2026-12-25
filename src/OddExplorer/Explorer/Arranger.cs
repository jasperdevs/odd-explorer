using System.Globalization;
using OddExplorer.Engine;
using OddExplorer.Files;
using OddExplorer.Services;
using OddSnap.Services;

namespace OddExplorer.Explorer;

/// <summary>Puts a folder in order and into groups. Without a window, so it runs beside everything else and can be tested.</summary>
internal static class Arranger
{
    /// <summary>An item as it was at one moment.</summary>
    internal readonly record struct Copy(Item Item, Entry Entry, long Size, Shell.ColumnFacts? Facts = null)
    {
        public bool IsFolder => (Entry.Flags & Files.EntryFlags.Folder) != 0;
        public string Name => Item.Label ?? Entry.Name;
        public bool IsHidden => (Entry.Flags & (Files.EntryFlags.Hidden | Files.EntryFlags.System)) != 0;
        public string Extension => IsFolder ? "" : System.IO.Path.GetExtension(Entry.Name);
    }

    public static Arranged Arrange(IReadOnlyCollection<Copy> all, ViewSettings view, bool showHidden, bool foldersFirst, DateTime now, string filter = "")
    {
        var items = new List<Copy>(all.Count);
        foreach (var item in all)
            if ((showHidden || !item.IsHidden) && Fits(item.Name, filter))
                items.Add(item);
        var names = new NaturalOrder(LocalizationService.CurrentCulture);
        Comparison<Copy> by = view.Sort switch
        {
            SortKey.Modified => (a, b) => a.Entry.ModifiedTicksUtc.CompareTo(b.Entry.ModifiedTicksUtc),
            SortKey.Created => (a, b) => a.Entry.CreatedTicksUtc.CompareTo(b.Entry.CreatedTicksUtc),
            SortKey.Size => (a, b) => a.Size.CompareTo(b.Size),
            SortKey.Kind => (a, b) => Compare(a.Extension, b.Extension),
            SortKey.Folder => (a, b) => names.Compare(a.Item.Folder, b.Item.Folder),
            SortKey.Taken => (a, b) => Nullable.Compare(a.Facts?.Taken, b.Facts?.Taken),
            SortKey.Length => (a, b) => (a.Facts?.Seconds ?? 0).CompareTo(b.Facts?.Seconds ?? 0),
            SortKey.Pixels => (a, b) => Pixels(a).CompareTo(Pixels(b)),
            SortKey.Artist => (a, b) => names.Compare(a.Facts?.Artist ?? "", b.Facts?.Artist ?? ""),
            SortKey.Title => (a, b) => names.Compare(a.Facts?.Title ?? "", b.Facts?.Title ?? ""),
            _ => (a, b) => names.Compare(a.Name, b.Name)
        };
        int direction = view.Descending ? -1 : 1;
        bool byFacts = ItemFacts.Has(view.Sort);
        bool grouped = view.Group != GroupKey.None && view.View != ViewKind.Columns;
        var today = now.ToLocalTime().Date;
        var groups = grouped ? items.ToDictionary(item => item.Item, item => GroupOf(item, view.Group, today)) : null;
        // A group follows the direction only when it is about the same thing: with the newest files first, "Today" is on top.
        int groupDirection = (view.Group, view.Sort) is (GroupKey.Name, SortKey.Name) or (GroupKey.Size, SortKey.Size) or (GroupKey.Modified, SortKey.Modified) ? direction : view.Group is GroupKey.Modified or GroupKey.Size ? -1 : 1;

        items = Sorted(items, (a, b) =>
        {
            if (groups is not null && groups[a.Item].Order.CompareTo(groups[b.Item].Order) is not 0 and var group)
                return group * groupDirection;
            if (groups is not null && string.CompareOrdinal(groups[a.Item].Title, groups[b.Item].Title) is not 0 and var title)
                return title;
            if (foldersFirst && a.IsFolder != b.IsFolder)
                return a.IsFolder ? -1 : 1;
            // Whoever sorts by the artist looks for artists: files without one come last, in both directions.
            if (byFacts && IsEmpty(a, view.Sort) is var empty && empty != IsEmpty(b, view.Sort))
                return empty ? 1 : -1;
            int order = by(a, b) * direction;
            if (order != 0)
                return order;
            order = view.Sort == SortKey.Name ? 0 : names.Compare(a.Name, b.Name);
            return order != 0 ? order : string.CompareOrdinal(a.Entry.Name, b.Entry.Name);
        });

        var made = new List<Group>();
        if (groups is not null)
            for (int i = 0; i < items.Count;)
            {
                string title = groups[items[i].Item].Title;
                int first = i;
                while (i < items.Count && groups[items[i].Item].Title == title)
                    i++;
                made.Add(new Group(title, first, i - first));
            }

        return new Arranged([.. items.Select(item => item.Item)], made);
    }

    private static long Pixels(Copy item) => item.Facts is { } facts ? (long)facts.Width * facts.Height : 0;

    private static bool IsEmpty(Copy item, SortKey key) => item.Facts is not { } facts || key switch
    {
        SortKey.Taken => facts.Taken is null,
        SortKey.Length => facts.Seconds == 0,
        SortKey.Pixels => facts.Width == 0,
        SortKey.Artist => facts.Artist is null,
        _ => facts.Title is null
    };

    /// <summary>What is not in a folder, such as search results, by something that has to be read first. null when nobody wants it any more.</summary>
    public static async Task<Arranged?> ByFacts(IReadOnlyList<Item> items, ViewSettings view, CancellationToken ct, Action<int>? read = null)
    {
        if (await ItemFacts.ReadAll(items, ct, read).ConfigureAwait(false) is not { } facts)
            return null;
        return Arrange([.. items.Select((item, i) => new Copy(item, item.Entry, item.Size, facts[i]))], view, showHidden: true, foldersFirst: false, DateTime.UtcNow);
    }

    internal static bool Fits(string name, string filter) => filter.Length == 0
        || (filter.AsSpan().ContainsAny('*', '?') ? System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(filter, name)
            : CultureInfo.InvariantCulture.CompareInfo.IndexOf(name, filter, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0);

    /// <summary>Large folders are put in order in parts, on several processors, and the parts are then joined two by two.</summary>
    internal static List<T> Sorted<T>(List<T> items, Comparison<T> order)
    {
        int parts = items.Count < 4_000 ? 1 : (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)Math.Clamp(Environment.ProcessorCount, 1, 16));
        if (parts == 1)
        {
            items.Sort(order);
            return items;
        }

        T[] from = [.. items], to = new T[from.Length];
        int Start(int part, int of) => (int)((long)from.Length * part / of);
        Parallel.For(0, parts, part => from.AsSpan(Start(part, parts)..Start(part + 1, parts)).Sort(order));
        for (; parts > 1; parts /= 2)
        {
            var (source, target, count) = (from, to, parts);
            Parallel.For(0, count / 2, pair =>
            {
                int a = Start(pair * 2, count), endA = Start(pair * 2 + 1, count), b = endA, endB = Start(pair * 2 + 2, count);
                for (int at = a; at < endB; at++)
                    target[at] = b >= endB || a < endA && order(source[a], source[b]) <= 0 ? source[a++] : source[b++];
            });
            (from, to) = (to, from);
        }

        return [.. from];
    }

    private static int Compare(string a, string b) => string.Compare(a, b, StringComparison.OrdinalIgnoreCase);

    private static (int Order, string Title) GroupOf(Copy item, GroupKey key, DateTime today) => key switch
    {
        GroupKey.Name => Letter(item.Name),
        GroupKey.Kind => ((int)item.Item.Kind == 0 ? 99 : (int)item.Item.Kind, Words.KindGroup(item.Item.Kind)),
        GroupKey.Size => item.Size switch
        {
            < 0 => (-1, Words.T("Folders")),
            0 => (0, Words.T("Empty")),
            < 100_000 => (1, Words.T("Small, under 100 KB")),
            < 10_000_000 => (2, Words.T("Medium, under 10 MB")),
            < 1_000_000_000 => (3, Words.T("Large, under 1 GB")),
            _ => (4, Words.T("Very large, over 1 GB"))
        },
        GroupKey.Modified => When(item.Entry.ModifiedTicksUtc <= 0 ? DateTime.MinValue : new DateTime(item.Entry.ModifiedTicksUtc, DateTimeKind.Utc).ToLocalTime().Date, today),
        _ => (0, "")
    };

    private static (int, string) Letter(string name)
    {
        if (name.Length == 0)
            return (0, "#");
        if (char.IsAsciiDigit(name[0]))
            return (1, "0 – 9");
        if (!char.IsLetter(name[0]))
            return (0, "#");
        // "É" belongs to "E". Letters that are written with two characters stay as they are.
        string first = StringInfo.GetNextTextElement(name).Normalize(System.Text.NormalizationForm.FormD);
        string letter = char.IsSurrogate(first[0]) ? first[..Math.Min(2, first.Length)] : first[..1].ToUpper(LocalizationService.CurrentCulture);
        return (2 + char.ConvertToUtf32(letter, 0), letter);
    }

    private static (int, string) When(DateTime day, DateTime today)
    {
        int days = (today - day).Days;
        int sinceWeekBegan = ((int)today.DayOfWeek - (int)LocalizationService.CurrentCulture.DateTimeFormat.FirstDayOfWeek + 7) % 7;
        return days switch
        {
            < 0 => (99_999, Words.T("Later")),
            0 => (99_998, Words.T("Today")),
            1 => (99_997, Words.T("Yesterday")),
            _ when days <= sinceWeekBegan => (99_996, Words.T("Earlier this week")),
            _ when days <= sinceWeekBegan + 7 => (99_995, Words.T("Last week")),
            _ when day.Year == today.Year && day.Month == today.Month => (99_994, Words.T("Earlier this month")),
            _ when day.Year == today.Year => (12_000 + day.Month, day.ToString("MMMM", LocalizationService.CurrentCulture)),
            _ when day.Year < 1971 => (0, Words.T("No date")),
            _ => (day.Year, day.Year.ToString(CultureInfo.InvariantCulture))
        };
    }
}
