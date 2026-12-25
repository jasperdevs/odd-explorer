using System.IO;
using System.Windows;
using Size = System.Windows.Size;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using OddExplorer.Engine;
using OddExplorer.Services;
using OddExplorer.Shell;
using OddExplorer.UI;
using OddSnap.UI;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Image = System.Windows.Controls.Image;

namespace OddExplorer.Explorer;

/// <summary>
/// What is in a file: the picture, the pages, the words, or the video itself. Everything is read beside the window, and of what
/// can't be shown it says what it is. For the pane on the side and for the quick preview.
/// </summary>
internal sealed class FileView : Grid
{
    private const int MostLetters = 200_000;
    private static readonly HashSet<string> Pictures = new(["png", "jpg", "jpeg", "gif", "bmp", "tif", "tiff", "ico", "webp"], StringComparer.OrdinalIgnoreCase);
    private readonly Image _picture = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock _text = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16) };
    private readonly ScrollViewer _scroller;
    private readonly KindIcon _icon = new() { Width = 72, Height = 72, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _note = new() { FontSize = Sizes.Text, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(24) };
    private readonly StackPanel _pages = new() { Orientation = System.Windows.Controls.Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 8) };
    private readonly TextBlock _page = new() { FontSize = Sizes.SmallText, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
    /// <summary>Only in the window: the pane has the name and the button below it already.</summary>
    private readonly StackPanel _about = new() { Visibility = Visibility.Hidden, Margin = new Thickness(0, 12, 0, 0) };
    private readonly TextBlock _aboutName = Line(Sizes.Subtitle, "TextFillColorPrimaryBrush"), _aboutFacts = Line(Sizes.SmallText, "TextFillColorSecondaryBrush"), _aboutNote = Line(Sizes.Text, "TextFillColorSecondaryBrush");
    private Item? _item;
    private readonly bool _isLarge;
    private CancellationTokenSource _loading = new();
    private MediaView? _media;
    private MovingPicture? _moving;
    private long _shownAt;
    private PdfPages? _pdf;
    private int _at;
    private string? _shown;

    /// <summary>The file before is still seen, because the next one is only being read. Nobody should look at nothing in between.</summary>
    private bool _isOld;
    private FileKind _kind;
    private readonly DispatcherTimer _patience = new() { Interval = TimeSpan.FromMilliseconds(250) };

    /// <param name="isLarge">In a window of its own: sharper pictures, larger letters, and videos that play.</param>
    public FileView(bool isLarge)
    {
        _isLarge = isLarge;
        if (!isLarge)
        {
            // The pane can be as low as 160: the sentence below the icon needs its two lines.
            (_icon.Width, _icon.Height, _note.Margin) = (56, 56, new Thickness(16, 12, 16, 12));
        }

        ClipToBounds = true;
        _text.FontSize = isLarge ? Sizes.Text : Sizes.SmallText;
        LocalizationService.SetSkipContentLocalization(_text, true);
        _icon.SetResourceReference(KindIcon.ForegroundProperty, "TextFillColorTertiaryBrush");
        _text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        _note.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        _page.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        RenderOptions.SetBitmapScalingMode(_picture, BitmapScalingMode.HighQuality);
        _scroller = new ScrollViewer { Content = _text, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        var back = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(4), Child = WindowParts.Row(0, SearchWindow.IconButton("\uE76B", "Page before", () => _ = Turn(-1)), _page, SearchWindow.IconButton("\uE76C", "Next page", () => _ = Turn(1))) };
        back.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorQuarternaryBrush");
        _pages.Children.Add(back);
        _aboutName.FontWeight = FontWeights.SemiBold;
        (_aboutName.TextTrimming, _aboutName.MaxHeight) = (TextTrimming.CharacterEllipsis, 60);
        LocalizationService.SetIsLeftToRight(_aboutName, true);
        _aboutNote.Margin = new Thickness(0, 16, 0, 0);
        OpenButton = WindowParts.Answer("Open", () => OpenRequested?.Invoke());
        (OpenButton.HorizontalAlignment, OpenButton.Margin) = (HorizontalAlignment.Center, new Thickness(0, 16, 0, 0));
        foreach (UIElement part in (UIElement[])[_aboutName, _aboutFacts, _aboutNote, OpenButton])
            _about.Children.Add(part);
        // The icon has its place from the start, so that it does not move when the words come.
        var card = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 440, Margin = new Thickness(24), Children = { _icon } };
        if (isLarge)
            card.Children.Add(_about);
        foreach (UIElement part in (UIElement[])[card, _picture, _scroller, _note, _pages])
            Children.Add(part);
        _patience.Tick += (_, _) => Clear();
        Clear();
    }

    /// <summary>How large what is shown is by itself: a picture, a page, a video. Nothing for all that fits everywhere.</summary>
    public event Action<Size?>? Sized;
    /// <summary>The button below what can't be shown.</summary>
    public event Action? OpenRequested;
    internal Wpf.Ui.Controls.Button OpenButton { get; }
    /// <summary>How much is free between the icon and the sentence at the bottom. Less than nothing: they lie over each other.</summary>
    internal double RoomAboveNote => _note.TranslatePoint(default, this).Y - _icon.TranslatePoint(new(0, _icon.ActualHeight), this).Y;
    internal string About => _about.Visibility == Visibility.Visible ? _aboutName.Text + "\n" + _aboutFacts.Text : "";
    internal bool Moves => _moving is not null;
    internal string Note => _about.Visibility == Visibility.Visible ? _aboutNote.Text : _note.Visibility == Visibility.Visible ? _note.Text : "";
    internal bool HasContent => !_isOld && (_picture.Source is not null || _scroller.Visibility == Visibility.Visible || _media is not null);
    internal bool IsOld => _isOld;
    internal string Text => _text.Text;
    internal int PageCount => _pdf?.Count ?? 0;

    private static TextBlock Line(double size, string brush)
    {
        var line = new TextBlock { FontSize = size, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        line.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return line;
    }

    private void Clear()
    {
        _patience.Stop();
        _isOld = false;
        _icon.Kind = _kind;
        _moving?.Stop();
        _moving = null;
        _picture.Source = null;
        _picture.Visibility = _scroller.Visibility = _note.Visibility = _pages.Visibility = Visibility.Collapsed;
        _about.Visibility = Visibility.Hidden;
        _icon.Visibility = Visibility.Visible;
        if (_media is { } media)
        {
            _media = null;
            Children.Remove(media);
            media.Close();
        }

        var pdf = _pdf;
        _pdf = null;
        if (pdf is not null)
            Task.Run(pdf.Dispose);
    }

    public async void Show(Item? item)
    {
        string? key = item is null ? null : $"{item.Path}|{item.Entry.Size}|{item.Entry.ModifiedTicksUtc}";
        if (key == _shown && key is not null)
            return;
        _shown = key;
        _item = item;
        _loading.Cancel();
        var loading = _loading = new CancellationTokenSource();
        _kind = item?.Kind ?? FileKind.Other;
        if (item is null || !HasContent && !_isOld && Note.Length == 0 || _media is not null)
        {
            // Nothing to keep, or something that would go on playing.
            Clear();
        }
        else
        {
            _isOld = true;
            _patience.Stop();
            _patience.Start();
        }

        if (item is null)
            return;
        AutomationProperties.SetName(this, item.ShownName);
        var ct = loading.Token;
        if (item.InZip is { } && item.IsFolder || item.InZip is not null && item.Size > Unpacked.MostInPassing)
        {
            Sized?.Invoke(null);
            Say(item.IsFolder ? Words.Size(item.Size) : Words.T("It is too large to be shown out of the ZIP file. Extract it first."));
            return;
        }

        if (item.OnPhone is not null && (item.IsFolder || item.Size > Unpacked.MostInPassing))
        {
            Sized?.Invoke(null);
            Say(item.IsFolder ? "" : Words.T("It is too large to be shown from the phone. Copy it first."));
            return;
        }

        if (item.IsFolder && !item.IsOnlineOnly)
        {
            Sized?.Invoke(null);
            await CountInside(item.ContentPath, ct);
            return;
        }

        if (item.Entry.Size == 0)
        {
            Sized?.Invoke(null);
            Say("This file is empty.");
            return;
        }

        if (item.IsOnlineOnly)
        {
            Sized?.Invoke(null);
            Say("This file is only online. Opening it downloads it.");
            return;
        }

        string path = item.ContentPath, extension = item.Extension;
        try
        {
            // While the arrows are held, none of the files on the way are read. The first one comes at once.
            bool isHeld = Environment.TickCount64 - _shownAt < 300;
            _shownAt = Environment.TickCount64;
            if (isHeld)
                await Task.Delay(60, ct);
            if (item.InZip is { } packed)
                path = await Task.Run(() => Unpacked.One(packed.Zip, packed.Inside, ct), ct);
            if (item.OnPhone is { } phone)
                path = await Task.Factory.StartNew(() => OnPhone.One(phone, ct), ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            if (Pictures.Contains(extension) && await Task.Run(() => PreviewPane.LoadPicture(path, _isLarge ? 3840 : 640), ct) is { } picture)
            {
                // Reading does not stop halfway, so another file can be shown by now.
                ct.ThrowIfCancellationRequested();
                Set(picture);
                if (_isLarge && extension.Equals("gif", StringComparison.OrdinalIgnoreCase) && await Task.Run(() => MovingPicture.Read(path, ct), ct) is { } pictures && !ct.IsCancellationRequested)
                    _moving = new MovingPicture(pictures, _picture);
                return;
            }

            if (extension.Equals("pdf", StringComparison.OrdinalIgnoreCase) && await Task.Run(() => PdfPages.Open(path), ct) is { } pdf)
            {
                if (ct.IsCancellationRequested)
                {
                    pdf.Dispose();
                    return;
                }

                if (pdf.Count > 0)
                {
                    int width = WidthOfPage;
                    var first = await Task.Run(() => pdf.Render(0, width, ct), CancellationToken.None);
                    if (ct.IsCancellationRequested)
                    {
                        pdf.Dispose();
                        return;
                    }

                    Arrive();
                    (_pdf, _at) = (pdf, 0);
                    ShowPlace();
                    if (ItemPictures.ToPicture(first) is { } page)
                        Set(page);
                    return;
                }

                pdf.Dispose();
            }

            ct.ThrowIfCancellationRequested();
            if (_isLarge && item.Kind is FileKind.Video or FileKind.Audio && MediaView.CanPlay)
            {
                Arrive();
                var media = _media = new MediaView(path, item.Kind == FileKind.Audio);
                bool isSound = item.Kind == FileKind.Audio;
                if (isSound)
                    Sized?.Invoke(null);
                else
                    _ = ShowUntil(media, path, ct);
                _media.Opened += size => { if (!ct.IsCancellationRequested && size.Width > 0) { double scale = VisualTreeHelper.GetDpi(this).DpiScaleX; Sized?.Invoke(new Size(size.Width / scale, size.Height / scale + MediaView.BarHeight * UiScale.Current)); } };
                _media.Failed += () => { if (!ct.IsCancellationRequested) { Clear(); _ = ShowThumbnail(path, ct, "This system can't play it here. Opening it uses another app."); } };
                _icon.Visibility = item.Kind == FileKind.Audio ? Visibility.Visible : Visibility.Collapsed;
                Children.Add(_media);
                return;
            }

            if (extension.Equals("zip", StringComparison.OrdinalIgnoreCase) && await Task.Run(() => NamesIn(path), ct) is { } names)
            {
                if (ct.IsCancellationRequested)
                    return;
                if (names.Length > 0)
                {
                    ShowText(names, false);
                }
                else
                {
                    Sized?.Invoke(null);
                    Say("There is nothing in this ZIP file.");
                }

                return;
            }

            if (item.Kind is not (FileKind.Picture or FileKind.Video or FileKind.Audio or FileKind.Archive or FileKind.App)
                && await Task.Run(() => FileText.Read(path, _isLarge ? MostLetters : 6000, ct), ct) is { } text && !string.IsNullOrWhiteSpace(text))
            {
                if (ct.IsCancellationRequested)
                    return;
                ShowText(text, item.Kind == FileKind.Code || extension.ToUpperInvariant() is "TXT" or "LOG" or "CSV" or "MD" or "INI" or "JSON" or "XML" or "YML");
                return;
            }

            await ShowThumbnail(path, ct, null);
        }
        catch (OperationCanceledException)
        {
            // Another file is chosen already.
        }
        catch (Shell.PhoneException ex)
        {
            if (!ct.IsCancellationRequested)
                Say(PhonePage.Why(ex.Why));
        }
        catch (IOException ex) when (item.InZip is not null)
        {
            if (!ct.IsCancellationRequested)
                Say(JobsPanel.Why(Files.ZipFolder.WhyNot(ex, item.InZip.Value.Zip)));
        }
        catch (Exception ex)
        {
            AppDiagnostics.LogWarning("preview.read", ex.GetType().Name);
            if (!ct.IsCancellationRequested)
                Say(ex is UnauthorizedAccessException ? "You are not allowed to read this file." : "This file can't be read right now.");
        }
    }

    /// <summary>What stood there before goes at the moment when the new one is ready.</summary>
    private void Arrive()
    {
        if (_isOld)
            Clear();
    }

    /// <summary>The still picture of a video, until the video itself moves.</summary>
    private async Task ShowUntil(MediaView media, string path, CancellationToken ct)
    {
        bool isOpen = false;
        media.Opened += _ =>
        {
            isOpen = true;
            if (_media == media)
                _picture.Visibility = Visibility.Collapsed;
        };
        var made = await Task.Run(() => FilePictures.Thumbnail(path, 1024, onlyCached: false, ct), CancellationToken.None);
        if (!ct.IsCancellationRequested && !isOpen && _media == media && ItemPictures.ToPicture(made) is { } still)
        {
            _picture.Source = still;
            _picture.Visibility = Visibility.Visible;
        }
    }

    private void ShowText(string text, bool inColumns)
    {
        Arrive();
        Sized?.Invoke(null);
        _text.Text = text;
        _text.FontFamily = inColumns ? new System.Windows.Media.FontFamily(OperatingSystem.IsWindows() ? "Cascadia Mono, Consolas" : OperatingSystem.IsMacOS() ? "Menlo" : "monospace") : (System.Windows.Media.FontFamily)FindResource("UiFontFamily");
        _scroller.ScrollToTop();
        _scroller.Visibility = Visibility.Visible;
        _icon.Visibility = Visibility.Collapsed;
    }

    /// <summary>What is directly in a folder, and what it takes.</summary>
    private async Task CountInside(string path, CancellationToken ct)
    {
        long files = 0, folders = 0, bytes = 0;
        try
        {
            await Task.Run(() => Files.Folder.Read(path, part =>
            {
                foreach (var entry in part)
                {
                    bool isFolder = (entry.Flags & Files.EntryFlags.Folder) != 0;
                    (files, folders, bytes) = isFolder ? (files, folders + 1, bytes) : (files + 1, folders, bytes + entry.Size);
                }
            }, ct), ct);
        }
        catch (Exception ex) when (ex is OperationCanceledException or Files.FolderException)
        {
            return;
        }

        if (ct.IsCancellationRequested)
            return;
        string[] parts = [folders > 0 ? Words.Count(folders, "1 folder", "{0} folders") : "", files > 0 ? Words.Count(files, "1 file", "{0} files") + ", " + Words.Size(bytes) : ""];
        Say(files + folders == 0 ? Words.T("This folder is empty.") : string.Join("\n", parts.Where(part => part.Length > 0)));
    }

    /// <summary>The names in an archive. Nothing is unpacked.</summary>
    private static string? NamesIn(string path)
    {
        const int most = 1000;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var archive = new System.IO.Compression.ZipArchive(stream);
            var names = archive.Entries.Where(entry => entry.Name.Length > 0).Take(most).Select(entry => $"{entry.FullName}   {Words.Size(entry.Length)}").ToList();
            int left = archive.Entries.Count(entry => entry.Name.Length > 0) - names.Count;
            if (left > 0)
                names.Add(Words.Count(left, "and 1 more", "and {0} more"));
            return string.Join("\n", names);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>What the system itself makes of files that we can't read: other kinds of pictures, documents, videos.</summary>
    private async Task ShowThumbnail(string path, CancellationToken ct, string? note)
    {
        var made = await Task.Run(() => FilePictures.Thumbnail(path, _isLarge ? 1024 : 512, onlyCached: false, ct), CancellationToken.None);
        if (ct.IsCancellationRequested)
            return;
        if (ItemPictures.ToPicture(made) is { } picture)
            Set(picture);
        // Windows has nothing that draws these. What is written in them is better than nothing.
        else if (_item is { Kind: FileKind.Picture } item && item.Extension.Equals("svg", StringComparison.OrdinalIgnoreCase)
            && await Task.Run(() => FileText.Read(path, _isLarge ? MostLetters : 6000, ct), CancellationToken.None) is { } text && !string.IsNullOrWhiteSpace(text))
        {
            if (!ct.IsCancellationRequested)
                ShowText(text, inColumns: true);
        }
        else
            ShowNoPicture();
        if (note is not null)
            Say(note);
    }

    private void Set(ImageSource picture)
    {
        Arrive();
        _picture.Source = picture;
        _picture.Visibility = Visibility.Visible;
        _icon.Visibility = Visibility.Collapsed;
        // One pixel of the picture on one of the screen, whatever a file says about how it should be printed.
        if (picture is not System.Windows.Media.Imaging.BitmapSource pixels)
            return;
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        (_picture.MaxWidth, _picture.MaxHeight) = (pixels.PixelWidth / scale / UiScale.Current, pixels.PixelHeight / scale / UiScale.Current);
        Sized?.Invoke(new Size(pixels.PixelWidth / scale, pixels.PixelHeight / scale));
    }

    private void ShowNoPicture()
    {
        Sized?.Invoke(null);
        Say(_item is not { } item ? "" : !_isLarge && item.Kind is FileKind.Video or FileKind.Audio && MediaView.CanPlay ? "Press the space bar to play it." : WhyNothing(item.Kind, item.Extension, _isLarge));
    }

    /// <summary>One sentence for a file of which only the icon can be shown.</summary>
    /// <param name="hasRoom">For what can be the reason as well.</param>
    internal static string WhyNothing(FileKind kind, string extension, bool hasRoom) => kind == FileKind.Picture || extension.TrimStart('.').ToUpperInvariant() is "PDF" or "ZIP"
        ? hasRoom ? "This file can't be shown. It may be damaged, or another app is using it." : "This file can't be shown."
        : "There is no preview for this kind of file.";

    private int WidthOfPage => (int)Math.Clamp((ActualWidth > 0 ? ActualWidth : 400) * VisualTreeHelper.GetDpi(this).DpiScaleX * UiScale.Current, 200, 2400);

    private void ShowPlace()
    {
        _page.Text = Words.T("{0} of {1}", _at + 1, PageCount);
        _pages.Visibility = PageCount > 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task Turn(int by)
    {
        if (_pdf is not { } pdf)
            return;
        var ct = _loading.Token;
        int at = _at = Math.Clamp(_at + by, 0, pdf.Count - 1);
        ShowPlace();
        int width = WidthOfPage;
        var page = await Task.Run(() => pdf.Render(at, width, ct), CancellationToken.None);
        if (!ct.IsCancellationRequested && at == _at && ItemPictures.ToPicture(page) is { } picture)
            Set(picture);
    }

    /// <summary>Page up and down, and the arrows in a text. False when there is nothing to turn.</summary>
    public bool Scroll(int by)
    {
        if (_pdf is { Count: > 1 })
        {
            _ = Turn(by);
            return true;
        }

        if (_scroller.Visibility != Visibility.Visible)
            return false;
        _scroller.ScrollToVerticalOffset(_scroller.VerticalOffset + by * _scroller.ViewportHeight * 0.9);
        return true;
    }

    private void Say(string text)
    {
        Arrive();
        if (!_isLarge || _picture.Visibility == Visibility.Visible)
        {
            _note.Text = Words.T(text);
            _note.Visibility = Visibility.Visible;
            return;
        }

        if (_item is not { } item)
            return;
        _aboutName.Text = item.ShownName;
        _aboutFacts.Text = string.Join("\n", new[] { Words.KindOf(item) + (item.Size < 0 || item.IsFolder ? "" : ", " + Words.Size(item.Size)), item.Entry.ModifiedTicksUtc > 0 ? Words.T("Changed {0}", Words.FullDate(item.Modified)) : "" }.Where(part => part.Length > 0));
        _aboutNote.Text = Words.T(text);
        _aboutNote.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _about.Visibility = Visibility.Visible;
    }

    public void PlayOrPause() => _media?.PlayOrPause();
    public void Jump(int seconds) => _media?.Jump(seconds);
    public void Mute() => _media?.Mute();
    internal TimeSpan MediaLength => _media?.Length ?? TimeSpan.Zero;
    internal TimeSpan MediaPosition => _media?.Position ?? TimeSpan.Zero;
    public bool IsMedia => _media is not null;

    public void Close()
    {
        _loading.Cancel();
        _shown = null;
        Clear();
    }
}
