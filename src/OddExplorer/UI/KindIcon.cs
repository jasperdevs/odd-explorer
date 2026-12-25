using System.Windows;
using System.Windows.Media;
using OddExplorer.Engine;
using Size = System.Windows.Size;

namespace OddExplorer.UI;

/// <summary>What a file is, as one of the app's own icons: the same on every system.</summary>
internal sealed class KindIcon : FrameworkElement
{
    // Fluent icons of 20 by 20 in OddSnap's font, and two that it does not have, drawn like them.
    private const string Box = "M2.5 4A.5.5 0 0 0 2 4.5v2c0 .28.22.5.5.5H3v7.5A2.5 2.5 0 0 0 5.5 17h9a2.5 2.5 0 0 0 2.5-2.5V7h.5a.5.5 0 0 0 .5-.5v-2a.5.5 0 0 0-.5-.5h-15ZM3 5h14v1H3V5Zm1 2h12v7.5c0 .83-.67 1.5-1.5 1.5h-9A1.5 1.5 0 0 1 4 14.5V7Zm3.5 2.5c0-.28.22-.5.5-.5h4a.5.5 0 0 1 0 1H8a.5.5 0 0 1-.5-.5Z";
    private const string Note = "M16 2.5v11a2.5 2.5 0 1 1-1-2V6.18L8 8.1v7.4a2.5 2.5 0 1 1-1-2v-9c0-.23.15-.42.37-.48l8-2.2A.5.5 0 0 1 16 2.5ZM15 3.16 8 5.08v1.98l7-1.92V3.16ZM13.5 12a1.5 1.5 0 1 0 0 3 1.5 1.5 0 0 0 0-3Zm-8 2a1.5 1.5 0 1 0 0 3 1.5 1.5 0 0 0 0-3Z";
    private static readonly Lazy<Geometry> BoxShape = new(() => Geometry.Parse(Box)), NoteShape = new(() => Geometry.Parse(Note));

    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(nameof(Kind), typeof(FileKind), typeof(KindIcon), new FrameworkPropertyMetadata(FileKind.Other, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ForegroundProperty = System.Windows.Documents.TextElement.ForegroundProperty.AddOwner(typeof(KindIcon), new FrameworkPropertyMetadata(System.Windows.Media.Brushes.Black, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.Inherits));

    /// <summary>Another one of the icons in its place, for what is not a file: a drive.</summary>
    public string? Symbol
    {
        get => _symbol;
        set
        {
            if (_symbol == value)
                return;
            _symbol = value;
            InvalidateVisual();
        }
    }

    public FileKind Kind { get => (FileKind)GetValue(KindProperty)!; set => SetValue(KindProperty, value); }
    public System.Windows.Media.Brush? Foreground { get => (System.Windows.Media.Brush?)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    private string? _symbol;

    public static string Glyph(FileKind kind) => kind switch
    {
        FileKind.Folder => "\uE8B7",
        FileKind.Picture => "\uE91B",
        FileKind.Video => "\uE714",
        FileKind.Code => "\uE943",
        FileKind.App => "\uE737",
        _ => "\uE8A5",
    };

    protected override Size MeasureOverride(Size availableSize) => new(Width is > 0 ? Width : 20, Height is > 0 ? Height : 20);

    protected override void OnRender(DrawingContext drawingContext)
    {
        double size = Math.Min(RenderSize.Width, RenderSize.Height);
        if (size <= 0)
            return;
        if (Symbol is null && Kind is (FileKind.Archive or FileKind.Audio))
        {
            drawingContext.PushTransform(new ScaleTransform(size / 20, size / 20));
            drawingContext.DrawGeometry(Foreground, null, Kind == FileKind.Audio ? NoteShape.Value : BoxShape.Value);
            drawingContext.Pop();
            return;
        }

        var text = new FormattedText(Symbol ?? Glyph(Kind), System.Globalization.CultureInfo.InvariantCulture, System.Windows.FlowDirection.LeftToRight,
            new Typeface(new System.Windows.Media.FontFamily(Icons.Font), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), size * 0.9, Foreground, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        drawingContext.DrawText(text, new System.Windows.Point((RenderSize.Width - text.Width) / 2, (RenderSize.Height - text.Height) / 2));
    }
}

internal static class Icons
{
    public const string Font = "Segoe Fluent Icons, Segoe MDL2 Assets";
    public const string Search = "\uE721", Settings = "\uE713", Down = "\uE70D", Open = "\uE8A7", Folder = "\uE838", Copy = "\uE8C8", More = "\uE712", Rename = "\uE8AC", Delete = "\uE74D", Warning = "\uE7BA", Close = "\uE711", Add = "\uE710", Sort = "\uE8CB", Check = "\uE73E", Cloud = "\uE896";

    public static System.Windows.Controls.TextBlock Of(string glyph, double size) => new()
    {
        Text = glyph,
        FontFamily = new System.Windows.Media.FontFamily(Font),
        FontSize = size,
        HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };
}
