using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using OddExplorer.Engine;
using OddExplorer.Services;
using OddExplorer.Shell;
using OddExplorer.UI;
using OddSnap.UI;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Image = System.Windows.Controls.Image;

namespace OddExplorer.Explorer;

/// <summary>
/// What is in a file: the picture, the pages, the words, or the video itself. Everything is read beside the window, and what
/// can't be read shows its icon. For the pane on the side and for the quick preview.
/// </summary>
internal sealed class FileView : Grid
{
    private const int MostLetters = 200_000;
    private static readonly HashSet<string> Pictures = new(["png", "jpg", "jpeg", "gif", "bmp", "tif", "tiff", "ico", "webp"], StringComparer.OrdinalIgnoreCase);
    private readonly Image _picture = new() { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
    private readonly TextBlock _text = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16) };
    private readonly ScrollViewer _scroller;
    private readonly KindIcon _icon = new() { Width = 72, Height = 72, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _note = new() { FontSize = Sizes.Text, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(24) };
    private readonly StackPanel _pages = new() { Orientation = System.Windows.Controls.Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 8) };
    private readonly TextBlock _page = new() { FontSize = Sizes.SmallText, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
    private readonly bool _isLarge;
    private CancellationTokenSource _loading = new();
    private MediaView? _media;
    private PdfPages? _pdf;
    private int _at;
    private string? _shown;

    /// <param name="isLarge">In a window of its own: sharper pictures, larger letters, and videos that play.</param>
    public FileView(bool isLarge)
    {
        _isLarge = isLarge;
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
        foreach (UIElement part in (UIElement[])[_icon, _picture, _scroller, _note, _pages])
            Children.Add(part);
        Clear();
    }

    internal bool HasContent => _picture.Source is not null || _scroller.Visibility == Visibility.Visible || _media is not null;
    internal string Text => _text.Text;
    internal int PageCount => _pdf?.Count ?? 0;

    private void Clear()
    {
        _picture.Source = null;
        _picture.Visibility = _scroller.Visibility = _note.Visibility = _pages.Visibility = Visibility.Collapsed;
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
        _loading.Cancel();
        var loading = _loading = new CancellationTokenSource();
        Clear();
        if (item is null)
            return;
        _icon.Kind = item.Kind;
        AutomationProperties.SetName(this, item.ShownName);
        if (item.IsFolder || item.Entry.Size == 0)
        {
            if (!item.IsFolder)
                Say("This file is empty.");
            return;
        }

        if (item.IsOnlineOnly)
        {
            Say("This file is only online. Opening it downloads it.");
            return;
        }

        var ct = loading.Token;
        string path = item.Path, extension = item.Extension;
        try
        {
            await Task.Delay(60, ct); // while the arrows are held, none of the files on the way are read
            if (Pictures.Contains(extension) && await Task.Run(() => PreviewPane.LoadPicture(path, _isLarge ? 2048 : 640), ct) is { } picture)
            {
                Set(picture);
                return;
            }

            if (extension.Equals("pdf", StringComparison.OrdinalIgnoreCase) && await Task.Run(() => PdfPages.Open(path), ct) is { } pdf)
            {
                if (ct.IsCancellationRequested)
                {
                    pdf.Dispose();
                    return;
                }

                (_pdf, _at) = (pdf, 0);
                if (pdf.Count > 0)
                {
                    await Turn(0);
                    return;
                }
            }

            if (_isLarge && item.Kind is FileKind.Video or FileKind.Audio && MediaView.CanPlay)
            {
                _media = new MediaView(path, item.Kind == FileKind.Audio);
                _media.Failed += () => { if (!ct.IsCancellationRequested) { Clear(); _ = ShowThumbnail(path, ct, "This system can't play it here. Opening it uses another app."); } };
                _icon.Visibility = item.Kind == FileKind.Audio ? Visibility.Visible : Visibility.Collapsed;
                Children.Add(_media);
                return;
            }

            if (item.Kind is not (FileKind.Picture or FileKind.Video or FileKind.Audio or FileKind.Archive or FileKind.App)
                && await Task.Run(() => FileText.Read(path, _isLarge ? MostLetters : 6000, ct), ct) is { } text && !string.IsNullOrWhiteSpace(text))
            {
                if (ct.IsCancellationRequested)
                    return;
                _text.Text = text;
                // Code and data stand in columns.
                _text.FontFamily = item.Kind == FileKind.Code || extension.ToUpperInvariant() is "TXT" or "LOG" or "CSV" or "MD" or "INI" or "JSON" or "XML" or "YML" ? new System.Windows.Media.FontFamily(OperatingSystem.IsWindows() ? "Cascadia Mono, Consolas" : OperatingSystem.IsMacOS() ? "Menlo" : "monospace") : (System.Windows.Media.FontFamily)FindResource("UiFontFamily");
                _scroller.ScrollToTop();
                _scroller.Visibility = Visibility.Visible;
                _icon.Visibility = Visibility.Collapsed;
                return;
            }

            await ShowThumbnail(path, ct, null);
        }
        catch (OperationCanceledException)
        {
            // Another file is chosen already.
        }
        catch (Exception ex)
        {
            AppDiagnostics.LogWarning("preview.read", ex.GetType().Name);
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
        if (note is not null)
            Say(note);
    }

    private void Set(ImageSource picture)
    {
        _picture.Source = picture;
        _picture.Visibility = Visibility.Visible;
        _icon.Visibility = Visibility.Collapsed;
    }

    private async Task Turn(int by)
    {
        if (_pdf is not { } pdf)
            return;
        var ct = _loading.Token;
        int at = _at = Math.Clamp(_at + by, 0, pdf.Count - 1);
        _page.Text = Words.T("{0} of {1}", at + 1, pdf.Count);
        _pages.Visibility = pdf.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX * UiScale.Current;
        int width = (int)Math.Clamp((ActualWidth > 0 ? ActualWidth : 400) * scale, 200, 2400);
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
        _note.Text = Words.T(text);
        _note.Visibility = Visibility.Visible;
    }

    public void PlayOrPause() => _media?.PlayOrPause();
    public bool IsMedia => _media is not null;

    public void Close()
    {
        _loading.Cancel();
        _shown = null;
        Clear();
    }
}
