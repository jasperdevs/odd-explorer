using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shell;
using OddExplorer.Services;
using OddExplorer.UI;
using OddSnap.UI;

namespace OddExplorer.Explorer;

/// <summary>The tabs at the top of the window. They can be put in another order, closed with the middle button, and files can be let go on one, or held over it to open it.</summary>
internal sealed class TabStrip : Grid
{
    private const double Widest = 220, Narrowest = 60;
    private readonly StackPanel _row = new() { Orientation = System.Windows.Controls.Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom };
    private readonly Wpf.Ui.Controls.Button _add, _all;
    private readonly System.Windows.Threading.DispatcherTimer _spring = new() { Interval = TimeSpan.FromMilliseconds(700) };
    private IReadOnlyList<string> _titles = [];
    private int _current, _held = -1, _springsTo = -1;
    private double _heldAt;
    private int _first; // the leftmost one that is shown, when there are more than fit

    public TabStrip()
    {
        LocalizationService.SetSkipContentLocalization(this, true);
        _add = SearchWindow.IconButton(Icons.Add, "New tab", () => Added?.Invoke(), "Ctrl+T");
        ((TextBlock)_add.Content).FontSize = 12;
        _add.Margin = new Thickness(4, 0, 0, 2);
        _add.VerticalAlignment = VerticalAlignment.Bottom;
        WindowChrome.SetIsHitTestVisibleInChrome(_add, true);
        _all = SearchWindow.IconButton(Icons.Down, "All tabs", () => AllRequested?.Invoke(_all!));
        ((TextBlock)_all.Content).FontSize = 10;
        _all.Margin = new Thickness(0, 0, 0, 2);
        _all.VerticalAlignment = VerticalAlignment.Bottom;
        WindowChrome.SetIsHitTestVisibleInChrome(_all, true);
        Children.Add(_row);
        SizeChanged += (_, _) => { ShowCurrent(); Build(); };
        MouseWheel += (_, e) => { _first += e.Delta > 0 ? -1 : 1; Build(); };
        _spring.Tick += (_, _) => { _spring.Stop(); if (_springsTo >= 0) Chosen?.Invoke(_springsTo); };
    }

    public event Action<int>? Chosen;
    public event Action<int>? Closed;
    public event Action? Added;

    /// <summary>There are more than fit. The list has all of them.</summary>
    public event Action<UIElement>? AllRequested;
    public event Action<int, int>? Moved;
    public event Action<int, UIElement>? MenuRequested;

    /// <summary>A tab was pulled out of the row: it becomes a window of its own.</summary>
    public event Action<int>? TornOff;

    /// <summary>Where files go that are let go on a tab. Held longer, the tab opens.</summary>
    public Func<int, string?>? FolderOf { get; set; }
    public event Action<int, string, IReadOnlyList<string>, DropWish>? Dropped;

    public void Show(IReadOnlyList<string> titles, int current)
    {
        (_titles, _current) = (titles, current);
        ShowCurrent();
        Build();
    }

    /// <summary>For tests: the ones in sight, and whether there is the list of all.</summary>
    internal (int First, int Count, bool HasList) InSight => (_first, _row.Children.OfType<Border>().Count(), _row.Children.Contains(_all));

    private void ShowCurrent()
    {
        var (_, fit) = Room();
        _first = Math.Clamp(_first, Math.Max(0, _current - fit + 1), Math.Max(0, _current));
    }

    private void Build()
    {
        _row.Children.Clear();
        var (width, fit) = Room();
        _first = Math.Clamp(_first, 0, Math.Max(0, _titles.Count - fit));
        for (int i = _first; i < Math.Min(_titles.Count, _first + fit); i++)
            _row.Children.Add(Make(i, width));
        _row.Children.Add(_add);
        if (fit < _titles.Count)
            _row.Children.Add(_all);
    }

    /// <summary>How wide each one is, and how many of them there is room for.</summary>
    private (double Width, int Fit) Room()
    {
        if (ActualWidth <= 0)
            return (Widest, _titles.Count);
        double room = ActualWidth - 44;
        if (room / Narrowest < _titles.Count)
            room -= 36; // for the list of all of them
        double width = Math.Clamp(room / Math.Max(1, _titles.Count), Narrowest, Widest);
        return (width, Math.Max(1, (int)(room / width + 0.001)));
    }

    private Border Make(int index, double width)
    {
        bool isCurrent = index == _current;
        var name = new TextBlock { Text = _titles[index], FontSize = Sizes.SmallText, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(12, 0, 4, 0) };
        name.SetResourceReference(TextBlock.ForegroundProperty, isCurrent ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
        var close = SearchWindow.IconButton(Icons.Close, "Close tab", () => Closed?.Invoke(index), "Ctrl+W");
        close.Width = close.MinWidth = close.Height = 24;
        close.Margin = new Thickness(0, 0, 4, 0);
        close.Focusable = false;
        ((TextBlock)close.Content).FontSize = 9;
        close.Visibility = isCurrent && width > 80 ? Visibility.Visible : Visibility.Collapsed;
        DockPanel.SetDock(close, Dock.Right);
        var tab = new Spoken(SpokenKind.Tab, _titles[index], () => isCurrent, () => Chosen?.Invoke(index)) { Width = width, Height = 32, CornerRadius = new CornerRadius(6, 6, 0, 0), Child = new DockPanel { Children = { close, name } }, Background = System.Windows.Media.Brushes.Transparent, ToolTip = _titles[index] };
        if (isCurrent)
            tab.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        Marks.Outline(tab, isCurrent, new Thickness(2, 2, 2, 0));
        WindowChrome.SetIsHitTestVisibleInChrome(tab, true);
        tab.MouseEnter += (_, _) =>
        {
            if (!isCurrent)
                tab.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorSecondaryBrush");
            close.Visibility = width > 80 ? Visibility.Visible : Visibility.Collapsed;
        };
        tab.MouseLeave += (_, _) =>
        {
            if (!isCurrent)
                tab.Background = System.Windows.Media.Brushes.Transparent;
            close.Visibility = isCurrent && width > 80 ? Visibility.Visible : Visibility.Collapsed;
        };
        tab.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            (_held, _heldAt) = (index, e.GetPosition(_row).X);
            CaptureMouse(); // showing the other folder takes a moment, and the mouse can have left the row by then
            if (!isCurrent)
                Chosen?.Invoke(index);
        };
        tab.MouseDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Middle)
                return;
            e.Handled = true;
            Closed?.Invoke(index);
        };
        tab.MouseRightButtonUp += (_, e) => { e.Handled = true; MenuRequested?.Invoke(index, tab); };
        DropTarget.Make(tab, () => FolderOf?.Invoke(index), (files, wish) => Dropped?.Invoke(index, FolderOf!(index)!, files, wish), over =>
        {
            _spring.Stop();
            _springsTo = over && !isCurrent ? index : -1;
            if (_springsTo >= 0)
                _spring.Start();
        });
        return tab;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        _held = -1;
        ReleaseMouseCapture();
    }

    /// <summary>A held tab goes to where the mouse is, one place at a time.</summary>
    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_held < 0)
            return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _held = -1;
            ReleaseMouseCapture();
            return;
        }

        var at = e.GetPosition(this);
        if (_titles.Count > 1 && (at.Y < -40 || at.Y > ActualHeight + 40))
        {
            int torn = _held;
            _held = -1;
            ReleaseMouseCapture();
            TornOff?.Invoke(torn);
            return;
        }

        double x = e.GetPosition(_row).X;
        if (Math.Abs(x - _heldAt) < 8 || _row.Children.Count < 2)
            return;
        int to = Math.Clamp(_first + (int)(x / ((FrameworkElement)_row.Children[0]).Width), 0, _titles.Count - 1);
        if (to == _held)
            return;
        int from = _held;
        (_held, _heldAt) = (to, x);
        Moved?.Invoke(from, to);
    }
}
