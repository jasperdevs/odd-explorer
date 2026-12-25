using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Threading;
using OddExplorer.Engine;
using OddExplorer.Explorer;
using OddExplorer.Services;
using OddSnap.UI;
using Button = Wpf.Ui.Controls.Button;
using ControlAppearance = Wpf.Ui.Controls.ControlAppearance;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MenuItem = System.Windows.Controls.MenuItem;
using Orientation = System.Windows.Controls.Orientation;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace OddExplorer.UI;

/// <summary>The search: a box to type in, the found files under it, and what is in the chosen one beside them.</summary>
internal sealed partial class SearchWindow : CaptureToolbarWindow
{
    private const double BaseWidth = 880, BaseHeight = 560, NarrowWidth = 640, LeastWidthWithPreview = 720;
    private const int FirstRows = 40;

    private readonly AppSettings _settings;
    private readonly Finder _finder;
    private readonly TextBox _box = new() { FontSize = Sizes.Subtitle, VerticalContentAlignment = VerticalAlignment.Center, FocusVisualStyle = null };
    private readonly TextBlock _hint = new() { FontSize = Sizes.Subtitle, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button _clear;
    private readonly ResultList _list = new();
    private readonly PreviewPane _preview;
    private readonly ColumnDefinition _previewColumn = new() { Width = GridLength.Auto };
    private readonly StackPanel _empty = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 420 };
    private readonly TextBlock _status = new() { FontSize = Sizes.SmallText, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _keys = new() { FontSize = Sizes.SmallText, VerticalAlignment = VerticalAlignment.Center };
    private readonly WrapPanel _kinds = new();
    private readonly StackPanel _choices = new() { Orientation = Orientation.Horizontal };
    private readonly DispatcherTimer _sayAgain = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly Border _border;
    private Filters _filters = new();
    private string _shownText = "";
    private Filters _shownFilters = new();
    private SearchResults? _results;
    private int _busy;
    private QuickPreview? _quick;
    internal QuickPreview? Quick => _quick;
    private bool _isLeaving;

    public event Action? SettingsRequested;

    /// <summary>No folder is chosen yet in which words inside files are searched.</summary>
    public event Action? InsideFilesRequested;

    public SearchWindow(AppSettings settings, Finder finder)
    {
        (_settings, _finder) = (settings, finder);
        Title = "OddExplorer";
        Width = settings.ShowPreview ? BaseWidth : NarrowWidth;
        Height = BaseHeight;
        MinWidth = 480;
        MinHeight = 320;
        ShowInTaskbar = false;
        Topmost = true;
        ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        SetResourceReference(FontFamilyProperty, "UiFontFamily");
        SetResourceReference(ForegroundProperty, "TextFillColorPrimaryBrush");
        LocalizationService.SetSkipContentLocalization(_box, true);

        _clear = IconButton(Icons.Close, "Clear", () => { _box.Clear(); _box.Focus(); });
        _preview = new PreviewPane(() => Act(OpenChosen), () => Act(RevealChosen), () => OpenMenu(_preview!.MoreButton));

        var rows = new Grid();
        rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rows.RowDefinitions.Add(new RowDefinition());
        rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Put(rows, BuildSearchRow(), 0);
        Put(rows, BuildFilterRow(), 1);
        Put(rows, BuildBody(), 2);
        Put(rows, BuildFooter(), 3);
        // Windows draws a line and a shadow around it. Elsewhere it needs its own, or it melts into a window behind it.
        _border = new Border { Child = rows, BorderThickness = OperatingSystem.IsWindows() ? Look.Outline : new Thickness(1) };
        Loaded += (_, _) => AddShadow();
        _border.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        _border.SetResourceReference(Border.BorderBrushProperty, OperatingSystem.IsWindows() ? "SurfaceStrokeColorFlyoutBrush" : "ControlStrokeColorSecondaryBrush");
        Content = _border;
        LocalizationService.ApplyTo(this);
        OddSnapWindowChrome.Apply(this);

        _list.CurrentChanged += CurrentChanged;
        _list.OpenRequested += () => Act(DoMain);
        _list.MenuRequested += OpenMenu;
        _box.TextChanged += (_, _) => TextChanged();
        _finder.Changed += Repeat;
        _finder.WordsRead += RepeatForWords;
        _finder.StatusChanged += StatusChanged;
        _sayAgain.Tick += (_, _) => { _sayAgain.Stop(); ShowStatus(); };
        PreviewKeyDown += KeyPressed;
        SizeChanged += (_, _) =>
        {
            ShowOrHidePreview();
            // In a narrow window the kinds need the whole line, and what is on the right gets the next.
            DockPanel.SetDock(_choices, ActualWidth < 800 * UiScale.Current ? Dock.Bottom : Dock.Right);
        };
        Deactivated += (_, _) => LeaveIfUnused();
        WindowPlacement.PlaceWhileOpening(this, Place);
        ApplyScale(UiScale.Current);
        UiScale.Changed += ApplyScale;
        Closed += (_, _) =>
        {
            UiScale.Changed -= ApplyScale;
            _finder.Changed -= Repeat;
            _finder.StatusChanged -= StatusChanged;
            _sayAgain.Stop();
        };
        ShowFilters();
        TextChanged();
    }

    // Opening and leaving

    /// <summary>In front, with the cursor in the box. The words of last time are selected, so typing replaces them.</summary>
    public void Open(string? query = null)
    {
        if (query is not null)
            _box.Text = query;
        else if (!_settings.KeepQuery && !IsVisible)
            (_box.Text, _filters) = ("", new Filters());
        ShowFilters();
        if (!IsVisible)
        {
            Show();
            Place();
        }

        Activate();
        _box.Focus();
        _box.SelectAll();
        Search(keepPlace: false);
    }

    public void Toggle()
    {
        if (IsVisible && IsActive)
            Leave();
        else
            Open();
    }

    partial void AddShadow();

    internal void Leave()
    {
        if (_isLeaving || !IsVisible)
            return;
        _isLeaving = true;
        Hide();
        _isLeaving = false;
    }

    private void LeaveIfUnused()
    {
        if (!_settings.StayOpen && _busy == 0 && !_list.IsDragging)
            Leave();
    }

    /// <summary>In the middle, and higher than the middle: the list grows down from where the eyes are.</summary>
    private void Place()
    {
        var room = WindowPlacement.MoveTo(this, WindowPlacement.AreaUnderMouse());
        double height = Math.Min(Height, room.Height - 24);
        WindowPlacement.Put(this, room.Left + (room.Width - Width) / 2, room.Top + Math.Max(12, (room.Height - height) * 0.35));
    }

    private void ApplyScale(double _) => UiScale.ApplyToWindow(this, _border, scaleWindowBounds: true);

    // What it is made of

    private static void Put(Grid grid, UIElement part, int row)
    {
        Grid.SetRow(part, row);
        grid.Children.Add(part);
    }

    internal static Button IconButton(string glyph, string name, Action clicked, string? key = null)
    {
        string translated = Words.T(name);
        var button = new Button
        {
            Content = Icons.Of(glyph, Sizes.Icon),
            Appearance = ControlAppearance.Transparent,
            BorderThickness = new Thickness(0),
            Width = Sizes.ControlHeight,
            MinWidth = Sizes.ControlHeight,
            Height = Sizes.ControlHeight,
            Padding = new Thickness(0),
            ToolTip = key is null ? translated : $"{translated} ({HotkeyFormatter.Shown(key)})",
            VerticalAlignment = VerticalAlignment.Center,
        };
        button.Resources["ButtonBackgroundDisabled"] = System.Windows.Media.Brushes.Transparent;
        AutomationProperties.SetName(button, translated);
        button.Click += (_, _) => clicked();
        return button;
    }

    /// <summary>For a box that is inside something with a frame already.</summary>
    internal static void TakeFrameAway(TextBox box)
    {
        box.Template = (ControlTemplate)XamlReader.Parse("""
            <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="TextBox">
                <ScrollViewer x:Name="PART_ContentHost" Focusable="False" VerticalAlignment="Center" Margin="{TemplateBinding Padding}" Padding="0"
                              HorizontalScrollBarVisibility="Hidden" VerticalScrollBarVisibility="Hidden"/>
            </ControlTemplate>
            """);
        box.Background = System.Windows.Media.Brushes.Transparent;
        box.BorderThickness = box.Padding = new Thickness(0);
    }

    private Grid BuildSearchRow()
    {
        // The box is the window: it has no frame of its own.
        TakeFrameAway(_box);
        _box.SetResourceReference(ForegroundProperty, "TextFillColorPrimaryBrush");
        _box.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.CaretBrushProperty, "TextFillColorPrimaryBrush");
        AutomationProperties.SetName(_box, Words.T("Search"));
        _hint.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
        _hint.Margin = new Thickness(3, 0, 0, 0);

        var glass = Icons.Of(Icons.Search, Sizes.PictureIcon);
        glass.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        glass.Margin = new Thickness(0, 0, 12, 0);
        var row = new Grid { Margin = new Thickness(Sizes.WindowEdge, 12, 12, 4), Height = 44, Background = System.Windows.Media.Brushes.Transparent };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new Grid { Children = { _hint, _box } };
        var buttons = WindowParts.Row(4, _clear, IconButton(Icons.Settings, "Settings", () => SettingsRequested?.Invoke(), "Ctrl+,"));
        Grid.SetColumn(text, 1);
        Grid.SetColumn(buttons, 2);
        row.Children.Add(glass);
        row.Children.Add(text);
        row.Children.Add(buttons);
        row.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed && !_box.IsMouseOver && !buttons.IsMouseOver)
                DragMove();
        };
        return row;
    }

    private DockPanel BuildFilterRow()
    {
        var row = new DockPanel { Margin = new Thickness(Sizes.PanelEdge, 0, Sizes.PanelEdge, 8) };
        DockPanel.SetDock(_choices, Dock.Right);
        row.Children.Add(_choices);
        row.Children.Add(_kinds);
        return row;
    }

    private Grid BuildBody()
    {
        var left = new Grid { Children = { _list, _empty } };
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition());
        body.ColumnDefinitions.Add(_previewColumn);
        Grid.SetColumn(_preview, 1);
        body.Children.Add(left);
        body.Children.Add(_preview);
        return body;
    }

    private DockPanel BuildFooter()
    {
        foreach (var text in (TextBlock[])[_status, _keys])
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        DockPanel.SetDock(_keys, Dock.Right);
        _keys.Margin = new Thickness(16, 0, 0, 0);
        return new DockPanel { Margin = new Thickness(Sizes.WindowEdge, 8, Sizes.WindowEdge, 12), Children = { _keys, _status } };
    }

    // The buttons that filter

    private void ShowFilters()
    {
        _kinds.Children.Clear();
        foreach (var kind in (FileKind?[])[null, FileKind.Folder, FileKind.Document, FileKind.Picture, FileKind.Video, FileKind.Audio])
            _kinds.Children.Add(Chip(Filters.Name(kind), _filters.Kind == kind, () => SetFilters(_filters with { Kind = kind })));
        bool rare = _filters.Kind is FileKind.Archive or FileKind.Code or FileKind.App;
        Button more = null!;
        more = Chip(rare ? Filters.Name(_filters.Kind) : "More", rare, () => Choose(more, (FileKind?[])[FileKind.App, FileKind.Archive, FileKind.Code], _filters.Kind, Filters.Name, kind => _filters with { Kind = kind }), opens: true);
        _kinds.Children.Add(more);

        _choices.Children.Clear();
        Button when = null!, size = null!, sort = null!;
        when = Chip(_filters.Changed == WhenChanged.Any ? "Date" : Filters.Name(_filters.Changed), _filters.Changed != WhenChanged.Any,
            () => Choose(when, Enum.GetValues<WhenChanged>(), _filters.Changed, Filters.Name, value => _filters with { Changed = value }), opens: true);
        size = Chip(_filters.Size == HowBig.Any ? "Size" : Filters.Name(_filters.Size), _filters.Size != HowBig.Any,
            () => Choose(size, Enum.GetValues<HowBig>(), _filters.Size, Filters.Name, value => _filters with { Size = value }), opens: true);
        sort = Chip(_filters.Sort == SortBy.Relevance ? "Sort" : Filters.Name(_filters.Sort), _filters.Sort != SortBy.Relevance,
            () => Choose(sort, (SortBy[])[SortBy.Relevance, SortBy.Modified, SortBy.Size, SortBy.Name], _filters.Sort, Filters.Name, value => _filters with { Sort = value }), opens: true);
        if (_filters.Folder is { } folder)
            _choices.Children.Add(Chip(System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(folder)) is { Length: > 0 } name ? name : folder, true, () => SetFilters(_filters with { Folder = null }), closes: true));
        if (_settings.ContentFolders.Count > 0)
            _choices.Children.Add(Chip("Inside files", _filters.InsideFiles, () => SetFilters(_filters with { InsideFiles = !_filters.InsideFiles })));
        _choices.Children.Add(when);
        _choices.Children.Add(size);
        _choices.Children.Add(sort);
    }

    /// <param name="literal">The name of a folder or something else that is no word of ours.</param>
    internal static Button Chip(string name, bool isOn, Action clicked, bool opens = false, bool closes = false, bool literal = false)
    {
        string text = literal ? name : Words.T(name);
        var label = new TextBlock { Text = text, FontSize = Sizes.SmallText, VerticalAlignment = VerticalAlignment.Center };
        object content = label;
        if (opens || closes)
        {
            var sign = Icons.Of(opens ? Icons.Down : Icons.Close, 8);
            sign.Margin = new Thickness(6, 1, 0, 0);
            content = new StackPanel { Orientation = Orientation.Horizontal, Children = { label, sign } };
        }

        var chip = new Button
        {
            Content = content,
            Appearance = isOn ? ControlAppearance.Secondary : ControlAppearance.Transparent,
            BorderThickness = new Thickness(0),
            Height = 28,
            MinWidth = 0,
            Padding = new Thickness(10, 0, 10, 0),
            Margin = new Thickness(0, 0, 2, 0),
        };
        chip.SetResourceReference(ForegroundProperty, isOn ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
        AutomationProperties.SetName(chip, text);
        Marks.Outline(chip, isOn);
        AutomationProperties.SetHelpText(chip, isOn ? Words.T("On") : "");
        chip.Click += (_, _) => clicked();
        return chip;
    }

    private void Choose<T>(Button from, IEnumerable<T> values, T current, Func<T, string> name, Func<T, Filters> chosen)
    {
        var menu = NewMenu();
        foreach (var value in values)
        {
            menu.Items.Add(Explorer.ItemMenu.OneOf(name(value), EqualityComparer<T>.Default.Equals(value, current), () => SetFilters(chosen(value))));
        }

        menu.PlacementTarget = from;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void SetFilters(Filters filters)
    {
        _filters = filters;
        ShowFilters();
        _box.Focus();
        Search(keepPlace: false);
    }

    // Searching

    private void TextChanged()
    {
        _clear.Visibility = _box.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _hint.Visibility = _box.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
        Search(keepPlace: false);
    }

    private void Repeat()
    {
        if (IsVisible)
            Search(keepPlace: true);
    }

    private void RepeatForWords()
    {
        if (InsideFiles.IsAsked(_shownText, _shownFilters.InsideFiles))
            Repeat();
    }

    private async void Search(bool keepPlace)
    {
        string text = _box.Text;
        var filters = _filters;
        _hint.Text = Words.T(filters.InsideFiles ? "Search for words inside your files" : "Search for a file or folder");
        if (string.IsNullOrWhiteSpace(text) && filters.IsNone && filters.Sort == SortBy.Relevance)
        {
            _ = _finder.Engine.SearchLatestAsync(""); // whatever still ran is of no use anymore
            var recent = _finder.Engine.RecentlyOpened(50);
            Show(null, text, filters);
            _list.Show(recent, keepPlace);
            ShowEmpty();
            return;
        }

        try
        {
            var results = await _finder.Engine.SearchLatestAsync(filters.ToQuery(text), filters.ToOptions(text, FirstRows, keepPlace));
            if (results is null)
                return;
            Show(results, text, filters);
            _list.Show(results, keepPlace);
            ShowEmpty();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            AppDiagnostics.LogError("search.run", ex);
            Say(Words.T("The search did not work: {0}", ex.Message));
        }
    }

    private void Show(SearchResults? results, string text, Filters filters) => (_results, _shownText, _shownFilters) = (results, text, filters);

    /// <summary>What stands where the results would be: how to search, or why nothing was found.</summary>
    private void ShowEmpty()
    {
        ShowStatus();
        _empty.Children.Clear();
        _empty.Visibility = _list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_list.Count > 0)
            return;

        if (string.IsNullOrWhiteSpace(_shownText) && _shownFilters.IsNone)
        {
            var examples = new StackPanel();
            foreach (var (typed, means) in (ReadOnlySpan<(string, string)>)[("invoice 2024", "both words"), ("*.pdf", "all PDF files"), ("size:>100mb", "large files"), ("date:today kind:picture", "today's pictures")])
            {
                var example = new Button { Content = typed, Appearance = ControlAppearance.Transparent, FontSize = Sizes.SmallText, Height = 28, Padding = new Thickness(8, 0, 8, 0), Width = 180, HorizontalContentAlignment = HorizontalAlignment.Left };
                LocalizationService.SetSkipContentLocalization(example, true);
                example.Click += (_, _) => { _box.Text = typed; _box.CaretIndex = typed.Length; _box.Focus(); };
                var meaning = new TextBlock { Text = Words.T(means), FontSize = Sizes.SmallText, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), Width = 160 };
                meaning.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
                examples.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Children = { example, meaning } });
            }

            EmptyPage.Fill(_empty, Words.T("Type a part of the name"), Words.T("More than one word is fine, in any order. Small typing mistakes are too."), examples);

            return;
        }

        if (_results?.Notice == ResultNotice.ContentNeedsThreeLetters)
        {
            Say("Type at least three letters", "Words inside files are found from three letters on.");
            return;
        }

        string? words = InsideFiles.IsAsked(_shownText, _shownFilters.InsideFiles) ? InsideFiles.Reading(_finder) : null;
        var state = _finder.Engine.Status.State;
        if (state is EngineState.Loading or EngineState.Scanning)
            Say("Not found yet", "Your files are still being read for the first time. New results appear here by themselves.");
        else if (words is not null)
            Say("Not found yet", "The files are still being read for the words in them. New results appear here by themselves.");
        else if (!_shownFilters.IsNone)
            Say("Nothing found", "Something may be left out by the buttons above.", ("Search everything", () => SetFilters(new Filters())));
        else if (_shownFilters.InsideFiles)
            Say("Nothing found", "Only the folders you chose in Settings are searched for words inside files.");
        else
            Say("Nothing found", "Try fewer letters, or only a part of the name.", ("Look inside files", () =>
            {
                if (_settings.ContentFolders.Count == 0)
                    InsideFilesRequested?.Invoke();
                else
                    SetFilters(new Filters { InsideFiles = true });
            }));

        void Say(string title, string about, (string Name, Action Do)? answer = null)
        {
            EmptyPage.Fill(_empty, Words.T(title), Words.T(about), answer is { } button ? WindowParts.Answer(button.Name, button.Do) : null);
        }
    }

    private void StatusChanged(EngineStatus _) => ShowStatus();

    private void ShowStatus()
    {
        var status = _finder.Engine.Status;
        bool enters = _settings.EnterAction == ResultAction.Open;
        _keys.Text = _list.Count == 0 ? "" : string.Join("     ", $"{HotkeyFormatter.Shown("Enter")}  {Words.T(enters ? "Open" : "Show in folder")}", $"{HotkeyFormatter.Shown("Ctrl+Enter")}  {Words.T(enters ? "Show in folder" : "Open")}");
        if (_sayAgain.IsEnabled)
            return;
        string reading = status.State switch
        {
            EngineState.Loading => Words.T("Getting ready"),
            EngineState.Scanning => Words.T("Reading your files for the first time: {0} so far", Words.Number(Math.Max(status.ScannedEntries, status.Files + status.Folders))),
            _ => InsideFiles.IsAsked(_shownText, _shownFilters.InsideFiles) ? InsideFiles.Reading(_finder) ?? "" : "",
        };
        string found = _results is not { } results ? Words.T("{0} files and folders", Words.Number((long)status.Files + status.Folders))
            : results.Total == 0 ? ""
            : results.ExactCount == 0 && results.UsedTypos ? Words.T("Nothing is called exactly that. These are close.")
            : Words.T(results.Total == 1 ? "{0} result" : "{0} results", Words.Number(results.Total));
        _status.Text = reading.Length == 0 ? found : _results is null || found.Length == 0 ? reading : $"{found}   ·   {reading}";
        WindowParts.ShowWorking(_status, false);
    }

    /// <summary>A sentence at the bottom for a few seconds.</summary>
    private void Say(string sentence)
    {
        _status.Text = sentence;
        WindowParts.ShowWorking(_status, true);
        _sayAgain.Stop();
        _sayAgain.Start();
    }

    /// <summary>In a small window the names are worth more than the preview.</summary>
    private void ShowOrHidePreview() => _preview.Visibility =
        _settings.ShowPreview && _list.Current is not null && Width >= LeastWidthWithPreview * UiScale.Current ? Visibility.Visible : Visibility.Collapsed;

    partial void TellReader(string sentence);

    private void CurrentChanged()
    {
        var row = _list.Current;
        // The keyboard stays in the box, so a screen reader has to be told which file is meant.
        string chosen = row is null ? "" : Words.T("{0} in {1}", row.Name, System.IO.Path.GetFileName(row.Folder));
        System.Windows.Automation.AutomationProperties.SetHelpText(_box, chosen);
        if (chosen.Length > 0)
            TellReader(chosen);
        ShowOrHidePreview();
        if (!_settings.ShowPreview)
            return;
        _preview.Show(row);
        if (row is not null && _shownFilters.InsideFiles && _shownText.Trim() is { Length: >= 3 } words)
            ShowExcerpt(row, words);
    }

    private async void ShowExcerpt(SearchRow row, string words)
    {
        string? excerpt = await Task.Run(() => _finder.Engine.GetExcerpt(row.Path, words));
        if (excerpt is not null && _list.Current?.Path == row.Path)
            _preview.Show(row, excerpt);
    }

    // What can be done with them

    private void KeyPressed(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var held = Keyboard.Modifiers;
        bool inBox = _box.IsKeyboardFocused, control = held == ModifierKeys.Control, shift = held == ModifierKeys.Shift, none = held == ModifierKeys.None;
        Action? action = key switch
        {
            Key.Escape when none => Leave,
            Key.Down when none || shift => () => _list.Move(1, shift),
            Key.Up when none || shift => () => _list.Move(-1, shift),
            Key.PageDown when none || shift => () => _list.Move(_list.PageSize, shift),
            Key.PageUp when none || shift => () => _list.Move(-_list.PageSize, shift),
            Key.Home when control => () => _list.Move(-_list.Count, false),
            Key.End when control => () => _list.Move(_list.Count, false),
            Key.Enter when inBox && none => () => Act(DoMain),
            Key.Enter when control => () => Act(DoOther),
            Key.C when control && (!inBox || _box.SelectionLength == 0) => () => Act(CopyChosen),
            Key.C when held == (ModifierKeys.Control | ModifierKeys.Shift) => () => Act(CopyPaths),
            Key.F2 when none => () => Act(RenameChosen),
            // In the box Delete takes a letter away, unless there is none after the cursor.
            Key.Delete when none && inBox && _box.SelectionLength == 0 && _box.CaretIndex == _box.Text.Length => () => Act(DeleteChosen),
            Key.Back when control && OperatingSystem.IsMacOS() && _box.Text.Length == 0 => () => Act(DeleteChosen),
            Key.P when control => TogglePreview,
            Key.Space when control && !OperatingSystem.IsMacOS() => ShowQuickPreview,
            Key.Y when control && OperatingSystem.IsMacOS() => ShowQuickPreview,
            Key.L or Key.F when control => () => { _box.Focus(); _box.SelectAll(); },
            Key.OemComma when control => () => SettingsRequested?.Invoke(),
            Key.Apps when none => () => OpenMenu(_list),
            Key.F10 when shift => () => OpenMenu(_list),
            _ => null,
        };
        if (action is null)
            return;
        e.Handled = true;
        action();
    }

    /// <summary>
    /// Until its picture is there Windows does not show it, and on a busy computer that can take a second. What is typed meanwhile counts,
    /// but nothing is opened or deleted that nobody could see.
    /// </summary>
    private bool IsOutOfSight =>
#if WINDOWS
        OddSnap.Native.Dwm.IsWindowCloaked(new System.Windows.Interop.WindowInteropHelper(this).Handle);
#else
        false;
#endif

    /// <summary>What goes wrong with a file is said at the bottom, and the search stays as it is.</summary>
    private void Act(Action action)
    {
        if (_list.Chosen.Count == 0 || IsOutOfSight)
            return;
        try
        {
            action();
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
        {
            AppDiagnostics.LogWarning("search.action", ex.GetType().Name);
            Say(ex.Message);
        }
    }

    private void DoMain() => (_settings.EnterAction == ResultAction.Open ? (Action)OpenChosen : RevealChosen)();
    private void DoOther() => (_settings.EnterAction == ResultAction.Open ? (Action)RevealChosen : OpenChosen)();

    private void OpenChosen()
    {
        var chosen = _list.Chosen;
        if (chosen.Count > 10 && !Ask("Open them all?", Words.T("You have selected {0} files.", Words.Number(chosen.Count)), "Open all", danger: false))
            return;
        Go(chosen, FileActions.Open);
    }

    private bool _isGoing;

    /// <summary>Beside the window: a disk that sleeps, or a large program, takes seconds to answer. When it works, the window goes.</summary>
    private async void Go(IReadOnlyList<SearchRow> rows, Action<string> how)
    {
        if (_isGoing)
            return; // pressed twice
        _isGoing = true;
        try
        {
            foreach (var row in rows.ToList())
            {
                await Task.Run(() => how(row.Path));
                Learn(row);
            }

            if (!_settings.StayOpen)
                Leave();
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
        {
            AppDiagnostics.LogWarning("search.action", ex.GetType().Name);
            Say(ex.Message);
        }
        finally
        {
            _isGoing = false;
        }
    }

    private void RevealChosen()
    {
        var row = _list.Current ?? _list.Chosen[0];
        Go([row], FileActions.ShowInFolder);
    }

    private void Learn(SearchRow row)
    {
        if (_settings.LearnFromOpened)
            _finder.Engine.RecordOpened(row.Path, _shownText);
    }

    private void CopyChosen()
    {
        var chosen = _list.Chosen;
        FileActions.CopyFiles(chosen.Select(row => row.Path));
        Say(Words.T(chosen.Count == 1 ? "Copied {0}" : "Copied {0} files", chosen.Count == 1 ? chosen[0].Name : Words.Number(chosen.Count)));
    }

    /// <summary>The search itself, for a terminal.</summary>
    private void CopyCommand()
    {
        FileActions.CopyText(CopyAsCommand.Search(_shownFilters.ToQuery(_shownText), _shownFilters.Sort));
        Say(Words.T("Copied the command"));
    }

    private void CopyPaths()
    {
        FileActions.CopyText(string.Join(Environment.NewLine, _list.Chosen.Select(row => row.Path)));
        Say(Words.T("Copied the path"));
    }

    private void RenameChosen()
    {
        var row = _list.Current ?? _list.Chosen[0];
        _busy++;
        try
        {
            if (RenameDialog.Ask(this, row.Path) is not { } renamed)
                return;
            _finder.Engine.RefreshEntry(row.Path);
            _finder.Engine.RefreshEntry(renamed);
            Say(Words.T("Renamed to {0}", System.IO.Path.GetFileName(renamed)));
        }
        finally
        {
            _busy--;
        }

        Search(keepPlace: true);
    }

    private async void DeleteChosen()
    {
        var chosen = _list.Chosen;
        string where = Words.T(Words.OnWindows ? "You can get it back from the Recycle Bin." : "You can get it back from the Trash.");
        string what = chosen.Count == 1 ? chosen[0].Name : Words.T("{0} files and folders", Words.Number(chosen.Count));
        if (!Ask(chosen.Count == 1 ? "Delete this?" : "Delete these?", what + "\n\n" + where, "Delete", danger: true))
            return;
        try
        {
            await FileActions.DeleteAsync([.. chosen.Select(row => row.Path)]);
            Say(Words.T("Deleted {0}", what));
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Say(ex.Message);
        }

        foreach (var row in chosen)
            _finder.Engine.RefreshEntry(row.Path);
        Search(keepPlace: true);
    }

    private bool Ask(string title, string message, string answer, bool danger)
    {
        _busy++;
        try
        {
            return ThemedConfirmDialog.Confirm(this, title, message, answer, "Cancel", danger);
        }
        finally
        {
            _busy--;
            Activate();
            _box.Focus();
        }
    }

    /// <summary>The space bar writes a space here, so it takes Ctrl with it. On a Mac it is the other key of Quick Look.</summary>
    internal void ShowQuickPreview()
    {
        if (_list.Current is null || _quick is not null)
            return;
        _busy++;
        _quick = new QuickPreview(new PreviewedResults(_list, () => Act(OpenChosen))) { Owner = this, Topmost = true };
        _quick.Closed += (_, _) =>
        {
            _quick = null;
            _busy--;
            if (!IsVisible)
                return;
            Activate();
            _box.Focus();
        };
        _quick.Show();
    }

    private void TogglePreview()
    {
        _settings.ShowPreview = !_settings.ShowPreview;
        double by = (BaseWidth - NarrowWidth) * UiScale.Current * (_settings.ShowPreview ? 1 : -1);
        Width = Math.Max(MinWidth, Width + by);
        SettingsChanged?.Invoke();
        CurrentChanged();
    }

    /// <summary>Something was switched here that has to be remembered.</summary>
    public event Action? SettingsChanged;

    private static ContextMenu NewMenu()
    {
        var menu = new ContextMenu();
        menu.SetResourceReference(StyleProperty, "HistoryActionsMenuStyle");
        FileTip.StayAwayFrom(menu);
        AppsKey.Keep(menu);
        return menu;
    }

    private static MenuItem Item(string name, Action clicked, string? key = null)
    {
        var item = new MenuItem { Header = Words.T(name), InputGestureText = key is null ? "" : HotkeyFormatter.Shown(key) };
        item.SetResourceReference(StyleProperty, "HistoryActionsMenuItem");
        item.Click += (_, _) => clicked();
        return item;
    }

    private void OpenMenu(UIElement from)
    {
        if (_list.Chosen is not { Count: > 0 } chosen)
            return;
        var menu = NewMenu();
        bool enters = _settings.EnterAction == ResultAction.Open;
        menu.Items.Add(Item("Open", () => Act(OpenChosen), enters ? "Enter" : "Ctrl+Enter"));
        menu.Items.Add(Item("Show in folder", () => Act(RevealChosen), enters ? "Ctrl+Enter" : "Enter"));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Copy", () => Act(CopyChosen), "Ctrl+C"));
        menu.Items.Add(Item("Copy path", () => Act(CopyPaths), "Ctrl+Shift+C"));
        string folder = chosen[0].IsFolder ? chosen[0].Path : chosen[0].Folder;
        menu.Items.Add(Item("Search only in this folder", () => SetFilters(_filters with { Folder = folder })));
        if (Installation.CanHaveCommand)
            menu.Items.Add(Item("Copy as command", CopyCommand));
        menu.Items.Add(new Separator());
        if (chosen.Count == 1)
            menu.Items.Add(Item("Rename", () => Act(RenameChosen), "F2"));
        menu.Items.Add(Item("Delete", () => Act(DeleteChosen), OperatingSystem.IsMacOS() ? "Ctrl+Backspace" : "Delete"));
        menu.PlacementTarget = from;
        if (from == _preview.MoreButton)
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    // For the tests

    internal TextBox Box => _box;
    internal ResultList List => _list;
    internal string StatusText => _status.Text;
    internal void Use(Filters filters) => SetFilters(filters);
}
