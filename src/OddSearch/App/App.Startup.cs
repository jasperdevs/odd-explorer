using System.Windows;
using System.Windows.Threading;
using OddSearch.Services;
using OddSearch.UI;
using OddSnap.Helpers;
using OddSnap.Services;
using OddSnap.UI;

namespace OddSearch;

public partial class App
{
    private SettingsService _settings = null!;
    private HotkeyService? _hotkey;
    private TrayIcon? _tray;
    private bool _isClosing;

    private void Begin(string[] arguments)
    {
        var (request, query) = SingleInstance.FromArguments(arguments);
        if (!SingleInstance.TryBecomeFirst())
        {
            SingleInstance.Tell(request, query, TimeSpan.FromSeconds(3));
            Shutdown();
            return;
        }

        if (request == AppRequest.Quit)
        {
            SingleInstance.Stop();
            Shutdown();
            return;
        }

        WriteDownFailures();
        _settings = new SettingsService();
        _settings.Load();
        AppDiagnostics.Enabled = _settings.Settings.WriteDiagnosticLogs;
        LocalizationService.ApplyCurrentCulture(_settings.Settings.InterfaceLanguage);
        UiChrome.UseQuickToolTips();
        UiScale.Set(_settings.Settings.UiScale);
        Theme.Refresh();
        ApplyFluentControlTheme();
        Theme.Changed += ApplyFluentControlTheme;
        SingleInstance.Listen((what, words) => Dispatcher.BeginInvoke(() => Do(what, words)));

        try
        {
            Installation.AddToMenu();
            Installation.SetStartsWithSystem(_settings.Settings.StartWithSystem);
        }
        catch (Exception ex)
        {
            AppDiagnostics.LogError("startup.system", ex);
        }

        _tray = new TrayIcon(_settings.Settings);
        _tray.Search += () => Do(AppRequest.Search);
        _tray.Settings += () => Do(AppRequest.Settings);
        _tray.Quit += () => Do(AppRequest.Quit);

        _hotkey = new HotkeyService();
        _hotkey.Pressed += () => Do(AppRequest.Search);
        if (!Installation.IsDevelopmentCopy)
            _hotkey.Register(_settings.Settings.HotkeyModifiers, _settings.Settings.HotkeyKey);

        // Started by the system it waits quietly for its shortcut.
        if (!arguments.Contains("--background"))
            Do(request, query);
    }

    private void Do(AppRequest request, string? query = null)
    {
        if (_isClosing)
            return;
        switch (request)
        {
            case AppRequest.Quit:
                Quit();
                break;
            default:
                new Window { Title = "OddSearch", Width = 720, Height = 480 }.Show();
                break;
        }
    }

    private void Quit()
    {
        if (_isClosing)
            return;
        _isClosing = true;
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _isClosing = true;
        _hotkey?.Dispose();
        _tray?.Dispose();
        SingleInstance.Stop();
        _settings?.Dispose();
        base.OnExit(e);
    }

    private void WriteDownFailures()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
                AppDiagnostics.LogError("app.unhandled", ex);
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            AppDiagnostics.LogError("task.unobserved", args.Exception);
            args.SetObserved();
        };
        DispatcherUnhandledException += (_, args) =>
        {
            AppDiagnostics.LogError("dispatcher.unhandled", args.Exception);
            args.Handled = true; // the search stays there: one thing that failed does not close it
        };
    }
}
