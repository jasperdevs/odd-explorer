using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using OddExplorer.Services;
using OddSnap.UI;

namespace OddExplorer.UI;

/// <summary>The first start: the shortcut, which files, and done. Closing it early keeps what is chosen so far.</summary>
public partial class SetupWizard : Window
{
    private readonly SettingsService _service;
    private readonly Border[] _dots;
    private readonly Grid[] _pages;
    private int _page;

    internal event Action? HotkeyChanged;

    /// <summary>The page about the files is behind them: now they may be read.</summary>
    internal event Action? FilesChosen;

    /// <summary>Whether to open the first window now: someone who came to the end wants to try it.</summary>
    internal bool GotToTheEnd { get; private set; }

    internal SetupWizard(SettingsService service)
    {
        _service = service;
        Theme.Refresh();
        InitializeComponent();
        OddSnapWindowChrome.Apply(this);
        Icon = AppLogo.Icon;
        WelcomeLogo.Source = AppLogo.Picture;
        FilesText.Text = $"The list of your files stays on {Words.Here}, and only your account can read it.";
        _dots = [Dot1, Dot2, Dot3];
        _pages = [WelcomePage, FoldersPage, DonePage];

        var settings = service.Settings;
        var keys = new HotkeyBox(settings);
        keys.Chosen += (modifiers, key) =>
        {
            (settings.HotkeyModifiers, settings.HotkeyKey) = (modifiers, key);
            service.Save();
            HotkeyChanged?.Invoke();
        };
        Row(OpeningRows, "Opens the search", "", keys);
        Row(OpeningRows, "Start with the computer", "", Switch(settings.StartWithSystem, on => settings.StartWithSystem = on));

        Row(FolderRows, OperatingSystem.IsWindows() ? $"All drives in {Words.Here}" : "Your own folder and the apps", "Only names, sizes, and dates are read. Settings has more choices.", null);
        var inside = new TextBlock();
        var choose = new Wpf.Ui.Controls.Button { Content = "Browse", MinWidth = 96, Height = Sizes.ControlHeight, FontSize = Sizes.Text };
        var card = Row(FolderRows, "Words inside files", "Off. Choose a folder to find files by what is written in them.", choose);
        choose.Click += (_, _) =>
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog { Title = Words.T("Choose a folder") };
            if (dialog.ShowDialog(this) != true || string.IsNullOrEmpty(dialog.FolderName))
                return;
            settings.ContentFolders = [dialog.FolderName];
            service.Save();
            card.Text = dialog.FolderName;
        };
        if (OperatingSystem.IsMacOS())
        {
            var allow = new Wpf.Ui.Controls.Button { Content = "Open", MinWidth = 96, Height = Sizes.ControlHeight, FontSize = Sizes.Text };
            allow.Click += (_, _) => Process.Start("open", "x-apple.systempreferences:com.apple.preference.security?Privacy_AllFiles")?.Dispose();
            Row(FolderRows, "Mail, Messages, and backups", "macOS keeps these to itself. Allow Full Disk Access to find files in them too. Everything else works without it.", allow);
        }

        UiScale.ApplyToWindow(this, WizardBorder, scaleWindowBounds: true);
        LocalizationService.ApplyTo(this);
        GoTo(0);
        Closed += (_, _) =>
        {
            settings.HasSetUp = true;
            service.Save();
        };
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

        bool last = page == _pages.Length - 1;
        SkipBtn.Visibility = !last ? Visibility.Visible : Visibility.Collapsed;
        BackBtn.Visibility = page == 0 ? Visibility.Collapsed : Visibility.Visible;
        NextBtn.Content = Words.T(last ? "Get started" : "Next");
        var settings = _service.Settings;
        string keys = HotkeyFormatter.Format(settings.HotkeyModifiers, settings.HotkeyKey);
        DoneText.Text = Words.T(OperatingSystem.IsMacOS() ? "Press {0} to search from everywhere. OddExplorer is in the Dock and in the menu bar." : "Press {0} to search from everywhere. OddExplorer is next to the clock.", keys);
    }

    private void Next_Click(object sender, RoutedEventArgs e)
    {
        if (_page < _pages.Length - 1)
        {
            GoTo(_page + 1);
            if (_page == _pages.Length - 1)
                FilesChosen?.Invoke();
            return;
        }

        GotToTheEnd = true;
        Close();
    }

    private void Back_Click(object sender, RoutedEventArgs e) => GoTo(Math.Max(0, _page - 1));
    private void Skip_Click(object sender, RoutedEventArgs e) => Close();

    private void OnSourceInit(object? sender, EventArgs e)
    {
    }

    private void Window_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }
}
