using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using OddExplorer.Engine;
using OddExplorer.Services;
using OddSnap.UI;
using OddSnap.UI.Controls;
using ComboBox = System.Windows.Controls.ComboBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Panel = System.Windows.Controls.Panel;
using RadioButton = System.Windows.Controls.RadioButton;

namespace OddExplorer.UI;

/// <summary>The settings. The frame, the menu and the cards are those of OddSnap; the pages are in the other files.</summary>
public partial class SettingsWindow : Window
{
    // Windows Settings does the same: when narrow the menu opens over the page, and cards stop growing at 1000.
    private const double NarrowBelowWidth = 760, MaxPageWidth = 1000, PageBottomSpace = 24;

    private readonly SettingsService _service;
    private readonly Finder _finder;
    private readonly Explorer.Workspace? _space;
    private readonly DispatcherTimer _flash = new() { Interval = TimeSpan.FromMilliseconds(1200) };
    private readonly List<(RadioButton Tab, FrameworkElement Card, string Section, string Title, string About)> _index = [];
    private string _section = "";
    private bool? _narrow, _dark;
    private bool _menuOpen, _isClosed;
    private RadioButton? _currentTab;
    private FrameworkElement? _flashed;

    /// <summary>A setting that other parts of the app go by was changed.</summary>
    internal event Action? Changed;
    internal event Action? HotkeyChanged;
    internal event Action? NewsRequested;
    internal Func<bool>? MayLeave { get; set; }
    internal event Action? LeaveRequested;
    internal event Action? UninstallRequested;

    /// <summary>All settings are others now: from a file, or as they were at the start.</summary>
    internal event Action? Replaced;

    internal SettingsWindow(SettingsService service, Finder finder, Explorer.Workspace? space = null)
    {
        (_service, _finder, _space) = (service, finder, space);
        InitializeComponent();
        MenuCard.Dress(SettingsSearchPanel);
        WindowReveal.ShowWhenDrawn(this);
        OddSnapUiCaptureVisibility.Track(this);
        OddSnapWindowChrome.ExtendIntoTitleBar(this);
        SourceInitialized += (_, _) => ApplyFrame();
        BuildPages();
        ApplyColors();
        _ = new SlidingIndicator(NavIndicator, NavItems, System.Windows.Controls.Orientation.Vertical);
        SidebarVersionText.Text = UpdateService.GetCurrentVersionLabel();
        ApplySidebarMode(narrow: false);
        LocalizationService.ApplyTo(this);
        Height = Math.Clamp(WindowPlacement.WorkAreaOf(this).Height * 0.75, 480, 634) * UiScale.Current;
        WindowPlacement.PlaceWhileOpening(this, FitOnScreen);
        SizeChanged += (_, _) => FollowWidth();
        PageHost.SizeChanged += (_, _) => FollowWidth();
        Theme.Changed += ApplyColors;
        UiScale.Changed += ScaleChanged;
        _finder.StatusChanged += ShowEngineStatus;
        var beat = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        beat.Tick += (_, _) => ShowContentStatus();
        Loaded += (_, _) =>
        {
            RememberPage();
            MenuChanged();
            FollowWidth();
            beat.Start();
            CheckForUpdates(byHand: false);
        };
        Activated += (_, _) =>
        {
            Theme.Refresh();
            if (_dark != Theme.IsDark)
                ApplyColors();
        };
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape)
                return;
            e.Handled = true;
            if (_menuOpen)
                SetMenuOpen(false);
            else
                Close();
        };
        // Who begins to type looks for a setting. The box itself does not ask for the keys when the window opens.
        PreviewTextInput += (_, e) =>
        {
            if (e.Text.Length == 0 || !char.IsLetterOrDigit(e.Text[0]) || Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase or System.Windows.Controls.ComboBox or System.Windows.Controls.ComboBoxItem or System.Windows.Controls.PasswordBox)
                return;
            FindSetting();
            SettingsSearchBox.Text = e.Text;
            SettingsSearchBox.CaretIndex = e.Text.Length;
            e.Handled = true;
        };
        PreviewMouseDown += (_, e) =>
        {
            if (SettingsSearchPopup.IsOpen && !SettingsSearchBox.IsMouseOver && !SettingsSearchResults.IsMouseOver)
                SettingsSearchPopup.IsOpen = false;
        };
        _flash.Tick += (_, _) => EndFlash();
        Closed += (_, _) =>
        {
            _isClosed = true;
            beat.Stop();
            _flash.Stop();
            _download?.Cancel();
            Theme.Changed -= ApplyColors;
            UiScale.Changed -= ScaleChanged;
            _finder.StatusChanged -= ShowEngineStatus;
        };
    }

    private AppSettings Settings => _service.Settings;

    private void Save()
    {
        _service.Save();
        Changed?.Invoke();
    }

    // The frame

    partial void MenuChanged();
    partial void PutSidebarOnGlass(bool narrow);

    private void ScaleChanged(double _) => ApplyColors();

    private void ApplyColors()
    {
        _dark = Theme.IsDark;
        OuterBorder.SetResourceReference(Border.BackgroundProperty, "ThemeWindowBackgroundBrush");
        ApplyFrame();
        Icon = AppLogo.Icon;
        SidebarLogo.Source = _logo.Source = AppLogo.Picture;
        MenuChanged();
        SetResourceReference(ForegroundProperty, "ThemeTextPrimaryBrush");
        UiScale.ApplyToWindow(this, OuterBorder, scaleWindowBounds: true);
        if (_narrow is { } narrow)
            PutSidebarOnGlass(narrow); // it goes by the scale
    }

    private void ApplyFrame()
    {
#if WINDOWS
        var window = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (window == IntPtr.Zero)
            return;
        OddSnap.Native.Dwm.TrySetWindowCornerPreference(window, OddSnap.Native.Dwm.DWMWCP_ROUND);
        OddSnap.Native.Dwm.TrySetImmersiveDarkMode(window, Theme.IsDark);
        OddSnapWindowChrome.SetTitleBarHeight(this, OddSnapWindowChrome.TitleBarHeight * UiScale.Current);
#endif
    }

    private void FitOnScreen()
    {
        const double margin = 12;
        var room = WindowPlacement.WorkAreaOf(this);
        double widest = Math.Max(360, room.Width - margin * 2), highest = Math.Max(360, room.Height - margin * 2);
        (MinWidth, MinHeight) = (Math.Min(MinWidth, widest), Math.Min(MinHeight, highest));
        (Width, Height) = (Math.Min(Width, widest), Math.Min(Height, highest));
        WindowPlacement.Put(this,
            Math.Clamp(Left, room.Left + margin, Math.Max(room.Left + margin, room.Right - Width - margin)),
            Math.Clamp(Top, room.Top + margin, Math.Max(room.Top + margin, room.Bottom - Height - margin)));
    }

    private void FollowWidth()
    {
        bool narrow = ActualWidth < NarrowBelowWidth * UiScale.Current && Look.SystemMenuWidth == 0;
        if (_narrow != narrow)
            ApplySidebarMode(narrow);
        if (PageHost.ActualWidth <= 0)
            return;
        foreach (var page in PageHost.Children.OfType<ScrollViewer>())
        {
            if (page.Content is not FrameworkElement content)
                continue;
            // It scrolls under the edge of the window; the space below the last card belongs to the content.
            page.Padding = new Thickness(page.Padding.Left, page.Padding.Top, page.Padding.Right, 0);
            content.Margin = new Thickness(0, 0, Math.Max(0, PageHost.ActualWidth - page.Padding.Left - page.Padding.Right - MaxPageWidth), PageBottomSpace);
        }
    }

    private void ApplySidebarMode(bool narrow)
    {
        _narrow = narrow;
        Grid.SetColumnSpan(SidebarPane, narrow ? 2 : 1);
        if (narrow)
            SidebarPane.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorQuarternaryBrush");
        else
            SidebarPane.Background = null;
        PutSidebarOnGlass(narrow);
        MenuButton.Visibility = SearchButton.Visibility = narrow ? Visibility.Visible : Visibility.Collapsed;
        SetMenuOpen(false);
    }

    /// <summary>Only matters in a narrow window; in a wide one the menu is always there.</summary>
    private void SetMenuOpen(bool open)
    {
        bool slide = open && !_menuOpen && !Motion.Disabled;
        _menuOpen = open;
        SidebarPane.Visibility = Look.SystemMenuWidth > 0 ? Visibility.Hidden : open || _narrow == false ? Visibility.Visible : Visibility.Collapsed;
        MenuDismissArea.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        SidebarOffset.BeginAnimation(TranslateTransform.XProperty, slide ? Motion.FromTo(-SidebarPane.Width, 0, 200, Motion.SmoothOut) : null);
    }

    private void MenuButton_Click(object sender, RoutedEventArgs e)
    {
        SetMenuOpen(!_menuOpen);
        if (_menuOpen)
            _currentTab?.Focus();
    }

    private void SearchButton_Click(object sender, RoutedEventArgs e) => FindSetting();

    private void FindSetting()
    {
        if (SearchButton.Visibility == Visibility.Visible)
        {
            SetMenuOpen(true);
            UpdateLayout(); // it can't have the keyboard before it is there
        }

        SettingsSearchBox.Focus();
    }

    private void MenuDismissArea_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => SetMenuOpen(false);

    // Pages

    private IEnumerable<(RadioButton Tab, ScrollViewer Page)> Pages => [(GeneralTab, GeneralPanel), (ExplorerTab, ExplorerPanel), (FoldersTab, FoldersPanel), (InsideTab, InsidePanel), (AboutTab, AboutPanel)];

    private void TabChanged(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || AboutPanel is null)
            return;
        var tabs = Pages.Select(page => page.Tab).ToList();
        bool forward = _currentTab is null || tabs.IndexOf((RadioButton)sender) > tabs.IndexOf(_currentTab);
        foreach (var (tab, page) in Pages)
        {
            page.Visibility = tab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            if (tab.IsChecked != true)
                continue;
            PageTitleText.Text = tab.Content as string ?? "";
            if (IsLoaded)
                PageTransition.EnterPage(page, forward);
        }

        RememberPage();
        MenuChanged();
    }

    private void RememberPage()
    {
        SetMenuOpen(false);
        _currentTab = Pages.First(page => page.Tab.IsChecked == true).Tab;
    }

    private void SelectMainTab(RadioButton tab)
    {
        if (tab.IsChecked == true)
            RememberPage();
        else
            tab.IsChecked = true;
    }

    internal void OpenPage(string name) => SelectMainTab(name switch { "Explorer" => ExplorerTab, "Folders" => FoldersTab, "Inside" => InsideTab, "About" => AboutTab, _ => GeneralTab });

    /// <summary>For pictures of what is further down.</summary>
    internal void ScrollToEnd() => Pages.First(page => page.Tab.IsChecked == true).Page.ScrollToEnd();

    // Finding a setting

    private void SettingsSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        string query = SettingsSearchBox.Text.Trim();
        if (query.Length < 2)
        {
            SettingsSearchPopup.IsOpen = false;
            return;
        }

        SettingsSearchResults.Items.Clear();
        var found = _index.Where(entry => entry.Card.Visibility == Visibility.Visible)
            .Select(entry => (Entry: entry, Score: SettingsSearchMatcher.Score(query, [entry.Title, Words.T(entry.Title)], [entry.About, Words.T(entry.About), entry.Tab.Content as string ?? "", Words.T(entry.Section)])))
            .Where(match => match.Score > 0).OrderByDescending(match => match.Score).Take(8).ToList();
        foreach (var (entry, _) in found)
        {
            var title = new TextBlock { Text = Words.T(entry.Title), FontSize = Sizes.Text, TextTrimming = TextTrimming.CharacterEllipsis };
            var page = new TextBlock { Text = $"{entry.Tab.Content} > {Words.T(entry.Section)}", FontSize = Sizes.SmallText, Margin = new Thickness(0, 1, 0, 0) };
            title.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextPrimaryBrush");
            page.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextSecondaryBrush");
            var item = new ListBoxItem { Content = new StackPanel { Children = { title, page } }, Tag = (Action)(() => Reveal(entry.Tab, entry.Card)) };
            AutomationProperties.SetName(item, $"{title.Text}, {page.Text}");
            SettingsSearchResults.Items.Add(item);
        }

        if (found.Count == 0)
        {
            var none = new TextBlock { Text = Words.T("No matching settings"), FontSize = Sizes.SmallText, Margin = new Thickness(8) };
            none.SetResourceReference(TextBlock.ForegroundProperty, "ThemeMutedBrush");
            SettingsSearchResults.Items.Add(new ListBoxItem { Content = none, IsEnabled = false });
        }

        SettingsSearchPopup.IsOpen = true;
    }

    private void SettingsSearchBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape when SettingsSearchBox.Text.Length > 0:
                SettingsSearchBox.Text = "";
                break;
            case Key.Down when SettingsSearchPopup.IsOpen && SettingsSearchResults.Items.Count > 0:
                SettingsSearchResults.SelectedIndex = 0;
                ((ListBoxItem)SettingsSearchResults.Items[0]!).Focus();
                break;
            case Key.Enter when SettingsSearchPopup.IsOpen:
                Go(SettingsSearchResults.Items[0]);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private void SettingsSearchResults_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source)
            Go(ItemsControl.ContainerFromElement(SettingsSearchResults, source));
    }

    private void SettingsSearchResults_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Go(SettingsSearchResults.SelectedItem);
        }
        else if (e.Key == Key.Escape)
        {
            SettingsSearchPopup.IsOpen = false;
            SettingsSearchBox.Focus();
        }
        else
        {
            return;
        }

        e.Handled = true;
    }

    private static void Go(object? result) => ((result as ListBoxItem)?.Tag as Action)?.Invoke();

    private void Reveal(RadioButton tab, FrameworkElement card)
    {
        SettingsSearchPopup.IsOpen = false;
        SettingsSearchBox.Text = "";
        SelectMainTab(tab);
        MenuChanged();
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
        {
            card.BringIntoView();
            EndFlash();
            _flashed = card;
            card.SetResourceReference(EdgeOf(card), "AccentFillColorDefaultBrush");
            _flash.Start();
            if (card is System.Windows.Controls.Control)
                card.Focus();
            else
                card.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        });
    }

    private void EndFlash()
    {
        _flash.Stop();
        _flashed?.ClearValue(EdgeOf(_flashed));
        _flashed = null;
    }

    private static DependencyProperty EdgeOf(FrameworkElement card) => card is System.Windows.Controls.Control ? System.Windows.Controls.Control.BorderBrushProperty : Border.BorderBrushProperty;

    // What the pages are made of

    private Style Styled(string key) => (Style)FindResource(key);

    private void Section(Panel page, string title)
    {
        _section = title;
        var label = new TextBlock { Text = title, Style = Styled("SectionLabel") };
        if (page.Children.Count > 0)
            label.Margin = new Thickness(0, 20, 0, 8);
        page.Children.Add(label);
    }

    /// <param name="sign">A character of the icon font, or something that is drawn.</param>
    private Border Card(Panel page, object? sign, string title, string about, params UIElement[] controls)
    {
        var row = Row(sign, title, about);
        foreach (var control in controls)
        {
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(control, row.ColumnDefinitions.Count - 1);
            if (control is FrameworkElement element)
            {
                element.VerticalAlignment = VerticalAlignment.Center;
                if (row.ColumnDefinitions.Count > 3)
                    element.Margin = new Thickness(8, 0, 0, 0);
                if (string.IsNullOrEmpty(AutomationProperties.GetName(element)) && element is not System.Windows.Controls.Button)
                    AutomationProperties.SetName(element, title);
            }

            row.Children.Add(control);
        }

        var card = new Border { Style = Styled("SettingCard"), Child = row };
        page.Children.Add(card);
        if (TabOf(page) is { } tab)
            _index.Add((tab, card, _section, title, about));
        return card;
    }

    /// <summary>A row that opens something is one big button, with an arrow at its end.</summary>
    private void Link(Panel page, object sign, string title, string about, Action opens)
    {
        var card = new Wpf.Ui.Controls.CardAction { Style = Styled("SupportCardAction"), Content = Row(sign, title, about, isButton: true) };
        AutomationProperties.SetName(card, title);
        AutomationProperties.SetHelpText(card, about);
        card.Click += (_, _) => opens();
        page.Children.Add(card);
        if (TabOf(page) is { } tab)
            _index.Add((tab, card, _section, title, about));
    }

    private Grid Row(object? sign, string title, string about, bool isButton = false)
    {
        var row = new Grid();
        if (!isButton)
            row.Style = Styled("SettingRow");
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        if (sign is not null)
            row.Children.Add(new Border { Style = Styled("SettingIconFrame"), Child = sign as UIElement ?? new TextBlock { Text = (string)sign, Style = Styled("SettingIconGlyph") } });
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        texts.Children.Add(new TextBlock { Text = title, Style = Styled("SettingTitle") });
        if (about.Length > 0)
            texts.Children.Add(new TextBlock { Text = about, Style = Styled("SettingDescription") });
        Grid.SetColumn(texts, 1);
        row.Children.Add(texts);
        return row;
    }

    /// <summary>The line under the title of a card, for one that changes.</summary>
    private static TextBlock About(Border card) => ((StackPanel)((Grid)card.Child!).Children.OfType<StackPanel>().First()).Children.OfType<TextBlock>().Last();
    private static TextBlock TitleOf(Border card) => ((StackPanel)((Grid)card.Child!).Children.OfType<StackPanel>().First()).Children.OfType<TextBlock>().First();

    private RadioButton? TabOf(Panel page) => Pages.FirstOrDefault(one => ReferenceEquals(one.Page.Content, page)).Tab;

    private Wpf.Ui.Controls.ToggleSwitch Switch(bool isOn, Action<bool> changed)
    {
        var toggle = Toggles.New(isOn);
        RoutedEventHandler happened = (_, _) =>
        {
            changed(toggle.IsChecked == true);
            Save();
        };
        toggle.Checked += happened;
        toggle.Unchecked += happened;
        return toggle;
    }

    private ComboBox Choice<T>(IEnumerable<(T Value, string Name)> choices, T current, Action<T> changed)
    {
        var all = choices.ToList();
        var box = new ComboBox { Style = (Style)FindResource(typeof(ComboBox)) };
        foreach (var (_, name) in all)
            box.Items.Add(new ComboBoxItem { Content = name });
        box.SelectedIndex = Math.Max(0, all.FindIndex(choice => EqualityComparer<T>.Default.Equals(choice.Value, current)));
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedIndex < 0)
                return;
            changed(all[box.SelectedIndex].Value);
            Save();
        };
        return box;
    }

    private System.Windows.Controls.Button Press(string name, Action clicked)
    {
        var button = new System.Windows.Controls.Button { Content = name, Style = (Style)FindResource(typeof(System.Windows.Controls.Button)) };
        button.Click += (_, _) => clicked();
        return button;
    }

    private static void OpenAddress(string address)
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(address) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppDiagnostics.LogError("settings.open-address", ex);
        }
    }
}
