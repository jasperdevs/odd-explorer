using System.Windows;
using System.Windows.Threading;
using OddExplorer.Services;
using OddExplorer.UI;
using OddSnap.Helpers;
using OddSnap.Services;
using OddSnap.UI;

namespace OddExplorer;

public partial class App
{
    private SettingsService _settings = null!;
    private HotkeyService? _hotkey;
    private TrayIcon? _tray;
    private Finder _finder = null!;
    private SearchWindow? _search;
    private SettingsWindow? _settingsWindow;
    private SpaceWindow? _space;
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
        Motion.Disabled = _settings.Settings.DisableAnimations;
        Theme.Refresh();
        ApplyFluentControlTheme();
        Theme.Changed += ApplyFluentControlTheme;
        SingleInstance.Listen((what, words) => Dispatcher.BeginInvoke(() => Do(what, words)));

        _finder = new Finder(_settings.Settings);
        _finder.Start();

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
        _tray.LargeFiles += () => OpenSpace(SpacePage.Files);
        _tray.Duplicates += () => OpenSpace(SpacePage.Duplicates);
        _tray.Quit += () => Do(AppRequest.Quit);

        _hotkey = new HotkeyService();
        _hotkey.Pressed += () => OpenSearch(null, toggles: true);
        UseHotkey();

        // Started by the system it waits quietly for its shortcut.
        bool quiet = arguments.Contains("--background");
        if (!_settings.Settings.HasSetUp && !quiet && request == AppRequest.Search && query is null)
            OpenSetup();
        else if (!quiet)
            Do(request, query);
        if (_hotkeyIsTaken && !quiet && _settings.Settings.HasSetUp)
            OpenSettings(); // it says so there, and another one can be chosen
        _ = ShowNewsAsync(byHand: false);
    }

    private bool _hotkeyIsTaken;

    private void UseHotkey()
    {
        var settings = _settings.Settings;
        _hotkey!.Unregister();
        _hotkeyIsTaken = settings.HotkeyKey != 0 && !Installation.IsDevelopmentCopy && !_hotkey.Register(settings.HotkeyModifiers, settings.HotkeyKey);
        _settingsWindow?.ShowHotkeyProblem(_hotkeyIsTaken);
        _tray?.Update(settings);
    }

    private void OpenSetup()
    {
        var setup = new SetupWizard(_settings);
        setup.HotkeyChanged += UseHotkey;
        setup.Closed += (_, _) =>
        {
            FollowSettings();
            if (setup.GotToTheEnd)
                OpenSearch(null, toggles: false);
        };
        setup.Show();
        setup.Activate();
    }

    private void OpenSettings()
    {
        if (_settingsWindow is null)
        {
            _settingsWindow = new SettingsWindow(_settings, _finder);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            _settingsWindow.Changed += FollowSettings;
            _settingsWindow.HotkeyChanged += UseHotkey;
            _settingsWindow.NewsRequested += () => _ = ShowNewsAsync(byHand: true);
            _settingsWindow.LeaveRequested += Quit;
            _settingsWindow.ShowHotkeyProblem(_hotkeyIsTaken);
            _settingsWindow.Show();
        }

        if (_settingsWindow.WindowState == WindowState.Minimized)
            _settingsWindow.WindowState = WindowState.Normal;
        _settingsWindow.Activate();
    }

    private void OpenSpace(SpacePage page)
    {
        if (_space is null)
        {
            _space = new SpaceWindow(_finder, page);
            _space.Closed += (_, _) => _space = null;
            _space.Show();
        }
        else
        {
            _space.Open(page);
        }

        _space.Activate();
    }

    private void FollowSettings()
    {
        _finder.Apply();
        _tray?.Update(_settings.Settings);
        try
        {
            Installation.SetStartsWithSystem(_settings.Settings.StartWithSystem);
        }
        catch (Exception ex)
        {
            AppDiagnostics.LogError("settings.system", ex);
        }

        // It is made again with the new settings, the next time it is needed.
        if (_search is { IsVisible: false } old)
            old.Close();
    }

    /// <summary>What changed, once after an update, or when someone asks for it.</summary>
    private async Task ShowNewsAsync(bool byHand)
    {
        try
        {
            string version = UpdateService.GetCurrentVersionLabel().TrimStart('v');
            string? seen = _settings.Settings.LastNewsSeen;
            if (!byHand && (Installation.IsDevelopmentCopy || !WhatsNewWindow.IsDue(_settings.Settings, version, _settings.IsNew || seen is null, gameIsOpen: false)))
            {
                if (_settings.Settings.LastNewsSeen != seen)
                    _settings.Save();
                return;
            }

            var notes = await ReleaseNotes.LoadAsync(version);
            if (_isClosing || notes.Count == 0)
                return;
            _settings.Settings.LastNewsSeen = version;
            _settings.Save();
            new WhatsNewWindow(notes, _settings).Show();
        }
        catch (Exception ex)
        {
            AppDiagnostics.LogWarning("news.show", ex.Message);
        }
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
            case AppRequest.Settings:
                OpenSettings();
                break;
            default:
                OpenSearch(query, toggles: false);
                break;
        }
    }

    private void OpenSearch(string? query, bool toggles)
    {
        if (_isClosing)
            return;
        if (_search is null)
        {
            _search = new SearchWindow(_settings.Settings, _finder);
            _search.SettingsRequested += () => Do(AppRequest.Settings);
            _search.SettingsChanged += _settings.Save;
            _search.Closed += (_, _) => _search = null;
        }

        if (toggles)
            _search.Toggle();
        else
            _search.Open(query);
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
        _finder?.Dispose();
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
