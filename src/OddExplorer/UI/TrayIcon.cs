using OddSnap.Helpers;
using OddSnap.Models;
using OddSnap.Services;

namespace OddExplorer.UI;

/// <summary>The icon next to the clock: what it does. How it gets there is up to the system.</summary>
public sealed partial class TrayIcon : IDisposable
{
    private AppSettings _settings;
    private bool _disposed, _keysWork;

    public event Action? Open, Search, Settings, LargeFiles, Duplicates, Quit;

    /// <param name="keysWork">Only then the shortcut stands beside what it does.</param>
    public void Update(AppSettings settings, bool keysWork)
    {
        if (_disposed)
            return;
        (_settings, _keysWork) = (settings, keysWork);
        Refresh();
    }

    // Built fresh each time, so the shortcut and the language are always current.
    private TrayMenu BuildMenu()
    {
        Theme.Refresh();
        var menu = new TrayMenu();
        var color = Theme.IsDark ? System.Drawing.Color.FromArgb(235, 255, 255, 255) : System.Drawing.Color.FromArgb(230, 0, 0, 0);
        System.Windows.Media.ImageSource? Icon(string id) => FluentIcons.GetImage(id, color);

        string? keys = !_keysWork ? null : HotkeyFormatter.Format(_settings.HotkeyModifiers, _settings.HotkeyKey);
        menu.Add(T("Open OddExplorer"), null, Icon("folder"), () => Open?.Invoke());
        menu.Add(T("Search files"), keys, Icon("search"), () => Search?.Invoke());
        menu.AddSeparator();
        menu.Add(T("Large files"), null, Icon("filter"), () => LargeFiles?.Invoke());
        menu.Add(T("Duplicates"), null, Icon("copy"), () => Duplicates?.Invoke());
        menu.AddSeparator();
        menu.Add(T("Settings"), null, Icon("gear"), () => Settings?.Invoke());
        menu.AddSeparator();
        menu.Add(T("Quit"), null, Icon("close"), () => Quit?.Invoke());
        return menu;
    }

    private static string Tip => T("OddExplorer - Click to search, right-click for menu");
    private static string T(string text) => LocalizationService.Translate(text);
}
