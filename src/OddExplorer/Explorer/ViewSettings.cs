namespace OddExplorer.Explorer;

public enum ViewKind { Details, List, Grid, Columns }
public enum SortKey { Name, Modified, Size, Kind, Created, Folder, Taken, Length, Pixels, Artist, Title }
public enum GroupKey { None, Name, Modified, Size, Kind }

/// <summary>How one folder is shown. Each folder keeps its own, see <see cref="ViewMemory"/>.</summary>
public sealed record ViewSettings
{
    public ViewKind View { get; init; } = ViewKind.Details;
    public SortKey Sort { get; init; } = SortKey.Name;
    public bool Descending { get; init; }
    public GroupKey Group { get; init; }

    /// <summary>The edge of a picture in the grid.</summary>
    public int GridSize { get => _gridSize; init => _gridSize = Array.IndexOf(GridSizes, value) >= 0 ? value : 96; }

    /// <summary>Of the columns behind the name, by <see cref="SortKey"/>. What is missing has its usual width.</summary>
    public Dictionary<SortKey, int> Widths { get => _widths; init => _widths = value ?? []; }
    public IReadOnlyList<SortKey> Columns { get => _columns; init => _columns = value ?? Usual; }

    public static readonly int[] GridSizes = [64, 96, 144, 208];
    private static readonly IReadOnlyList<SortKey> Usual = [SortKey.Modified, SortKey.Kind, SortKey.Size];

    // From a file anything can come, also nothing: what is not possible is as usual.
    private readonly int _gridSize = 96;
    private readonly Dictionary<SortKey, int> _widths = [];
    private readonly IReadOnlyList<SortKey> _columns = Usual;

    /// <summary>Newest and largest first is what people look for; names start at A.</summary>
    public ViewSettings SortBy(SortKey key) => this with
    {
        Sort = key,
        Descending = key == Sort ? !Descending : key is SortKey.Modified or SortKey.Created or SortKey.Size or SortKey.Taken or SortKey.Length or SortKey.Pixels
    };

    /// <summary>The columns behind the name. In search results the folder is always one of them.</summary>
    public IReadOnlyList<SortKey> Shown(bool folders) => folders && !Columns.Contains(SortKey.Folder) ? [SortKey.Folder, .. Columns] : Columns;

    /// <summary>A step larger or smaller: rows, a list, and pictures of each size. null at the end, and in columns.</summary>
    public ViewSettings? Resized(int by)
    {
        int at = View switch { ViewKind.Details => 0, ViewKind.List => 1, ViewKind.Grid => 2 + Math.Max(0, Array.IndexOf(GridSizes, GridSize)), _ => -1 };
        int to = at + Math.Sign(by);
        return at < 0 || to < 0 || to >= GridSizes.Length + 2 ? null
            : to < 2 ? this with { View = (ViewKind)to } : this with { View = ViewKind.Grid, GridSize = GridSizes[to - 2] };
    }

    public bool Equals(ViewSettings? other) => other is not null && (View, Sort, Descending, Group, GridSize) == (other.View, other.Sort, other.Descending, other.Group, other.GridSize)
        && Columns.SequenceEqual(other.Columns) && Widths.Count == other.Widths.Count && Widths.All(pair => other.Widths.TryGetValue(pair.Key, out int width) && width == pair.Value);

    public override int GetHashCode() => HashCode.Combine(View, Sort, Descending, Group, GridSize, Columns.Aggregate(0, (hash, key) => hash * 31 + (int)key + 1));
}
