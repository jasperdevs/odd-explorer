using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using OddExplorer.Services;
using OddExplorer.UI;
using OddSnap.UI;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Image = System.Windows.Controls.Image;
using Point = System.Windows.Point;

namespace OddExplorer.Explorer;

/// <summary>One file on the screen. When it scrolls away another one takes its place, so nothing here belongs to a file for long.</summary>
internal abstract partial class ItemCell : Grid
{
    private readonly Border _back = new() { CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 1, 0, 1) }, _tint = new() { CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 1, 0, 1), Opacity = 0 };
    private readonly Border _focus = new() { CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 1, 0, 1), BorderThickness = new Thickness(1.5), Visibility = Visibility.Collapsed };
    protected readonly Image Picture = new() { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    protected readonly KindIcon Fallback = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    protected readonly TextBlock NameText = new() { FontSize = Sizes.Text, TextTrimming = TextTrimming.CharacterEllipsis };
    private bool _isOver, _isChosen;
    private long _shownVersion = -1;

    public Item? Item { get; private set; }
    public int Row { get; private set; } = -1;

    protected ItemCell()
    {
        Background = System.Windows.Media.Brushes.Transparent;
        _tint.SetResourceReference(Border.BackgroundProperty, "AccentFillColorDefaultBrush");
        _back.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorTertiaryBrush");
        _back.Opacity = 0;
        _focus.SetResourceReference(Border.BorderBrushProperty, "FocusStrokeColorOuterBrush");
        NameText.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        Fallback.SetResourceReference(KindIcon.ForegroundProperty, "TextFillColorSecondaryBrush");
        RenderOptions.SetBitmapScalingMode(Picture, BitmapScalingMode.HighQuality);
        // Names are what they are in every language.
        LocalizationService.SetIsLeftToRight(NameText, true);
        LocalizationService.SetSkipContentLocalization(this, true);
        Children.Add(_back);
        Children.Add(_tint);
        Children.Add(_focus);
        MouseEnter += (_, _) =>
        {
            _isOver = true;
            PaintBack();
            // A name that is cut off can be read whole. Measuring it exactly is not worth it: a letter is about half as wide as it is high.
            if (Item is { Note: null } item)
                ToolTip = item.ShownName.Length * NameText.FontSize * 0.5 > NameText.ActualWidth ? item.ShownName : null;
        };
        MouseLeave += (_, _) => { _isOver = false; PaintBack(); };
    }

    public void Show(Item item, int row, ViewSettings view, IReadOnlyList<ShownColumn> columns, bool extensions, bool folders, bool again = false)
    {
        Row = row;
        long version = HashCode.Combine(item.Entry, item.FolderSize, extensions, folders, view.GetHashCode());
        if (!again && Item == item && _shownVersion == version)
        {
            ArrangeColumns(columns);
            return;
        }

        bool isOther = Item != item;
        (Item, _shownVersion) = (item, version);
        ShowName(item, extensions);
        ShowPicture(item, view, isOther);
        ShowRest(item, view, folders);
        ArrangeColumns(columns);
        AutomationProperties.SetName(this, Said(item));
        ToolTip = item.Label is null && item.Note is null ? null : item.Note;
    }

    public void Leave()
    {
        Item = null;
        Row = -1;
        _isOver = false;
        Picture.Source = null;
    }

    public static string Said(Item item) => string.Join(", ", new[]
    {
        item.ShownName, Words.Kind(item.Kind), item.IsFolder || item.Size < 0 ? "" : Words.Size(item.Size), item.Entry.ModifiedTicksUtc <= 0 ? "" : Words.Date(item.Modified)
    }.Where(part => part.Length > 0));

    private void ShowName(Item item, bool extensions)
    {
        string name = item.ShownName;
        if (!extensions && item.Label is null && item.Extension is { Length: > 0 } extension)
            name = name[..^(extension.Length + 1)];
        if (item.Matches is not { Count: > 0 } matches)
        {
            NameText.Text = name;
            return;
        }

        NameText.Inlines.Clear();
        int at = 0;
        foreach (var match in matches)
        {
            int start = Math.Max(at, match.Start), end = Math.Min(name.Length, match.Start + match.Length);
            if (end <= start)
                continue;
            if (start > at)
                NameText.Inlines.Add(new Run(name[at..start]));
            NameText.Inlines.Add(new Run(name[start..end]) { FontWeight = FontWeights.Bold });
            at = end;
        }

        if (at < name.Length)
            NameText.Inlines.Add(new Run(name[at..]));
    }

    protected abstract int PictureSize(ViewSettings view);

    private void ShowPicture(Item item, ViewSettings view, bool isOther)
    {
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX * UiScale.Current;
        int size = Math.Min(512, (int)Math.Ceiling(PictureSize(view) * scale));
        bool thumbnail = PictureSize(view) >= 48 || item.Kind == Engine.FileKind.Picture;
        Fallback.Kind = item.Kind;
        Fallback.Symbol = item.Symbol;
        if (item.KeepsSymbol)
        {
            Set(null, false);
            return;
        }

        var (known, isThumbnail, isFinal) = ItemPictures.Shared.Look(item, size, thumbnail);
        if (known is not null || isOther)
            Set(known, isThumbnail);
        if (!isFinal)
            ItemPictures.Shared.Ask(item, size, thumbnail, () => Item == item, (picture, isContent) =>
            {
                if (Item == item)
                    Set(picture, isContent);
            });
    }

    private void Set(ImageSource? picture, bool isThumbnail)
    {
        Picture.Source = picture;
        Picture.Visibility = picture is null ? Visibility.Collapsed : Visibility.Visible;
        Fallback.Visibility = picture is null ? Visibility.Visible : Visibility.Collapsed;
        PictureChanged(isThumbnail);
    }

    protected virtual void PictureChanged(bool isThumbnail) { }
    protected abstract void ShowRest(Item item, ViewSettings view, bool folders);
    public virtual void ArrangeColumns(IReadOnlyList<ShownColumn> columns) { }

    /// <summary>Whether a point is on the picture or the letters and not on the empty rest of the row.</summary>
    public abstract bool IsOnContent(Point point);

    public void Paint(bool isChosen, bool isCurrent, bool isActive, bool isDropTarget)
    {
        _isChosen = isChosen;
        Marks.Outline(_back, isChosen || isDropTarget);
        _tint.Opacity = isDropTarget ? 0.35 : isChosen ? isActive ? 0.24 : 0.12 : 0;
        _focus.Visibility = isCurrent ? Visibility.Visible : Visibility.Collapsed;
        PaintBack();
    }

    private void PaintBack() => _back.Opacity = _isOver && !_isChosen || _back.BorderThickness.Left > 0 ? 1 : 0;

    protected static TextBlock Fact()
    {
        var text = new TextBlock { FontSize = Sizes.SmallText, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        return text;
    }
}

/// <summary>A line of the details, of the list and of the columns.</summary>
internal sealed class RowCell : ItemCell
{
    private readonly Canvas _line = new();
    private readonly Dictionary<SortKey, TextBlock> _facts = [];
    private readonly TextBlock _more = Icons.Of("\uE76C", Sizes.TitleBarIcon), _cloud = Icons.Of(Icons.Cloud, Sizes.SmallIcon);
    private readonly Grid _icon = new() { Width = 20, Height = 20 };
    private ViewKind _kind;
    private bool _isFolder;

    public RowCell()
    {
        _icon.Children.Add(Picture);
        _icon.Children.Add(Fallback);
        Fallback.Width = Fallback.Height = 18;
        Picture.Width = Picture.Height = 20;
        NameText.VerticalAlignment = VerticalAlignment.Center;
        foreach (var sign in (TextBlock[])[_more, _cloud])
            sign.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        foreach (UIElement part in (UIElement[])[_icon, NameText, _more, _cloud])
            _line.Children.Add(part);
        Canvas.SetLeft(_icon, 8);
        Children.Add(_line);
    }

    protected override int PictureSize(ViewSettings view) => 20;

    protected override void ShowRest(Item item, ViewSettings view, bool folders)
    {
        (_kind, _isFolder) = (view.View, item.Opens);
        _more.Visibility = view.View == ViewKind.Columns && item.Opens ? Visibility.Visible : Visibility.Collapsed;
        _cloud.Visibility = item.IsOnlineOnly ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (key, text) in _facts)
            text.Text = "";
        if (view.View != ViewKind.Details)
            return;
        foreach (var key in folders ? [SortKey.Folder, .. view.Columns] : view.Columns)
        {
            if (!_facts.TryGetValue(key, out var text))
            {
                _facts[key] = text = Fact();
                _line.Children.Add(text);
            }

            text.Text = key switch
            {
                SortKey.Modified => item.Entry.ModifiedTicksUtc <= 0 ? "" : Words.Date(item.Modified),
                SortKey.Created => item.Entry.CreatedTicksUtc <= 0 ? "" : Words.Date(item.Created),
                SortKey.Size => item.Size < 0 ? "" : Words.Size(item.Size),
                SortKey.Folder => Words.Place(item.Folder),
                _ => Words.KindOf(item)
            };
        }
    }

    public override void ArrangeColumns(IReadOnlyList<ShownColumn> columns)
    {
        double width = double.IsNaN(Width) ? 0 : Width, height = double.IsNaN(Height) ? 32 : Height;
        Canvas.SetTop(_icon, (height - 20) / 2);
        double name = _kind == ViewKind.Details && columns.Count > 0 ? columns[0].Width : width;
        double signs = _cloud.Visibility == Visibility.Visible ? 22 : 0;
        NameText.Width = Math.Max(0, name - 40 - signs - (_more.Visibility == Visibility.Visible ? 24 : 6));
        Center(NameText, 38, height, 19);
        Center(_more, width - 20, height, 10);
        Center(_cloud, name - 26, height, 12);
        if (_kind != ViewKind.Details)
            return;
        foreach (var text in _facts.Values)
            text.Visibility = Visibility.Collapsed;
        foreach (var column in columns.Skip(1))
        {
            if (!_facts.TryGetValue(column.Key, out var text))
                continue;
            text.Visibility = Visibility.Visible;
            text.Width = Math.Max(0, column.Width - 16);
            text.TextAlignment = column.Key == SortKey.Size ? TextAlignment.Right : TextAlignment.Left;
            Center(text, column.Left + 8, height, 16);
        }
    }

    private static void Center(FrameworkElement part, double left, double height, double own)
    {
        Canvas.SetLeft(part, left);
        Canvas.SetTop(part, Math.Round((height - own) / 2));
    }

    public override bool IsOnContent(Point point) => point.X < 40 + Math.Min(NameText.ActualWidth, NameText.DesiredSize.Width) || _kind != ViewKind.Details;
}

/// <summary>A picture with its name under it.</summary>
internal sealed class TileCell : ItemCell
{
    private readonly Border _frame = new() { CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, ClipToBounds = true };
    private readonly Grid _area = new() { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 10, 0, 0) };
    private readonly TextBlock _note = Fact();
    private int _size;

    public TileCell()
    {
        NameText.TextWrapping = TextWrapping.Wrap;
        NameText.TextAlignment = TextAlignment.Center;
        NameText.MaxHeight = 38;
        _note.TextAlignment = TextAlignment.Center;
        _frame.Child = Picture;
        _area.Children.Add(_frame);
        _area.Children.Add(Fallback);
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(6, 0, 6, 4), Height = 38 };
        texts.Children.Add(NameText);
        texts.Children.Add(_note);
        Children.Add(_area);
        Children.Add(texts);
    }

    protected override int PictureSize(ViewSettings view) => view.GridSize;

    protected override void ShowRest(Item item, ViewSettings view, bool folders)
    {
        _size = view.GridSize;
        (_area.Width, _area.Height) = (_size + 8, _size);
        Fallback.Width = Fallback.Height = Math.Min(56, _size * 0.6);
        (Picture.MaxWidth, Picture.MaxHeight) = (_size + 8, _size);
        _note.Text = item.Note ?? "";
        _note.Visibility = item.Note is null ? Visibility.Collapsed : Visibility.Visible;
        NameText.TextWrapping = item.Note is null ? TextWrapping.Wrap : TextWrapping.NoWrap;
    }

    public override bool IsOnContent(Point point) => point.Y > 8 && point.X > 6 && point.X < ActualWidth - 6;
}
