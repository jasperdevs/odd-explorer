using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;
using OddSnap.Models;
using OddSnap.Services;

namespace OddExplorer.UI;

public sealed partial class TrayIcon
{
    private readonly NotifyIcon _icon;
    private Icon? _picture;
    private readonly UserPreferenceChangedEventHandler _themeChanged;

    public TrayIcon(AppSettings settings)
    {
        _settings = settings;
        _picture = DrawIcon();
        _icon = new NotifyIcon { Text = Tip, Icon = _picture, Visible = true };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                Search?.Invoke();
            else if (e.Button == MouseButtons.Right && !_disposed)
                BuildMenu().ShowAtCursor();
        };
        _themeChanged = (_, e) =>
        {
            if (e.Category is UserPreferenceCategory.Color or UserPreferenceCategory.General or UserPreferenceCategory.VisualStyle or UserPreferenceCategory.Accessibility)
                System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    Theme.OnSystemThemeChanged();
                    Refresh();
                });
        };
        SystemEvents.UserPreferenceChanged += _themeChanged;
    }

    public void Notify(string title, string text)
    {
        if (!_disposed)
            _icon.ShowBalloonTip(5000, title, text, ToolTipIcon.None);
    }

    private void Refresh()
    {
        if (_disposed)
            return;
        _icon.Text = Tip;
        var old = _picture;
        _icon.Icon = _picture = DrawIcon();
        old?.Dispose();
    }

    /// <summary>The logo without its tile, in the color that Windows' own icons have on this taskbar.</summary>
    private static Icon DrawIcon()
    {
        bool dark = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0) is not 1;
        using var stream = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/" + (dark ? "oddexplorer_on_dark.png" : "oddexplorer_on_light.png"))).Stream;
        using var logo = new Bitmap(stream);
        using var small = new Bitmap(64, 64, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(small))
        {
            graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            graphics.DrawImage(logo, 0, 0, 64, 64);
        }

        IntPtr handle = small.GetHicon();
        try
        {
            using var borrowed = Icon.FromHandle(handle);
            return (Icon)borrowed.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        SystemEvents.UserPreferenceChanged -= _themeChanged;
        _icon.Visible = false;
        _icon.Dispose();
        _picture?.Dispose();
    }
}
