using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using OddExplorer.Services;
using OddExplorer.UI;
using OddSnap.UI;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;
using Size = System.Windows.Size;
using TextBox = System.Windows.Controls.TextBox;

namespace OddExplorer.Explorer;

/// <summary>
/// The files of a folder, as rows or as pictures. Only what can be seen exists, so a folder with 100,000 files opens like one
/// with ten. It knows about selecting, the keyboard, dragging and renaming, and nothing about the disk.
/// </summary>
internal sealed partial class ItemsView : Grid
{
    private const double Edge = 8, GroupHeight = 36;
    private readonly ScrollViewer _scroller = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
    private readonly Canvas _canvas = new() { Background = System.Windows.Media.Brushes.Transparent, VerticalAlignment = VerticalAlignment.Top };
    private readonly Border _band = new() { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(2), Visibility = Visibility.Collapsed, IsHitTestVisible = false };
    private readonly ColumnHeader _header = new();
    internal ColumnHeader Header => _header;
    private readonly Dictionary<int, ItemCell> _cells = [];
    private readonly Stack<ItemCell> _rowPool = [], _tilePool = [];
    private readonly List<GroupTitle> _titles = [];
    private readonly HashSet<string> _folded = [];
    private Arranged _all = Arranged.Nothing;
    private readonly HashSet<Item> _chosen = [];
    private readonly HashSet<string> _cut = [];
    private Arranged _shown = Arranged.Nothing;
    private Dictionary<Item, int>? _rows;
    private List<Section> _sections = [];
    private ViewSettings _view = new();
    private Item? _current, _anchor;
    private double _cellWidth, _cellHeight, _height, _laidOutFor = -1;
    private int _across = 1;
    private string _typed = "";
    private long _typedAt;

    private readonly record struct Section(Group? Group, double Top, int First, int Count, int Lines);

    public ItemsView()
    {
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition());
        SetRow(_scroller, 1);
        _band.SetResourceReference(Border.BorderBrushProperty, "AccentFillColorDefaultBrush");
        _band.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorSecondaryBrush");
        System.Windows.Controls.Panel.SetZIndex(_band, 10);
        _canvas.Children.Add(_band);
        _scroller.Content = _canvas;
        Children.Add(_header);
        Children.Add(_scroller);
        SetRow(_menuPlace, 1);
        Children.Add(_menuPlace);
        Focusable = true;
        FocusVisualStyle = null;
        AllowDrop = true;
        Background = System.Windows.Media.Brushes.Transparent;
        LocalizationService.SetSkipContentLocalization(this, true);
        AutomationProperties.SetName(this, Words.T("Files"));

        _header.SortRequested += key => ViewChanged?.Invoke(_view.SortBy(key));
        _header.ColumnsChanged += (widths, columns) => ViewChanged?.Invoke(_view with { Widths = widths, Columns = columns });
        _header.Items = () => _shown.Items;
        _header.Resizing += () => { foreach (var cell in _cells.Values) cell.ArrangeColumns(_header.Shown); };
        // After a change of the size WPF says only here how much room there really is.
        _scroller.ScrollChanged += (_, e) =>
        {
            if (e.VerticalChange != 0)
                FileTip.Interrupt();
            if (LayOut())
                Realize();
            ShowWaiting();
        };
        _scroller.SizeChanged += (_, _) => { if (LayOut()) Realize(); ShowWaiting(); };
        GotKeyboardFocus += (_, _) => PaintAll();
        LostKeyboardFocus += (_, _) => PaintAll();
        HandlePointer();
        HandleDrops();
    }

    /// <summary>Enter or a double click. The second value: somewhere else, in a new tab.</summary>
    public event Action<IReadOnlyList<Item>, bool>? OpenRequested;
    public event Action? SelectionChanged;

    /// <summary>For what is selected, or for the folder when that is nothing.</summary>
    public event Action<UIElement?>? MenuRequested;
    public event Action? PreviewRequested;
    public event Action<ViewSettings>? ViewChanged;
    public event Action<Item, string>? Renamed;

    public ViewSettings View => _view;
    public bool ShowsExtensions { get; set; } = true;
    public bool ShowsBoxes { get; set; }
    public bool HasSmallRows { get; set; }
    private double RowHeight => HasSmallRows ? 24 : 32;

    /// <summary>In search results the folder of each file says which one it is.</summary>
    public bool ShowsFolders { get; set; }
    public int Count => _shown.Items.Length;
    public IReadOnlyCollection<Item> Chosen => _chosen;
    public IReadOnlyList<Item> ChosenInOrder => [.. _chosen.OrderBy(item => RowOf(item))];
    public Item? Current => _current is { } item && _chosen.Contains(item) ? item : _chosen.FirstOrDefault();
    public double Place => _scroller.VerticalOffset;
    internal IReadOnlyList<Item> Items => _shown.Items;

    /// <summary>Also what is in closed groups.</summary>
    internal Arranged Whole => _all;
    internal IEnumerable<ItemCell> Cells => _cells.Values;

    /// <summary>Asks for what belongs to an item that can be seen now, such as the size of a folder.</summary>
    public Action<Item>? Seen { get; set; }

    // What it shows

    /// <param name="fromTop">Another folder. Otherwise the same one changed, and the place and the selection stay.</param>
    public void Show(Arranged shown, ViewSettings view, bool fromTop)
    {
        if (fromTop)
        {
            _folded.Clear();
            FileTip.Interrupt();
        }

        _all = shown;
        shown = WithoutFolded(shown);
        // The file on top stays on top when others come and go above it.
        Item? top = null;
        double within = 0;
        if (!fromTop && _shown.Items.Length > 0 && _scroller.VerticalOffset > 0 && FirstVisible() is >= 0 and var first)
            (top, within) = (_shown.Items[first], RectOf(first).Top - _scroller.VerticalOffset);

        bool otherLook = view.View != _view.View || view.GridSize != _view.GridSize;
        (_shown, _view, _rows) = (shown, view, null);
        if (fromTop)
        {
            EndRename(false);
            _chosen.Clear();
            (_current, _anchor) = (null, null);
        }
        else if (_chosen.RemoveWhere(item => RowOf(item) < 0) > 0 || _current is not null && RowOf(_current) < 0)
        {
            _anchor = _anchor is not null && RowOf(_anchor) >= 0 ? _anchor : null;
            _current = _current is not null && RowOf(_current) >= 0 ? _current : null;
            SelectionChanged?.Invoke();
        }

        _header.Visibility = view.View == ViewKind.Details ? Visibility.Visible : Visibility.Collapsed;
        _header.Show(view, ShowsFolders);
        if (otherLook)
            foreach (int row in _cells.Keys.ToList())
                Release(row);
        LayOut(force: true);
        if (fromTop)
            _scroller.ScrollToVerticalOffset(0);
        else if (top is not null && RowOf(top) is >= 0 and var now)
            _scroller.ScrollToVerticalOffset(Math.Max(0, RectOf(now).Top - within));
        Realize();
        if (_renaming is not null)
            PlaceRename();
    }

    /// <summary>The rows are higher now, or have boxes.</summary>
    public void LayOutAgain()
    {
        if (LayOut(force: true))
            Realize();
        foreach (var cell in _cells.Values)
            if (cell.Item is { } item)
                cell.Show(item, cell.Row, _view, _header.Shown, ShowsExtensions, ShowsFolders, again: true);
        PaintAll();
    }

    public int RowOf(Item item)
    {
        if (_rows is null)
        {
            _rows = new Dictionary<Item, int>(_shown.Items.Length);
            for (int i = 0; i < _shown.Items.Length; i++)
                _rows[_shown.Items[i]] = i;
        }

        return _rows.GetValueOrDefault(item, -1);
    }

    /// <summary>Where every item belongs. True when something moved.</summary>
    private bool LayOut(bool force = false)
    {
        double width = _scroller.ViewportWidth > 0 ? _scroller.ViewportWidth : ActualWidth;
        if (width <= 0)
            return false;
        if (!force && Math.Abs(width - _laidOutFor) < 0.5)
            return true;

        _laidOutFor = width;
        double room = Math.Max(40, width - 2 * Edge);
        (_across, _cellWidth, _cellHeight) = _view.View switch
        {
            ViewKind.List => Fill(room, 232, RowHeight),
            ViewKind.Grid => Fill(room, _view.GridSize + 32, _view.GridSize + 56),
            _ => (1, room, RowHeight)
        };
        _sections = [];
        double top = _view.View == ViewKind.Grid ? 4 : 0;
        foreach (var group in _shown.Groups.Count > 0 ? _shown.Groups : [null!])
        {
            int count = group?.Count ?? _shown.Items.Length;
            int lines = (count + _across - 1) / _across;
            _sections.Add(new Section(group, top, group?.First ?? 0, count, lines));
            top += (group is null ? 0 : GroupHeight) + lines * _cellHeight;
        }

        _height = top + Edge;
        _canvas.Height = Math.Max(_height, 0);
        _header.Fit(room);
        return true;

        static (int, double, double) Fill(double room, double least, double height)
        {
            int across = Math.Max(1, (int)(room / least));
            return (across, room / across, height);
        }
    }

    private Rect RectOf(int row)
    {
        int low = 0, high = _sections.Count - 1;
        while (low < high)
        {
            int middle = (low + high + 1) / 2;
            if (_sections[middle].First <= row)
                low = middle;
            else
                high = middle - 1;
        }

        var section = _sections[low];
        int at = row - section.First;
        return new Rect(Edge + at % _across * _cellWidth, section.Top + (section.Group is null ? 0 : GroupHeight) + at / _across * _cellHeight, _cellWidth, _cellHeight);
    }

    /// <summary>The rows that a stretch of the list touches.</summary>
    private IEnumerable<int> RowsBetween(double top, double bottom)
    {
        foreach (var section in _sections)
        {
            double start = section.Top + (section.Group is null ? 0 : GroupHeight);
            if (start > bottom)
                yield break;
            if (start + section.Lines * _cellHeight < top)
                continue;
            int from = Math.Max(0, (int)((top - start) / _cellHeight)) * _across;
            int to = Math.Min(section.Count - 1, ((int)((bottom - start) / _cellHeight) + 1) * _across - 1);
            for (int i = from; i <= to; i++)
                yield return section.First + i;
        }
    }

    private int FirstVisible()
    {
        foreach (int row in RowsBetween(_scroller.VerticalOffset, _scroller.VerticalOffset + 1 + GroupHeight))
            return row;
        return -1;
    }

    private void Realize()
    {
        double height = _scroller.ViewportHeight > 0 ? _scroller.ViewportHeight : ActualHeight;
        if (height <= 0 || _sections.Count == 0)
            return;
        // The empty place below the files belongs to them, for dropping and for drawing a frame.
        if (Math.Abs(_canvas.MinHeight - height) > 0.5)
            _canvas.MinHeight = height;
        double top = _scroller.VerticalOffset;
        var visible = RowsBetween(top, top + height).ToHashSet();
        foreach (int row in _cells.Keys.Where(row => !visible.Contains(row) || row >= Count).ToList())
            Release(row);
        foreach (int row in visible)
        {
            var item = _shown.Items[row];
            if (!_cells.TryGetValue(row, out var cell))
                _cells[row] = cell = Take();
            var place = RectOf(row);
            cell.Width = place.Width;
            cell.Height = place.Height;
            Canvas.SetLeft(cell, place.Left);
            Canvas.SetTop(cell, place.Top);
            cell.HasBox = ShowsBoxes && _view.View != ViewKind.Columns;
            cell.Show(item, row, _view, _header.Shown, ShowsExtensions, ShowsFolders);
            cell.HidesName = item == _renamed;
            Paint(cell);
            Seen?.Invoke(item);
        }

        int used = 0;
        foreach (var section in _sections)
        {
            if (section.Group is null || section.Top + GroupHeight < top || section.Top > top + height)
                continue;
            if (used == _titles.Count)
            {
                var made = new GroupTitle();
                _titles.Add(made);
                _canvas.Children.Add(made);
            }

            var title = _titles[used++];
            title.Show(section.Group);
            title.Visibility = Visibility.Visible;
            Canvas.SetLeft(title, Edge + 4);
            Canvas.SetTop(title, section.Top + 12);
        }

        for (; used < _titles.Count; used++)
            _titles[used].Visibility = Visibility.Collapsed;
    }

    private ItemCell Take()
    {
        var pool = _view.View == ViewKind.Grid ? _tilePool : _rowPool;
        if (pool.TryPop(out var cell))
        {
            cell.Visibility = Visibility.Visible;
            return cell;
        }

        cell = _view.View == ViewKind.Grid ? new TileCell() : new RowCell();
        _canvas.Children.Add(cell);
        return cell;
    }

    private void Release(int row)
    {
        if (!_cells.Remove(row, out var cell))
            return;
        cell.Leave();
        cell.Visibility = Visibility.Collapsed;
        (cell is TileCell ? _tilePool : _rowPool).Push(cell);
    }

    /// <summary>The size of a folder came in, or something else about an item that is on the screen.</summary>
    public void ShowAgain(Item item)
    {
        if (RowOf(item) is >= 0 and var row && _cells.TryGetValue(row, out var cell))
            cell.Show(item, row, _view, _header.Shown, ShowsExtensions, ShowsFolders, again: true);
    }

    /// <summary>What was cut is paler until it was pasted.</summary>
    public void ShowCut(IEnumerable<string> paths)
    {
        _cut.Clear();
        _cut.UnionWith(paths);
        PaintAll();
    }

    private void Paint(ItemCell cell)
    {
        if (cell.Item is not { } item)
            return;
        cell.Paint(_chosen.Contains(item), _current == item && HasKeyboard && _byKeyboard, HasKeyboard, _dropAt == item);
        cell.Opacity = _cut.Contains(item.Path) ? 0.45 : item.IsHidden ? 0.6 : 1;
    }

    /// <summary>The files, and not the names of the columns above them: those have a frame of their own.</summary>
    private bool HasKeyboard => IsKeyboardFocusWithin && !_header.IsKeyboardFocusWithin;

    private void PaintAll()
    {
        foreach (var cell in _cells.Values)
            Paint(cell);
    }

    // Selecting

    private bool _byKeyboard;

    public void Select(IEnumerable<Item> items, bool scroll = true)
    {
        _chosen.Clear();
        Item? first = null;
        foreach (var item in items)
            if (RowOf(item) >= 0)
            {
                _chosen.Add(item);
                first ??= item;
            }

        (_current, _anchor) = (first, first);
        if (first is not null && scroll)
            ScrollTo(RowOf(first), center: true);
        Selected();
    }

    /// <summary>By name: after copying, making a folder, or going up to where someone came from. False when none is there yet.</summary>
    /// <param name="arePaths">For what a search found: many files in different folders have the same name.</param>
    public bool SelectNames(IReadOnlyCollection<string> names, bool scroll = true, bool arePaths = false)
    {
        var wanted = names.ToHashSet(StringComparer.Ordinal);
        var found = _shown.Items.Where(item => wanted.Contains(arePaths ? item.Path : item.Name)).ToList();
        if (found.Count == 0)
            return false;
        Select(found, scroll);
        return true;
    }

    public void SelectAll()
    {
        _chosen.UnionWith(_shown.Items);
        _current ??= _shown.Items.FirstOrDefault();
        Selected();
    }

    public void SelectNone()
    {
        _chosen.Clear();
        _anchor = null;
        Selected();
    }

    public void Invert()
    {
        foreach (var item in _shown.Items)
            if (!_chosen.Remove(item))
                _chosen.Add(item);
        Selected();
    }

    private void Selected()
    {
        PaintAll();
        AutomationProperties.SetName(this, _current is { } item && _chosen.Contains(item) ? ItemCell.Said(item) : Words.T("Files"));
        TellReader();
        SelectionChanged?.Invoke();
    }

    /// <summary>On Linux and macOS the name of the list, which says what is chosen, is enough.</summary>
    partial void TellReader();

    /// <summary>The keyboard goes there, and what is chosen stays: Ctrl+Space then adds one after the other.</summary>
    private void GoTo(int row)
    {
        _current = _shown.Items[row];
        ScrollTo(row, center: false);
        PaintAll();
        AutomationProperties.SetName(this, ItemCell.Said(_current));
        TellReader();
    }

    private void Choose(int row, bool extend, bool add, bool scroll)
    {
        var item = _shown.Items[row];
        if (extend)
        {
            int from = _anchor is null ? 0 : Math.Max(0, RowOf(_anchor));
            if (!add)
                _chosen.Clear();
            for (int i = Math.Min(from, row); i <= Math.Max(from, row); i++)
                _chosen.Add(_shown.Items[i]);
            _anchor ??= _shown.Items[from];
        }
        else if (add)
        {
            if (!_chosen.Remove(item))
                _chosen.Add(item);
            _anchor = item;
        }
        else
        {
            _chosen.Clear();
            _chosen.Add(item);
            _anchor = item;
        }

        _current = item;
        if (scroll)
            ScrollTo(row, center: false);
        Selected();
    }

    public void ScrollTo(int row, bool center)
    {
        if (row < 0 || row >= Count)
            return;
        // In a tab that was just opened nothing has its size yet.
        if (_sections.Count == 0 || _scroller.ViewportHeight <= 0)
        {
            _toBeSeen = _shown.Items[row];
            return;
        }

        _toBeSeen = null;
        var place = RectOf(row);
        double height = _scroller.ViewportHeight, top = _scroller.VerticalOffset;
        if (place.Top >= top && place.Bottom <= top + height)
            return;
        _scroller.ScrollToVerticalOffset(center ? place.Top - (height - place.Height) / 2 : place.Top < top ? place.Top - (row < _across ? 40 : 0) : place.Bottom - height);
        _scroller.UpdateLayout();
        // It does not know yet how long the list is now, and could not go that far.
        if (_scroller.ExtentHeight < _height - 1)
            _toBeSeen = _shown.Items[row];
        Realize();
    }

    private Item? _toBeSeen;

    private void ShowWaiting()
    {
        if (_toBeSeen is { } item && _sections.Count > 0 && _scroller.ViewportHeight > 0)
            ScrollTo(RowOf(item), center: true);
    }

    public void ScrollToOffset(double offset)
    {
        _scroller.UpdateLayout();
        _scroller.ScrollToVerticalOffset(offset);
        _scroller.UpdateLayout();
        Realize();
    }

    // Keyboard

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || _renaming is not null)
            return;
        var held = Keyboard.Modifiers;
        bool shift = (held & ModifierKeys.Shift) != 0, control = (held & ModifierKeys.Control) != 0;
        if ((held & (ModifierKeys.Alt | ModifierKeys.Windows)) != 0)
            return;
        _byKeyboard = true;
        _renames.Stop();
        int row = _current is null ? -1 : RowOf(_current);
        int page = Math.Max(1, (int)(_scroller.ViewportHeight / Math.Max(1, _cellHeight)) - 1) * _across;
        int? to = e.Key switch
        {
            Key.Down => row < 0 ? 0 : Below(row),
            Key.Up => row < 0 ? 0 : Above(row),
            Key.Right when _across > 1 => row + 1,
            Key.Left when _across > 1 => row - 1,
            Key.Home => 0,
            Key.End => Count - 1,
            Key.PageDown => row + page,
            Key.PageUp => row - page,
            _ => null
        };
        if (to is { } target)
        {
            e.Handled = true;
            target = Math.Clamp(target, 0, Math.Max(0, Count - 1));
            if (Count == 0)
                return;
            if (control && !shift)
                GoTo(target);
            else
                Choose(target, extend: shift, add: control, scroll: true);
            return;
        }

        switch (e.Key)
        {
            case Key.Space when control:
                if (row >= 0)
                    Choose(row, extend: false, add: true, scroll: true);
                break;
            case Key.Space when _typed.Length > 0 && Environment.TickCount64 - _typedAt < 1000 || EarlyName is { IsAwaited: true }:
                return; // part of a name that is being typed
            case Key.Space:
                PreviewRequested?.Invoke();
                break;
            case Key.Escape when _chosen.Count > 0:
                SelectNone();
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    /// <summary>In a grid with groups the next line can be shorter, or belong to the next group.</summary>
    private int Below(int row)
    {
        var place = RectOf(row);
        foreach (int other in RowsBetween(place.Bottom + 1, place.Bottom + GroupHeight + _cellHeight / 2))
            if (RectOf(other).Left >= place.Left - 1)
                return other;
        return row + _across < Count ? row + _across : _across > 1 && LineOf(row) == LineOf(Count - 1) ? row : Count - 1;
    }

    private int Above(int row)
    {
        var place = RectOf(row);
        int found = -1;
        foreach (int other in RowsBetween(Math.Max(0, place.Top - GroupHeight - _cellHeight / 2), place.Top - 1))
            if (RectOf(other).Left <= place.Left + 1)
                found = other;
        return found >= 0 ? found : row;
    }

    private double LineOf(int row) => RectOf(row).Top;

    /// <summary>For something that is being made here and has no row yet.</summary>
    public EarlyName? EarlyName { get; set; }

    /// <summary>Typing goes to the name that starts like that. The same letter again goes to the next one.</summary>
    protected override void OnTextInput(TextCompositionEventArgs e)
    {
        base.OnTextInput(e);
        if (e.Handled || _renaming is not null || string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0]) || (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == ModifierKeys.Control)
            return;
        if (EarlyName?.Type(e.Text) == true)
        {
            e.Handled = true;
            return;
        }

        long now = Environment.TickCount64;
        bool goesOn = now - _typedAt < 1000;
        if (!goesOn && string.IsNullOrWhiteSpace(e.Text))
            return;
        _typed = goesOn ? _typed + e.Text : e.Text;
        _typedAt = now;
        e.Handled = true;
        _byKeyboard = true;
        JumpTo(_typed);
    }

    internal void JumpTo(string typed)
    {
        if (Count == 0)
            return;
        bool again = typed.Length > 1 && typed.All(letter => char.ToUpperInvariant(letter) == char.ToUpperInvariant(typed[0]));
        string start = again ? typed[..1] : typed;
        int at = _current is null ? -1 : RowOf(_current);
        int from = typed.Length == 1 || again ? at + 1 : Math.Max(0, at);
        var letters = LocalizationService.CurrentCulture.CompareInfo;
        for (int i = 0; i < Count; i++)
        {
            int row = (from + i) % Count;
            if (letters.IsPrefix(_shown.Items[row].ShownName, start, System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace))
            {
                Choose(row, extend: false, add: false, scroll: true);
                return;
            }
        }
    }

    public void OpenChosen(bool elsewhere)
    {
        if (_chosen.Count > 0)
            OpenRequested?.Invoke(ChosenInOrder, elsewhere);
    }

    // Renaming in place

    private TextBox? _renaming;
    private Item? _renamed;
    public bool IsRenaming => _renaming is not null;
    internal TextBox? NameBox => _renaming;
    internal TextBox? RenameBox => _renaming;

    /// <param name="typed">What was typed before and is not possible as a name.</param>
    /// <param name="goesOnAt">What is typed next goes there. Otherwise it takes the place of the name.</param>
    public void StartRename(Item item, string? typed = null, int? goesOnAt = null)
    {
        EndRename(false);
        int row = RowOf(item);
        if (row < 0)
            return;
        ScrollTo(row, center: false);
        _renamed = item;
        var box = _renaming = new TextBox { Text = typed ?? item.Name, FontSize = Sizes.Text, Padding = new Thickness(4, 0, 4, 0), MinHeight = 0, VerticalContentAlignment = VerticalAlignment.Center, TextAlignment = _view.View == ViewKind.Grid ? TextAlignment.Center : TextAlignment.Left };
        System.Windows.Controls.Panel.SetZIndex(box, 20);
        AutomationProperties.SetName(box, Words.T("New name"));
        LocalizationService.SetIsLeftToRight(box, true);
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Escape)
            {
                e.Handled = true;
                EndRename(e.Key == Key.Enter);
                Focus();
            }
            else if (e.Key == Key.Tab)
            {
                e.Handled = true;
                int next = RowOf(item) + ((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1);
                var following = next >= 0 && next < Count ? _shown.Items[next] : null;
                EndRename(true);
                if (following is null)
                    return;
                Select([following]);
                StartRename(following);
            }
        };
        box.LostKeyboardFocus += (_, e) =>
        {
            if (_renaming == box && e.NewFocus is not System.Windows.Controls.ContextMenu && e.NewFocus is not System.Windows.Controls.MenuItem)
                EndRename(true);
        };
        _canvas.Children.Add(box);
        PlaceRename();
        if (Cell(item) is { } named)
            named.HidesName = true;
        box.UpdateLayout();
        box.Focus();
        int dot = item.IsFolder || typed is not null ? -1 : NameEnd(item.Name);
        box.Select(goesOnAt ?? 0, goesOnAt is not null ? 0 : dot > 0 ? dot : box.Text.Length);
    }

    /// <summary>Where the name ends and the kind begins: "archive.tar.gz" is an "archive".</summary>
    internal static int NameEnd(string name)
    {
        int dot = name.LastIndexOf('.');
        if (dot <= 0)
            return name.Length;
        int before = name.LastIndexOf('.', dot - 1);
        return before > 0 && name[(before + 1)..dot].Equals("tar", StringComparison.OrdinalIgnoreCase) ? before : dot;
    }

    private void PlaceRename()
    {
        if (_renaming is null || _renamed is null)
            return;
        int row = RowOf(_renamed);
        if (row < 0)
        {
            EndRename(false); // it was deleted or renamed by something else meanwhile
            return;
        }

        var place = RectOf(row);
        var name = _view.View == ViewKind.Grid
            ? new Rect(place.Left + 4, place.Top + _view.GridSize + 14, place.Width - 8, 28)
            : new Rect(place.Left + 34 + BoxRoom, place.Top + (HasSmallRows ? 0 : 2), Math.Max(80, (_view.View == ViewKind.Details ? _header.NameWidth : place.Width) - 38 - BoxRoom), HasSmallRows ? 24 : 28);
        (_renaming.Width, _renaming.Height) = (name.Width, name.Height);
        Canvas.SetLeft(_renaming, name.Left);
        Canvas.SetTop(_renaming, name.Top);
    }

    internal void EndRename(bool keep)
    {
        if (_renaming is not { } box || _renamed is not { } item)
            return;
        // A space at the end is a slip. But a name that has one already is not changed by looking at it.
        string name = box.Text == item.Name ? item.Name : box.Text.Trim();
        (_renaming, _renamed) = (null, null);
        _canvas.Children.Remove(box);
        var cell = Cell(item);
        if (cell is not null)
            cell.HidesName = false;
        if (!keep || name.Length == 0 || name == item.Name)
            return;
        // The disk needs a moment. When it says no, the old name is back.
        cell?.ShowNext(name, ShowsExtensions);
        var before = item.Entry;
        var look = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        look.Tick += (_, _) =>
        {
            look.Stop();
            if (item.Entry == before && Cell(item) is { } still)
                still.Show(item, still.Row, _view, _header.Shown, ShowsExtensions, ShowsFolders, again: true);
        };
        look.Start();
        Renamed?.Invoke(item, name);
    }

    internal string? ShownName(Item item) => Cell(item)?.ShownName;

    /// <summary>What can be seen just now.</summary>
    public IReadOnlyList<Item> InSight => [.. _cells.Values.Select(cell => cell.Item).OfType<Item>()];

    private ItemCell? Cell(Item item)
    {
        return RowOf(item) is >= 0 and var row && _cells.TryGetValue(row, out var cell) && cell.Item == item ? cell : null;
    }
}
