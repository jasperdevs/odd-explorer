using Avalonia.Controls;
using OddSnap.Models;
using OddSnap.Services;
using SkiaSharp;
using AvaloniaTray = Avalonia.Controls.TrayIcon;
using Desktop = OddSnap.Toolkit.Desktop;

namespace OddExplorer.UI;

/// <summary>In the menu bar on macOS, and in the panel on Linux, with the menu of the system.</summary>
public sealed partial class TrayIcon
{
    private readonly AvaloniaTray _icon = new();
    private readonly NativeMenu _menu = new();

    public TrayIcon(AppSettings settings)
    {
        _settings = settings;
        MacOSProperties.SetIsTemplateIcon(_icon, true);
        _icon.Clicked += (_, _) => Search?.Invoke();
        _icon.Menu = _menu;
        _menu.NeedsUpdate += (_, _) => BuildMenu().PutInto(_menu);
        Refresh();
        _icon.IsVisible = true;
        AvaloniaTray.SetIcons(Avalonia.Application.Current!, [_icon]);
        Desktop.Current.LookChanged += LookChanged;
    }

    public void Notify(string title, string text)
    {
        if (!_disposed)
            Desktop.Current.Notify(title, text);
    }

    private void Refresh()
    {
        _icon.ToolTipText = Tip;
        _icon.Icon = DrawIcon();
        BuildMenu().PutInto(_menu);
    }

    private void LookChanged() => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
    {
        if (_disposed)
            return;
        Theme.OnSystemThemeChanged();
        Refresh();
    });

    private static WindowIcon DrawIcon()
    {
        // The menu bar of macOS colors it by itself. The panel of GNOME is always dark.
        bool dark = !OperatingSystem.IsMacOS() && (Desktop.Current.IsDark || (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "").Contains("GNOME", StringComparison.OrdinalIgnoreCase));
        const int size = 64;
        using var stream = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/oddexplorer_on_dark.png", UriKind.Absolute)).Stream;
        using var logo = SKImage.FromEncodedData(stream);
        using var surface = SKSurface.Create(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var tint = new SKPaint { IsAntialias = true, ColorFilter = SKColorFilter.CreateBlendMode(dark ? SKColors.White : SKColors.Black, SKBlendMode.SrcIn) };
        surface.Canvas.DrawImage(logo, new SKRect(0, 0, size, size), new SKSamplingOptions(SKCubicResampler.Mitchell), tint);
        using var picture = surface.Snapshot();
        using var data = picture.Encode(SKEncodedImageFormat.Png, 100);
        return new WindowIcon(new MemoryStream(data.ToArray()));
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Desktop.Current.LookChanged -= LookChanged;
        _icon.IsVisible = false;
        AvaloniaTray.GetIcons(Avalonia.Application.Current!)?.Remove(_icon);
        _icon.Dispose();
    }
}
