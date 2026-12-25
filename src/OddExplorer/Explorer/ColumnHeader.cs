using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using OddExplorer.Services;
using OddExplorer.UI;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;

namespace OddExplorer.Explorer;

internal readonly record struct ShownColumn(SortKey Key, double Left, double Width);

/// <summary>The names of the columns. A click sorts, the edges change the width, the right button chooses which ones there are.</summary>
internal sealed class ColumnHeader : Border
{
    public const double LeastName = 170;
    private static readonly SortKey[] All = [SortKey.Modified, SortKey.Created, SortKey.Kind, SortKey.Size];
    private readonly Canvas _canvas = new();
    private ViewSettings _view = new();
    private bool _folders;
    private double _room;
    private Dictionary<SortKey, int> _widths = [];

    public ColumnHeader()
    {
        Height = 32;
        Child = _canvas;
        Background = System.Windows.Media.Brushes.Transparent;
        BorderThickness = new Thickness(0, 0, 0, 1);
        SetResourceReference(BorderBrushProperty, "DividerStrokeColorDefaultBrush");
        ClipToBounds = true;
        MouseRightButtonUp += (_, e) => { e.Handled = true; ChooseColumns(); };
    }

    public event Action<SortKey>? SortRequested;
    public event Action<Dictionary<SortKey, int>, IReadOnlyList<SortKey>>? ColumnsChanged;
    public event Action? Resizing;

    /// <summary>The first one is the name.</summary>
    public IReadOnlyList<ShownColumn> Shown { get; private set; } = [];
    public double NameWidth => Shown.Count > 0 ? Shown[0].Width : 200;

    public static string Title(SortKey key) => Words.T(key switch
    {
        SortKey.Modified => "Changed",
        SortKey.Created => "Created",
        SortKey.Size => "Size",
        SortKey.Kind => "Kind",
        SortKey.Folder => "Folder",
        _ => "Name"
    });

    private int WidthOf(SortKey key) => _widths.TryGetValue(key, out int width) ? Math.Clamp(width, 60, 600) : key switch { SortKey.Folder => 240, SortKey.Kind => 130, SortKey.Size => 96, _ => 124 };

    public void Show(ViewSettings view, bool folders)
    {
        (_view, _folders, _widths) = (view, folders, new(view.Widths));
        if (_room > 0)
            Fit(_room);
    }

    /// <summary>The name takes what the others leave. When that gets too little, the kind goes first, which the icon shows as well, and then the last columns.</summary>
    public void Fit(double room)
    {
        _room = room;
        List<SortKey> keys = _folders ? [SortKey.Folder, .. _view.Columns] : [.. _view.Columns];
        while (keys.Count > 0 && room - keys.Sum(WidthOf) < (keys.Contains(SortKey.Kind) ? 230 : LeastName))
            keys.RemoveAt(keys.IndexOf(SortKey.Kind) is >= 0 and var kind ? kind : keys.Count - 1);
        double name = room - keys.Sum(WidthOf), left = name;
        var shown = new List<ShownColumn> { new(SortKey.Name, 0, name) };
        foreach (var key in keys)
        {
            shown.Add(new ShownColumn(key, left, WidthOf(key)));
            left += WidthOf(key);
        }

        Shown = shown;
        Build();
    }

    private void Build()
    {
        _canvas.Children.Clear();
        foreach (var column in Shown)
        {
            var text = new TextBlock { Text = Title(column.Key), FontSize = Sizes.SmallText, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            var line = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, HorizontalAlignment = column.Key == SortKey.Size ? System.Windows.HorizontalAlignment.Right : System.Windows.HorizontalAlignment.Left, Margin = new Thickness(column.Key == SortKey.Name ? 12 : 8, 0, 8, 0), Children = { text } };
            if (_view.Sort == column.Key)
            {
                var arrow = Icons.Of(_view.Descending ? "\uE70D" : "\uE70E", 8);
                arrow.Margin = new Thickness(6, 1, 0, 0);
                arrow.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
                line.Children.Add(arrow);
            }

            var back = new Border { Child = line, Width = Math.Max(0, column.Width), Height = 31, CornerRadius = new CornerRadius(4), Background = System.Windows.Media.Brushes.Transparent };
            back.MouseEnter += (_, _) => back.SetResourceReference(BackgroundProperty, "SubtleFillColorSecondaryBrush");
            back.MouseLeave += (_, _) => back.Background = System.Windows.Media.Brushes.Transparent;
            back.MouseLeftButtonUp += (_, e) => { e.Handled = true; SortRequested?.Invoke(column.Key); };
            AutomationProperties.SetName(back, Title(column.Key));
            Canvas.SetLeft(back, column.Left + 8);
            _canvas.Children.Add(back);
        }

        // The edge on the left of a column is its own: the name gives and takes what changes.
        foreach (var column in Shown.Skip(1))
        {
            var edge = new Border { Width = 9, Height = 31, Background = System.Windows.Media.Brushes.Transparent, Cursor = System.Windows.Input.Cursors.SizeWE };
            var mark = new Border { Width = 1, Margin = new Thickness(4, 8, 4, 8) };
            mark.SetResourceReference(BackgroundProperty, "DividerStrokeColorDefaultBrush");
            edge.Child = mark;
            Canvas.SetLeft(edge, column.Left + 8 - 4);
            double from = 0;
            int before = 0;
            edge.MouseLeftButtonDown += (_, e) => { e.Handled = true; from = e.GetPosition(this).X; before = WidthOf(column.Key); edge.CaptureMouse(); };
            edge.MouseMove += (_, e) =>
            {
                if (!edge.IsMouseCaptured)
                    return;
                double others = Shown.Skip(1).Where(other => other.Key != column.Key).Sum(other => other.Width);
                _widths[column.Key] = (int)Math.Clamp(before + from - e.GetPosition(this).X, 60, Math.Max(60, _room - others - LeastName));
                Move();
            };
            edge.MouseLeftButtonUp += (_, e) =>
            {
                if (!edge.IsMouseCaptured)
                    return;
                e.Handled = true;
                edge.ReleaseMouseCapture();
                ColumnsChanged?.Invoke(new(_widths), _view.Columns);
            };
            _canvas.Children.Add(edge);
        }
    }

    /// <summary>While an edge is dragged only the places change. The edge itself has to stay the one that is held.</summary>
    private void Move()
    {
        double left = _room - Shown.Skip(1).Sum(column => (double)WidthOf(column.Key));
        var shown = new List<ShownColumn> { new(SortKey.Name, 0, left) };
        foreach (var column in Shown.Skip(1))
        {
            shown.Add(new ShownColumn(column.Key, left, WidthOf(column.Key)));
            left += WidthOf(column.Key);
        }

        Shown = shown;
        for (int i = 0; i < shown.Count; i++)
        {
            var back = (Border)_canvas.Children[i];
            Canvas.SetLeft(back, shown[i].Left + 8);
            back.Width = Math.Max(0, shown[i].Width);
            if (i > 0)
                Canvas.SetLeft(_canvas.Children[shown.Count + i - 1], shown[i].Left + 8 - 4);
        }

        Resizing?.Invoke();
    }

    private void ChooseColumns()
    {
        var menu = new System.Windows.Controls.ContextMenu { PlacementTarget = this };
        foreach (var key in All)
        {
            var item = new System.Windows.Controls.MenuItem { Header = Title(key), IsCheckable = true, IsChecked = _view.Columns.Contains(key), StaysOpenOnClick = true };
            item.Click += (_, _) =>
            {
                var now = _view.Columns.Contains(key) ? _view.Columns.Where(other => other != key).ToArray() : [.. All.Where(other => other == key || _view.Columns.Contains(other))];
                _view = _view with { Columns = now };
                ColumnsChanged?.Invoke(new(_widths), now);
            };
            menu.Items.Add(item);
        }

        menu.IsOpen = true;
    }
}
