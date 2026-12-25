using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using OddExplorer.Services;
using OddExplorer.UI;
using OddSnap.UI;

namespace OddExplorer.Explorer;

/// <summary>The folders under the places, and the order of the favorites.</summary>
internal sealed partial class Sidebar
{
    private const double RowHeight = 32;
    private readonly ScrollViewer _scroller = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
    private readonly Canvas _over = new() { IsHitTestVisible = false };
    private readonly Border _mark = new() { Height = 2, CornerRadius = new CornerRadius(1), Visibility = Visibility.Collapsed };
    private readonly Dictionary<string, TreeNode> _roots = [];
    private readonly Dictionary<TreeNode, Branch> _branches = [];
    private readonly DispatcherTimer _scrollOn = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(30) };
    private List<string> _favorites = [];
    private FolderTree _tree = null!;
    private TreeNode? _marked, _used;
    private bool _follows, _showWhenThere;
    private double _scrollBy;

    /// <param name="Content">The icon and the name.</param>
    /// <param name="Node">null for the pages that are no folder.</param>
    private sealed record Row(Location Place, Spoken Line, DockPanel Content, TextBlock? Arrow, TreeNode? Node);

    internal FolderTree Tree => _tree;

    /// <summary>For tests: the names of everything that is shown, with a blank for each step inwards.</summary>
    internal IEnumerable<string> ShownTree => _all.SelectMany(row => (IEnumerable<string>)[row.Node?.Name ?? row.Place.Title, .. RowsUnder(row).Select(one => new string(' ', one.Node.Depth + (one.Note is null ? 0 : 1)) + (one.Note ?? one.Node.Name))]);
    internal int MadeRows => _branches.Values.Sum(branch => branch.Made.Count);
    internal Spoken? LineOf(string path) => _all.FirstOrDefault(row => row.Node is not null && Finder.Same(row.Place.Path, path))?.Line
        ?? _branches.Values.SelectMany(branch => branch.Made.Values).FirstOrDefault(row => Finder.Same(row.Place.Path, path))?.Line;
    internal string? MarkedPath => _marked?.Path;

    private void FollowTree()
    {
        _tree = new FolderTree(_space.Explorer) { IsSeen = () => IsVisible && System.Windows.Window.GetWindow(this)?.WindowState != System.Windows.WindowState.Minimized };
        _tree.Changed += TreeChanged;
        _follows = _space.Explorer.TreeFollows;
        _space.SettingsChanged += FollowSettings;
        _scroller.ScrollChanged += (_, _) => Realize();
        _scroller.SizeChanged += (_, _) => Realize();
        _scrollOn.Tick += (_, _) => _scroller.ScrollToVerticalOffset(_scroller.VerticalOffset + _scrollBy);
        Unloaded += (_, _) => { _scrollOn.Stop(); _spring.Stop(); };
    }

    private void FollowSettings()
    {
        _tree.ShowAgain();
        if (_space.Explorer.TreeFollows && !_follows)
            ShowOpenFolder();
        _follows = _space.Explorer.TreeFollows;
    }

    /// <summary>The window is closed: nothing is watched any more.</summary>
    public void Close()
    {
        _space.SettingsChanged -= FollowSettings;
        _tree.Dispose();
        _spring.Stop();
        _scrollOn.Stop();
    }

    // What there is

    /// <summary>The places are read again when a drive comes or goes. What was open in them stays open.</summary>
    private TreeNode RootFor(string section, string path, string name)
    {
        string key = $"{section}|{path}";
        if (!_roots.TryGetValue(key, out var node))
            _roots[key] = node = new TreeNode(name, null, path);
        node.Name = name;
        return node;
    }

    private Branch BranchOf(TreeNode root) => _branches.TryGetValue(root, out var branch) ? branch : _branches[root] = new Branch(this, root);

    private void KeepTree(List<Row> before, object? focused)
    {
        foreach (var gone in before.Select(row => row.Node).OfType<TreeNode>().Where(node => _all.All(row => row.Node != node)))
        {
            _tree.Forget(gone);
            _branches.Remove(gone);
            foreach (string key in _roots.Where(pair => pair.Value == gone).Select(pair => pair.Key).ToList())
                _roots.Remove(key);
        }

        Mark();
        if (focused is not null)
            FocusOn(focused is Location place ? _all.FirstOrDefault(row => row.Place == place) : focused);
        if (_showWhenThere)
            ShowOpenFolder();
    }

    private void TreeChanged(TreeNode root)
    {
        if (!_branches.TryGetValue(root, out var branch))
            return;
        branch.Show();
        Mark();
        _lines.UpdateLayout();
        Realize();
    }

    private void Realize()
    {
        double top = _scroller.VerticalOffset, height = _scroller.ViewportHeight > 0 ? _scroller.ViewportHeight : ActualHeight;
        foreach (var branch in _branches.Values)
            if (branch.Rows.Count > 0)
                branch.Realize(top - RowHeight, top + height + RowHeight);
    }

    private double TopOf(UIElement part) => part.TranslatePoint(default, _over).Y;

    /// <summary>The folders under one place. Only the rows that can be seen exist: there are folders with 50,000 others in them.</summary>
    private sealed class Branch(Sidebar side, TreeNode root) : Canvas
    {
        private readonly Dictionary<TreeNode, TextBlock> _notes = [];
        private Dictionary<TreeNode, int>? _at;

        public List<TreeRow> Rows { get; private set; } = [];
        public Dictionary<TreeNode, Row> Made { get; } = [];

        public int IndexOf(TreeNode node)
        {
            if (_at is null)
            {
                _at = new Dictionary<TreeNode, int>(Rows.Count);
                for (int i = 0; i < Rows.Count; i++)
                    if (Rows[i].Note is null)
                        _at[Rows[i].Node] = i;
            }

            return _at.GetValueOrDefault(node, -1);
        }

        public void Show()
        {
            Rows = side._tree.Rows(root);
            _at = null;
            Height = Rows.Count * RowHeight;
            // The keyboard does not vanish together with a folder, it goes to the one it was in.
            if (Made.FirstOrDefault(row => row.Value.Line.IsKeyboardFocused && IndexOf(row.Key) < 0).Key is { } lost)
            {
                var parent = lost.Parent;
                while (parent is { Parent: not null } && IndexOf(parent) < 0)
                    parent = parent.Parent;
                side.FocusOn(parent);
            }

            foreach (var node in Made.Keys.Where(node => IndexOf(node) < 0).ToList())
                Remove(node);
            if (Rows.Count == 0)
                Realize(0, 0);
        }

        private void Remove(TreeNode node)
        {
            if (Made.Remove(node, out var row))
                Children.Remove(row.Line);
        }

        public void Realize(double from, double to)
        {
            double own = Rows.Count == 0 ? 0 : side.TopOf(this), width = side._lines.ActualWidth;
            int first = Math.Max(0, (int)((from - own) / RowHeight)), last = Math.Min(Rows.Count - 1, (int)((to - own) / RowHeight));
            foreach (var (node, row) in Made.ToList())
                if (IndexOf(node) is var at && (at < first || at > last) && !row.Line.IsKeyboardFocused)
                    Remove(node);
            var notes = new HashSet<TreeNode>();
            for (int i = first; i <= last; i++)
            {
                var (node, note) = Rows[i];
                FrameworkElement part;
                if (note is not null)
                {
                    notes.Add(node);
                    part = NoteOf(node, note);
                }
                else
                {
                    bool hadKeyboard = false;
                    if (Made.TryGetValue(node, out var row) && row.Place.Path != node.Path)
                    {
                        hadKeyboard = row.Line.IsKeyboardFocused; // it has another name now
                        Remove(node);
                        row = null;
                    }

                    if (row is null)
                    {
                        Made[node] = row = side.Make(Location.Folder(node.Path), node.Name, "\uE8B7", node, menu: side.MenuFor(node));
                        row.Content.Opacity = node.IsHidden ? 0.6 : 1;
                        Children.Add(row.Line);
                        side.Paint(row);
                        if (hadKeyboard)
                            row.Line.Focus();
                    }

                    part = row.Line;
                }

                part.Width = width;
                SetTop(part, i * RowHeight);
            }

            foreach (var node in _notes.Keys.Where(node => !notes.Contains(node)).ToList())
            {
                Children.Remove(_notes[node]);
                _notes.Remove(node);
            }
        }

        private TextBlock NoteOf(TreeNode node, string note)
        {
            if (!_notes.TryGetValue(node, out var text))
            {
                _notes[node] = text = new TextBlock { FontSize = Sizes.SmallText, TextTrimming = TextTrimming.CharacterEllipsis, IsHitTestVisible = false, Padding = new Thickness(8 + 14 * Math.Min(node.Depth + 1, 12) + 30, 8, 4, 0) };
                text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
                Children.Add(text);
            }

            text.Text = note;
            return text;
        }
    }

    private Action<ContextMenu> MenuFor(TreeNode node) => menu =>
    {
        string path = node.Path;
        bool isOne = Favorites(_space.Explorer).Any(one => Finder.Same(one, path));
        menu.Items.Add(new Separator());
        menu.Items.Add(isOne ? ItemMenu.Entry("Remove from favorites", () => FavoriteChanged?.Invoke(path, false)) : ItemMenu.Entry("Add to favorites", () => FavoriteChanged?.Invoke(path, true), glyph: "\uE734"));
    };

    // The arrow

    private static TextBlock MakeArrow(double left)
    {
        var arrow = Icons.Of("\uE76C", 7);
        arrow.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
        arrow.VerticalAlignment = VerticalAlignment.Center;
        arrow.Margin = new Thickness(left - 9, 0, 0, 0);
        arrow.IsHitTestVisible = false;
        return arrow;
    }

    /// <summary>Closed, the sidebar is as calm as if there were no arrows: only the line under the pointer or the keyboard has one.</summary>
    private static void PaintArrow(Row row, bool bright)
    {
        if (row is not { Arrow: { } arrow, Node: { } node })
            return;
        arrow.Text = node.IsOpen ? "\uE70D" : "\uE76C";
        arrow.Opacity = node.IsOpen || row.Line.IsMouseOver || row.Line.IsKeyboardFocused ? 1 : 0;
        arrow.SetResourceReference(TextBlock.ForegroundProperty, bright ? "TextOnAccentFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
    }

    private void Open(TreeNode node, bool open)
    {
        if (node.IsOpen == open)
            return;
        if (open)
            _tree.Open(node);
        else
            _tree.Close(node);
        RowOf(node)?.Line.OpenChanged(open);
    }

    private static string Help(Row row, bool isCurrent) => string.Join(", ", new[]
    {
        isCurrent ? Words.T("Open now") : "",
        // Windows has words of its own for this.
        row.Node is not { IsOpen: true } node ? "" : node.Note ?? (OperatingSystem.IsWindows() ? "" : Words.T("Its folders are shown"))
    }.Where(part => part.Length > 0));

    // Which one is open

    private bool IsMarked(Row row) => row.Node is { } node ? node == _marked : row.Place.Kind == _current.Kind && (row.Place.Kind != PageKind.Phone || row.Place.Path == _current.Path);

    private void Request(Row row)
    {
        _used = row.Node;
        Requested?.Invoke(row.Place);
        Mark();
    }

    /// <summary>One folder can be there several times: as a favorite, as a drive, and in the tree. Only one of them is marked, the one that was used.</summary>
    private void Mark()
    {
        _marked = null;
        if (_current.Kind == PageKind.Folder)
        {
            string path = _current.Path;
            var roots = _all.Select(row => row.Node).OfType<TreeNode>().ToList();
            if (_used is not null && roots.Contains(_used.Root))
                _marked = _tree.Find(_used.Root, path) == _used ? _used : null;
            _marked ??= roots.FirstOrDefault(root => Finder.Same(root.Path, path)) ?? roots.Select(root => _tree.Find(root, path)).FirstOrDefault(node => node is not null);
        }

        foreach (var row in _all)
            Paint(row);
        foreach (var branch in _branches.Values)
            foreach (var row in branch.Made.Values)
                Paint(row);
    }

    /// <summary>Opens the tree down to the folder that is open, under the place that is nearest to it.</summary>
    public async void ShowOpenFolder()
    {
        _showWhenThere = _all.Count == 0;
        if (_showWhenThere || _current.Kind != PageKind.Folder)
            return;
        string path = _current.Path;
        if (_marked is null)
        {
            var roots = _all.Select(row => row.Node).OfType<TreeNode>().Where(root => FolderTree.Way(root.Path, path) is not null).ToList();
            var root = _used is not null && roots.Contains(_used.Root) ? _used.Root : roots.MaxBy(root => root.Path.Length);
            if (root is null || await _tree.Reveal(root, path) is not { } found || path != _current.Path)
                return;
            _used = found;
            Mark();
        }

        ScrollTo(_marked!);
    }

    // The keyboard

    private Row? RowOf(TreeNode node) => node.Parent is null ? _all.FirstOrDefault(row => row.Node == node) : _branches.GetValueOrDefault(node.Root)?.Made.GetValueOrDefault(node);

    /// <summary>What has the keyboard, in a way that is still true after everything was built again.</summary>
    private object? Focused() => _all.FirstOrDefault(row => row.Line.IsKeyboardFocused) is { } line ? line.Node ?? (object)line.Place
        : _branches.Values.SelectMany(branch => branch.Made).FirstOrDefault(row => row.Value.Line.IsKeyboardFocused).Key;

    /// <param name="where">A folder, or a row at the top.</param>
    private bool FocusOn(object? where)
    {
        if (where is TreeNode node)
        {
            ScrollTo(node);
            where = RowOf(node);
        }

        return where is Row row && row.Line.Focus();
    }

    private void ScrollTo(TreeNode node)
    {
        _lines.UpdateLayout();
        double top, height = RowHeight;
        if (node.Parent is null)
        {
            if (RowOf(node) is not { } row)
                return;
            (top, height) = (TopOf(row.Line), row.Line.ActualHeight);
        }
        else
        {
            if (!_branches.TryGetValue(node.Root, out var branch) || branch.IndexOf(node) is not (>= 0 and var at))
                return;
            top = TopOf(branch) + at * RowHeight;
        }

        double room = _scroller.ViewportHeight;
        if (room > 0 && top < _scroller.VerticalOffset)
            _scroller.ScrollToVerticalOffset(Math.Max(0, top - height));
        else if (room > 0 && top + height > _scroller.VerticalOffset + room)
            _scroller.ScrollToVerticalOffset(top + 2 * height - room);
        _scroller.UpdateLayout();
        Realize();
    }

    /// <summary>The arrows, as in every tree. True when the key had something to do here.</summary>
    private bool Walk(Row row, Key key)
    {
        int root = _all.FindIndex(one => one == row || one.Node is { } node && node == row.Node?.Root);
        int at = row.Node is { Parent: not null } inside ? _branches[inside.Root].IndexOf(inside) : -1;
        if (root < 0)
            return false;
        switch (key)
        {
            case Key.Right when row.Node is { } node:
                if (!node.IsOpen)
                    Open(node, true);
                else if (Next(1) is TreeNode child && child.Parent == node)
                    FocusOn(child);
                return true;
            case Key.Left when row.Node is { } node:
                if (node.IsOpen)
                    Open(node, false);
                else if (node.Parent is not null)
                    FocusOn(node.Parent);
                return true;
            case Key.Down or Key.Up:
                FocusOn(Next(key == Key.Down ? 1 : -1));
                return true;
            case Key.Home:
                FocusOn(_all[0].Node ?? (object)_all[0]);
                return true;
            case Key.End:
                root = _all.Count;
                at = -1;
                FocusOn(Next(-1));
                return true;
            default:
                return false;
        }

        object? Next(int by)
        {
            while (true)
            {
                at += by;
                if (at < -1)
                {
                    if (--root < 0)
                        return null;
                    at = RowsOf(root).Count - 1;
                }
                else if (at >= RowsOf(root).Count && at >= 0)
                {
                    if (++root >= _all.Count)
                        return null;
                    at = -1;
                }

                if (at < 0)
                    return _all[root].Node ?? (object)_all[root];
                if (RowsOf(root)[at] is { Note: null } next)
                    return next.Node;
            }
        }

        IReadOnlyList<TreeRow> RowsOf(int index) => index < _all.Count ? RowsUnder(_all[index]) : [];
    }

    private IReadOnlyList<TreeRow> RowsUnder(Row row) => row.Node is { } node ? _branches[node].Rows : [];

    // The order of the favorites

    /// <summary>A favorite is dragged to another place with the mouse. The menu has the same for the keyboard.</summary>
    private void CanBeMoved(Row row)
    {
        var line = row.Line;
        double? from = null;
        int? to = null;
        line.MouseLeftButtonDown += (_, e) => { from = e.GetPosition(_over).Y; to = null; line.CaptureMouse(); };
        line.MouseMove += (_, e) =>
        {
            if (from is not { } start || !line.IsMouseCaptured)
                return;
            double y = e.GetPosition(_over).Y;
            if (to is null && Math.Abs(y - start) < 6)
                return;
            if (to is null)
                line.Focus(); // for Escape
            to = _all.Count(one => IsFavorite(one) && TopOf(one.Line) + one.Line.ActualHeight / 2 < y);
            line.Opacity = 0.6;
            ShowMark(to.Value);
            double inView = y - _scroller.VerticalOffset;
            ScrollWhileOutside(inView < 0 ? inView : Math.Max(0, inView - _scroller.ViewportHeight));
        };
        // Before the one that opens the place, which has nothing to do after a drag.
        line.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (from is null)
                return;
            var target = to;
            var at = e.GetPosition(line);
            End();
            line.ReleaseMouseCapture();
            if (target is { } place)
                PutBefore([row.Place.Path], place);
            e.Handled = target is not null || at.X < 0 || at.Y < 0 || at.X > line.ActualWidth || at.Y > line.ActualHeight;
        };
        line.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || to is null)
                return;
            e.Handled = true;
            End();
            line.ReleaseMouseCapture();
        };
        line.LostMouseCapture += (_, _) => End();

        void End()
        {
            if (from is null)
                return;
            (from, to) = (null, null);
            line.Opacity = 1;
            _mark.Visibility = Visibility.Collapsed;
            _scrollOn.Stop();
        }
    }

    private bool IsFavorite(Row row) => row.Node is { } node && _roots.TryGetValue($"favorite|{row.Place.Path}", out var one) && one == node;

    /// <summary>A line before this one of the favorites, or behind the last.</summary>
    private void ShowMark(int place)
    {
        var favorites = _all.Where(IsFavorite).ToList();
        if (favorites.Count == 0)
            return;
        double y = place < favorites.Count ? TopOf(favorites[place].Line) : TopOf(favorites[^1].Line) + favorites[^1].Line.ActualHeight + _branches[favorites[^1].Node!].ActualHeight + 1;
        _mark.Width = Math.Max(0, _lines.ActualWidth);
        Canvas.SetLeft(_mark, _lines.Margin.Left);
        Canvas.SetTop(_mark, y - 2);
        _mark.Visibility = Visibility.Visible;
    }

    private IReadOnlyList<string>? _asked;
    private bool _areFolders;

    /// <summary>
    /// Near the upper and the lower edge of a favorite there is room for another one. Only for folders: a file is always meant for the
    /// folder itself. Whether they are some is found out beside the window, until then it is the folder too.
    /// </summary>
    private bool Between(Row row, System.Windows.DragEventArgs e, bool letGo)
    {
        double y = e.GetPosition(row.Line).Y;
        int? place = PlaceAt(row, y);
        if (place is null || ItemsView.FilesIn(e) is not { } files || !AreFolders(files))
        {
            _mark.Visibility = Visibility.Collapsed;
            return false;
        }

        if (!letGo)
        {
            ShowMark(place.Value);
            e.Effects = Drops.Shown(DropWish.Link, e.AllowedEffects);
            return true;
        }

        e.Effects = Drops.Answered(DropWish.Link, e.AllowedEffects);
        PutBefore(files, place.Value);
        return true;
    }

    private int? PlaceAt(Row row, double y)
    {
        if (!IsFavorite(row))
            return null;
        int at = _all.Where(IsFavorite).ToList().IndexOf(row);
        double edge = row.Line.ActualHeight / 4;
        return y < edge ? at : y > row.Line.ActualHeight - edge && !row.Node!.IsOpen ? at + 1 : null;
    }

    private bool AreFolders(IReadOnlyList<string> files)
    {
        if (_asked is not null && _asked.SequenceEqual(files))
            return _areFolders;
        (_asked, _areFolders) = (files, false);
        Task.Run(() => files.All(Directory.Exists)).ContinueWith(all => Dispatcher.BeginInvoke(() =>
        {
            if (_asked == files && all.IsCompletedSuccessfully)
                _areFolders = all.Result;
        }), TaskScheduler.Default);
        return false;
    }

    private void ScrollWhileDragging(System.Windows.DragEventArgs e)
    {
        double y = e.GetPosition(_scroller).Y, room = _scroller.ActualHeight;
        ScrollWhileOutside(y < 24 ? -8 : y > room - 24 ? 8 : 0);
    }

    private void ScrollWhileOutside(double distance)
    {
        _scrollBy = Math.Clamp(distance, -30, 30);
        if (distance == 0)
            _scrollOn.Stop();
        else if (!_scrollOn.IsEnabled)
            _scrollOn.Start();
    }
}
