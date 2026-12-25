namespace OddExplorer.Explorer;

public enum ViewKind { Details, List, Grid, Columns }
public enum SortKey { Name, Modified, Size, Kind, Created, Folder }
public enum GroupKey { None, Name, Modified, Size, Kind }

/// <summary>How one folder is shown. Each folder keeps its own, see <see cref="ViewMemory"/>.</summary>
public sealed record ViewSettings
{
    public ViewKind View { get; init; } = ViewKind.Details;
    public SortKey Sort { get; init; } = SortKey.Name;
    public bool Descending { get; init; }
    public GroupKey Group { get; init; }

    /// <summary>The edge of a picture in the grid.</summary>
    public int GridSize { get; init; } = 96;

    /// <summary>Of the columns behind the name, by <see cref="SortKey"/>. What is missing has its usual width.</summary>
    public Dictionary<SortKey, int> Widths { get; init; } = [];
    public IReadOnlyList<SortKey> Columns { get; init; } = [SortKey.Modified, SortKey.Kind, SortKey.Size];

    public static readonly int[] GridSizes = [64, 96, 144, 208];

    /// <summary>Newest and largest first is what people look for; names start at A.</summary>
    public ViewSettings SortBy(SortKey key) => this with
    {
        Sort = key,
        Descending = key == Sort ? !Descending : key is SortKey.Modified or SortKey.Created or SortKey.Size
    };

    public bool Equals(ViewSettings? other) => other is not null && (View, Sort, Descending, Group, GridSize) == (other.View, other.Sort, other.Descending, other.Group, other.GridSize)
        && Columns.SequenceEqual(other.Columns) && Widths.Count == other.Widths.Count && Widths.All(pair => other.Widths.TryGetValue(pair.Key, out int width) && width == pair.Value);

    public override int GetHashCode() => HashCode.Combine(View, Sort, Descending, Group, GridSize);
}
