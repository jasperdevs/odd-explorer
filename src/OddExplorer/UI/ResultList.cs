using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using OddExplorer.Engine;
using OddExplorer.Services;
using OddSnap.UI;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Point = System.Windows.Point;
using Orientation = System.Windows.Controls.Orientation;

namespace OddExplorer.UI;

/// <summary>
/// The found files. Only the rows that can be seen exist, so a million results cost no more than ten. The keyboard stays
/// in the search box, which passes the arrows on to here.
/// </summary>
internal sealed class ResultList : Border
{
    public const double RowHeight = 52;

    /// <summary>Windows draws with numbers that are not exact this far down. Nobody scrolls there: they type another letter.</summary>
    public const int Limit = 50_000;

    private readonly ScrollViewer _scroller = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
    private readonly Canvas _canvas = new() { Background = System.Windows.Media.Brushes.Transparent, VerticalAlignment = VerticalAlignment.Top };
    private readonly List<ResultRow> _rows = [];
    private readonly HashSet<int> _chosen = [];
    private Func<int, int, IReadOnlyList<SearchRow>>? _read, _readFromDisk;
    private int _current = -1, _anchor = -1;
    private Point? _pressedAt;
    private bool _chooseOnRelease;

    /// <summary>Somebody chose a row. Until then the first one is only offered, and stays the first when another file comes in front.</summary>
    private bool _isTouched;

    /// <summary>Another row is the current one, or its file has changed.</summary>
    public event Action? CurrentChanged;
    public event Action? OpenRequested;
    public event Action<UIElement>? MenuRequested;

    public ResultList()
    {
        _scroller.Content = _canvas;
        Child = _scroller;
        _scroller.ScrollChanged += (_, e) =>
        {
            if (e.VerticalChange != 0)
                FileTip.Interrupt();
            Realize();
        };
        SizeChanged += (_, _) => Realize();
        AutomationProperties.SetName(this, Words.T("Results"));
    }

    public int Count { get; private set; }

    /// <summary>In the search a folder has no size, because the system does not know it either.</summary>
    public bool ShowsSizesOfFolders { get; init; }

    public int CurrentIndex => _current;

    /// <summary>The row that Enter opens, as the disk has it now.</summary>
    public SearchRow? Current { get; private set; }

    /// <summary>Nothing is chosen until somebody does: for a list that is there to delete from.</summary>
    public bool StartsEmpty { get; init; }

    /// <summary>Everything that is chosen, from the top to the bottom.</summary>
    public IReadOnlyList<SearchRow> Chosen => _read is null ? [] : [.. _chosen.Order().Select(Row).OfType<SearchRow>()];

    private SearchRow? Row(int index) => _read?.Invoke(index, 1) is [{ IsGone: false } row, ..] ? row : null;

    /// <param name="keepPlace">The same search again because files changed: what is chosen stays chosen, and nothing scrolls.</param>
    public void Show(SearchResults results, bool keepPlace) => Show(results.Total, results.GetRows, results.RefreshRows, keepPlace);

    public void Show(IReadOnlyList<SearchRow> rows, bool keepPlace)
    {
        Show(rows.Count, Part, Part, keepPlace);
        IReadOnlyList<SearchRow> Part(int first, int count) => [.. rows.Skip(first).Take(count)];
    }

    private void Show(int total, Func<int, int, IReadOnlyList<SearchRow>> read, Func<int, int, IReadOnlyList<SearchRow>> readFromDisk, bool keepPlace)
    {
        // By their paths: the rows have other numbers when a file came or went.
        bool keeps = keepPlace && _isTouched && _current >= 0;
        string? before = keeps ? Current?.Path : null;
        var chosen = keeps ? Chosen.Select(row => row.Path).ToHashSet(StringComparer.Ordinal) : [];
        var (near, lowest, highest) = (_current, _chosen.Count > 0 ? _chosen.Min() : _current, _chosen.Count > 0 ? _chosen.Max() : _current);
        (_read, _readFromDisk) = (read, readFromDisk);
        Count = Math.Min(total, Limit);
        _canvas.Height = Count * RowHeight;
        _chosen.Clear();
        int index = Count == 0 || StartsEmpty ? -1 : 0;
        if (keeps && Count > 0)
        {
            // They moved a little at most, because some file came or went.
            int from = Math.Clamp(Math.Min(lowest, near) - 50, 0, Count - 1);
            var around = _read!(from, Math.Min(Math.Max(highest, near) + 50, Count) - from);
            index = -1;
            for (int i = 0; i < around.Count; i++)
            {
                if (chosen.Contains(around[i].Path))
                    _chosen.Add(from + i);
                if (around[i].Path == before)
                    index = from + i;
            }

            if (index < 0 && _chosen.Count > 0)
                index = _chosen.Min();
            else if (index < 0 && !StartsEmpty)
                index = Math.Min(near, Count - 1);
        }

        if (!keepPlace)
        {
            _isTouched = false;
            _scroller.ScrollToVerticalOffset(0);
        }

        if (_chosen.Count > 0)
        {
            _anchor = index;
            SetCurrent(index, scroll: false);
        }
        else
        {
            Choose(index, scroll: false);
        }

        Realize();
    }

    /// <summary>Another row, a page further, or the first or last one.</summary>
    public void Move(int by, bool extend)
    {
        if (Count == 0)
            return;
        _isTouched = true;
        int to = Math.Clamp(_current + by, 0, Count - 1);
        if (extend)
            ExtendTo(to);
        else
            Choose(to, scroll: true);
    }

    public int PageSize => Math.Max(1, (int)(_scroller.ViewportHeight / RowHeight) - 1);

    private void Choose(int index, bool scroll)
    {
        _chosen.Clear();
        _anchor = index;
        if (index >= 0)
            _chosen.Add(index);
        SetCurrent(index, scroll);
    }

    private void ExtendTo(int index)
    {
        if (_anchor < 0)
            _anchor = index;
        _chosen.Clear();
        for (int i = Math.Min(_anchor, index); i <= Math.Max(_anchor, index); i++)
            _chosen.Add(i);
        SetCurrent(index, scroll: true);
    }

    private void SetCurrent(int index, bool scroll)
    {
        _current = index;
        Current = index < 0 ? null : Row(index);
        if (scroll && index >= 0)
        {
            double top = index * RowHeight, height = _scroller.ViewportHeight;
            if (top < _scroller.VerticalOffset)
                _scroller.ScrollToVerticalOffset(top);
            else if (top + RowHeight > _scroller.VerticalOffset + height)
                _scroller.ScrollToVerticalOffset(top + RowHeight - height);
        }

        PaintChosen();
        CurrentChanged?.Invoke();
    }

    /// <summary>Makes the rows that can be seen say what belongs there.</summary>
    private void Realize()
    {
        double height = _scroller.ViewportHeight > 0 ? _scroller.ViewportHeight : ActualHeight;
        if (height <= 0 || double.IsNaN(height))
            return;
        int first = Math.Max(0, (int)(_scroller.VerticalOffset / RowHeight));
        int count = Math.Min((int)Math.Ceiling(height / RowHeight) + 1, Math.Max(0, Count - first));
        double width = Math.Max(0, _scroller.ViewportWidth > 0 ? _scroller.ViewportWidth : ActualWidth);
        // What the list of files knows stands there at once. The disk is asked beside the window: it can be a computer that is off.
        var rows = count > 0 ? _read!(first, count) : [];
        while (_rows.Count < count)
        {
            var row = new ResultRow();
            row.MouseLeftButtonDown += Pressed;
            row.MouseMove += Moved;
            row.MouseLeftButtonUp += Released;
            row.MouseRightButtonUp += Menu;
            _rows.Add(row);
            _canvas.Children.Add(row);
        }

        for (int i = 0; i < _rows.Count; i++)
        {
            var row = _rows[i];
            if (i >= rows.Count)
            {
                row.Visibility = Visibility.Collapsed;
                row.Index = -1;
                continue;
            }

            row.Visibility = Visibility.Visible;
            row.Width = width;
            Canvas.SetTop(row, (first + i) * RowHeight);
            row.Show(first + i, rows[i], ShowsSizesOfFolders);
        }

        PaintChosen();
        if (count > 0)
            AskDisk(first, count);
    }

    private bool _asks;
    private (int First, int Count)? _askNext;

    /// <summary>One question at a time. What was scrolled past meanwhile is never asked.</summary>
    private async void AskDisk(int first, int count)
    {
        if (_asks)
        {
            _askNext = (first, count);
            return;
        }

        _asks = true;
        try
        {
            for ((int First, int Count)? next = (first, count); next is { } part; next = _askNext)
            {
                _askNext = null;
                var source = _readFromDisk!;
                var rows = await Task.Run(() => source(part.First, part.Count));
                if (source != _readFromDisk)
                    continue;
                foreach (var row in _rows)
                    if (row.Visibility == Visibility.Visible && row.Index - part.First is >= 0 and var at && at < rows.Count)
                    {
                        if (rows[at].IsGone)
                            row.Opacity = 0.4;
                        else
                            row.Show(row.Index, rows[at], ShowsSizesOfFolders);
                    }
                if (_current - part.First is >= 0 and var current && current < rows.Count && Current is { } known && (rows[current].IsGone || rows[current].Path == known.Path && (rows[current].Size, rows[current].ModifiedUtc) != (known.Size, known.ModifiedUtc)))
                {
                    Current = rows[current].IsGone ? null : rows[current];
                    CurrentChanged?.Invoke();
                }
            }
        }
        catch (Exception ex) when (ex is ObjectDisposedException or IOException or InvalidOperationException)
        {
            // The search was closed meanwhile.
        }
        finally
        {
            _asks = false;
        }
    }

    private void PaintChosen()
    {
        foreach (var row in _rows)
            row.IsChosen = row.Index >= 0 && _chosen.Contains(row.Index);
    }

    private void Pressed(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ResultRow { Index: >= 0 } row)
            return;
        e.Handled = true;
        _isTouched = true;
        if (e.ClickCount == 2)
        {
            _pressedAt = null;
            Choose(row.Index, scroll: false);
            OpenRequested?.Invoke();
            return;
        }

        _pressedAt = e.GetPosition(this);
        var held = Keyboard.Modifiers;
        if ((held & ModifierKeys.Shift) != 0)
        {
            ExtendTo(row.Index);
        }
        else if ((held & ModifierKeys.Control) != 0)
        {
            if (!_chosen.Remove(row.Index))
                _chosen.Add(row.Index);
            _anchor = row.Index;
            SetCurrent(row.Index, scroll: false);
        }
        else if (_chosen.Count > 1 && _chosen.Contains(row.Index))
        {
            _chooseOnRelease = true; // it may be the start of dragging all of them
        }
        else
        {
            Choose(row.Index, scroll: false);
        }
    }

    private void Moved(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_pressedAt is not { } from || e.LeftButton != MouseButtonState.Pressed)
            return;
        var at = e.GetPosition(this);
        if (Math.Abs(at.X - from.X) < 5 && Math.Abs(at.Y - from.Y) < 5)
            return;
        _pressedAt = null;
        _chooseOnRelease = false;
        var files = Chosen.Select(row => row.Path).ToArray();
        if (files.Length == 0)
            return;
        var data = new System.Windows.DataObject();
        var list = new System.Collections.Specialized.StringCollection();
        list.AddRange(files);
        data.SetFileDropList(list);
        IsDragging = true;
        try
        {
            // Never as a move: where it is dropped a copy or a link appears, and the file stays where it is.
            System.Windows.DragDrop.DoDragDrop((DependencyObject)sender, data, System.Windows.DragDropEffects.Copy | System.Windows.DragDropEffects.Link);
        }
        finally
        {
            IsDragging = false;
        }
    }

    /// <summary>Another window is in front while something is dragged there, and this one has to stay.</summary>
    public bool IsDragging { get; private set; }

    private void Released(object sender, MouseButtonEventArgs e)
    {
        _pressedAt = null;
        if (_chooseOnRelease && sender is ResultRow { Index: >= 0 } row)
            Choose(row.Index, scroll: false);
        _chooseOnRelease = false;
    }

    private void Menu(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ResultRow { Index: >= 0 } row)
            return;
        e.Handled = true;
        if (!_chosen.Contains(row.Index))
            Choose(row.Index, scroll: false);
        MenuRequested?.Invoke(row);
    }

    /// <summary>One found file: its name with the found letters in bold, the way to it, and its size and date.</summary>
    private sealed class ResultRow : Grid
    {
        private readonly Border _back = new() { CornerRadius = new CornerRadius(4), Margin = new Thickness(8, 1, 8, 1) };
        private readonly Border _pill = new() { Width = 3, Height = 16, CornerRadius = new CornerRadius(1.5), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), Visibility = Visibility.Collapsed };
        private readonly KindIcon _icon = new() { Width = 20, Height = 20, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _name = new() { FontSize = Sizes.Text, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock _place = new() { FontSize = Sizes.SmallText, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) };
        private readonly TextBlock _date = new() { FontSize = Sizes.SmallText, HorizontalAlignment = HorizontalAlignment.Right };
        private readonly TextBlock _size = new() { FontSize = Sizes.SmallText, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 2, 0, 0) };
        private bool _isChosen, _isOver;
        private string? _path;

        public int Index { get; set; } = -1;

        public ResultRow()
        {
            Height = RowHeight;
            Background = System.Windows.Media.Brushes.Transparent;
            var tile = new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(4), Child = _icon, VerticalAlignment = VerticalAlignment.Center };
            tile.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorSecondaryBrush");
            _icon.SetResourceReference(KindIcon.ForegroundProperty, "TextFillColorSecondaryBrush");
            _name.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            foreach (var text in (TextBlock[])[_place, _date, _size])
                text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            _pill.SetResourceReference(Border.BackgroundProperty, "AccentFillColorDefaultBrush");
            // Names and paths are what they are in every language.
            LocalizationService.SetIsLeftToRight(_name, true);
            LocalizationService.SetIsLeftToRight(_place, true);
            LocalizationService.SetSkipContentLocalization(this, true);

            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0), Children = { _name, _place } };
            var facts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _date, _size } };
            var line = new Grid { Margin = new Thickness(20, 0, 20, 0) };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            line.ColumnDefinitions.Add(new ColumnDefinition());
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            SetColumn(texts, 1);
            SetColumn(facts, 2);
            line.Children.Add(tile);
            line.Children.Add(texts);
            line.Children.Add(facts);
            Children.Add(_back);
            Children.Add(_pill);
            Children.Add(line);
            MouseEnter += (_, _) => { _isOver = true; Paint(); FileTip.Over(this, () => _path); };
            MouseMove += (_, _) => FileTip.Over(this, () => _path);
            MouseLeave += (_, _) => { _isOver = false; Paint(); FileTip.Leave(this); };
        }

        public bool IsChosen
        {
            get => _isChosen;
            set
            {
                if (_isChosen == value)
                    return;
                _isChosen = value;
                Paint();
            }
        }

        public void Show(int index, SearchRow row, bool sizeOfFolders)
        {
            Index = index;
            _icon.Kind = row.Kind;
            // Also when its drive or its computer is not connected.
            Opacity = row.IsGone || (row.Flags & EntryFlags.Offline) != 0 ? 0.4 : 1;
            _name.Inlines.Clear();
            int at = 0;
            foreach (var match in row.NameMatches)
            {
                if (match.Start < at || match.Start + match.Length > row.Name.Length)
                    continue;
                if (match.Start > at)
                    _name.Inlines.Add(new Run(row.Name[at..match.Start]));
                _name.Inlines.Add(new Run(row.Name.Substring(match.Start, match.Length)) { FontWeight = FontWeights.Bold });
                at = match.Start + match.Length;
            }

            if (at < row.Name.Length)
                _name.Inlines.Add(new Run(row.Name[at..]));
            _place.Text = Words.Place(row.Folder);
            _date.Text = Words.Date(row.ModifiedUtc);
            bool hasSize = !row.IsFolder || sizeOfFolders;
            _size.Text = hasSize ? Words.Size(row.Size) : "";
            _size.Visibility = hasSize ? Visibility.Visible : Visibility.Collapsed;
            if (_path != row.Path)
                FileTip.Leave(this); // it is about the file that was here
            _path = row.Path;
            AutomationProperties.SetHelpText(this, row.Path);
            AutomationProperties.SetName(this, $"{row.Name}, {Words.Kind(row.Kind)}, {_place.Text}, {_date.Text} {_size.Text}");
        }

        private void Paint()
        {
            _pill.Visibility = _isChosen ? Visibility.Visible : Visibility.Collapsed;
            if (_isChosen || _isOver)
                _back.SetResourceReference(Border.BackgroundProperty, _isChosen ? "SubtleFillColorSecondaryBrush" : "SubtleFillColorTertiaryBrush");
            else
                _back.Background = System.Windows.Media.Brushes.Transparent;
        }
    }
}
