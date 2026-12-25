using OddExplorer.Engine;
using OddExplorer.Services;

namespace OddExplorer.UI;

internal enum WhenChanged { Any, Today, Week, Month, Year, Older }
internal enum HowBig { Any, Small, Medium, Large, Huge }

/// <summary>What the buttons under the search box say. Whatever is typed is searched on top of it.</summary>
internal sealed record Filters
{
    public FileKind? Kind { get; init; }
    public WhenChanged Changed { get; init; }
    public HowBig Size { get; init; }
    public string? Folder { get; init; }
    public bool InsideFiles { get; init; }
    public SortBy Sort { get; init; } = SortBy.Relevance;

    public bool IsNone => Kind is null && Changed == WhenChanged.Any && Size == HowBig.Any && Folder is null;

    public SearchQuery ToQuery(string text, DateTime? now = null)
    {
        const long mega = 1024 * 1024;
        var today = (now ?? DateTime.Now).Date;
        DateTime? from = Changed switch
        {
            WhenChanged.Today => today,
            WhenChanged.Week => today.AddDays(-6),
            WhenChanged.Month => today.AddMonths(-1),
            WhenChanged.Year => today.AddYears(-1),
            _ => null,
        };
        var (least, most) = Size switch
        {
            HowBig.Small => ((long?)null, (long?)mega),
            HowBig.Medium => (mega, 100 * mega),
            HowBig.Large => (100 * mega, 1024 * mega),
            HowBig.Huge => (1024 * mega, null),
            _ => (null, null),
        };
        return new SearchQuery
        {
            Text = InsideFiles ? "" : text,
            Content = InsideFiles && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null,
            Kind = Kind,
            MinSize = least,
            MaxSize = most,
            ModifiedFrom = from,
            ModifiedBefore = Changed == WhenChanged.Older ? today.AddYears(-1) : null,
            InFolder = Folder,
        };
    }

    /// <summary>With nothing typed there is no best match, and the newest of a kind are what people look for.</summary>
    public SearchOptions ToOptions(string text, int count, bool isRepeat = false) => new()
    {
        Sort = Sort == SortBy.Relevance && string.IsNullOrWhiteSpace(text) ? SortBy.Modified : Sort,
        Descending = Sort is SortBy.Relevance or SortBy.Modified or SortBy.Size,
        Count = count,
        IsRepeat = isRepeat,
    };

    public static string Name(FileKind? kind) => kind switch
    {
        null => "Everything",
        FileKind.Folder => "Folders",
        FileKind.Document => "Documents",
        FileKind.Picture => "Pictures",
        FileKind.Video => "Videos",
        FileKind.Audio => "Music and sound",
        FileKind.Archive => "Archives",
        FileKind.Code => "Code",
        FileKind.App => "Apps",
        _ => "Other",
    };

    public static string Name(WhenChanged when) => when switch
    {
        WhenChanged.Today => "Today",
        WhenChanged.Week => "Last 7 days",
        WhenChanged.Month => "Last month",
        WhenChanged.Year => "Last year",
        WhenChanged.Older => "Older than a year",
        _ => "Any time",
    };

    public static string Name(HowBig size) => size switch
    {
        HowBig.Small => "Under 1 MB",
        HowBig.Medium => "1 to 100 MB",
        HowBig.Large => "100 MB to 1 GB",
        HowBig.Huge => "Over 1 GB",
        _ => "Any size",
    };

    public static string Name(SortBy sort) => sort switch
    {
        SortBy.Name => "Name",
        SortBy.Path => "Folder",
        SortBy.Size => "Largest first",
        SortBy.Modified => "Newest first",
        _ => "Best match",
    };
}
