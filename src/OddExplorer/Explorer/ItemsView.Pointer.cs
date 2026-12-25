using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using OddExplorer.UI;
using DataObject = System.Windows.DataObject;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;

namespace OddExplorer.Explorer;

/// <summary>Files that are being dragged, or were dropped, and what someone wants done with them.</summary>
internal enum DropWish { Copy, Move, Link, Ask }

internal sealed partial class ItemsView
{
    private Point? _pressedAt;
    private bool _chooseOnRelease, _renameOnRelease, _dragsBand, _bandAdds, _rightDrag;
    private int _pressedRow = -1;
    private HashSet<Item> _beforeBand = [];
    private readonly DispatcherTimer _scrollOn = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(30) };
    private double _scrollBy;
    private readonly DispatcherTimer _renames = new();
    private long _focusedAt;
    private int _wheel;

    /// <summary>As someone chose it in the settings.</summary>
    public bool OpensWithOneClick { get; set; }

    /// <summary>A second, slower click on the name of a chosen file: it gets another name.</summary>
    public event Action? RenameRequested;

    /// <summary>A double click where there is no file.</summary>
    public event Action? EmptyDoubleClicked;

    /// <summary>What this app drags now. Files of its own know that they are not coming from somewhere else.</summary>
    public static IReadOnlyList<string>? Dragged { get; private set; }

    private int RowAt(Point point)
    {
        foreach (int row in RowsBetween(point.Y - 0.01, point.Y + 0.01))
            if (RectOf(row).Contains(point))
                return row;
        return -1;
    }

    private void HandlePointer()
    {
        _canvas.MouseLeftButtonDown += Pressed;
        _canvas.MouseRightButtonDown += RightPressed;
        _canvas.MouseMove += Moved;
        _canvas.MouseLeftButtonUp += Released;
        _canvas.MouseRightButtonUp += RightReleased;
        _canvas.MouseDown += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Middle && RowAt(e.GetPosition(_canvas)) is >= 0 and var row)
            {
                e.Handled = true;
                OpenRequested?.Invoke([_shown.Items[row]], true);
            }
        };
        _canvas.LostMouseCapture += (_, _) => EndBand();
        _scrollOn.Tick += (_, _) => _scroller.ScrollToVerticalOffset(_scroller.VerticalOffset + _scrollBy);
        Unloaded += (_, _) => { _scrollOn.Stop(); _renames.Stop(); };
        _renames.Tick += (_, _) =>
        {
            _renames.Stop();
            if (IsKeyboardFocusWithin && !IsRenaming && _chosen.Count == 1 && _chosen.Contains(_renameNext!))
                RenameRequested?.Invoke();
        };
        GotKeyboardFocus += (_, _) => _focusedAt = _focusedAt == 0 ? Environment.TickCount64 : _focusedAt;
        LostKeyboardFocus += (_, _) => { if (!IsKeyboardFocusWithin) { _focusedAt = 0; _renames.Stop(); } };
        PreviewMouseWheel += (_, e) =>
        {
            _renames.Stop();
            if (Keyboard.Modifiers == ModifierKeys.None && !OperatingSystem.IsMacOS())
                e.Handled = Turn(e.Delta);
            if (Keyboard.Modifiers != ModifierKeys.Control)
                return;
            e.Handled = true;
            // A touchpad sends many small steps.
            _wheel = Math.Sign(_wheel) == -Math.Sign(e.Delta) ? e.Delta : _wheel + e.Delta;
            for (; Math.Abs(_wheel) >= 120; _wheel -= Math.Sign(_wheel) * 120)
                Resize(Math.Sign(_wheel));
        };
    }

    /// <summary>
    /// As many files as somebody set in the system, three when nobody did, and one line of pictures. The lines of WPF are half as high as
    /// ours. A Mac says itself how far it goes.
    /// </summary>
    private bool Turn(int delta)
    {
        int lines = SystemParameters.WheelScrollLines;
        double step = lines < 0 ? _scroller.ViewportHeight * 0.9 : lines * (_view.View is ViewKind.Grid ? _cellHeight / 3 : _cellHeight);
        double before = _scroller.VerticalOffset, to = Math.Clamp(before - delta / 120.0 * step, 0, _scroller.ScrollableHeight);
        if (to == before)
            return false;
        _scroller.ScrollToVerticalOffset(to);
        return true;
    }

    /// <summary>Larger or smaller, in the steps that there are: rows, a list, and four sizes of pictures.</summary>
    public void Resize(int by)
    {
        if (_view.Resized(by) is { } other)
            ViewChanged?.Invoke(other);
    }

    private void Pressed(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _byKeyboard = false;
        _renames.Stop();
        EarlyName?.Forget();
        // A click that brings the window to the front is no wish for another name.
        bool wasHere = _focusedAt > 0 && Environment.TickCount64 - _focusedAt > 300 && !IsRenaming;
        EndRename(true);
        Focus();
        var at = e.GetPosition(_canvas);
        int row = RowAt(at);
        var held = Keyboard.Modifiers;
        bool shift = (held & ModifierKeys.Shift) != 0, control = (held & ModifierKeys.Control) != 0;
        _renameOnRelease = false;
        if (row < 0 && HeadingAt(at) is { } heading)
        {
            // The arrow and a double click close a group and open it, a click on its name chooses everything in it.
            if (heading.OnArrow || e.ClickCount == 2 || heading.Group.IsClosed)
                Fold(heading.Group);
            else
                Select(GroupItems(heading.Group), scroll: false);
            return;
        }

        if (e.ClickCount == 1)
            _beganOnFile = row >= 0;
        if (e.ClickCount == 2 && row < 0 && !shift && !control && !_beganOnFile)
        {
            EmptyDoubleClicked?.Invoke();
            return;
        }

        if (row >= 0 && _cells.TryGetValue(row, out var boxed) && boxed.IsOnBox(e.GetPosition(boxed)))
        {
            Choose(row, shift, add: true, scroll: false);
            return;
        }

        // The first click has opened it. Who clicks twice out of habit does not want it twice, nor what is at this point in the folder now.
        if (e.ClickCount > 1 && OpensWithOneClick && _beganOnFile && !shift && !control)
            return;

        if (e.ClickCount == 2 && row >= 0 && !shift && !OpensWithOneClick)
        {
            _pressedAt = null;
            _canvas.ReleaseMouseCapture();
            if (!_chosen.Contains(_shown.Items[row]))
                Choose(row, false, false, false);
            OpenRequested?.Invoke(ChosenInOrder, control);
            return;
        }

        _pressedAt = at;
        _chooseOnRelease = false;
        // Beside the name of a file that is not chosen starts a frame around several, as everywhere.
        _dragsBand = row < 0 || !_chosen.Contains(_shown.Items[row]) && _cells.TryGetValue(row, out var cell) && !cell.IsOnContent(e.GetPosition(cell));
        if (row < 0)
        {
            if (!shift && !control && _chosen.Count > 0)
                SelectNone();
        }
        else if (_chosen.Contains(_shown.Items[row]) && !shift)
        {
            _chooseOnRelease = true; // it may be the start of dragging all of them
            _renameOnRelease = wasHere && !control && _chosen.Count == 1 && e.ClickCount == 1 && _cells.TryGetValue(row, out var named) && named.IsOnName(e.GetPosition(named));
        }
        else
        {
            Choose(row, shift, control, scroll: false);
        }

        _pressedRow = _dragsBand || shift || control ? -1 : row;
        _bandAdds = shift;
        _beforeBand = shift || control ? [.. _chosen] : [];
        _canvas.CaptureMouse();
    }

    private void Moved(object sender, MouseEventArgs e)
    {
        var at = e.GetPosition(_canvas);
        if (_pressedAt is not { } from)
            return;
        bool left = e.LeftButton == MouseButtonState.Pressed, right = _rightDrag && e.RightButton == MouseButtonState.Pressed;
        if (!left && !right)
            return;
        if (_band.Visibility != Visibility.Visible && Math.Abs(at.X - from.X) < 5 && Math.Abs(at.Y - from.Y) < 5)
            return;
        if (_dragsBand && left)
        {
            Band(from, at);
            return;
        }

        _pressedAt = null;
        _chooseOnRelease = _renameOnRelease = false;
        _pressedRow = -1;
        _canvas.ReleaseMouseCapture();
        Drag(right);
    }

    private void Band(Point from, Point to)
    {
        var frame = new Rect(from, new Point(Math.Clamp(to.X, 0, _canvas.ActualWidth), Math.Clamp(to.Y, 0, Math.Max(_canvas.ActualHeight, _canvas.MinHeight))));
        _band.Visibility = Visibility.Visible;
        (_band.Width, _band.Height) = (Math.Max(1, frame.Width), Math.Max(1, frame.Height));
        Canvas.SetLeft(_band, frame.Left);
        Canvas.SetTop(_band, frame.Top);
        double top = _scroller.VerticalOffset, bottom = top + _scroller.ViewportHeight;
        ScrollWhileOutside(to.Y < top ? to.Y - top : to.Y > bottom ? to.Y - bottom : 0);

        var inside = RowsBetween(frame.Top, frame.Bottom).Where(row => RectOf(row).IntersectsWith(frame)).Select(row => _shown.Items[row]).ToHashSet();
        // With Shift it adds to what was chosen before, with Ctrl it turns that around.
        if (_bandAdds)
            inside.UnionWith(_beforeBand);
        else
            inside.SymmetricExceptWith(_beforeBand);
        if (inside.SetEquals(_chosen))
            return;
        _chosen.Clear();
        _chosen.UnionWith(inside);
        _current = _anchor = _chosen.FirstOrDefault();
        Selected();
    }

    private Item? _renameNext;
    private bool _beganOnFile;

    /// <summary>A key does something now, so the slow click before it does not ask for a new name any more.</summary>
    public void NotNow() => _renames.Stop();

    private void ScrollWhileOutside(double distance)
    {
        _scrollBy = Math.Clamp(distance, -60, 60);
        if (distance == 0)
            _scrollOn.Stop();
        else if (!_scrollOn.IsEnabled)
            _scrollOn.Start();
    }

    private void EndBand()
    {
        _pressedAt = null;
        _dragsBand = false;
        _band.Visibility = Visibility.Collapsed;
        ScrollWhileOutside(0);
    }

    private void Released(object sender, MouseButtonEventArgs e)
    {
        bool wasBand = _band.Visibility == Visibility.Visible;
        int row = RowAt(e.GetPosition(_canvas));
        bool choose = _chooseOnRelease && !wasBand && row >= 0, rename = _renameOnRelease && !wasBand, open = OpensWithOneClick && !wasBand && row >= 0 && row == _pressedRow;
        _chooseOnRelease = _renameOnRelease = false;
        _pressedRow = -1;
        EndBand();
        _canvas.ReleaseMouseCapture();
        if (choose)
            Choose(row, false, (Keyboard.Modifiers & ModifierKeys.Control) != 0, scroll: false);
        if (open)
        {
            OpenRequested?.Invoke([_shown.Items[row]], false);
        }
        else if (rename)
        {
            // Only now is it sure that no double click comes.
            _renameNext = _chosen.FirstOrDefault();
            _renames.Interval = TimeSpan.FromMilliseconds(System.Windows.Forms.SystemInformation.DoubleClickTime + 50);
            _renames.Start();
        }
    }

    private void RightPressed(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _byKeyboard = false;
        _renames.Stop();
        EndRename(true);
        Focus();
        int row = RowAt(e.GetPosition(_canvas));
        if (row < 0)
            SelectNone();
        else if (!_chosen.Contains(_shown.Items[row]))
            Choose(row, false, false, scroll: false);
        (_pressedAt, _rightDrag, _dragsBand) = (row < 0 ? null : e.GetPosition(_canvas), true, false);
    }

    private void RightReleased(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (!_rightDrag)
            return;
        (_pressedAt, _rightDrag) = (null, false);
        MenuRequested?.Invoke(null);
    }

    /// <summary>With the menu key it opens beside the file and not where the mouse happens to be.</summary>
    public UIElement? CellOfCurrent => _current is not null && _cells.TryGetValue(RowOf(_current), out var cell) && IsInSight(cell) ? cell : _menuPlace;

    /// <summary>Where the menu of the folder opens: at the top, where the first file would be.</summary>
    private readonly Border _menuPlace = new() { Width = 1, Height = 1, Margin = new Thickness(2 * Edge, Edge, 0, 0), HorizontalAlignment = System.Windows.HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };

    private bool IsInSight(ItemCell cell) => Canvas.GetTop(cell) is var top && top + cell.Height > _scroller.VerticalOffset && top < _scroller.VerticalOffset + _scroller.ViewportHeight;

    // Dragging out

    /// <summary>The folders and drives of the first page. They can be copied and linked to, and never go away from their place.</summary>
    public bool OnlyLends { get; set; }

    /// <summary>What is dragged now may only be copied or linked to.</summary>
    public static bool IsLent { get; private set; }

    private void Drag(bool asks)
    {
        var chosen = ChosenInOrder;
        // Another file can be where a deleted one was, and that one would be taken.
        if (chosen.Count == 0 || chosen.Any(item => item.Trashed is not null))
            return;
        // A whole phone is nothing to be copied by accident.
        if (chosen.Any(item => item.OnPhone is { File: null }))
            return;
        IReadOnlyList<string> paths = chosen[0].OnPhone is not null ? OnPhone.Of(chosen) : chosen[0].InZip is null ? [.. chosen.Select(item => item.Path)] : Packed.Of(chosen);
        var data = new DataObject();
        var list = new System.Collections.Specialized.StringCollection();
        list.AddRange([.. RealOnes(paths, chosen)]);
        if (list.Count > 0)
            data.SetFileDropList(list);
        else
            data.SetData("OddExplorer.Packed", "");
        bool isNowhere = paths is Packed or OnPhone;
        (Dragged, s_asks, IsLent, WasTaken) = (paths, asks, OnlyLends || isNowhere, false);
        FileTip.Interrupt();
        DragBegins?.Invoke();
        var end = DragDropEffects.None;
        try
        {
            end = System.Windows.DragDrop.DoDragDrop(this, data, isNowhere ? DragDropEffects.Copy : DragDropEffects.Copy | DragDropEffects.Link | (OnlyLends ? 0 : DragDropEffects.Move));
        }
        finally
        {
            (Dragged, s_asks, IsLent) = (null, false, false);
            _rightDrag = false;
        }

        if (end == DragDropEffects.None && !WasTaken)
            DragGivenUp?.Invoke();
    }

    public event Action? DragBegins;
    /// <summary>Escape, or let go where nobody takes it.</summary>
    public event Action? DragGivenUp;
    /// <summary>What is dragged now was let go in a window of ours. To the source we say "nothing", or it would delete the files itself.</summary>
    public static bool WasTaken { get; set; }

    /// <summary>
    /// Other programs only take files that are on the disk. Out of a ZIP file they are written there first, unless that takes long: then they can
    /// only be dragged inside OddExplorer. A phone would let the mouse wait, so from there it is always so.
    /// </summary>
    private static IReadOnlyList<string> RealOnes(IReadOnlyList<string> paths, IReadOnlyList<Item> chosen)
    {
        if (paths is OnPhone)
            return [];
        if (paths is not Packed packed)
            return paths;
        try
        {
            return chosen.Sum(item => Math.Max(0, item.Size)) <= Unpacked.MostInPassing ? Unpacked.All(packed) : [];
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            return []; // letting it go says why
        }
    }

    private static bool s_asks;

    // Dropping here

    private Item? _dropAt;
    private readonly DispatcherTimer _springs = new() { Interval = TimeSpan.FromMilliseconds(1200) };

    /// <summary>Files were let go over a folder of this list, or over the list itself (null).</summary>
    public event Action<Item?, IReadOnlyList<string>, DropWish>? Dropped;

    /// <summary>What would happen there: asked while something is held over it.</summary>
    public Func<Item?, IReadOnlyList<string>, DropWish?, DropWish?>? WhatWouldHappen { get; set; }

    /// <summary>Something is held over a folder long enough to go into it.</summary>
    public event Action<Item>? SpringOpened;

    private void HandleDrops()
    {
        DragEnter += Over;
        DragOver += Over;
        DragLeave += (_, _) => DropTarget(null);
        Drop += (_, e) =>
        {
            var target = _dropAt;
            DropTarget(null);
            if (HeldIn(e) is not { } files || Possible(e, Wish(target, files)) is not { } wish)
            {
                e.Effects = DragDropEffects.None;
                return;
            }

            e.Handled = true;
            e.Effects = Drops.Answered(wish, e.AllowedEffects);
            Dropped?.Invoke(target, files, wish);
        };
        _springs.Tick += (_, _) =>
        {
            _springs.Stop();
            if (_dropAt is { Opens: true } folder)
                SpringOpened?.Invoke(folder);
        };
    }

    private void Over(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (HeldIn(e) is not { } files)
        {
            e.Effects = DragDropEffects.None;
            return;
        }

        double y = e.GetPosition(_scroller).Y;
        ScrollWhileOutside(y < 28 ? (y - 28) / 2 : y > _scroller.ActualHeight - 28 ? (y - _scroller.ActualHeight + 28) / 2 : 0);
        int row = RowAt(e.GetPosition(_canvas));
        var over = row >= 0 && _shown.Items[row] is var item && (item.Opens || item.IsProgram || item.TakesFiles) && !files.Contains(item.Path) ? item : null;
        DropTarget(over);
        e.Effects = Drops.Shown(Possible(e, Wish(over, files)), e.AllowedEffects);
    }

    private DropWish? Wish(Item? target, IReadOnlyList<string> files) => WhatWouldHappen?.Invoke(target, files, WishOfKeys());

    /// <summary>As everywhere: Ctrl copies, Shift moves, both or Alt make a link, the right button asks.</summary>
    internal static DropWish? WishOfKeys()
    {
        if (s_asks)
            return DropWish.Ask;
        var held = HeldKeys.Now;
        bool control = (held & ModifierKeys.Control) != 0, shift = (held & ModifierKeys.Shift) != 0, alt = (held & ModifierKeys.Alt) != 0;
        if (OperatingSystem.IsMacOS())
            return alt ? control ? DropWish.Link : DropWish.Copy : control ? DropWish.Move : null;
        return alt || control && shift ? DropWish.Link : control ? DropWish.Copy : shift ? DropWish.Move : null;
    }

    internal static DropWish? Possible(DragEventArgs e, DropWish? wish) => wish is not { } sure ? null : Drops.Possible(sure, e.AllowedEffects, ours: Dragged is not null && !IsLent)
        // Some browsers let an address only be linked to, and a link file is just that.
        ?? ((e.AllowedEffects & DragDropEffects.Link) != 0 && HeldIn(e) is Loose ? DropWish.Link : null);

    internal static IReadOnlyList<string>? FilesIn(DragEventArgs e) => Dragged ?? (e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop) && e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] { Length: > 0 } files ? files : null);

    /// <summary>Files, or something another program would make files of: see Loose.</summary>
    internal static IReadOnlyList<string>? HeldIn(DragEventArgs e) => FilesIn(e) ?? Loose.In(e.Data);

    private void DropTarget(Item? item)
    {
        if (item is null)
            ScrollWhileOutside(0);
        if (_dropAt == item)
            return;
        _dropAt = item;
        _springs.Stop();
        if (item is not null)
            _springs.Start();
        PaintAll();
    }
}
