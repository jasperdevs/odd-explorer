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
    private Border? _box;
    private TextBlock? _check;
    private bool _isOver, _isChosen, _folders;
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
            ShowTip();
        };
        MouseMove += (_, _) => ShowTip();
        MouseLeave += (_, _) => { _isOver = false; PaintBack(); FileTip.Leave(this); };
    }

    public void Show(Item item, int row, ViewSettings view, IReadOnlyList<ShownColumn> columns, bool extensions, bool folders, bool again = false)
    {
        Row = row;
        long version = HashCode.Combine(item.Entry, item.FolderSize, extensions, folders, view.GetHashCode());
        if (!again && Item == item && _shownVersion == version)
        {
            ArrangeColumns(_columns = columns);
            return;
        }

        bool isOther = Item != item;
        if (isOther)
            FileTip.Leave(this); // it is about the file that was here
        (Item, _shownVersion, _folders) = (item, version, folders);
        ShowName(item, extensions);
        ShowPicture(item, view, isOther);
        ShowRest(item, view, folders);
        ShowSign(ItemClouds.SignOf(item));
        if (ItemClouds.Look(item) is null)
            ItemClouds.Shared.Ask(item, () => Item == item, () => SignChanged(item));
        ArrangeColumns(columns);
        _columns = columns;
        AutomationProperties.SetName(this, Said(item));
        AutomationProperties.SetHelpText(this, item.Note ?? "");
        FileTip.Refresh(this);
    }

    private IReadOnlyList<ShownColumn> _columns = [];

    private void SignChanged(Item item)
    {
        ShowSign(ItemClouds.SignOf(item));
        ArrangeColumns(_columns);
        AutomationProperties.SetName(this, Said(item));
        FileTip.Refresh(this);
    }

    /// <summary>Whether it is only in a cloud, on its way, or always here. null: nothing to say.</summary>
    protected abstract void ShowSign(string? sign);

    /// <summary>What the file is, before someone opens it. What is inside of it is added when it was read: it has its place in a line that is there already.</summary>
    private void ShowTip() => FileTip.Over(this, () =>
    {
        if (Item is not { } item)
            return null;
        if (item.Note is { } note)
            return note;
        // A place has nothing to tell but its name. Measuring it exactly is not worth it: a letter is about half as wide as it is high.
        if (item.Label is not null)
            return item.ShownName.Length * NameText.FontSize * 0.5 > NameText.ActualWidth ? item.ShownName : null;
        if (ItemFacts.Look(item) is null)
            ItemFacts.Shared.Ask(item, () => _isOver && Item == item, () => FileTip.Refresh(this));
        return TipOf(item, _folders);
    });

    internal static string TipOf(Item item, bool folders)
    {
        var facts = item.Facts;
        string inside = facts is null ? "" : item.Kind == Engine.FileKind.Picture ? ItemFacts.Text(facts, SortKey.Pixels) : ItemFacts.Text(facts, SortKey.Length);
        return string.Join('\n', new[]
        {
            item.ShownName,
            inside.Length > 0 ? $"{Words.KindOf(item)}, {inside}" : Words.KindOf(item),
            item.Size < 0 ? "" : Words.Size(item.Size),
            item.Entry.ModifiedTicksUtc <= 0 ? "" : Words.T(item.Trashed is null ? "Changed: {0}" : "Deleted: {0}", Words.FullDate(item.Modified)),
            ItemClouds.Text(item),
            folders ? Words.Place(item.Folder) : ""
        }.Where(line => line.Length > 0));
    }

    public void Leave()
    {
        FileTip.Leave(this);
        Item = null;
        Row = -1;
        _isOver = false;
        Picture.Source = null;
        HidesName = false;
    }

    public static string Said(Item item) => string.Join(", ", new[]
    {
        item.ShownName, Words.Kind(item.Kind), item.IsFolder || item.Size < 0 ? "" : Words.Size(item.Size), item.Entry.ModifiedTicksUtc <= 0 ? "" : Words.Date(item.Modified),
        ItemClouds.SignOf(item) is null ? "" : ItemClouds.Text(item)
    }.Where(part => part.Length > 0));

    /// <summary>While the name is written in a box over it.</summary>
    public bool HidesName { get => NameText.Opacity == 0; set => NameText.Opacity = value ? 0 : 1; }
    internal string NameNow => NameText.Text;
    internal bool HasFrame => _focus.Visibility == Visibility.Visible;

    /// <summary>The name it gets in a moment. The next time the file is shown, it has the one from the disk.</summary>
    public void ShowNext(string name, bool extensions)
    {
        if (Item is { } item)
            ShowName(item, extensions, name);
    }

    internal string ShownName { get; private set; } = "";

    private void ShowName(Item item, bool extensions, string? next = null)
    {
        string name = next ?? item.ShownName;
        ShownName = next ?? item.Name;
        if (!extensions && item.Label is null && item.Extension is { Length: > 0 } extension && name.Length > extension.Length + 1 && name.EndsWith("." + extension, StringComparison.OrdinalIgnoreCase))
            name = name[..^(extension.Length + 1)];
        if (next is not null || item.Matches is not { Count: > 0 } matches)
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
        int size = _pictureSize = Math.Min(512, (int)Math.Ceiling(PictureSize(view) * scale));
        // Smaller than that nothing could be seen on a folder.
        bool thumbnail = PictureSize(view) >= (item.IsFolder ? 96 : 48) || item.Kind == Engine.FileKind.Picture;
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
            ItemPictures.Shared.Ask(item, size, thumbnail, IsWanted, (picture, isContent) =>
            {
                if (IsWanted())
                    Set(picture, isContent);
            });

        // While somebody zooms, the ones of the size before can come last.
        bool IsWanted() => Item == item && _pictureSize == size;
    }

    private volatile int _pictureSize;
    internal int WidthOfPicture => (Picture.Source as System.Windows.Media.Imaging.BitmapSource)?.PixelWidth ?? 0;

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

    /// <summary>On the letters of the name, where a slow second click changes it.</summary>
    public abstract bool IsOnName(Point point);

    public const double BoxWidth = 26;

    /// <summary>A small box to choose this one beside the others, for who has no free hand for Ctrl.</summary>
    public bool HasBox { get; set; }
    public bool IsOnBox(Point point) => HasBox && point.X < 6 + BoxWidth && (this is RowCell || point.Y < 6 + BoxWidth);

    private void PaintBox()
    {
        bool shows = HasBox && (_isOver || _isChosen);
        if (shows && _box is null)
        {
            _check = Icons.Of(Icons.Check, 11);
            _check.HorizontalAlignment = HorizontalAlignment.Center;
            _check.VerticalAlignment = VerticalAlignment.Center;
            _check.SetResourceReference(TextBlock.ForegroundProperty, "TextOnAccentFillColorPrimaryBrush");
            _box = new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), Margin = new Thickness(8, this is RowCell ? 0 : 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = this is RowCell ? VerticalAlignment.Center : VerticalAlignment.Top, Child = _check, IsHitTestVisible = false };
            Children.Add(_box);
        }

        if (_box is null)
            return;
        _box.Visibility = shows ? Visibility.Visible : Visibility.Collapsed;
        _check!.Visibility = _isChosen ? Visibility.Visible : Visibility.Collapsed;
        _box.SetResourceReference(Border.BackgroundProperty, _isChosen ? "AccentFillColorDefaultBrush" : "ControlFillColorDefaultBrush");
        _box.SetResourceReference(Border.BorderBrushProperty, _isChosen ? "AccentFillColorDefaultBrush" : "ControlStrokeColorDefaultBrush");
    }

    public void Paint(bool isChosen, bool isCurrent, bool isActive, bool isDropTarget)
    {
        _isChosen = isChosen;
        Marks.Outline(_back, isChosen || isDropTarget);
        _tint.Opacity = isDropTarget ? 0.35 : isChosen ? isActive ? 0.24 : 0.12 : 0;
        _focus.Visibility = isCurrent ? Visibility.Visible : Visibility.Collapsed;
        PaintBack();
    }

    private void PaintBack()
    {
        _back.Opacity = _isOver && !_isChosen || _back.BorderThickness.Left > 0 ? 1 : 0;
        PaintBox();
    }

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
        Children.Add(_line);
    }

    protected override int PictureSize(ViewSettings view) => 20;

    protected override void ShowRest(Item item, ViewSettings view, bool folders)
    {
        (_kind, _isFolder) = (view.View, item.Opens);
        _more.Visibility = view.View == ViewKind.Columns && item.Opens ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (key, text) in _facts)
            text.Text = "";
        if (view.View != ViewKind.Details)
            return;
        foreach (var key in view.Shown(folders))
        {
            if (!_facts.TryGetValue(key, out var text))
            {
                _facts[key] = text = Fact();
                _line.Children.Add(text);
            }

            text.Text = TextOf(item, key);
        }

        if (view.Columns.Any(ItemFacts.Has) && ItemFacts.Look(item) is null)
            ItemFacts.Shared.Ask(item, () => Item == item, () =>
            {
                foreach (var (key, text) in _facts)
                    if (ItemFacts.Has(key) && view.Columns.Contains(key))
                        text.Text = TextOf(item, key);
            });
    }

    protected override void ShowSign(string? sign)
    {
        _cloud.Text = sign ?? "";
        _cloud.Visibility = sign is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>What a column says. Empty as long as it was not read.</summary>
    internal static string TextOf(Item item, SortKey key) => key switch
    {
        SortKey.Modified => item.Entry.ModifiedTicksUtc <= 0 ? "" : Words.DateAndTime(item.Modified),
        SortKey.Created => item.Entry.CreatedTicksUtc <= 0 ? "" : Words.DateAndTime(item.Created),
        SortKey.Size => item.Size < 0 ? "" : Words.Size(item.Size),
        SortKey.Folder => Words.Place(item.Folder),
        SortKey.Kind => Words.KindOf(item),
        _ => ItemFacts.Look(item) is { } facts ? ItemFacts.Text(facts, key) : ""
    };

    public override void ArrangeColumns(IReadOnlyList<ShownColumn> columns)
    {
        double width = double.IsNaN(Width) ? 0 : Width, height = double.IsNaN(Height) ? 32 : Height;
        double box = HasBox && _kind != ViewKind.Columns ? BoxWidth : 0;
        Canvas.SetLeft(_icon, 8 + box);
        Canvas.SetTop(_icon, (height - 20) / 2);
        double name = _kind == ViewKind.Details && columns.Count > 0 ? columns[0].Width : width;
        double signs = _cloud.Visibility == Visibility.Visible ? 22 : 0;
        NameText.Width = Math.Max(0, name - 40 - box - signs - (_more.Visibility == Visibility.Visible ? 24 : 6));
        Center(NameText, 38 + box, height, 19);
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
            text.TextAlignment = ColumnHeader.IsRight(column.Key) ? TextAlignment.Right : TextAlignment.Left;
            Center(text, column.Left + 8, height, 16);
        }
    }

    private static void Center(FrameworkElement part, double left, double height, double own)
    {
        Canvas.SetLeft(part, left);
        Canvas.SetTop(part, Math.Round((height - own) / 2));
    }

    private double NameEnd => Canvas.GetLeft(NameText) + 2 + Math.Min(NameText.ActualWidth, WidthOfName());

    /// <summary>The text on the screen is as wide as its column. Only a press asks for this.</summary>
    private double WidthOfName()
    {
        var alone = new TextBlock { Text = Item?.ShownName ?? "", FontSize = NameText.FontSize, FontFamily = NameText.FontFamily, FontWeight = NameText.FontWeight };
        alone.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        return alone.DesiredSize.Width;
    }

    public override bool IsOnContent(Point point) => point.X < NameEnd || _kind != ViewKind.Details;
    public override bool IsOnName(Point point) => point.X >= Canvas.GetLeft(NameText) - 2 && point.X < NameEnd;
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

    private TextBlock? _sign;
    private Border? _signBack;

    /// <summary>In the corner of the picture, on a ground of its own: it has to be seen on every picture.</summary>
    protected override void ShowSign(string? sign)
    {
        if (sign is not null && _signBack is null)
        {
            _sign = Icons.Of(sign, Sizes.SmallIcon);
            _sign.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            _signBack = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(11), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Child = _sign, IsHitTestVisible = false };
            _signBack.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
            _area.Children.Add(_signBack);
        }

        if (_signBack is null)
            return;
        _sign!.Text = sign ?? "";
        _signBack.Visibility = sign is null ? Visibility.Collapsed : Visibility.Visible;
    }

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
    public override bool IsOnName(Point point) => IsOnContent(point) && point.Y > 12 + _size;
}
