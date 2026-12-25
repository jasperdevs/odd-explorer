using OddExplorer.Engine;
using OddExplorer.Services;
using OddExplorer.UI;

namespace OddExplorer.Explorer;

/// <summary>A list whose chosen file the quick preview shows, and in which its arrows go on.</summary>
internal interface IPreviewed
{
    Item? Current { get; }
    event Action? CurrentChanged;
    void Move(int by);
    void Open();
}

internal sealed class PreviewedPane(Pane pane) : IPreviewed
{
    public Item? Current => pane.Items.Current;
    public event Action? CurrentChanged { add => pane.SelectionChanged += value; remove => pane.SelectionChanged -= value; }
    public void Open() => pane.Items.OpenChosen(elsewhere: false);

    public void Move(int by)
    {
        var items = pane.Items;
        if (items.Current is not { } current)
            return;
        int row = items.RowOf(current) + by;
        if (row >= 0 && row < items.Count)
            items.Select([items.Items[row]]);
    }
}

internal sealed class PreviewedResults(ResultList list, Action open) : IPreviewed
{
    public Item? Current => list.Current is { } row ? Item.Of(row) : null;
    public event Action? CurrentChanged { add => list.CurrentChanged += value; remove => list.CurrentChanged -= value; }
    public void Move(int by) => list.Move(by, extend: false);
    public void Open() => open();
}
