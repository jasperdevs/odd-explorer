using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using OddExplorer.Engine;
using OddExplorer.Files;
using OddExplorer.Services;
using OddExplorer.UI;
using OddSnap.Native;
using OddSnap.UI;
using Button = Wpf.Ui.Controls.Button;
using ControlAppearance = Wpf.Ui.Controls.ControlAppearance;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using MenuItem = System.Windows.Controls.MenuItem;
using TextBox = System.Windows.Controls.TextBox;

namespace OddExplorer.Explorer;

/// <summary>The window: tabs, the way to the folder, the search, the places, the files, and what is known about the chosen one.</summary>
internal sealed partial class ExplorerWindow : Window, ICommandsHost
{
    private readonly List<Tab> _tabs = [];
    private readonly List<SavedTab> _closedTabs = [];
    private readonly TabStrip _strip = new();
    private readonly Grid _content = new(), _middle = new(), _sides = new();
    private readonly AddressBar _address = new();
    private readonly TextBox _search = new() { FontSize = Sizes.Text, BorderThickness = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent, Padding = new Thickness(4, 0, 4, 0), MinHeight = 0, Height = 30, VerticalContentAlignment = VerticalAlignment.Center, FocusVisualStyle = null };
    private readonly TextBlock _hintSize = new() { FontSize = Sizes.Text };
    private readonly TextBlock _searchHint = new() { FontSize = Sizes.Text, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(7, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button _back, _forward, _up, _clearSearch, _viewButton, _sortButton, _split, _details, _undoLast, _copyCommand;
    private string? _command;

    /// <summary>For tests: "Copy as command" when it is offered.</summary>
    internal bool OffersUndo => _undoLast.Visibility == Visibility.Visible;
    internal Button? CopyCommand => _copyCommand.Visibility == Visibility.Visible ? _copyCommand : null;
    private readonly Sidebar _sidebar;
    private readonly DetailsPane _detailsPane = new();
    private readonly Splitter _sidebarSplitter, _detailsSplitter;
    private readonly FilterBar _filters;
    private readonly JobsPanel _jobs;
    private readonly TextBlock _status = new() { FontSize = Sizes.SmallText, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _said = new() { FontSize = Sizes.SmallText, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(16, 0, 0, 0) };
    private readonly DispatcherTimer _unsay = new() { Interval = TimeSpan.FromSeconds(8) };
    private readonly Commands _commands;
    private readonly ItemMenu _menu;
    private readonly Border _border;
    private readonly HashSet<Question> _asked = [];
    private double _before;
    private Tab _tab = null!;
    private QuickPreview? _quick;
    private bool _showsSearch, _asking, _byMouse;

    public ExplorerWindow(Workspace space, IReadOnlyList<Location>? start = null)
    {
        Space = space;
        var settings = space.Explorer;
        Title = "OddExplorer";
        Width = Math.Max(520, settings.Width);
        Height = Math.Max(360, settings.Height);
        MinWidth = 480;
        MinHeight = 320;
        ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (start is null && settings is { Left: { } wasLeft, Top: { } wasTop })
            GoWhereItWas(wasLeft, wasTop);
        SetResourceReference(FontFamilyProperty, "UiFontFamily");
        SetResourceReference(ForegroundProperty, "TextFillColorPrimaryBrush");
        SetResourceReference(BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        TopOfWindow.Use(this);

        _commands = new Commands(this, space);
        _menu = new ItemMenu(this, _commands);
        _back = SearchWindow.IconButton("\uE72B", "Back", () => Active.Back(), OperatingSystem.IsMacOS() ? "Ctrl+[" : "Alt+Left");
        _forward = SearchWindow.IconButton("\uE72A", "Forward", () => Active.Forward(), OperatingSystem.IsMacOS() ? "Ctrl+]" : "Alt+Right");
        _up = SearchWindow.IconButton("\uE74A", "Up", () => Active.Up(), OperatingSystem.IsMacOS() ? "Ctrl+Up" : "Alt+Up");
        ShowsPast(_back, forward: false);
        ShowsPast(_forward, forward: true);
        _clearSearch = SearchWindow.IconButton(Icons.Close, "Clear", () => { LeaveSearch(); Active.FocusItems(); });
        _viewButton = SearchWindow.IconButton("\uE8FD", "View", ShowViewMenu);
        _sortButton = SearchWindow.IconButton(Icons.Sort, "Sort", () => Below(_sortButton!, [.. SortEntries(Active), new Separator(), GroupMenu(Active)]));
        _split = SearchWindow.IconButton("\uE746", "Side by side", ToggleSplit, "F9");
        _details = SearchWindow.IconButton("\uE90D", "Preview", ToggleDetails, OperatingSystem.IsMacOS() ? "Ctrl+Shift+P" : "Alt+P");
        _undoLast = new Button { Content = Words.T("Undo"), Appearance = ControlAppearance.Transparent, BorderThickness = new Thickness(0), Height = 22, MinWidth = 0, Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(4, 0, 0, 0), FontSize = Sizes.SmallText, FontWeight = FontWeights.SemiBold, Visibility = Visibility.Collapsed };
        _undoLast.Click += (_, _) => TakeBack();
        _copyCommand = new Button { Content = Words.T("Copy as command"), Appearance = ControlAppearance.Transparent, BorderThickness = new Thickness(0), Height = 22, MinWidth = 0, Padding = new Thickness(8, 0, 8, 0), FontSize = Sizes.SmallText, Visibility = Visibility.Collapsed };
        _copyCommand.Click += (_, _) =>
        {
            FileClipboard.Current.PutText(_command!);
            Say(Words.T("Copied the command"), canUndo: true);
        };
        _filters = new FilterBar(space.Settings.Settings);
        _filters.Changed += filters => { if (Active.Place is { Kind: PageKind.Search } place) Active.Go(place with { Filters = filters }); };
        _sidebar = new Sidebar(space);
        _sidebarSplitter = new Splitter("Width of the places", () => _before = settings.SidebarWidth, (by, done) => { settings.SidebarWidth = (int)Math.Clamp(_before + by, 140, 420); LayOutMiddle(); if (done) space.Settings.Save(); });
        _detailsSplitter = new Splitter("Width of the preview", () => _before = settings.PreviewWidth, (by, done) => { settings.PreviewWidth = (int)Math.Clamp(_before - by, 200, 640); LayOutMiddle(); if (done) space.Settings.Save(); });
        _jobs = new JobsPanel(space.Jobs, space.Arrivals);
        _jobs.Asked += Ask;

        var rows = new Grid();
        rows.RowDefinitions.Add(new RowDefinition { Height = new GridLength(TopOfWindow.Height) });
        rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rows.RowDefinitions.Add(new RowDefinition());
        rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var top = new Border { Child = _strip };
        top.SetResourceReference(Border.BackgroundProperty, TopOfWindow.IsDarker ? "SolidBackgroundFillColorBaseAltBrush" : "SubtleFillColorSecondaryBrush");
        Put(top, 0);
        Put(BuildBar(), 1);
        Put(_middle, 2);
        Put(BuildStatus(), 3);
        // Where it is the left side of the window, the sidebar goes from the top to the bottom. Otherwise it is below the tabs.
        _sides.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _sides.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _sides.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(rows, 2);
        _sides.Children.Add(rows);
        _border = new Border { Child = _sides };
        Content = _border;
        LayOutMiddle();
        ConnectParts();

        var places = start is { Count: > 0 } ? [.. start.Select(place => new SavedTab(place.Saved))]
            : settings.KeepTabs && settings.Tabs.Count > 0 ? settings.Tabs : [new SavedTab("home:")];
        foreach (var saved in places.Take(50))
            _tabs.Add(NewTab(Location.FromSaved(saved.Left), saved.Right is { } right ? Location.FromSaved(right) : null));
        Choose(start is { Count: > 0 } ? 0 : Math.Clamp(settings.CurrentTab, 0, _tabs.Count - 1));

        PreviewKeyDown += (_, _) => _byMouse = false;
        PreviewMouseLeftButtonUp += (_, _) => GiveKeysToFiles();
        LostKeyboardFocus += (_, _) => GiveKeysToFiles();
        GotKeyboardFocus += (_, _) => GiveKeysToFiles(); // from a menu that was closed
        ItemMenu.Closed += MenuClosed; // on Linux nobody has the keyboard then
        Activated += (_, _) => GiveKeysToFiles();
        PreviewKeyDown += Pressed;
        PreviewMouseDown += (_, e) =>
        {
            _byMouse = true;
            // The buttons on the side of the mouse.
            if (e.ChangedButton is System.Windows.Input.MouseButton.XButton1 or System.Windows.Input.MouseButton.XButton2)
            {
                e.Handled = true;
                if (e.ChangedButton == System.Windows.Input.MouseButton.XButton1)
                    Active.Back();
                else
                    Active.Forward();
            }
        };
        _unsay.Tick += (_, _) => { _unsay.Stop(); _said.Text = ""; _undoLast.Visibility = _copyCommand.Visibility = Visibility.Collapsed; };
        space.Finder.StatusChanged += EngineChanged;
        space.SettingsChanged += LayOutMiddle;
        Places.Changed += PlacesChanged;
        Shell.Phones.Current.Changed += PlacesChanged;
        UiScale.Changed += Scale;
        Scale(UiScale.Current);
        if (settings.IsMaximized && start is null)
            Loaded += (_, _) => WindowState = WindowState.Maximized;
        Loaded += (_, _) => Active.FocusItems();
        Closing += (_, _) => Remember();
        Closed += (_, _) =>
        {
            ItemMenu.Closed -= MenuClosed;
            space.Finder.StatusChanged -= EngineChanged;
            space.SettingsChanged -= LayOutMiddle;
            Places.Changed -= PlacesChanged;
            Shell.Phones.Current.Changed -= PlacesChanged;
            UiScale.Changed -= Scale;
            _unsay.Stop();
            _jobs.Close();
            _detailsPane.Close();
            _sidebar.Close();
            foreach (var tab in _tabs)
                tab.Close();
        };

        void Put(UIElement part, int row)
        {
            Grid.SetRow(part, row);
            rows.Children.Add(part);
        }
    }

    /// <summary>Opens it with everything in it: the places and the files. When those need longer, it does not wait for them.</summary>
    public void ShowWhenFilled()
    {
        var pane = Active;
        var late = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        late.Tick += (_, _) => Open();
        _sidebar.DrivesRead += Look;
        pane.StateChanged += Look;
        Closed += (_, _) => Stop();
        late.Start();
        Look();

        void Look()
        {
            if (_sidebar.IsBuilt && !pane.IsLate)
                Open();
        }

        void Stop()
        {
            late.Stop();
            _sidebar.DrivesRead -= Look;
            pane.StateChanged -= Look;
        }

        void Open()
        {
            if (!late.IsEnabled)
                return;
            Stop();
            Show();
            Activate();
        }
    }

    public Workspace Space { get; }
    public nint Handle => new WindowInteropHelper(this).Handle;
    public Pane Active => _tab.Active;
    public Pane? Other => _tab.Other;
    public bool HasTwoSides => _tab.Other is not null;
    internal IReadOnlyList<Tab> Tabs => _tabs;
    internal AddressBar Address => _address;
    internal DetailsPane Details => _detailsPane;
    internal TextBox SearchBox => _search;
    internal string SearchHint => _searchHint.Text;
    internal Commands Commands => _commands;
    internal JobsPanel Jobs => _jobs;
    internal Sidebar Sidebar => _sidebar;
    internal QuickPreview? Quick => _quick;
    internal string Status => _status.Text;
    internal string Said => _said.Text;
    internal TabStrip Strip => _strip;

    public event Action? SettingsRequested;
    public event Action? InsideFilesRequested;
    /// <summary>With one folder or two beside each other, and where on the screen when it was pulled there.</summary>
    public event Action<Location, Location?, System.Windows.Point?, Tab?>? NewWindowRequested;
    public event Action<SpacePage, string?>? SpaceRequested;

    /// <summary>What takes the room in this folder.</summary>
    public void ShowSpace(string folder) => SpaceRequested?.Invoke(SpacePage.Files, folder);

    private void Scale(double scale)
    {
        UiScale.ApplyToWindow(this, _border, scaleWindowBounds: false);
        TopOfWindow.Scale(this);
        (MinWidth, MinHeight) = (Math.Max(480, 420 * scale), Math.Max(320, 240 * scale));
        LayOutMiddle();
    }

    /// <summary>To the place on the screen that it had the last time, in pixels. That screen can be gone, or have another size now.</summary>
    private void GoWhereItWas(int left, int top)
    {
        var bar = new System.Drawing.Rectangle(left + 60, top + 8, 200, 24);
        if (System.Windows.Forms.Screen.AllScreens.FirstOrDefault(screen => screen.WorkingArea.IntersectsWith(bar)) is not { } screen)
            return;
        WindowStartupLocation = WindowStartupLocation.Manual;
        WindowPlacement.PlaceWhileOpening(this, () =>
        {
            // By now somebody else can have given it a place, as for a tab that became a window.
            var room = WindowPlacement.MoveTo(this, screen.WorkingArea);
            var at = WindowPlacement.ToUnitsOf(this, new System.Drawing.Rectangle(left, top, 1, 1));
            WindowPlacement.Put(this, Math.Clamp(at.Left, room.Left - 8, Math.Max(room.Left, room.Right - Width) + 8), Math.Clamp(at.Top, room.Top, Math.Max(room.Top, room.Bottom - Height) + 8));
        });
    }

    // What it is made of

    private ColumnDefinition _searchColumn = null!;

    private Grid BuildBar()
    {
        var bar = new Grid { Margin = new Thickness(8, 8, 8, 8) };
        foreach (var width in (GridLength[])[GridLength.Auto, new(3, GridUnitType.Star), new(1, GridUnitType.Star), GridLength.Auto])
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        bar.ColumnDefinitions[2].MinWidth = 140;
        _searchColumn = bar.ColumnDefinitions[2];
        bar.ColumnDefinitions[2].MaxWidth = 320;
        var box = new Border { Height = Sizes.ControlHeight, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), Margin = new Thickness(8, 0, 4, 0) };
        box.SetResourceReference(Border.BackgroundProperty, "ControlFillColorDefaultBrush");
        box.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        var glass = Icons.Of(Icons.Search, Sizes.TextIcon);
        glass.Margin = new Thickness(9, 0, 3, 0);
        foreach (var text in (TextBlock[])[glass, _searchHint])
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
        _search.SetResourceReference(ForegroundProperty, "TextFillColorPrimaryBrush");
        _search.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.CaretBrushProperty, "TextFillColorPrimaryBrush");
        SearchWindow.TakeFrameAway(_search);
        LocalizationService.SetSkipContentLocalization(_search, true);
        AutomationProperties.SetName(_search, Words.T("Search"));
        _clearSearch.Width = _clearSearch.MinWidth = _clearSearch.Height = 24;
        ((TextBlock)_clearSearch.Content).FontSize = 10;
        _clearSearch.Visibility = Visibility.Collapsed;
        var inside = new DockPanel();
        DockPanel.SetDock(_clearSearch, Dock.Right);
        inside.Children.Add(glass);
        inside.Children.Add(_clearSearch);
        inside.Children.Add(new Grid { Children = { _searchHint, _search } });
        DockPanel.SetDock(glass, Dock.Left);
        box.Child = inside;
        _search.GotKeyboardFocus += (_, _) => box.SetResourceReference(Border.BorderBrushProperty, "AccentFillColorDefaultBrush");
        _search.LostKeyboardFocus += (_, _) => box.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");

        var go = WindowParts.Row(2, _back, _forward, _up);
        go.Margin = new Thickness(0, 0, 8, 0);
        Button more = null!;
        more = SearchWindow.IconButton(Icons.More, "More", () => ShowMainMenu(more));
        var tools = WindowParts.Row(2, _viewButton, _sortButton, _split, _details, more);
        Grid.SetColumn(_address, 1);
        Grid.SetColumn(box, 2);
        Grid.SetColumn(tools, 3);
        foreach (UIElement part in (UIElement[])[go, _address, box, tools])
            bar.Children.Add(part);
        return bar;
    }

    private DockPanel BuildStatus()
    {
        _status.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        _said.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        LocalizationService.SetSkipContentLocalization(_status, true);
        LocalizationService.SetSkipContentLocalization(_said, true);
        AutomationProperties.SetLiveSetting(_said, AutomationLiveSetting.Polite);
        return new DockPanel { Height = 28, Margin = new Thickness(16, 0, 12, 0), Children = { _status, _said, _undoLast, _copyCommand }, LastChildFill = false };
    }

    /// <summary>In a narrow window the files need the room more than what is beside them.</summary>
    private void LayOutMiddle()
    {
        var settings = Space.Explorer;
        double width = (ActualWidth > 0 ? ActualWidth : Width) / UiScale.Current;
        bool sidebar = settings.ShowSidebar && width >= 620, details = settings.ShowPreview && width >= 760;
        if (_middle.Children.Count == 0)
        {
            for (int i = 0; i < 5; i++)
                _middle.ColumnDefinitions.Add(new ColumnDefinition { Width = i == 2 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            _middle.ColumnDefinitions[2].MinWidth = 200;
            var files = new DockPanel();
            DockPanel.SetDock(_filters, Dock.Top);
            files.Children.Add(_filters);
            files.Children.Add(_content);
            var beside = TopOfWindow.HasTallSidebar ? _sides : _middle;
            beside.Children.Add(_sidebar);
            beside.Children.Add(_sidebarSplitter);
            Grid.SetColumn(_sidebarSplitter, 1);
            TopOfWindow.Ground(_sidebar, _sidebarSplitter);
            Put(files, 2);
            Put(_detailsSplitter, 3);
            Put(_detailsPane, 4);
            Put(_jobs, 2);
            System.Windows.Controls.Panel.SetZIndex(_jobs, 10);
            SizeChanged += (_, _) => LayOutMiddle();
        }

        // What is in a menu too makes room for the address.
        double room = width - (sidebar ? settings.SidebarWidth : 0);
        _searchColumn.MinWidth = room >= 560 ? 140 : 100;
        _jobs.Width = Math.Clamp(width - (sidebar ? settings.SidebarWidth : 0) - (details ? settings.PreviewWidth : 0) - 32, 200, 380);
        _sortButton.Visibility = _split.Visibility = _details.Visibility = room >= 560 ? Visibility.Visible : Visibility.Collapsed;
        _sidebar.Visibility = _sidebarSplitter.Visibility = sidebar ? Visibility.Visible : Visibility.Collapsed;
        bool showed = _detailsPane.Visibility == Visibility.Visible;
        _detailsPane.Visibility = _detailsSplitter.Visibility = details ? Visibility.Visible : Visibility.Collapsed;
        _sidebar.Width = settings.SidebarWidth - _sidebar.Margin.Left - _sidebar.Margin.Right;
        // The buttons of the window are on the sidebar when it is there.
        _strip.Margin = new Thickness(sidebar && TopOfWindow.HasTallSidebar ? 8 : TopOfWindow.Left, 0, TopOfWindow.Right, 0);
        _detailsPane.Width = settings.PreviewWidth;
        if (details && !showed && _tab is not null)
            _detailsPane.Show(Active.Chosen, WordsAround());

        void Put(UIElement part, int column)
        {
            Grid.SetColumn(part, column);
            _middle.Children.Add(part);
        }
    }

    private void ConnectParts()
    {
        _strip.Chosen += Choose;
        _strip.Closed += CloseTab;
        _strip.FolderOf = index => index < _tabs.Count ? _tabs[index].Active.Folder : null;
        _strip.Dropped += (index, folder, files, wish) => LetGo(_tabs[index].Active, folder, files, wish);
        _strip.Added += () => AddTab(Location.Home);
        _strip.Moved += (from, to) =>
        {
            var tab = _tabs[from];
            _tabs.RemoveAt(from);
            _tabs.Insert(to, tab);
            ShowTabs();
        };
        _strip.MenuRequested += (index, from) =>
        {
            var tab = _tabs[index];
            Below(from,
                ItemMenu.Entry("New tab", () => AddTab(Location.Home), "Ctrl+T"),
                ItemMenu.Entry("Duplicate tab", () => AddTab(tab.Active.Place)),
                ItemMenu.Entry("Move to a new window", () => MoveToWindow(tab, null), isEnabled: _tabs.Count > 1),
                ItemMenu.Entry("Open a closed tab again", ReopenTab, "Ctrl+Shift+T", _closedTabs.Count > 0),
                new Separator(),
                ItemMenu.Entry("Close tab", () => CloseTab(_tabs.IndexOf(tab)), "Ctrl+W"),
                ItemMenu.Entry("Close the other tabs", () => { foreach (var other in _tabs.Where(one => one != tab).ToList()) CloseTab(_tabs.IndexOf(other)); }, isEnabled: _tabs.Count > 1));
        };
        _strip.AllRequested += from => Below(from, [.. _tabs.Select((tab, index) =>
        {
            var entry = ItemMenu.OneOf("", tab == _tab, () => Choose(_tabs.IndexOf(tab)));
            entry.Header = new TextBlock { Text = tab.Active.Place.Title, MaxWidth = 360, TextTrimming = TextTrimming.CharacterEllipsis };
            LocalizationService.SetSkipContentLocalization(entry, true);
            AutomationProperties.SetName(entry, tab.Active.Place.Title);
            return entry;
        })]);
        _strip.TornOff += index =>
        {
            // Under the mouse, so that it looks as if the tab was let go there.
            var at = PointToScreen(System.Windows.Input.Mouse.GetPosition(this));
            var scale = System.Windows.Media.VisualTreeHelper.GetDpi(this);
            MoveToWindow(_tabs[index], new System.Windows.Point(at.X / scale.DpiScaleX - 120, at.Y / scale.DpiScaleY - 20));
        };
        _sidebar.Requested += place => { Active.Go(place); Active.FocusItems(); };
        _sidebar.ElsewhereRequested += place => AddTab(place, inBack: true);
        _sidebar.Dropped += (folder, files, wish) => LetGo(Active, folder, files, wish);
        _sidebar.Trashed += files => Follow(Space.Jobs.Delete(files));
        _sidebar.FavoriteChanged += SetFavorite;
        _sidebar.EmptyRequested += EmptyTrash;
        _sidebar.Said += sentence => Say(sentence);
        _sidebar.DrivesRead += PlaceChanged;
        _address.Requested += place => { Active.Go(place); Active.FocusItems(); };
        _address.ElsewhereRequested += place => AddTab(place, inBack: true);
        _address.FileRequested += path => Active.Go(Location.Folder(Path.GetDirectoryName(path)!), [Path.GetFileName(path)]);
        _address.SearchRequested += words => { _search.Text = words; _search.Focus(); };
        _address.Missing += (typed, folder) =>
        {
            Say(Words.T("There is no {0}", folder));
            _address.StartTyping(typed);
        };
        _address.CopyRequested += path =>
        {
            FileClipboard.Current.PutText(path);
            Say(Words.T("Copied the path"));
        };
        _address.TerminalRequested += folder => _commands.Terminal(folder);
        _address.Dropped += (folder, files, wish) => LetGo(Active, folder, files, wish);
        _address.Left += () => Active.FocusItems();
        _search.TextChanged += (_, _) => SearchTyped();
        _search.SizeChanged += (_, _) => FitSearchHint();
        _search.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape)
            {
                e.Handled = true;
                LeaveSearch();
                Active.FocusItems();
            }
            else if (e.Key is System.Windows.Input.Key.Down or System.Windows.Input.Key.Enter)
            {
                e.Handled = true;
                var items = Active.Items;
                if (Active.IsLate)
                {
                    // What stands there is not the answer to what was typed.
                    if (e.Key == System.Windows.Input.Key.Enter)
                        Active.OpenFirstWhenThere();
                    return;
                }

                if (items.Count == 0)
                    return;
                if (items.Chosen.Count == 0)
                    items.Select([items.Items[0]]);
                if (e.Key == System.Windows.Input.Key.Enter)
                    items.OpenChosen(elsewhere: false);
                else
                    Active.FocusItems();
            }
        };
    }

    private void Prepare(Pane pane)
    {
        pane.PlaceChanged += () => { if (_tab is not null && IsShown(pane)) PlaceChanged(); };
        pane.SelectionChanged += () => { if (_tab is not null && IsShown(pane)) SelectionChanged(); };
        pane.StateChanged += () => { if (_tab is not null && IsShown(pane)) { ShowStatus(); ShowButtons(); } };
        pane.ElsewhereRequested += place => AddTab(place, inBack: true);
        pane.ShowRequested += item =>
        {
            AddTab(Location.Folder(item.Folder));
            Active.SelectWhenThere([item.Name]);
        };
        pane.Asks = (title, message, answer) => Ask(title, message, answer, danger: false);
        pane.DragGivenUp += () => Choose(_tabs.FindIndex(tab => tab.Panes.Contains(pane))); // held over a tab, another one opened
        pane.InsideFilesRequested += () => InsideFilesRequested?.Invoke();
        pane.MenuRequested += beside => _menu.Open(pane, beside);
        pane.PreviewRequested += ShowQuickPreview;
        pane.RenameRequested += _commands.Rename;
        pane.AddToZipRequested += (zip, files) => _commands.AddToZip(pane, zip, files);
        pane.OpenWithRequested += (program, files) => _commands.OpenWith(pane, program, files);
        pane.PutBackRequested += () => RestoreTrashed(pane, pane.Chosen);
        pane.EmptyRequested += () => EmptyTrash(pane);
        pane.ExtractRequested += () => { pane.FocusItems(); _commands.ExtractAll(); };
        pane.Dropped += (folder, files, wish) => LetGo(pane, folder, files, wish);
        pane.Renamed += (items, item, name) => _commands.RenameTo(pane, items, item, name);
        pane.Failed += sentence => Say(sentence);
        bool IsShown(Pane one) => _tab.Active == one;
    }

    private void LetGo(Pane pane, string folder, IReadOnlyList<string> files, DropWish wish)
    {
        if (wish != DropWish.Ask)
        {
            _commands.Drop(pane, folder, files, wish);
            return;
        }

        // After dragging with the right button.
        bool isLent = ItemsView.IsLent;
        var menu = ItemMenu.New();
        menu.Items.Add(ItemMenu.Entry("Copy here", () => _commands.Drop(pane, folder, files, DropWish.Copy)));
        if (!isLent)
            menu.Items.Add(ItemMenu.Entry("Move here", () => _commands.Drop(pane, folder, files, DropWish.Move)));
        if (files is not Packed)
            menu.Items.Add(ItemMenu.Entry("Link here", () => _commands.Drop(pane, folder, files, DropWish.Link)));
        menu.Items.Add(new Separator());
        menu.Items.Add(ItemMenu.Entry("Cancel"));
        menu.PlacementTarget = pane.IsLoaded ? pane : Active; // the one of a tab behind this one is not in the window
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    // Tabs

    private Tab NewTab(Location place, Location? beside = null)
    {
        var tab = new Tab(Space, Prepare, place, beside);
        tab.ActiveChanged += () => { if (tab == _tab) { PlaceChanged(); SelectionChanged(); } };
        return tab;
    }

    /// <param name="inBack">From the middle button: it waits there, and what someone looks at stays.</param>
    public void AddTab(Location place, bool inBack = false)
    {
        int at = _tabs.IndexOf(_tab) + 1;
        _tabs.Insert(at, NewTab(place));
        if (inBack)
            ShowTabs();
        else
            Choose(at);
    }

    internal void Choose(int index)
    {
        if (index < 0 || index >= _tabs.Count)
            return;
        _tab = _tabs[index];
        _content.Children.Clear();
        _content.Children.Add(_tab);
        ShowTabs();
        PlaceChanged();
        SelectionChanged();
        if (IsLoaded)
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () => Active.FocusItems());
    }

    internal void CloseTab(int index)
    {
        if (index < 0 || index >= _tabs.Count)
            return;
        if (_tabs.Count == 1)
        {
            Close();
            return;
        }

        var tab = _tabs[index];
        _closedTabs.Add(tab.Saved);
        _tabs.RemoveAt(index);
        if (tab == _tab)
            Choose(Math.Min(index, _tabs.Count - 1));
        else
            ShowTabs();
        tab.Close();
    }

    internal void MoveToWindow(Tab tab, System.Windows.Point? at)
    {
        if (_tabs.Count < 2)
            return;
        var saved = tab.Saved;
        foreach (var pane in tab.Panes)
            pane.Remember();
        CloseTab(_tabs.IndexOf(tab));
        _closedTabs.RemoveAt(_closedTabs.Count - 1); // it is still open, only somewhere else
        NewWindowRequested?.Invoke(Location.FromSaved(saved.Left), saved.Right is { } right ? Location.FromSaved(right) : null, at, tab);
    }

    /// <summary>A tab that became this window keeps the way back, and what was chosen in it.</summary>
    public void TakePast(Tab tab)
    {
        foreach (var (mine, other) in _tab.Panes.Zip(tab.Panes))
            mine.TakePast(other);
        PlaceChanged();
    }

    public void OpenElsewhere(Location place) => NewWindowRequested?.Invoke(place, null, null, null);

    /// <summary>As in Explorer: another window of the same folder.</summary>
    private void NewWindow() => OpenElsewhere(Active.Place.Kind == PageKind.Search ? Location.Home : Active.Place);

    /// <summary>The places before, with the right button or when Back is held for a moment.</summary>
    private void ShowsPast(Button button, bool forward)
    {
        var held = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        held.Tick += (_, _) => { held.Stop(); if (button.IsMouseOver) Open(); };
        button.PreviewMouseLeftButtonDown += (_, _) => held.Start();
        button.PreviewMouseLeftButtonUp += (_, _) => held.Stop();
        button.MouseLeave += (_, _) => held.Stop();
        button.MouseRightButtonUp += (_, e) => { e.Handled = true; Open(); };

        void Open()
        {
            var pane = Active;
            var places = pane.Past(forward);
            if (places.Count > 0)
                Below(button, [.. places.Take(20).Select(one => ItemMenu.Named(one.Place.Title, () => pane.Step(one.Steps)))]);
        }
    }

    internal void ReopenTab()
    {
        if (_closedTabs.Count == 0)
            return;
        var saved = _closedTabs[^1];
        _closedTabs.RemoveAt(_closedTabs.Count - 1);
        _tabs.Add(NewTab(Location.FromSaved(saved.Left), saved.Right is { } right ? Location.FromSaved(right) : null));
        Choose(_tabs.Count - 1);
    }

    private Func<string, string?>? WordsAround() => Active is { IsForWords: true, Place.Query: { } query } && (QueryParser.Parse(query).Content ?? query.Trim()) is { Length: >= 3 } words
        ? path => Space.Finder.Engine.GetExcerpt(path, words)
        : null;

    private void ShowTabs() => _strip.Show([.. _tabs.Select(tab => tab.Active.Place.Title)], _tabs.IndexOf(_tab));

    public void OpenBeside(Location place)
    {
        _tab.Split(place);
        PlaceChanged();
    }

    private void ToggleSplit()
    {
        if (_tab.Other is { } other)
            _tab.Close(other);
        else
            _tab.Split(Active.Place.Kind == PageKind.Search ? Location.Home : Active.Place);
        PlaceChanged();
    }

    private static bool s_hasRemembered;

    private void Remember()
    {
        var settings = Space.Explorer;
        // The window that is closed last is the one that comes back. But a new one in which nothing was opened does not take the
        // place of the tabs that somebody had in another window before.
        bool isUnused = _tabs is [{ Saved: { Left: "home:", Right: null } }];
        if (!isUnused || !s_hasRemembered)
        {
            settings.Tabs = [.. _tabs.Select(tab => tab.Saved)];
            settings.CurrentTab = _tabs.IndexOf(_tab);
            s_hasRemembered = true;
        }

        settings.IsMaximized = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal && ActualWidth > 0)
        {
            (settings.Width, settings.Height) = (ActualWidth, ActualHeight);
            if (User32.GetWindowRect(new System.Windows.Interop.WindowInteropHelper(this).Handle, out var at))
                (settings.Left, settings.Top) = (at.Left, at.Top);
        }

        Space.Settings.Save();
    }

    /// <summary>After a crash or when the power goes, the tabs are there again too.</summary>
    private void RememberTabs()
    {
        var settings = Space.Explorer;
        if (!IsLoaded || _tabs is [{ Saved: { Left: "home:", Right: null } }])
            return;
        List<SavedTab> tabs = [.. _tabs.Select(tab => tab.Saved)];
        int current = _tabs.IndexOf(_tab);
        if (settings.CurrentTab == current && settings.Tabs.SequenceEqual(tabs))
            return;
        (settings.Tabs, settings.CurrentTab, s_hasRemembered) = (tabs, current, true);
        Space.Settings.Save();
    }

    // Showing what is going on

    private void PlaceChanged()
    {
        RememberTabs();
        var place = Active.Place;
        // It was about the folder before. What can be undone stays: that is still the last thing that happened.
        if (_canTake is null && _canGive is null && _said.Text.Length > 0 && !place.Equals(_saidAt))
            _said.Text = "";
        Title = place.Title + " - OddExplorer";
        _address.Show(place.Kind == PageKind.Search && place.Filters?.Folder is { } within ? Location.Folder(within) : place);
        _sidebar.Show(place);
        ShowTabs();
        _showsSearch = true;
        if (place.Kind != PageKind.Search)
            _search.Text = "";
        else if (_search.Text != place.Query)
            _search.Text = place.Query;
        _showsSearch = false;
        ShowSearchBox();
        _filters.Visibility = place.Kind == PageKind.Search ? Visibility.Visible : Visibility.Collapsed;
        if (place.Kind == PageKind.Search)
            _filters.Show(place.Filters ?? new Filters(), place.Path);
        ShowButtons();
        ShowStatus();
        AskForRoom();
    }

    private string _room = "", _roomOf = "";
    private long _roomAsked;

    /// <summary>How much is free on the drive of this folder. Read beside the window: the drive may sleep, or be in another house.</summary>
    private void AskForRoom()
    {
        if (Active.Folder is not { } folder)
        {
            (_room, _roomOf) = ("", "");
            return;
        }

        if (!Finder.Same(_roomOf, folder) && !(_roomOf.Length > 0 && Commands.IsSameDrive(_roomOf, folder)))
            _room = "";
        else if (Environment.TickCount64 - _roomAsked < 3000)
            return;
        (_roomOf, _roomAsked) = (folder, Environment.TickCount64);
        Task.Run(() => Places.FreeAt(folder)).ContinueWith(free => Dispatcher.BeginInvoke(() =>
        {
            if (_roomOf != folder || !free.IsCompletedSuccessfully)
                return;
            _room = free.Result is { } bytes ? Words.T("{0} free", Words.Size(bytes)) : "";
            ShowStatus();
        }), TaskScheduler.Default);
    }

    private void ShowButtons()
    {
        _back.IsEnabled = Active.CanGoBack;
        _forward.IsEnabled = Active.CanGoForward;
        _up.IsEnabled = Active.Place.Parent is not null;
        _viewButton.IsEnabled = _sortButton.IsEnabled = Active.Place.Kind != PageKind.Home;
        ((TextBlock)_viewButton.Content).Text = GlyphOf(Active.View.View);
        _split.Appearance = HasTwoSides ? ControlAppearance.Secondary : ControlAppearance.Transparent;
        _details.Appearance = Space.Explorer.ShowPreview ? ControlAppearance.Secondary : ControlAppearance.Transparent;
        Marks.Outline(_split, HasTwoSides);
        Marks.Outline(_details, Space.Explorer.ShowPreview);
    }

    /// <summary>In the older icons of Windows 10 that one is a calendar.</summary>
    private static readonly string ColumnsGlyph = OperatingSystem.IsWindows() && !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) ? "\uE784" : "\uE8C0";

    private static string GlyphOf(ViewKind view) => view switch { ViewKind.Grid => "\uF0E2", ViewKind.List => "\uE71D", ViewKind.Columns => ColumnsGlyph, _ => "\uE8FD" };

    private void SelectionChanged()
    {
        ShowStatus();
        if (_detailsPane.Visibility == Visibility.Visible)
            _detailsPane.Show(Active.Chosen, WordsAround());
    }

    private void ShowStatus()
    {
        var pane = Active;
        var chosen = pane.Items.Chosen;
        int count = pane.Items.Count;
        var parts = new List<string>();
        if (pane.Place.Kind == PageKind.Search)
            parts.Add(pane.FoundText);
        else if (pane.Place.Kind != PageKind.Home && (pane.Place.Kind != PageKind.Folder || pane.Model.State != FolderState.Problem))
            parts.Add(pane.CanNarrow && pane.Model.Filter.Length > 0 ? Words.T("{0} of {1} items", Words.Number(count), Words.Number(pane.Model.Unfiltered)) : Words.Count(pane.CanNarrow ? Math.Max(count, pane.Model.Unfiltered) : count, "One item", "{0} items"));
        if (pane.FactsRead is { } read)
            parts.Add(Words.T("Reading the files to sort them: {0} %", read));
        if (chosen.Count > 0)
        {
            long size = chosen.Where(item => item.Size > 0).Sum(item => item.Size);
            parts.Add(Words.T("{0} selected", Words.Number(chosen.Count)) + (size > 0 ? ", " + Words.Size(size) : ""));
        }
        else if (pane.Folder is not null && pane.Model.Hidden > 0)
        {
            parts.Add(Words.T("{0} hidden", Words.Number(pane.Model.Hidden)));
        }

        if (chosen.Count == 0 && pane.Folder is not null && _room.Length > 0)
            parts.Add(_room);

        if (_isChecking)
            parts.Add(Words.T("Checking the copies"));
        var engine = Space.Finder.Engine.Status;
        if (engine.State is EngineState.Scanning)
            parts.Add(Words.T("Reading your files for the first time: {0} so far", Words.Number(Math.Max(engine.ScannedEntries, engine.Files + engine.Folders))));
        if (pane.IsForWords && InsideFiles.Reading(Space.Finder) is { } reading)
            parts.Add(reading);
        _status.Text = string.Join("   ", parts.Where(part => part.Length > 0));
    }

    private void EngineChanged(EngineStatus _) => ShowStatus();
    private void PlacesChanged() => Dispatcher.BeginInvoke(_sidebar.Refresh);

    /// <param name="command">What does the same in a terminal.</param>
    public void Say(string sentence, bool canUndo = false, string? command = null)
    {
        (_said.Text, _saidAt) = (sentence, Active.Place);
        _command = command is not null && Installation.CanHaveCommand && CopyAsCommand.Fits(command) ? command : null;
        _copyCommand.Visibility = _command is null ? Visibility.Collapsed : Visibility.Visible;
        (_canTake, _canGive) = (canUndo ? Space.Jobs.NextUndo : null, null);
        _undoLast.Content = Words.T("Undo");
        _undoLast.Visibility = _canTake is null ? Visibility.Collapsed : Visibility.Visible;
        _unsay.Stop();
        _unsay.Start();
    }

    private Location? _saidAt;

    /// <summary>What the button beside the sentence is about. It never takes back anything else.</summary>
    private UndoStep? _canTake, _canGive;

    internal void TakeBack()
    {
        if (_canTake is not null && _canTake == Space.Jobs.NextUndo)
            _commands.Undo(isSure: true);
        else if (_canGive is not null && _canGive == Space.Jobs.NextRedo)
            _commands.Redo(isSure: true);
        _undoLast.Visibility = Visibility.Collapsed;
    }

    /// <summary>For tests: nobody is there to click.</summary>
    internal bool? SaysYes { get; set; }
    internal static bool? EverybodySaysYes { get; set; }

    public bool Ask(string title, string message, string answer, bool danger)
    {
        if ((SaysYes ?? EverybodySaysYes) is { } said)
            return said;
        bool sure = ThemedConfirmDialog.Confirm(this, title, message, answer, "Cancel", danger);
        Activate();
        Active.FocusItems();
        return sure;
    }

    private bool _isChecking;

    /// <summary>Copies are there and can be used while they are still read back. Only when that takes a while it is said, below the files.</summary>
    private void FollowCheck(Job job)
    {
        if (!job.IsChecking)
            return;
        Task.Delay(1000).ContinueWith(_ => Dispatcher.BeginInvoke(Look), TaskScheduler.Default);
        job.Checked.ContinueWith(_ => Dispatcher.BeginInvoke(Look), TaskScheduler.Default);

        void Look()
        {
            _isChecking = Space.Jobs.All.Any(one => one.IsChecking);
            ShowStatus();
        }
    }

    public void Follow(Job job) => Follow(job, null);

    public void Follow(Job job, Func<string>? done)
    {
        _jobs.Update();
        // What was said before is about something else, like "is copied when you paste it" while it is being copied.
        if (_said.Text.Length > 0 && _canTake is null)
            _said.Text = "";
        job.Completion.ContinueWith(_ => Dispatcher.BeginInvoke(() =>
        {
            _roomAsked = 0;
            AskForRoom();
            FollowCheck(job);
            if (job.Problems.FirstOrDefault(problem => !problem.IsNote) is { } problem && job.Items <= 1)
                Say($"{Path.GetFileName(problem.Path)}: {JobsPanel.Why(problem)}");
            else if (job.FoundNothing)
                Say(Words.T("Something else was done meanwhile, so nothing was changed"));
            else if (job.Kind is JobKind.Undo or JobKind.Redo && job.TakenBack is null && job.State != JobState.Canceled)
                Say(Words.T("Nothing was changed")); // everything was skipped, and it can be tried again
            else if (job.State is JobState.Done or JobState.DoneWithProblems && done is not null)
                Say(job.Results.Count > 0 ? done() : JobsPanel.Done(job), canUndo: job.CanUndo);
            else if (job.Kind == JobKind.Undo && job.TakenBack is not null)
            {
                Say(JobsPanel.Done(job));
                if (Space.Jobs.NextRedo is { } redo)
                {
                    _canGive = redo;
                    _undoLast.Content = Words.T("Redo");
                    _undoLast.Visibility = Visibility.Visible;
                }
            }
            else if (job.State is JobState.Done or JobState.DoneWithProblems)
                Say(JobsPanel.Done(job), canUndo: job.CanUndo && job.Kind is not JobKind.New || job is { Kind: JobKind.Redo, TakenBack: not null }, job.HasChanged ? CopyAsCommand.Of(job.Kind, job.Sources, job.ToFolder) : null);
            else if (job.State == JobState.Canceled)
                Say(Words.T("Stopped"), canUndo: job.CanUndo);
        }), TaskScheduler.Default);
    }

    /// <summary>One question after the other, and only in one window when there are several.</summary>
    private void Ask(Job job, Question question)
    {
        if (_asking || !IsVisible || !_asked.Add(question) || OwnerOfQuestions is { } other && other != this && other.IsVisible)
            return;
        OwnerOfQuestions = this;
        _asking = true;
        Dispatcher.BeginInvoke(() =>
        {
            try
            {
                if (AnswerForTests is { } answer)
                    answer(question);
                else
                    new QuestionDialog(question, job.ToFolder, job.Kind) { Owner = this }.ShowDialog();
            }
            finally
            {
                _asking = false;
                OwnerOfQuestions = null;
                _jobs.Update();
            }
        });
    }

    private static ExplorerWindow? OwnerOfQuestions { get; set; }
    internal Action<Question>? AnswerForTests { get; set; }

    // Searching

    private void ShowSearchBox()
    {
        bool isEmpty = _search.Text.Length == 0;
        _searchHint.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
        _clearSearch.Visibility = isEmpty && Active.Place.Kind != PageKind.Search ? Visibility.Collapsed : Visibility.Visible;
        FitSearchHint();
    }

    private void SearchTyped()
    {
        ShowSearchBox();
        if (_showsSearch)
            return;
        string text = _search.Text;
        var place = Active.Place;
        if (place.Kind == PageKind.Search)
        {
            if (text.Length == 0)
                Active.Back();
            else
                Active.Go(place with { Query = text });
        }
        else if (text.Length > 0)
        {
            string folder = place.Kind == PageKind.Folder ? Active.Folder ?? place.Path : "";
            Active.Go(new Location(PageKind.Search, folder, text, new Filters { Folder = folder.Length > 0 ? folder : null }));
        }

        // Going somewhere gives the keyboard away, and someone is typing.
        if (!_search.IsKeyboardFocused && IsActive)
            _search.Focus();
    }

    private void LeaveSearch()
    {
        if (Active.Place.Kind == PageKind.Search && Active.CanGoBack)
            Active.Back();
        else
            _search.Text = "";
    }

    /// <summary>In a narrow box only "Search" stands there, and not a name that is cut off.</summary>
    private void FitSearchHint()
    {
        if (_tab is null)
            return;
        string whole = Active.Place.Kind == PageKind.Folder ? Words.T("Search in {0}", Active.Place.Title) : Words.T("Search everywhere");
        _hintSize.Text = whole;
        _hintSize.FontFamily = _searchHint.FontFamily;
        _hintSize.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        _searchHint.Text = _search.ActualWidth > 0 && _hintSize.DesiredSize.Width + 8 > _search.ActualWidth ? Words.T("Search") : whole;
    }

    /// <summary>And once more a moment later: the window can be the active one again only after its menu has gone.</summary>
    private void MenuClosed()
    {
        GiveKeysToFiles();
        Task.Delay(150).ContinueWith(_ => Dispatcher.BeginInvoke(GiveKeysToFiles), TaskScheduler.Default);
    }

    private bool _isGivingKeys;

    /// <summary>
    /// After a click on a button the arrow keys go on in the files, and so they do when what had the keyboard is gone, as a side that was
    /// closed. Who goes through the buttons with the Tab key stays there. A button that is still held keeps the keyboard: without it the click
    /// would come to nothing. When it is let go this is called again.
    /// </summary>
    private void GiveKeysToFiles()
    {
        if (_isGivingKeys)
            return;
        _isGivingKeys = true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () =>
        {
            _isGivingKeys = false;
            if (IsActive && _tab is not null && System.Windows.Input.Keyboard.FocusedElement is var has && (has is null || has == this || has is MenuItem or System.Windows.Controls.ContextMenu && !((UIElement)has).IsVisible || _byMouse && has is System.Windows.Controls.Primitives.ButtonBase { IsPressed: false, IsMouseCaptured: false } && IsKeyboardFocusWithin))
                Active.FocusItems();
        });
    }

    // Menus

    private void Below(UIElement from, params object[] items)
    {
        // The keyboard comes back to what had it. After a click with the mouse that is the files, not the button.
        if (_byMouse)
            Active.FocusItems();
        var menu = ItemMenu.New();
        foreach (object item in items)
            menu.Items.Add(item);
        menu.PlacementTarget = from;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private static MenuItem Choice(string name, bool isOn, Action chosen, string? key = null)
    {
        var item = ItemMenu.Entry(name, chosen, key);
        item.IsCheckable = true;
        item.IsChecked = isOn;
        return item;
    }

    /// <summary>The number that this view has in the explorer of the system: 6 in Windows, 2 in Finder.</summary>
    private static string? ViewKey(ViewKind view, int size = 0)
    {
        var found = Array.FindIndex(ViewKeys, one => one.View == view && (one.Size == size || one.Size == 0 || size == 0));
        return found < 0 ? null : OperatingSystem.IsWindows() ? $"Ctrl+Shift+{found + 1}" : $"Ctrl+{found + 1}";
    }

    private void ShowViewMenu()
    {
        var pane = Active;
        var view = pane.View;
        var items = new List<object>
        {
            ItemMenu.OneOf("Details", view.View == ViewKind.Details, () => pane.Use(view with { View = ViewKind.Details }), ViewKey(ViewKind.Details)),
            ItemMenu.OneOf("List", view.View == ViewKind.List, () => pane.Use(view with { View = ViewKind.List }), ViewKey(ViewKind.List)),
            ItemMenu.OneOf("Grid", view.View == ViewKind.Grid, () => pane.Use(view with { View = ViewKind.Grid }), OperatingSystem.IsWindows() ? null : ViewKey(ViewKind.Grid))
        };
        if (pane.Place.Kind == PageKind.Folder)
            items.Add(ItemMenu.OneOf("Columns", view.View == ViewKind.Columns, () => pane.Use(view with { View = ViewKind.Columns }), ViewKey(ViewKind.Columns)));
        if (view.View == ViewKind.Grid)
        {
            items.Add(new Separator());
            foreach (var (size, name) in ViewSettings.GridSizes.Zip(["Small pictures", "Medium pictures", "Large pictures", "Very large pictures"]))
                items.Add(ItemMenu.OneOf(name, view.GridSize == size, () => pane.Use(view with { GridSize = size }), OperatingSystem.IsWindows() ? ViewKey(ViewKind.Grid, size) : null));
        }

        items.Add(new Separator());
        if (pane.CanNarrow)
            items.Add(ItemMenu.Entry("Filter this folder", pane.Narrow, "Ctrl+Shift+F"));
        var settings = Space.Explorer;
        items.Add(Choice("Hidden files", settings.ShowHidden, ToggleHidden, OperatingSystem.IsMacOS() ? "Ctrl+Shift+." : "Ctrl+H"));
        items.Add(Choice("File extensions", settings.ShowExtensions, () => { settings.ShowExtensions = !settings.ShowExtensions; Space.Changed(); }));
        items.Add(Choice("Folders first", settings.FoldersFirst, () => { settings.FoldersFirst = !settings.FoldersFirst; Space.Changed(); }));
        items.Add(Choice("Small rows", settings.SmallRows, () => { settings.SmallRows = !settings.SmallRows; Space.Changed(); }));
        items.Add(Choice("Sidebar", settings.ShowSidebar, () => { settings.ShowSidebar = !settings.ShowSidebar; Space.Changed(); }));
        if (pane.Place.Kind == PageKind.Folder)
        {
            items.Add(new Separator());
            items.Add(ItemMenu.Entry("Use this view for all folders", () =>
            {
                if (Ask("Use this view for all folders?", Words.T("Every folder is shown like this one, until you change it there."), "Use it", danger: false))
                {
                    Space.Memory.Forget();
                    settings.Standard = Space.Memory.Standard = view;
                    Space.Changed();
                    foreach (var one in _tabs.SelectMany(tab => tab.Panes).Where(one => one.Place.Kind == PageKind.Folder))
                        one.Use(view);
                }
            }));
        }

        Below(_viewButton, [.. items]);
    }

    public MenuItem SortMenu(Pane pane)
    {
        var menu = ItemMenu.Entry("Sort by", glyph: Icons.Sort);
        foreach (object entry in SortEntries(pane))
            menu.Items.Add(entry);
        return menu;
    }

    private static List<object> SortEntries(Pane pane)
    {
        var view = pane.View;
        var entries = new List<object>();
        foreach (var key in (SortKey[])[SortKey.Name, SortKey.Modified, SortKey.Kind, SortKey.Size, SortKey.Created, .. view.Columns.Where(ItemFacts.Has)])
            entries.Add(ItemMenu.OneOf(ColumnHeader.Title(key), view.Sort == key, () => pane.Use(view.SortBy(key))));
        entries.Add(new Separator());
        entries.Add(Choice("Reverse order", view.Descending, () => pane.Use(view with { Descending = !view.Descending })));
        return entries;
    }

    public MenuItem GroupMenu(Pane pane)
    {
        var view = pane.View;
        var menu = ItemMenu.Entry("Group by", glyph: "\uF168");
        foreach (var (key, name) in ((GroupKey, string)[])[(GroupKey.None, "No groups"), (GroupKey.Name, "Name"), (GroupKey.Modified, "Changed"), (GroupKey.Kind, "Kind"), (GroupKey.Size, "Size")])
            menu.Items.Add(ItemMenu.OneOf(name, view.Group == key, () => pane.Use(view with { Group = key })));
        if (pane.Items.HasGroups && pane.Place.Kind != PageKind.Home)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(ItemMenu.Entry("Close all groups", () => pane.Items.FoldAll(true)));
            menu.Items.Add(ItemMenu.Entry("Open all groups", () => pane.Items.FoldAll(false)));
        }

        menu.IsEnabled = view.View != ViewKind.Columns;
        return menu;
    }

    private void ShowMainMenu(UIElement from)
    {
        var undo = Space.Jobs.NextUndo;
        var redo = Space.Jobs.NextRedo;
        Below(from,
            ItemMenu.Entry("New folder", () => _commands.NewFolder(), "Ctrl+Shift+N", _commands.CanPutHere),
            ItemMenu.NewMenu(_commands),
            new Separator(),
            ItemMenu.Entry("Undo", _commands.Undo, "Ctrl+Z", undo is not null),
            ItemMenu.Entry("Redo", _commands.Redo, OperatingSystem.IsWindows() ? "Ctrl+Y" : "Ctrl+Shift+Z", redo is not null),
            new Separator(),
            ItemMenu.Entry("Select all", () => Active.Items.SelectAll(), "Ctrl+A"),
            ItemMenu.Entry("Invert selection", () => Active.Items.Invert(), "Ctrl+Shift+A"),
            new Separator(),
            SortMenu(Active),
            GroupMenu(Active),
            Choice("Side by side", HasTwoSides, ToggleSplit, "F9"),
            Choice("Preview", Space.Explorer.ShowPreview, ToggleDetails, OperatingSystem.IsMacOS() ? "Ctrl+Shift+P" : "Alt+P"),
            new Separator(),
            ItemMenu.Entry("Large files", () => SpaceRequested?.Invoke(SpacePage.Files, Active.Folder)),
            ItemMenu.Entry("Duplicates", () => SpaceRequested?.Invoke(SpacePage.Duplicates, Active.Folder)),
            OperatingSystem.IsWindows() ? ItemMenu.Entry("Connect a network drive", () => Shell.SystemWindows.MapNetworkDrive(Handle)) : ItemMenu.Entry("Open in the terminal", _commands.Terminal),
            new Separator(),
            ItemMenu.Entry("New window", NewWindow, "Ctrl+N"),
            ItemMenu.Entry("Settings", () => SettingsRequested?.Invoke(), "Ctrl+,"));
    }

    private void ToggleHidden()
    {
        Space.Explorer.ShowHidden = !Space.Explorer.ShowHidden;
        Space.Changed();
    }

    internal void ToggleDetails()
    {
        Space.Explorer.ShowPreview = !Space.Explorer.ShowPreview;
        Space.Settings.Save();
        LayOutMiddle();
        ShowButtons();
    }

    public void ShowQuickPreview()
    {
        if (_quick is not null)
        {
            _quick.Close();
            return;
        }

        if (Active.Items.Current is null)
            return;
        _quick = new QuickPreview(new PreviewedPane(Active)) { Owner = this };
        _quick.Closed += (_, _) => { _quick = null; Active.FocusItems(); };
        _quick.Show();
        _quick.Activate();
    }

    public void ShowCut(IReadOnlyCollection<string> paths)
    {
        foreach (var pane in _tabs.SelectMany(tab => tab.Panes))
            foreach (var items in pane.Lists)
                items.ShowCut(paths);
    }

    public void ShowRenameMany(IReadOnlyList<Item> items) => new RenameManyWindow(items, names => Follow(Space.Jobs.RenameMany(names))) { Owner = this }.ShowDialog();

    // Favorites and the trash

    public bool IsFavorite(string folder) => Sidebar.Favorites(Space.Explorer).Any(path => Finder.Same(path, folder));

    public void SetFavorite(string folder, bool isOne)
    {
        var all = Sidebar.Favorites(Space.Explorer);
        all.RemoveAll(path => Finder.Same(path, folder));
        if (isOne)
            all.Add(folder);
        Space.Explorer.Favorites = all;
        Space.Settings.Save();
        _sidebar.Refresh();
    }

    /// <summary>To where they were. When something else is there by now, they get another name beside it.</summary>
    public void RestoreTrashed(Pane pane, IReadOnlyList<Item> items)
    {
        var chosen = items.Select(item => item.Trashed).OfType<TrashedItem>().Where(item => item.From is not null).ToList();
        if (chosen.Count == 0)
            return;
        var job = Space.Jobs.Restore(chosen);
        Follow(job);
        job.Completion.ContinueWith(_ => Dispatcher.BeginInvoke(pane.Refresh), TaskScheduler.Default);
    }

    /// <summary>One file and no other. There is no way back, so it is always asked.</summary>
    public void DeleteTrashed(Pane pane, IReadOnlyList<Item> items)
    {
        var chosen = items.Select(item => item.Trashed).OfType<TrashedItem>().ToList();
        if (chosen.Count == 0 || !Ask(chosen.Count == 1 ? "Delete this forever?" : "Delete these forever?", (chosen.Count == 1 ? items[0].Name : Words.T("{0} files and folders", Words.Number(chosen.Count))) + "\n\n" + Words.T("This can't be undone."), "Delete forever", danger: true))
            return;
        var trash = Space.Trash;
        Task.Run(() =>
        {
            string said = "";
            foreach (var one in chosen)
                try
                {
                    trash.Remove(one);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    said = ex.Message;
                }

            Dispatcher.BeginInvoke(() => { Say(said.Length > 0 ? said : Words.Count(chosen.Count, "Deleted one file forever", "Deleted {0} files forever")); pane.Refresh(); });
        });
    }

    /// <summary>From the sidebar, where nobody has seen yet what is in it.</summary>
    private void EmptyTrash() => Task.Run(() => Space.Jobs.InTrash().Count).ContinueWith(found => Dispatcher.BeginInvoke(() =>
    {
        if (!found.IsCompletedSuccessfully)
            Say(found.Exception!.GetBaseException().Message);
        else if (found.Result == 0)
            Say(Words.T("It is empty already"));
        else
            EmptyTrash(Active, found.Result);
    }), TaskScheduler.Default);

    public void EmptyTrash(Pane pane, int? known = null)
    {
        if (!Ask(Words.OnWindows ? "Empty the Recycle Bin?" : "Empty the Trash?", Words.Count(known ?? pane.Items.Count, "One file is deleted forever. This can't be undone.", "{0} files and folders are deleted forever. This can't be undone."), "Delete forever", danger: true))
            return;
        var trash = Space.Trash;
        Task.Run(() =>
        {
            string said;
            try
            {
                trash.Empty();
                said = Words.T("It is empty now");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                said = ex.Message;
            }

            Dispatcher.BeginInvoke(() => { Say(said); if (pane.Place.Kind == PageKind.Trash) pane.Refresh(); });
        });
    }
}
