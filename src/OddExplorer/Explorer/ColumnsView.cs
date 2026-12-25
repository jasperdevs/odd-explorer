using System.Windows;
using System.Windows.Controls;
using OddExplorer.UI;
using OddSnap.UI;

namespace OddExplorer.Explorer;

/// <summary>One folder beside the other: what is chosen in a column opens in the next.</summary>
internal sealed class ColumnsView : ScrollViewer
{
    private const double ColumnWidth = 240;
    private readonly StackPanel _columns = new() { Orientation = System.Windows.Controls.Orientation.Horizontal };
    private readonly List<Column> _all = [];
    private readonly Workspace _space;
    private readonly Action<ItemsView, Func<string?>> _prepare;
    private Column? _active;

    public sealed record Column(FolderModel Model, ItemsView Items, Border Frame);

    /// <param name="prepare">Connects a new column to the menus, dragging and keys that every list has.</param>
    public ColumnsView(Workspace space, Action<ItemsView, Func<string?>> prepare)
    {
        (_space, _prepare) = (space, prepare);
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        Focusable = false;
        Content = _columns;
        SizeChanged += (_, _) => { foreach (var column in _all) column.Frame.Height = ViewportHeight > 0 ? ViewportHeight : ActualHeight; };
    }

    /// <summary>The deepest folder that is open now, and it is not the one before.</summary>
    public event Action<string>? FolderChanged;
    public event Action? SelectionChanged;

    /// <summary>The files of a column are there, or others.</summary>
    public event Action<ItemsView>? Read;

    public IReadOnlyList<Column> All => _all;
    public ItemsView? Active => _active?.Items;

    /// <summary>The list that shows this folder. null when none does.</summary>
    public ItemsView? ListOf(string folder) => _all.Find(column => Services.Finder.Same(column.Model.Path, folder))?.Items;
    public FolderModel? Last => _all.LastOrDefault()?.Model;

    public void Open(string folder)
    {
        // Going to a folder that is open already only closes what is behind it.
        int known = _all.FindIndex(column => Services.Finder.Same(column.Model.Path, folder));
        CloseAfter(known);
        if (known < 0)
            Append(folder);
        Activate(_all[^1]);
    }

    private void CloseAfter(int index)
    {
        while (_all.Count > index + 1)
        {
            var last = _all[^1];
            _all.RemoveAt(_all.Count - 1);
            last.Model.Dispose();
            _columns.Children.Remove(last.Frame);
        }
    }

    private void Append(string folder)
    {
        var model = new FolderModel(_space.Explorer);
        var items = new ItemsView { ShowsExtensions = _space.Explorer.ShowExtensions };
        var message = new TextBlock { FontSize = Sizes.SmallText, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16), IsHitTestVisible = false };
        message.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        var frame = new Border { Width = ColumnWidth, BorderThickness = new Thickness(0, 0, 1, 0), Child = new Grid { Children = { items, message } }, Height = ViewportHeight > 0 ? ViewportHeight : double.NaN };
        frame.SetResourceReference(Border.BorderBrushProperty, "DividerStrokeColorDefaultBrush");
        var column = new Column(model, items, frame);
        var view = _space.Memory.For(folder) with { View = ViewKind.Columns, Group = GroupKey.None };
        model.Changed += isNew =>
        {
            items.Show(model.Shown, model.View, isNew);
            message.Text = model.State == FolderState.Problem ? Pane.WhyNot(model.Problem ?? Files.FolderProblem.Other)
                : model.State != FolderState.Loading && items.Count == 0 ? Services.Words.T("This folder is empty") : "";
            Read?.Invoke(items);
        };
        items.GotKeyboardFocus += (_, _) => Activate(column);
        items.SelectionChanged += () => Selected(column);
        items.PreviewMouseLeftButtonUp += (_, _) => Clicked(column);
        _prepare(items, () => model.Path);
        _all.Add(column);
        _columns.Children.Add(frame);
        model.Open(folder, view);
        UpdateLayout();
        ScrollToHorizontalOffset(ExtentWidth);
    }

    private void Activate(Column column)
    {
        if (_active == column)
            return;
        _active = column;
        SelectionChanged?.Invoke();
    }

    private void Selected(Column column)
    {
        Activate(column);
        int at = _all.IndexOf(column);
        if (at < 0)
            return;
        var folder = column.Items.Chosen.Count == 1 && column.Items.Current is { Opens: true } one ? one.Path : null;
        if (at + 1 < _all.Count && folder is not null && Services.Finder.Same(_all[at + 1].Model.Path, folder))
        {
            SelectionChanged?.Invoke();
            return;
        }

        CloseAfter(at);
        if (folder is not null)
            Append(folder);
        FolderChanged?.Invoke(_all[^1].Model.Path);
        SelectionChanged?.Invoke();
    }

    /// <summary>A click on the folder that is chosen already goes back to it: what is open behind it closes.</summary>
    internal void Clicked(Column column)
    {
        int next = _all.IndexOf(column) + 1;
        if (next == 0 || next >= _all.Count || column.Items.IsRenaming || column.Items.Chosen.Count != 1 || column.Items.Chosen.First() is not { Opens: true } one || !Services.Finder.Same(_all[next].Model.Path, one.Path)
            || next == _all.Count - 1 && _all[next].Items.Chosen.Count == 0)
            return;
        CloseAfter(next);
        _all[next].Items.Select([]);
        Activate(column);
        FolderChanged?.Invoke(_all[^1].Model.Path);
        SelectionChanged?.Invoke();
    }

    /// <summary>Left and right go between the columns.</summary>
    public bool Step(int by)
    {
        int to = (_active is null ? 0 : _all.IndexOf(_active)) + by;
        if (to < 0 || to >= _all.Count)
            return false;
        var column = _all[to];
        column.Items.Focus();
        if (by > 0 && column.Items.Chosen.Count == 0 && column.Items.Count > 0)
            column.Items.Select([column.Items.Items[0]]);
        Activate(column);
        return true;
    }

    public void Refresh()
    {
        foreach (var column in _all)
        {
            column.Items.ShowsExtensions = _space.Explorer.ShowExtensions;
            column.Model.Refresh();
        }
    }

    public void Use(ViewSettings view)
    {
        foreach (var column in _all)
            column.Model.Use(view with { View = ViewKind.Columns, Group = GroupKey.None });
    }

    public void Close() => CloseAfter(-1);
}
