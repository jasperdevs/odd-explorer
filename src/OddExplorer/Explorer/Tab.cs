using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OddExplorer.Services;
using OddExplorer.UI;
using OddSnap.UI;

namespace OddExplorer.Explorer;

/// <summary>A tab: one folder, or two beside each other.</summary>
internal sealed class Tab : Grid
{
    private readonly Workspace _space;
    private readonly Action<Pane> _prepare;
    private readonly List<Side> _sides = [];
    private double _share = 0.5, _shareBefore;

    private sealed record Side(Pane Pane, Border Head, TextBlock Name, DockPanel Frame);

    public Tab(Workspace space, Action<Pane> prepare, Location start, Location? beside = null)
    {
        (_space, _prepare) = (space, prepare);
        Add(start);
        Active = _sides[0].Pane;
        if (beside is not null)
            Split(beside);
        Active = _sides[0].Pane;
        LayOut();
    }

    public Pane Active { get; private set; }
    public Pane? Other => _sides.Count == 2 ? _sides[_sides[0].Pane == Active ? 1 : 0].Pane : null;
    public IEnumerable<Pane> Panes => _sides.Select(side => side.Pane);
    public SavedTab Saved => new(_sides[0].Pane.Place.Saved, _sides.Count == 2 ? _sides[1].Pane.Place.Saved : null);
    public event Action? ActiveChanged;

    private void Add(Location start)
    {
        var pane = new Pane(_space, start);
        var name = new TextBlock { FontSize = Sizes.SmallText, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        LocalizationService.SetSkipContentLocalization(name, true);
        LocalizationService.SetIsLeftToRight(name, true);
        var close = SearchWindow.IconButton(Icons.Close, "Close this side", () => Close(pane));
        close.Width = close.MinWidth = 24;
        close.Height = 24;
        ((TextBlock)close.Content).FontSize = 10;
        DockPanel.SetDock(close, Dock.Right);
        var head = new Border { Padding = new Thickness(20, 2, 8, 2), Child = new DockPanel { Children = { close, name } }, BorderThickness = new Thickness(0, 0, 0, 1) };
        head.SetResourceReference(Border.BorderBrushProperty, "DividerStrokeColorDefaultBrush");
        var frame = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        frame.Children.Add(head);
        frame.Children.Add(pane);
        pane.PreviewMouseDown += (_, _) => Activate(pane);
        pane.GotKeyboardFocus += (_, _) => Activate(pane);
        pane.PlaceChanged += Paint;
        _sides.Add(new Side(pane, head, name, frame));
        _prepare(pane);
    }

    public void Activate(Pane pane)
    {
        if (Active == pane)
            return;
        Active = pane;
        Paint();
        ActiveChanged?.Invoke();
    }

    public void Split(Location place)
    {
        if (_sides.Count == 2)
        {
            Other!.Go(place);
            return;
        }

        Add(place);
        LayOut();
        Activate(_sides[1].Pane);
    }

    public void Close(Pane pane)
    {
        if (_sides.Count < 2)
            return;
        var side = _sides.First(one => one.Pane == pane);
        _sides.Remove(side);
        Active = _sides[0].Pane;
        side.Pane.Dispose();
        LayOut();
        ActiveChanged?.Invoke();
        Active.FocusItems();
    }

    private void LayOut()
    {
        Children.Clear();
        ColumnDefinitions.Clear();
        foreach (var side in _sides)
        {
            if (Children.Count > 0)
            {
                ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var splitter = new Splitter("Width of the sides", () => _shareBefore = _share, (by, _) =>
                {
                    _share = Math.Clamp(_shareBefore + by / Math.Max(1, ActualWidth), 0.2, 0.8);
                    ColumnDefinitions[0].Width = new GridLength(_share, GridUnitType.Star);
                    ColumnDefinitions[2].Width = new GridLength(1 - _share, GridUnitType.Star);
                });
                SetColumn(splitter, 1);
                Children.Add(splitter);
            }

            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(_sides.Count == 1 ? 1 : Children.Count == 0 ? _share : 1 - _share, GridUnitType.Star) });
            SetColumn(side.Frame, ColumnDefinitions.Count - 1);
            Children.Add(side.Frame);
        }

        Paint();
    }

    /// <summary>With two sides each says where it is, and the one that is used has its name in the darker letters.</summary>
    private void Paint()
    {
        foreach (var side in _sides)
        {
            side.Head.Visibility = _sides.Count == 2 ? Visibility.Visible : Visibility.Collapsed;
            side.Name.Text = side.Pane.Place.Title;
            side.Name.ToolTip = side.Pane.Place.Kind == PageKind.Folder ? side.Pane.Place.Path : null;
            side.Name.FontWeight = side.Pane == Active ? FontWeights.SemiBold : FontWeights.Normal;
            side.Name.SetResourceReference(TextBlock.ForegroundProperty, side.Pane == Active ? "TextFillColorPrimaryBrush" : "TextFillColorTertiaryBrush");
        }
    }

    public void Close()
    {
        foreach (var side in _sides)
            side.Pane.Dispose();
    }
}
