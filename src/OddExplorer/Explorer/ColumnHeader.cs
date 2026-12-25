using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using OddExplorer.Services;
using OddExplorer.UI;
using OddSnap.UI;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace OddExplorer.Explorer;

internal readonly record struct ShownColumn(SortKey Key, double Left, double Width);

/// <summary>
/// The names of the columns. A click sorts, dragging one puts it in another place, the edges change the width and fit it with a
/// double click, the right button chooses which ones there are.
/// </summary>
internal sealed partial class ColumnHeader : Border
{
    public const double LeastName = 170;
    private const int Least = 60, Most = 600;
    internal static readonly SortKey[] All = [SortKey.Modified, SortKey.Created, SortKey.Kind, SortKey.Size, SortKey.Taken, SortKey.Length, SortKey.Pixels, SortKey.Artist, SortKey.Title, SortKey.Folder];
    private readonly Canvas _canvas = new();
    private readonly Dictionary<SortKey, Part> _parts = [];
    private readonly TextBlock _measure = new() { FontSize = Sizes.SmallText, Opacity = 0, IsHitTestVisible = false };
    private readonly Border _line = new() { Width = 2, Height = 24, CornerRadius = new CornerRadius(1), Visibility = Visibility.Collapsed, IsHitTestVisible = false };
    private ViewSettings _view = new();
    private bool _folders;
    private double _room;
    private int? _reading;
    private Dictionary<SortKey, int> _widths = [];

    /// <summary>What there is of one column here.</summary>
    private sealed record Part(Spoken Back, TextBlock Text, TextBlock Sign, Border? Edge);

    public ColumnHeader()
    {
        Height = 32;
        Child = _canvas;
        Background = System.Windows.Media.Brushes.Transparent;
        BorderThickness = new Thickness(0, 0, 0, 1);
        SetResourceReference(BorderBrushProperty, "DividerStrokeColorDefaultBrush");
        _line.SetResourceReference(BackgroundProperty, "AccentFillColorDefaultBrush");
        ClipToBounds = true;
        MouseRightButtonUp += (_, e) => { e.Handled = true; ChooseColumns(null, this); };
    }

    public event Action<SortKey>? SortRequested;
    public event Action<Dictionary<SortKey, int>, IReadOnlyList<SortKey>>? ColumnsChanged;
    public event Action? Resizing;

    /// <summary>What the columns stand above, to find out how wide they have to be.</summary>
    public Func<IReadOnlyList<Item>>? Items { get; set; }

    /// <summary>The first one is the name.</summary>
    public IReadOnlyList<ShownColumn> Shown { get; private set; } = [];
    public double NameWidth => Shown.Count > 0 ? Shown[0].Width : 200;

    /// <summary>While something has to be read before it can be sorted, in percent.</summary>
    public int? Reading
    {
        get => _reading;
        set
        {
            if (_reading == value)
                return;
            _reading = value;
            Sign();
        }
    }

    public static string Title(SortKey key) => Words.T(key switch
    {
        SortKey.Modified => "Changed",
        SortKey.Created => "Created",
        SortKey.Size => "Size",
        SortKey.Kind => "Kind",
        SortKey.Folder => "Folder",
        SortKey.Taken => "Date taken",
        SortKey.Length => "Length",
        SortKey.Pixels => "Pixels",
        SortKey.Artist => "Artist",
        SortKey.Title => "Title",
        _ => "Name"
    });

    /// <summary>Numbers are easier to compare when their ends stand under each other.</summary>
    public static bool IsRight(SortKey key) => key is SortKey.Size or SortKey.Length;

    private int WidthOf(SortKey key) => _widths.TryGetValue(key, out int width) ? Math.Clamp(width, Least, Most) : key switch { SortKey.Folder => 240, SortKey.Kind => 130, SortKey.Size => 96, SortKey.Length => 84, SortKey.Pixels => 110, _ => 160 };

    /// <summary>What a column can give away before one of them has to go: a date and its time can still be read whole.</summary>
    private static int LeastOf(SortKey key) => key switch { SortKey.Modified or SortKey.Created or SortKey.Taken => 136, SortKey.Kind or SortKey.Artist or SortKey.Title or SortKey.Pixels => 96, SortKey.Folder => 110, SortKey.Size => 80, _ => 68 };

    public void Show(ViewSettings view, bool folders)
    {
        (_view, _folders, _widths) = (view, folders, new(view.Widths));
        if (_room > 0)
            Fit(_room);
    }

    /// <summary>
    /// The name takes what the others leave. When that gets too little, they get narrower, then the kind goes first, which the icon
    /// shows as well, and then the last columns.
    /// </summary>
    public void Fit(double room)
    {
        _room = room;
        List<SortKey> keys = [.. _view.Shown(_folders)];
        var widths = keys.ToDictionary(key => key, WidthOf);
        while (keys.Count > 0)
        {
            double over = keys.Sum(key => widths[key]) - room + (keys.Contains(SortKey.Kind) ? 230 : LeastName);
            if (over <= 0)
                break;
            double canGive = keys.Sum(key => (double)Math.Max(0, widths[key] - LeastOf(key)));
            if (over <= canGive)
            {
                foreach (var key in keys)
                    widths[key] -= (int)Math.Ceiling(Math.Max(0, widths[key] - LeastOf(key)) * over / canGive);
                break;
            }

            keys.RemoveAt(keys.IndexOf(SortKey.Kind) is >= 0 and var kind ? kind : keys.Count - 1);
        }

        Place(keys, widths);
    }

    private void Place(List<SortKey> keys, Dictionary<SortKey, int> widths)
    {
        double left = _room - keys.Sum(key => widths[key]);
        var shown = new List<ShownColumn> { new(SortKey.Name, 0, left) };
        foreach (var key in keys)
        {
            shown.Add(new ShownColumn(key, left, widths[key]));
            left += widths[key];
        }

        bool isOther = !Shown.Select(column => column.Key).SequenceEqual(shown.Select(column => column.Key));
        Shown = shown;
        if (isOther)
            Build();
        foreach (var column in Shown)
        {
            var part = _parts[column.Key];
            part.Back.Width = Math.Max(0, column.Width);
            Canvas.SetLeft(part.Back, column.Left + 8);
            if (part.Edge is not null)
                Canvas.SetLeft(part.Edge, column.Left + 8 - 4);
        }

        Sign();
    }

    /// <summary>In their order, which is also the one of a screen reader. Those that stay are the same ones, so the keyboard stays on them.</summary>
    private void Build()
    {
        var focused = _parts.FirstOrDefault(part => part.Value.Back.IsKeyboardFocused);
        _canvas.Children.Clear();
        foreach (var column in Shown)
        {
            if (!_parts.ContainsKey(column.Key))
                _parts[column.Key] = Make(column.Key);
            _canvas.Children.Add(_parts[column.Key].Back);
        }

        foreach (var column in Shown.Skip(1))
            _canvas.Children.Add(_parts[column.Key].Edge!);
        _canvas.Children.Add(_line);
        _canvas.Children.Add(_measure);
        if (focused.Value is { } part)
            (Shown.Any(column => column.Key == focused.Key) ? part : _parts[SortKey.Name]).Back.Focus();
    }

    private Part Make(SortKey key)
    {
        var text = new TextBlock { Text = Title(key), FontSize = Sizes.SmallText, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        var sign = Icons.Of("\uE70D", 8);
        sign.Margin = new Thickness(6, 1, 0, 0);
        sign.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        DockPanel.SetDock(sign, Dock.Right);
        var line = new DockPanel { HorizontalAlignment = IsRight(key) ? System.Windows.HorizontalAlignment.Right : System.Windows.HorizontalAlignment.Left, Margin = new Thickness(key == SortKey.Name ? 12 : 8, 0, 8, 0), Children = { sign, text } };
        var back = new Spoken(SpokenKind.Heading, Title(key), () => _view.Sort == key, () => SortRequested?.Invoke(key))
        {
            Child = line, Height = 31, CornerRadius = new CornerRadius(4), Background = System.Windows.Media.Brushes.Transparent, Focusable = true, FocusVisualStyle = (Style?)TryFindResource("DefaultControlFocusVisualStyle")
        };
        // One stop for the Tab key, and the arrows from there: otherwise everybody goes through all of them on the way to the files.
        back.SetValue(KeyboardNavigation.IsTabStopProperty, key == SortKey.Name);
        back.MouseEnter += (_, _) => back.SetResourceReference(BackgroundProperty, "SubtleFillColorSecondaryBrush");
        back.MouseLeave += (_, _) => back.Background = System.Windows.Media.Brushes.Transparent;
        back.MouseRightButtonUp += (_, e) => { e.Handled = true; ChooseColumns(key, back); };
        back.KeyDown += (_, e) => Pressed(key, e);
        HandleDrag(key, back);
        return new Part(back, text, sign, key == SortKey.Name ? null : MakeEdge(key));
    }

    /// <summary>The arrow at the column that sorts, or how far reading for it is.</summary>
    private void Sign()
    {
        foreach (var column in Shown)
        {
            var (back, text, sign, _) = _parts[column.Key];
            bool sorts = _view.Sort == column.Key, reads = sorts && _reading is not null;
            text.Text = reads ? $"{Title(column.Key)}  {_reading} %" : Title(column.Key);
            sign.Visibility = sorts && !reads ? Visibility.Visible : Visibility.Collapsed;
            sign.Text = _view.Descending ? "\uE70D" : "\uE70E";
            AutomationProperties.SetHelpText(back, !sorts ? "" : Words.T(_view.Descending ? "Sorted by this, turned around" : "Sorted by this"));
        }
    }

    // The width

    /// <summary>The edge on the left of a column is its own: the name gives and takes what changes.</summary>
    private Border MakeEdge(SortKey key)
    {
        var edge = new Border { Width = 9, Height = 31, Background = System.Windows.Media.Brushes.Transparent, Cursor = System.Windows.Input.Cursors.SizeWE };
        var mark = new Border { Width = 1, Margin = new Thickness(4, 8, 4, 8) };
        mark.SetResourceReference(BackgroundProperty, "DividerStrokeColorDefaultBrush");
        edge.Child = mark;
        double from = 0;
        int before = 0;
        bool moved = false;
        edge.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            if (e.ClickCount == 2)
            {
                // It stands between two columns, and people mean the one before it as often as the one behind it.
                int at = IndexOf(key);
                FitTo(at > 1 ? [Shown[at - 1].Key, key] : [key]);
                return;
            }

            // What was made narrower for lack of room is what it is now, otherwise the others would jump.
            foreach (var column in Shown.Skip(1))
                _widths[column.Key] = (int)column.Width;
            (from, before, moved) = (e.GetPosition(this).X, _widths[key], false);
            edge.CaptureMouse();
        };
        edge.MouseMove += (_, e) =>
        {
            if (!edge.IsMouseCaptured || !moved && Math.Abs(e.GetPosition(this).X - from) < 2)
                return;
            moved = true;
            double others = Shown.Skip(1).Where(other => other.Key != key).Sum(other => other.Width);
            _widths[key] = (int)Math.Clamp(before + from - e.GetPosition(this).X, Least, Math.Max(Least, Math.Min(Most, _room - others - LeastName)));
            Place([.. Shown.Skip(1).Select(column => column.Key)], Shown.Skip(1).ToDictionary(column => column.Key, column => _widths[column.Key]));
            Resizing?.Invoke();
        };
        edge.MouseLeftButtonUp += (_, e) =>
        {
            if (!edge.IsMouseCaptured)
                return;
            e.Handled = true;
            edge.ReleaseMouseCapture();
            if (moved)
                Changed(_view.Columns);
        };
        return edge;
    }

    private int IndexOf(SortKey key) => Shown.ToList().FindIndex(column => column.Key == key);

    /// <summary>As wide as what is in them. The longest texts are enough to find out, also of 50,000 files.</summary>
    public void FitTo(IReadOnlyList<SortKey> keys)
    {
        var items = Items?.Invoke() ?? [];
        int step = Math.Max(1, items.Count / 4000);
        foreach (var key in keys)
        {
            var texts = new HashSet<string>();
            for (int i = 0; i < items.Count; i += step)
                texts.Add(RowCell.TextOf(items[i], key));
            double widest = Measured(Title(key)) + 14;
            foreach (string text in texts.OrderByDescending(text => text.Length).Take(60))
                widest = Math.Max(widest, Measured(text));
            _widths[key] = (int)Math.Clamp(Math.Ceiling(widest) + 18, Least, Math.Min(Most, Math.Max(Least, _room - LeastName)));
        }

        Changed(_view.Columns);
    }

    public void FitAll() => FitTo([.. Shown.Skip(1).Select(column => column.Key)]);

    private double Measured(string text)
    {
        _measure.Text = text;
        _measure.InvalidateMeasure();
        _measure.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        return _measure.DesiredSize.Width;
    }

    private void Changed(IReadOnlyList<SortKey> columns) => ColumnsChanged?.Invoke(new(_widths), columns);

    // The order

    private void HandleDrag(SortKey key, Spoken back)
    {
        double? from = null;
        int? to = null;
        back.MouseLeftButtonDown += (_, e) => { e.Handled = true; from = e.GetPosition(this).X; to = null; back.CaptureMouse(); };
        back.MouseMove += (_, e) =>
        {
            if (from is not { } start || !back.IsMouseCaptured)
                return;
            double x = e.GetPosition(this).X;
            // The name stays the first one: the icon belongs to it.
            if (key == SortKey.Name || to is null && Math.Abs(x - start) < 6)
                return;
            to = Math.Max(1, Shown.Count(column => column.Left + column.Width / 2 + 8 < x));
            back.Opacity = 0.6;
            Canvas.SetLeft(_line, (to < Shown.Count ? Shown[to.Value].Left : _room) + 8 - 1);
            Canvas.SetTop(_line, 4);
            _line.Visibility = Visibility.Visible;
        };
        back.MouseLeftButtonUp += (_, e) =>
        {
            if (from is null)
                return;
            e.Handled = true;
            var (target, x) = (to, e.GetPosition(back).X);
            End();
            back.ReleaseMouseCapture();
            if (target is { } place)
                MoveTo(key, place);
            else if (x >= 0 && x <= back.ActualWidth)
                SortRequested?.Invoke(key);
        };
        back.LostMouseCapture += (_, _) => End();

        void End()
        {
            (from, to) = (null, null);
            back.Opacity = 1;
            _line.Visibility = Visibility.Collapsed;
        }
    }

    /// <param name="place">Before which of the columns that are shown now.</param>
    internal void MoveTo(SortKey key, int place)
    {
        int now = IndexOf(key);
        if (now < 1 || place == now || place == now + 1)
            return;
        // Those that have no room now keep their place behind the one they follow.
        List<SortKey> all = [.. _view.Shown(_folders)];
        SortKey? before = place < Shown.Count ? Shown[place].Key : null;
        all.Remove(key);
        all.Insert(before is { } one ? all.IndexOf(one) : all.IndexOf(Shown[^1].Key) + 1, key);
        // In search results the folder is there by itself, as long as nobody gave it another place.
        if (!_view.Columns.Contains(SortKey.Folder) && all[0] == SortKey.Folder)
            all.RemoveAt(0);
        Changed(all);
    }

    // The keyboard and the menu

    private void Pressed(SortKey key, KeyEventArgs e)
    {
        int at = IndexOf(key);
        bool control = Keyboard.Modifiers == ModifierKeys.Control;
        switch (e.Key == Key.System ? e.SystemKey : e.Key)
        {
            case Key.Left or Key.Right when control:
                int by = e.Key == Key.Left ? -1 : 2;
                if (at > 0 && at + by >= 1 && at + by <= Shown.Count)
                    MoveTo(key, at + by);
                break;
            case Key.Left when Keyboard.Modifiers == ModifierKeys.None:
                _parts[Shown[Math.Max(0, at - 1)].Key].Back.Focus();
                break;
            case Key.Right when Keyboard.Modifiers == ModifierKeys.None:
                _parts[Shown[Math.Min(Shown.Count - 1, at + 1)].Key].Back.Focus();
                break;
            case Key.Enter or Key.Space:
                SortRequested?.Invoke(key);
                break;
            case Key.Down or Key.Escape:
                (Parent as UIElement)?.Focus();
                break;
            case Key.Apps:
            case Key.F10 when Keyboard.Modifiers == ModifierKeys.Shift:
                ChooseColumns(key, _parts[key].Back);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private void ChooseColumns(SortKey? of, UIElement beside)
    {
        var menu = ItemMenu.New();
        if (of is { } one && one != SortKey.Name)
            menu.Items.Add(ItemMenu.Entry("Fit this column", () => FitTo([one])));
        menu.Items.Add(ItemMenu.Entry("Fit all columns", FitAll, "Ctrl++"));
        menu.Items.Add(new Separator());
        foreach (var key in All)
        {
            // In search results the folder stays: without it nobody knows which file it is.
            bool always = _folders && key == SortKey.Folder;
            var item = ItemMenu.Entry("", () => Choose(key), isEnabled: !always);
            (item.Header, item.IsCheckable, item.IsChecked, item.StaysOpenOnClick) = (Title(key), true, always || _view.Columns.Contains(key), true);
            menu.Items.Add(item);
        }

        menu.PlacementTarget = beside;
        menu.Placement = beside is Spoken { IsKeyboardFocused: true } ? System.Windows.Controls.Primitives.PlacementMode.Bottom : System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    /// <summary>A new one goes where it is in the menu, as far as the others are in that order.</summary>
    internal void Choose(SortKey key)
    {
        List<SortKey> now = [.. _view.Columns];
        if (!now.Remove(key))
            now.Insert(now.FindIndex(other => Array.IndexOf(All, other) > Array.IndexOf(All, key)) is >= 0 and var at ? at : now.Count, key);
        _view = _view with { Columns = now };
        Changed(now);
    }
}
