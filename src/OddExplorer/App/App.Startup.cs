using System.IO;
using System.Windows;
using System.Windows.Threading;
using OddExplorer.Explorer;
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
    private Workspace _shared = null!;
    private readonly List<ExplorerWindow> _windows = []; // the one that was used last is at the end
    private SearchWindow? _search;
    private SettingsWindow? _settingsWindow;
    private SpaceWindow? _space;
    private bool _isClosing;

    partial void ListenToSystem();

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

        StartTimes.Done("first");
        WriteDownFailures();
        _settings = new SettingsService();
        _settings.Load();
        StartTimes.Done("settings");
        // A copy on a stick writes nothing into the system before somebody says so.
        if (_settings.IsNew && AppStoragePaths.IsPortable)
            _settings.Settings.StartWithSystem = false;
        AppDiagnostics.Enabled = _settings.Settings.WriteDiagnosticLogs;
        LocalizationService.ApplyCurrentCulture(_settings.Settings.InterfaceLanguage);
        UiChrome.UseQuickToolTips();
        UiScale.Set(_settings.Settings.UiScale);
        Motion.Disabled = _settings.Settings.DisableAnimations;
        Theme.Refresh();
        ApplyFluentControlTheme();
        Theme.Changed += ApplyFluentControlTheme;
        StartTimes.Done("look");
        SingleInstance.Listen((what, words) => Dispatcher.BeginInvoke(() => Do(what, words)));

        ListenToCommands();

        // The first time nothing is read, and nothing starts with the computer, before the setup said so and could be told otherwise.
        bool quiet = arguments.Contains("--background");
        bool setsUp = !_settings.Settings.HasSetUp && !quiet && request == AppRequest.Open && query is null;
        _finder = new Finder(_settings.Settings);
        if (!setsUp)
            _finder.Start();
        _shared = new Workspace(_settings, _finder);
        _shared.Jobs.Changed += () => Dispatcher.BeginInvoke(ShowQuestion);
        FileActions.Deletes = async paths =>
        {
            var job = _shared.Jobs.Delete(paths);
            await job.Completion;
            return job.Problems.FirstOrDefault(problem => !problem.IsNote) is { } problem ? JobsPanel.Why(problem) : null;
        };
        FileActions.Renames = async (path, name) =>
        {
            var job = _shared.Jobs.Rename(path, name);
            await job.Completion;
            return job.Problems.FirstOrDefault(problem => !problem.IsNote) is { } problem ? JobsPanel.Why(problem) : null;
        };
        // They can be asked for from beside the window.
        FileActions.OpensFolder = path => Dispatcher.BeginInvoke(() => OpenFolder(path));
        FileActions.ShowsFile = path => Dispatcher.BeginInvoke(() => OpenFolder(path, shows: true));

        StartTimes.Done("files");
        try
        {
            Installation.AddToMenu();
            Installation.AddCommand();
            if (!setsUp)
                Installation.SetStartsWithSystem(_settings.Settings.StartWithSystem);
        }
        catch (Exception ex)
        {
            AppDiagnostics.LogError("startup.system", ex);
        }

        StartTimes.Done("system");
        _tray = new TrayIcon(_settings.Settings);
        _tray.Open += () => Do(AppRequest.Open);
        _tray.Search += () => Do(AppRequest.Search);
        _tray.Settings += () => Do(AppRequest.Settings);
        _tray.LargeFiles += () => OpenSpace(SpacePage.Files);
        _tray.Duplicates += () => OpenSpace(SpacePage.Duplicates);
        _tray.Quit += () => Do(AppRequest.Quit);

        _hotkey = new HotkeyService();
        _hotkey.Pressed += () => OpenSearch(null, toggles: true);
        UseHotkey();
        ListenToSystem();

        // Started by the system it waits quietly for its shortcut.
        StartTimes.Done("tray");
        if (setsUp)
            OpenSetup();
        else if (!quiet)
            Do(request, query);
        StartTimes.Done("window");
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => { StartTimes.Done("drawn"); StartTimes.Write(); Task.Run(Unpacked.RemoveOld); });
        if (_hotkeyIs == HotkeyState.Taken && !quiet && _settings.Settings.HasSetUp)
            OpenSettings(); // it says so there, and another one can be chosen
        _ = ShowNewsAsync(byHand: false);
    }

    private HotkeyState _hotkeyIs;

    private void UseHotkey()
    {
        var settings = _settings.Settings;
        _hotkey!.Unregister();
        _hotkeyIs = settings.HotkeyKey == 0 ? HotkeyState.None : Installation.IsDevelopmentCopy ? HotkeyState.LeftAlone
            : _hotkey.Register(settings.HotkeyModifiers, settings.HotkeyKey) ? HotkeyState.Works : HotkeyState.Taken;
        _settingsWindow?.ShowHotkey(_hotkeyIs);
        _setup?.ShowHotkey(_hotkeyIs);
        _tray?.Update(settings, _hotkeyIs == HotkeyState.Works);
    }

    private void OpenSetup()
    {
        var setup = _setup = new SetupWizard(_settings, _finder);
        setup.HotkeyChanged += UseHotkey;
        setup.FilesChosen += StartReading;
        bool isOpened = false;
        // The first window is there before the setup goes, so that nobody looks at nothing.
        setup.Leaving = close =>
        {
            isOpened = true;
            StartReading();
            FollowSettings();
            OpenFolder(null);
            var late = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            late.Tick += (_, _) => { late.Stop(); close(); };
            late.Start();
            if (_windows.LastOrDefault() is { } window)
                window.ContentRendered += (_, _) => { late.Stop(); close(); };
        };
        setup.Closed += (_, _) =>
        {
            _setup = null;
            if (_isClosing || isOpened)
                return;
            StartReading();
            FollowSettings();
            OpenFolder(null);
        };
        setup.ShowHotkey(_hotkeyIs);
        setup.Show();
        setup.Activate();
    }

    private SetupWizard? _setup;
    private bool _reads;

    private void StartReading()
    {
        if (_reads)
        {
            _finder.Apply();
            return;
        }

        _reads = true;
        _finder.Apply();
        _finder.Start();
    }

    private void OpenSettings()
    {
        _search?.Leave(); // it stays above everything else
        if (_settingsWindow is null)
        {
            _settingsWindow = new SettingsWindow(_settings, _finder, _shared);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            _settingsWindow.Changed += FollowSettings;
            _settingsWindow.HotkeyChanged += UseHotkey;
            _settingsWindow.NewsRequested += () => _ = ShowNewsAsync(byHand: true);
            _settingsWindow.MayLeave = MayQuit;
            _settingsWindow.LeaveRequested += Leave;
            _settingsWindow.Replaced += UseOtherSettings;
            _settingsWindow.UninstallRequested += Uninstall;
            _settingsWindow.ShowHotkey(_hotkeyIs);
            _settingsWindow.Show();
        }

        if (_settingsWindow.WindowState == WindowState.Minimized)
            _settingsWindow.WindowState = WindowState.Normal;
        _settingsWindow.Activate();
    }

    /// <summary>After an import or a reset: everything that goes by a setting looks again, and the page shows the new ones.</summary>
    private void UseOtherSettings()
    {
        ApplyOtherSettings();
        OpenSettings();
    }

    private void ApplyOtherSettings()
    {
        var settings = _settings.Settings;
        AppDiagnostics.Enabled = settings.WriteDiagnosticLogs;
        LocalizationService.ApplyCurrentCulture(settings.InterfaceLanguage);
        Motion.Disabled = settings.DisableAnimations;
        UiScale.Set(settings.UiScale);
        FollowSettings();
        UseHotkey();
        _shared.Memory.Standard = _shared.Explorer.Standard;
        _shared.Changed();
        if (_settingsWindow is null)
            return;
        _settingsWindow.Close();
        OpenSettings();
    }

    private bool _uninstalls;

    private async void Uninstall()
    {
        if (!ThemedConfirmDialog.Confirm(_settingsWindow, "Uninstall OddExplorer?", "Its settings and the list of your files go too. Your files stay where they are.", "Uninstall", "Cancel") || !MayQuit())
            return;
        try
        {
            if (await Installation.PutProgramAway(path => _shared.Jobs.Delete([path]).Completion) is { } leftOver
                && !ThemedConfirmDialog.Confirm(_settingsWindow, "Delete the app yourself", Words.T("Everything else goes now. The app itself could not be moved to the Trash: {0}", leftOver), "Go on", "Cancel", danger: false))
                return;
            _uninstalls = true;
            Leave();
        }
        catch (Exception ex)
        {
            AppDiagnostics.LogError("uninstall", ex);
        }
    }

    private void OpenAbout()
    {
        OpenSettings();
        _settingsWindow?.OpenPage("About");
    }

    /// <param name="folder">Where somebody was when they asked. Null: everywhere.</param>
    private void OpenSpace(SpacePage page, string? folder = null)
    {
        if (_space is null)
        {
            _space = new SpaceWindow(_finder, page, folder);
            _space.Closed += (_, _) => _space = null;
            _space.Show();
        }
        else
        {
            _space.Open(page, folder);
        }

        _space.Activate();
    }

    private void FollowSettings()
    {
        _finder.Apply();
        _tray?.Update(_settings.Settings, _hotkeyIs == HotkeyState.Works);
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
            // It comes from GitHub, which is not asked when somebody does not want updates looked for.
            if (!byHand && (Installation.IsDevelopmentCopy || !_settings.Settings.AutoCheckForUpdates || !WhatsNewWindow.IsDue(_settings.Settings, version, _settings.IsNew || seen is null, gameIsOpen: false)))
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
            case AppRequest.Open:
                OpenFolder(query);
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
            _search.InsideFilesRequested += OpenInsideFiles;
            _search.SettingsChanged += _settings.Save;
            _search.Closed += (_, _) => _search = null;
        }

        if (toggles)
            _search.Toggle();
        else
            _search.Open(query);
        _setup?.Tried();
    }

    /// <summary>A folder from another program comes as a tab into the window that was used last. A file is shown in its folder.</summary>
    /// <param name="shows">A folder is shown in the one around it as well, instead of being opened.</param>
    private async void OpenFolder(string? path, bool shows = false)
    {
        if (_isClosing)
            return;
        // The control panel and other places that are no folders at all belong to Windows.
        if (OperatingSystem.IsWindows() && path is not null && (path.StartsWith("::", StringComparison.Ordinal) || path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)))
        {
            using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe") { ArgumentList = { path }, UseShellExecute = false });
            return;
        }

        // A drive on the network can take seconds to answer.
        string? file = path is not null && Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)) is { Length: > 0 } && await Task.Run(() => shows || !Directory.Exists(path) && File.Exists(path)) ? Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) : null;
        if (_isClosing)
            return;
        OpenPlace(path is null ? null : Location.Folder(file is null ? path : Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path))!), file is null ? [] : [file]);
    }

    /// <param name="chosen">Names of what is selected there.</param>
    private void OpenPlace(Location? place, IReadOnlyList<string> chosen)
    {
        var window = _windows.LastOrDefault();
        if (window is null)
            window = OpenWindow(place is null ? null : [place]);
        else if (place is not null && !window.Active.Place.Equals(place))
            window.AddTab(place);
        if (chosen.Count > 0)
            window.Active.SelectWhenThere(chosen);
        if (window.WindowState == WindowState.Minimized)
            window.WindowState = WindowState.Normal;
        window.Activate();
    }

    private void OpenInsideFiles()
    {
        OpenSettings();
        _settingsWindow!.OpenPage("Inside");
    }

    /// <param name="at">Where a tab was let go that became a window.</param>
    private ExplorerWindow OpenWindow(IReadOnlyList<Location>? places, System.Windows.Point? at = null)
    {
        var window = new ExplorerWindow(_shared, places);
        if (at is { } corner)
            (window.WindowStartupLocation, window.Left, window.Top) = (WindowStartupLocation.Manual, corner.X, corner.Y);
        _windows.Add(window);
        window.Activated += (_, _) => { _windows.Remove(window); _windows.Add(window); };
        window.Closed += (_, _) => _windows.Remove(window);
        window.SettingsRequested += OpenSettings;
        window.InsideFilesRequested += OpenInsideFiles;
        window.SpaceRequested += OpenSpace;
        window.NewWindowRequested += (place, beside, at, tab) =>
        {
            var made = OpenWindow([place], at);
            if (beside is not null)
                made.OpenBeside(beside);
            if (tab is not null)
                made.TakePast(tab);
        };
        window.ShowWhenFilled();
        return window;
    }

    /// <summary>A copy that goes on after its window was closed can have a question. It needs a window to ask it in.</summary>
    private void ShowQuestion()
    {
        if (!_isClosing && _windows.Count == 0 && _shared.Jobs.All.Any(job => job.Question is not null))
            OpenWindow([Location.Home]);
    }

    private void Quit()
    {
        if (!_isClosing && MayQuit())
            Leave();
    }

    /// <summary>Asks when something would be cut off.</summary>
    private bool MayQuit()
    {
        if (_shared.Arrivals.All.Any(arrival => !arrival.IsFinished))
            return ThemedConfirmDialog.Confirm(_windows.LastOrDefault(), "Stop and quit?", "Another app is still giving files. What has not arrived completely is left out.", "Quit", "Go on");
        int working = _shared.Jobs.All.Count(job => !job.IsFinished);
        return working == 0 || ThemedConfirmDialog.Confirm(_windows.LastOrDefault(), "Stop and quit?", "Files are still being copied, moved, or deleted. What is done stays, and OddExplorer offers to go on with the rest next time.", "Quit", "Go on");
    }

    private void Leave()
    {
        _isClosing = true;
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _isClosing = true;
        _commands.Cancel();
        _hotkey?.Dispose();
        _tray?.Dispose();
        SingleInstance.Stop();
        foreach (var window in _windows.ToList())
            window.Close();
        Unpacked.Close();
        _shared?.Dispose();
        _finder?.Dispose();
        _settings?.Dispose();
        if (_uninstalls)
            Installation.Uninstall();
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
