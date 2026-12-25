using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using OddExplorer.Services;
using OddSnap.UI;

namespace OddExplorer.UI;

/// <summary>The first start: which files, and the shortcut to try. "Start" on both pages takes what most people want.</summary>
public partial class SetupWizard : Window
{
    private readonly SettingsService _service;
    private readonly Finder _finder;
    private readonly Border[] _dots;
    private readonly Grid[] _pages;
    private int _page;
    private HotkeyState _keysAre;
    private bool _hasTried, _isDone, _isClosed;

    internal event Action? HotkeyChanged;

    /// <summary>The page about the files is behind them: now they may be read.</summary>
    internal event Action? FilesChosen;

    internal SetupWizard(SettingsService service, Finder finder)
    {
        _service = service;
        _finder = finder;
        Theme.Refresh();
        InitializeComponent();
        OddSnapWindowChrome.Apply(this);
        Icon = AppLogo.Icon;
        WelcomeLogo.Source = AppLogo.Tile;
        _dots = [Dot1, Dot2];
        _pages = [WelcomePage, TryPage];

        var settings = service.Settings;
        Row(WelcomeRows, "Files it finds", $"Only names, sizes, and dates are read, and they stay on {Words.Here}.", FilesBox());
        Row(WelcomeRows, "Start when you sign in", "So that the shortcut always works.", Switch(settings.StartWithSystem, on => settings.StartWithSystem = on));
        if (OperatingSystem.IsMacOS())
        {
            var allow = new Wpf.Ui.Controls.Button { Content = "Allow", MinWidth = 96, Height = Sizes.ControlHeight, FontSize = Sizes.Text };
            allow.Click += (_, _) => Process.Start("open", "x-apple.systempreferences:com.apple.preference.security?Privacy_AllFiles")?.Dispose();
            Row(WelcomeRows, "Mail, Messages, and backups", "macOS keeps these to itself. Full Disk Access finds files in them too.", allow);
        }

        var keys = new HotkeyBox(settings);
        keys.Chosen += (modifiers, key) =>
        {
            (settings.HotkeyModifiers, settings.HotkeyKey) = (modifiers, key);
            service.Save();
            HotkeyChanged?.Invoke();
            ShowTry();
        };
        Row(TryRows, "Shortcut", "Click the box to press other keys.", keys);
        WhereText.Text = OperatingSystem.IsMacOS() ? "OddExplorer waits in the menu bar." : OperatingSystem.IsWindows() ? "OddExplorer waits next to the clock." : "OddExplorer waits in the background.";

        UiScale.ApplyToWindow(this, WizardBorder, scaleWindowBounds: true);
        LocalizationService.ApplyTo(this);
        LocalizationService.SetSkipContentLocalization(TryPlace, true);
        GoTo(0);
        finder.StatusChanged += FilesCounted;
        Closed += (_, _) =>
        {
            finder.StatusChanged -= FilesCounted;
            _isClosed = true;
            // Who closes it did not agree that something changes in the system.
            if (!_isDone)
                settings.StartWithSystem = false;
            settings.HasSetUp = true;
            service.Save();
        };
    }

    /// <summary>Whoever opens what comes next. It closes this one when that is on the screen.</summary>
    internal Action<Action>? Leaving { get; set; }

    /// <summary>The search was opened, so the shortcut works.</summary>
    internal void Tried()
    {
        _hasTried = _page == 1;
        ShowTry();
    }

    /// <summary>Whether the shortcut does something. Only then somebody is asked to press it.</summary>
    internal void ShowHotkey(HotkeyState state)
    {
        _keysAre = state;
        ShowTry();
    }

    private void FilesCounted(Engine.EngineStatus _) => ShowTry();

    private void ShowTry()
    {
        var settings = _service.Settings;
        var status = _finder.Engine.Status;
        long files = Math.Max(status.ScannedEntries, status.Files + status.Folders);
        string known = files == 0 ? Words.T("Your files are being read now.") : Words.T("It knows {0} files and folders already.", Words.Number(files));
        string keys = settings.HotkeyKey == 0 ? "" : HotkeyFormatter.Format(settings.HotkeyModifiers, settings.HotkeyKey);
        (TryText.Text, TryMore.Text) = _keysAre == HotkeyState.Taken ? (Words.T("Another app or the system has these keys"), Words.T("Click the box above and press others."))
            : _keysAre == HotkeyState.LeftAlone ? (Words.T("Your files can be found"), known)
            : keys.Length == 0 ? (Words.T("No shortcut"), Words.T("Click the box above and press the keys you want."))
            : _hasTried ? (Words.T("That was it"), known)
            : (Words.T("Press {0}", keys), known);
    }

    /// <summary>Everything is the usual choice. Settings can take more than one folder.</summary>
    private System.Windows.Controls.ComboBox FilesBox()
    {
        var settings = _service.Settings;
        string home = Words.Home;
        var box = new System.Windows.Controls.ComboBox { MinWidth = 150, MaxWidth = 190, Height = Sizes.ControlHeight, FontSize = Sizes.Text };
        var choices = new List<string?> { null };
        Add(OperatingSystem.IsWindows() ? "All drives" : "Your own folder");
        if (OperatingSystem.IsWindows())
        {
            choices.Add(home);
            Add("Your own folder");
        }

        if (settings.Folders.Count > 0 && !choices.Contains(settings.Folders[0]))
        {
            choices.Add(settings.Folders[0]);
            Add(System.IO.Path.GetFileName(settings.Folders[0]));
        }

        Add("Choose a folder");
        int before = box.SelectedIndex = settings.Folders.Count == 0 ? 0 : choices.IndexOf(settings.Folders[0]);
        box.SelectionChanged += (_, _) =>
        {
            int now = box.SelectedIndex;
            if (now < 0 || now == before)
                return;
            if (now == choices.Count)
            {
                var dialog = new Microsoft.Win32.OpenFolderDialog { Title = Words.T("Choose a folder") };
                if (dialog.ShowDialog(this) != true || string.IsNullOrEmpty(dialog.FolderName))
                {
                    box.SelectedIndex = before;
                    return;
                }

                now = choices.IndexOf(dialog.FolderName);
                if (now < 0)
                {
                    now = choices.Count;
                    choices.Add(dialog.FolderName);
                    string name = System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(dialog.FolderName));
                    box.Items.Insert(now, new ComboBoxItem { Content = name.Length > 0 ? name : dialog.FolderName });
                }

                before = now;
                box.SelectedIndex = now;
            }

            before = now;
            settings.Folders = choices[now] is { } folder ? [folder] : [];
            _service.Save();
        };
        return box;

        void Add(string name) => box.Items.Add(new ComboBoxItem { Content = Words.T(name) });
    }

    private Wpf.Ui.Controls.ToggleSwitch Switch(bool isOn, Action<bool> changed)
    {
        var toggle = Toggles.New(isOn);
        toggle.Checked += (_, _) => { changed(true); _service.Save(); };
        toggle.Unchecked += (_, _) => { changed(false); _service.Save(); };
        return toggle;
    }

    /// <returns>The line under the title.</returns>
    private TextBlock Row(StackPanel page, string title, string about, FrameworkElement? control)
    {
        var line = new Grid();
        line.ColumnDefinitions.Add(new ColumnDefinition());
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var more = new TextBlock { Text = about, FontSize = Sizes.SmallText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0), Visibility = about.Length > 0 ? Visibility.Visible : Visibility.Collapsed };
        more.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        line.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0), Children = { new TextBlock { Text = title, Style = (Style)FindResource("WizRowTitle") }, more } });
        if (control is not null)
        {
            control.VerticalAlignment = VerticalAlignment.Center;
            if (string.IsNullOrEmpty(AutomationProperties.GetName(control)))
                AutomationProperties.SetName(control, title);
            Grid.SetColumn(control, 1);
            line.Children.Add(control);
        }

        page.Children.Add(new Border { Style = (Style)FindResource("WizRow"), Child = line });
        return more;
    }

    internal void GoTo(int page)
    {
        _page = page;
        for (int i = 0; i < _pages.Length; i++)
        {
            _pages[i].Visibility = i == page ? Visibility.Visible : Visibility.Collapsed;
            _dots[i].Opacity = i == page ? 1 : 0.35;
        }

        BackBtn.Visibility = page == 0 ? Visibility.Collapsed : Visibility.Visible;
        NextBtn.Content = Words.T(page == _pages.Length - 1 ? "Start" : "Next");
        ShowTry();
    }

    private void Next_Click(object sender, RoutedEventArgs e)
    {
        if (_page < _pages.Length - 1)
        {
            GoTo(_page + 1);
            FilesChosen?.Invoke();
            return;
        }

        if (_isDone)
            return;
        _isDone = true;
        if (Leaving is null)
            Close();
        else
            Leaving(() => { if (!_isClosed) Close(); });
    }

    private void Back_Click(object sender, RoutedEventArgs e) => GoTo(Math.Max(0, _page - 1));
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void OnSourceInit(object? sender, EventArgs e)
    {
    }

    private void Window_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }
}
