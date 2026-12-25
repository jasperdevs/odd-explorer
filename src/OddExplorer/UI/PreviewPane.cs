using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OddExplorer.Engine;
using OddExplorer.Explorer;
using OddExplorer.Services;
using OddSnap.UI;
using Button = Wpf.Ui.Controls.Button;
using ControlAppearance = Wpf.Ui.Controls.ControlAppearance;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Image = System.Windows.Controls.Image;

namespace OddExplorer.UI;

/// <summary>What is in the chosen file, and what can be done with it.</summary>
internal sealed class PreviewPane : Border
{
    public const double PaneWidth = 296;
    private const long LargestPicture = 64L * 1024 * 1024, MostPixels = 120_000_000;
    private const int PictureEdge = 640;
    private const int MostLetters = 6000;
    private static readonly HashSet<string> Pictures = new([".png", ".jpg", ".jpeg", ".gif", ".bmp", ".tif", ".tiff", ".ico", ".webp"], StringComparer.OrdinalIgnoreCase);

    private readonly Image _picture = new() { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Margin = new Thickness(8) };
    private readonly TextBlock _text = new() { FontSize = Sizes.SmallText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12) };
    private readonly ScrollViewer _textArea;
    private readonly KindIcon _icon = new() { Width = 64, Height = 64, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _note = new() { FontSize = Sizes.SmallText, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(16) };
    private readonly TextBlock _name = new() { FontSize = Sizes.Text, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, MaxHeight = 60, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _facts = new() { FontSize = Sizes.SmallText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private readonly StackPanel _about = new();
    private readonly Grid _content = new();
    private CancellationTokenSource? _loading;
    private string? _shown;

    public Button MoreButton { get; }

    public PreviewPane(Action open, Action reveal, Action more)
    {
        Width = PaneWidth;
        BorderThickness = new Thickness(1, 0, 0, 0);
        SetResourceReference(BorderBrushProperty, "DividerStrokeColorDefaultBrush");
        LocalizationService.SetSkipContentLocalization(_name, true);
        LocalizationService.SetSkipContentLocalization(_text, true);
        LocalizationService.SetIsLeftToRight(_name, true);
        _icon.SetResourceReference(KindIcon.ForegroundProperty, "TextFillColorTertiaryBrush");
        _name.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        foreach (var text in (TextBlock[])[_facts, _note, _text])
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");

        _textArea = new ScrollViewer { Content = _text, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        var frame = new Border { CornerRadius = new CornerRadius(4), ClipToBounds = true, Child = new Grid { Children = { _icon, _picture, _textArea, _note } } };
        frame.SetResourceReference(BackgroundProperty, "SubtleFillColorTertiaryBrush");

        var openButton = WindowParts.Answer("Open", open, does: true);
        openButton.HorizontalAlignment = HorizontalAlignment.Stretch;
        openButton.MinWidth = 0;
        var folder = SearchWindow.IconButton(Icons.Folder, "Show in folder", reveal);
        MoreButton = SearchWindow.IconButton(Icons.More, "More", more);
        folder.Margin = MoreButton.Margin = new Thickness(4, 0, 0, 0);
        var buttons = new Grid { Margin = new Thickness(0, 16, 0, 0) };
        buttons.ColumnDefinitions.Add(new ColumnDefinition());
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(folder, 1);
        Grid.SetColumn(MoreButton, 2);
        buttons.Children.Add(openButton);
        buttons.Children.Add(folder);
        buttons.Children.Add(MoreButton);
        _about.Margin = new Thickness(0, 12, 0, 0);
        _about.Children.Add(_name);
        _about.Children.Add(_facts);
        _about.Children.Add(buttons);

        _content.Margin = new Thickness(Sizes.PanelEdge, 4, Sizes.PanelEdge, Sizes.PanelEdge);
        _content.RowDefinitions.Add(new RowDefinition());
        _content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_about, 1);
        _content.Children.Add(frame);
        _content.Children.Add(_about);
        Child = _content;
        Show(null);
    }

    /// <summary>Loaded beside everything else: a large picture never holds up typing.</summary>
    public async void Show(SearchRow? row, string? excerpt = null)
    {
        string? key = row is null ? null : $"{row.Path}|{row.Size}|{row.ModifiedUtc.Ticks}|{excerpt}";
        if (key == _shown && key is not null)
            return;
        _shown = key;
        _loading?.Cancel();
        _content.Visibility = row is null ? Visibility.Hidden : Visibility.Visible;
        if (row is null)
            return;

        _name.Text = row.Name;
        _name.ToolTip = row.Path;
        _facts.Text = string.Join("\n", new[] { Words.KindOf(row) + (row.IsFolder ? "" : ", " + Words.Size(row.Size)), Words.T("Changed {0}", Words.FullDate(row.ModifiedUtc)) });
        _icon.Kind = row.Kind;
        _icon.Visibility = Visibility.Visible;
        _picture.Visibility = _textArea.Visibility = _note.Visibility = Visibility.Collapsed;
        _picture.Source = null;
        AutomationProperties.SetName(this, row.Name);
        if (row.IsFolder)
            return;
        if (row.IsCloudPlaceholder)
        {
            Say("This file is only online. Opening it downloads it.");
            return;
        }

        var loading = _loading = new CancellationTokenSource();
        try
        {
            await Task.Delay(60, loading.Token); // while the arrows are held, none of the files on the way are read
            if (Pictures.Contains(Path.GetExtension(row.Name)))
            {
                var picture = row.Size > LargestPicture ? null : await Task.Run(() => LoadPicture(row.Path), loading.Token);
                if (loading.IsCancellationRequested)
                    return;
                if (picture is null)
                {
                    Say(row.Size > LargestPicture ? "This picture is too large to be shown here." : FileView.WhyNothing(row.Kind, Path.GetExtension(row.Name), hasRoom: false));
                    return;
                }

                _picture.Source = picture;
                _picture.Visibility = Visibility.Visible;
                _icon.Visibility = Visibility.Collapsed;
                return;
            }

            string? text = await Task.Run(() => FileText.Read(row.Path, MostLetters, loading.Token), loading.Token);
            if (loading.IsCancellationRequested)
                return;
            if (string.IsNullOrWhiteSpace(text))
            {
                Say(row.Size == 0 ? "This file is empty." : FileView.WhyNothing(row.Kind, Path.GetExtension(row.Name), hasRoom: false));
                return;
            }

            _text.Text = excerpt is null ? text : $"… {excerpt} …\n\n{text}";
            _textArea.ScrollToTop();
            _textArea.Visibility = Visibility.Visible;
            _icon.Visibility = Visibility.Collapsed;
        }
        catch (OperationCanceledException)
        {
            // Another file is chosen already.
        }
        catch (Exception ex)
        {
            // Gone, locked, damaged or not allowed: its icon and what is known about it stay.
            AppDiagnostics.LogWarning("preview.read", ex.GetType().Name);
            if (!loading.IsCancellationRequested)
                Say("This file can't be read right now.");
        }
    }

    private void Say(string text)
    {
        _note.Text = Words.T(text);
        _note.Visibility = Visibility.Visible;
    }

    internal static BitmapSource? LoadPicture(string path, int edge = PictureEdge)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return LoadPicture(stream, edge);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    internal static BitmapSource? LoadPicture(Stream stream, int edge)
    {
        try
        {
            var (width, height) = PictureSize.Read(stream);
            if (width < 1 || height < 1 || (long)width * height > MostPixels)
                return null;
            stream.Position = 0;
            int turn = Upright.Read(stream);
            stream.Position = 0;
            var picture = new BitmapImage();
            picture.BeginInit();
            picture.CacheOption = BitmapCacheOption.OnLoad;
            picture.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            // Only the longer side is given, so a strip that is very high does not become much higher.
            if (width >= height)
                picture.DecodePixelWidth = Math.Min(width, edge);
            else
                picture.DecodePixelHeight = Math.Min(height, edge);
            picture.StreamSource = stream;
            picture.EndInit();
            picture.Freeze();
            return Upright.Turn(picture, turn);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null; // broken, locked, or a kind that this system can't read: then its icon stays
        }
    }
}
