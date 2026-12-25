using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using OddExplorer.Engine;
using OddExplorer.Explorer;
using OddExplorer.Services;
using OddSnap.UI;
using Button = Wpf.Ui.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ControlAppearance = Wpf.Ui.Controls.ControlAppearance;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using ProgressBar = System.Windows.Controls.ProgressBar;
using TextBlock = System.Windows.Controls.TextBlock;

namespace OddExplorer.UI;

internal enum SpacePage { Files, Folders, Duplicates }

/// <summary>What takes the most room: large files, large folders, and files that are there more than once.</summary>
internal sealed class SpaceWindow : Window
{
    private const int MostFiles = 1000, MostFolders = 300, MostGroups = 200;

    private readonly Finder _finder;
    private readonly StackPanel _tabs = new() { Orientation = System.Windows.Controls.Orientation.Horizontal };
    private readonly ResultList _list = new() { ShowsSizesOfFolders = true, StartsEmpty = true };
    private readonly StackPanel _groups = new() { Margin = new Thickness(Sizes.WindowEdge, 0, Sizes.WindowEdge, 16) };
    private readonly ScrollViewer _groupArea;
    private readonly StackPanel _start = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 440 };
    private readonly TextBlock _status = new() { FontSize = Sizes.SmallText, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly ProgressBar _progress = new() { Height = 4, Margin = new Thickness(Sizes.WindowEdge, 0, Sizes.WindowEdge, 8), Visibility = Visibility.Collapsed };
    private readonly Button _where, _delete;
    private readonly List<(CheckBox Box, string Path, DuplicateGroup Group, List<CheckBox> All)> _boxes = [];
    private SpacePage _page;
    private string? _folder;
    private CancellationTokenSource? _running;
    private IReadOnlyList<DuplicateGroup>? _found;
    /// <summary>What the page says as long as nothing in it has to stay.</summary>
    private string _about = "";

    /// <param name="folder">Where to look. Null: everywhere.</param>
    public SpaceWindow(Finder finder, SpacePage page, string? folder = null)
    {
        (_finder, _folder) = (finder, folder);
        Title = Words.T("Space");
        Width = 760;
        Height = 600;
        MinWidth = 480;
        MinHeight = 360;
        ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Icon = AppLogo.Icon;
        SetResourceReference(BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        SetResourceReference(ForegroundProperty, "TextFillColorPrimaryBrush");
        SetResourceReference(FontFamilyProperty, "UiFontFamily");
        WindowReveal.ShowWhenDrawn(this);

        _where = new Button { Height = Sizes.ControlHeight, FontSize = Sizes.Text, VerticalAlignment = VerticalAlignment.Center };
        _where.Click += (_, _) => ChooseFolder();
        _delete = WindowParts.Answer("Delete", DeleteChosen);
        _groupArea = new ScrollViewer { Content = _groups, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };

        var top = new DockPanel { Margin = new Thickness(16, 8, Sizes.WindowEdge, 12) };
        DockPanel.SetDock(_where, Dock.Right);
        top.Children.Add(_where);
        top.Children.Add(_tabs);
        var middle = new Grid { Children = { _list, _groupArea, _start } };
        _status.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        var footer = WindowParts.Footer(_status, _delete);
        footer.Padding = new Thickness(Sizes.WindowEdge, 12, Sizes.WindowEdge, 16);
        var rows = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        DockPanel.SetDock(_progress, Dock.Bottom);
        rows.Children.Add(top);
        rows.Children.Add(footer);
        rows.Children.Add(_progress);
        rows.Children.Add(middle);
        Content = rows;
        OddSnapWindowChrome.BlendTitleBar(this);
        UiScale.ApplyToWindow(this, rows, scaleWindowBounds: true);
        LocalizationService.ApplyTo(this);

        _list.CurrentChanged += ShowDelete;
        _list.OpenRequested += () => { if (_list.Current is { } row) Go(row.Path, FileActions.Open); };
        _list.MenuRequested += OpenMenu;
        PreviewKeyDown += KeyPressed;
        Closed += (_, _) => _running?.Cancel();
        Open(page);
    }

    public void Open(SpacePage page)
    {
        _running?.Cancel();
        _page = page;
        _tabs.Children.Clear();
        foreach (var (which, name) in ((SpacePage, string)[])[(SpacePage.Files, "Large files"), (SpacePage.Folders, "Large folders"), (SpacePage.Duplicates, "Duplicates")])
        {
            var tab = new Button
            {
                Content = Words.T(name), Height = Sizes.ControlHeight, FontSize = Sizes.Text, Margin = new Thickness(0, 0, 4, 0),
                Appearance = which == page ? ControlAppearance.Secondary : ControlAppearance.Transparent, BorderThickness = new Thickness(0),
            };
            Marks.Outline(tab, which == page);
            AutomationProperties.SetHelpText(tab, which == page ? Words.T("On") : "");
            tab.Click += (_, _) => Open(which);
            _tabs.Children.Add(tab);
        }

        _where.Content = _folder is null ? Words.T("Everywhere") : Path.GetFileName(Path.TrimEndingDirectorySeparator(_folder)) is { Length: > 0 } name1 ? name1 : _folder;
        _where.ToolTip = _folder ?? Words.T("Choose another folder");
        AutomationProperties.SetName(_where, Words.T("Choose another folder") + ": " + _where.Content);
        _list.Visibility = page == SpacePage.Duplicates ? Visibility.Collapsed : Visibility.Visible;
        _groupArea.Visibility = page == SpacePage.Duplicates && _found is { Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        _start.Visibility = Visibility.Collapsed;
        _progress.Visibility = Visibility.Collapsed;
        if (_folder is not null && !_finder.Knows(_folder))
            ShowUnknown();
        else if (page == SpacePage.Duplicates)
            ShowDuplicates();
        else
            Load();
    }

    /// <summary>A stick, or a folder that was left out: "nothing found" would not be true.</summary>
    private void ShowUnknown()
    {
        _list.Visibility = _groupArea.Visibility = _delete.Visibility = Visibility.Collapsed;
        _start.Visibility = Visibility.Visible;
        _about = _status.Text = "";
        EmptyPage.Fill(_start, Words.T("This folder is not in the list of files"), Words.T("Add it in Settings, under Search. Then what is in it can be found here too."), WindowParts.Answer("Look everywhere", () => Use(null)));
    }

    private bool IsOfSystem => _folder is not null && SystemPlaces.Current.Has(_folder);

    private async void Load()
    {
        var running = _running = new CancellationTokenSource();
        var (page, folder) = (_page, _folder);
        _status.Text = Words.T("Looking...");
        try
        {
            var (rows, system) = await Task.Run(() => (page == SpacePage.Files
                ? _finder.Engine.BiggestFiles(MostFiles, folder, running.Token, withSystem: false)
                : [.. _finder.Engine.BiggestFolders(MostFolders, folder, running.Token, withSystem: false).Select(found => new SearchRow
                {
                    Name = found.Name, Folder = Path.GetDirectoryName(found.Path) ?? "", Size = found.Size, Kind = FileKind.Folder, Flags = EntryFlags.Folder,
                })], IsOfSystem ? 0 : _finder.Engine.SystemSize(folder)), running.Token);
            if (running.IsCancellationRequested)
                return;
            _about = rows.Count == 0 ? Words.T("Nothing found")
                : page == SpacePage.Files ? Words.T(rows.Count == 1 ? "This file takes {1}." : "These {0} files take {1}.", Words.Number(rows.Count), Words.Size(rows.Sum(row => row.Size)))
                : Words.T("Each size is everything in the folder.");
            if (system > 0)
                _about += " " + Words.T("The system takes {0} and is left out.", Words.Size(system));
            if (IsOfSystem)
                _about = Words.T("This folder belongs to the system. Nothing in it can be deleted here.");
            _list.Show(rows, keepPlace: true);
            ShowDelete();
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void ChooseFolder()
    {
        var menu = new ContextMenu { PlacementTarget = _where, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        menu.SetResourceReference(StyleProperty, "HistoryActionsMenuStyle");
        Add("Everywhere", () => Use(null));
        Add("Choose a folder", () =>
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog { Title = Words.T("Choose a folder") };
            if (dialog.ShowDialog(this) == true && !string.IsNullOrEmpty(dialog.FolderName))
                Use(dialog.FolderName);
        });
        menu.IsOpen = true;

        void Add(string name, Action clicked)
        {
            var item = new System.Windows.Controls.MenuItem { Header = Words.T(name) };
            item.SetResourceReference(StyleProperty, "HistoryActionsMenuItem");
            item.Click += (_, _) => clicked();
            menu.Items.Add(item);
        }
    }

    internal void Use(string? folder) => Open(_page, folder);

    /// <summary>What was found stays when it is the same page of the same folder.</summary>
    public void Open(SpacePage page, string? folder)
    {
        if (folder != _folder)
            (_folder, _found) = (folder, null);
        Open(page);
    }

    internal string Status => _status.Text;
    internal Button DeleteButton => _delete;
    internal Button Where => _where;
    internal ResultList List => _list;
    internal IReadOnlyList<CheckBox> Boxes => [.. _boxes.Select(one => one.Box)];

    // Files that are there more than once

    private void ShowDuplicates()
    {
        _start.Children.Clear();
        _delete.IsEnabled = false;
        if (_found is not null)
        {
            _groupArea.Visibility = _found.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            FillGroups();
            return;
        }

        _about = _status.Text = "";
        _groupArea.Visibility = Visibility.Collapsed;
        _start.Visibility = Visibility.Visible;
        var title = new TextBlock { Text = Words.T("Find files that are there more than once"), FontSize = Sizes.Text, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
        var about = new TextBlock { Text = Words.T("Every byte is compared, so it takes a while with large files. You decide what goes, and it goes to the {0}.", Words.T(Words.OnWindows ? "Recycle Bin" : "Trash")), FontSize = Sizes.SmallText, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 16) };
        about.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        var go = WindowParts.Answer("Look for duplicates", () => _ = FindDuplicatesAsync(), does: true);
        if (!IsOfSystem)
            about.Text += " " + Words.T("The folders of the system and of the apps are left out.");
        go.HorizontalAlignment = HorizontalAlignment.Center;
        _start.Children.Add(title);
        _start.Children.Add(about);
        _start.Children.Add(go);
    }

    internal async Task FindDuplicatesAsync()
    {
        var running = _running = new CancellationTokenSource();
        _start.Children.Clear();
        var stop = WindowParts.Answer("Cancel", running.Cancel);
        stop.HorizontalAlignment = HorizontalAlignment.Center;
        _start.Children.Add(stop);
        _progress.Visibility = Visibility.Visible;
        _progress.Value = 0;
        var began = Environment.TickCount64;
        var progress = new Progress<DuplicateProgress>(now =>
        {
            if (running.IsCancellationRequested || _found is not null)
                return;
            // As the time goes, because one film takes as long as a thousand letters. It never goes back.
            double gone = Environment.TickCount64 - began;
            _progress.IsIndeterminate = now.Left is null && _progress.Value == 0;
            if (now.Left is { } left)
                _progress.Value = Math.Max(_progress.Value, 100 * gone / Math.Max(1, gone + left.TotalMilliseconds));
            _status.Text = now.Stage == DuplicateStage.Sizes ? Words.T("Looking for files of the same size")
                : Words.T("Comparing {0} of {1} files", Words.Number(now.Done), Words.Number(now.Total)) + (now.Left is { } time ? ", " + Words.HowLong(time) : "");
        });
        try
        {
            _found = await _finder.Engine.FindDuplicatesAsync(_folder is null ? _finder.Engine.Roots : [_folder], new DuplicateOptions { MinSize = 1024 }, progress, running.Token);
        }
        catch (OperationCanceledException)
        {
        }

        if (_running != running)
            return;
        _progress.Visibility = Visibility.Collapsed;
        if (_page == SpacePage.Duplicates)
            Open(SpacePage.Duplicates);
    }

    private void FillGroups()
    {
        _groups.Children.Clear();
        _boxes.Clear();
        var groups = _found!.OrderByDescending(group => group.WastedBytes).ToList();
        _about = groups.Count == 0 ? Words.T("No file is there more than once.") : Words.T(groups.Count == 1 ? "{0} file is there more than once. The copies take {1}." : "{0} files are there more than once. The copies take {1}.", Words.Number(groups.Count), Words.Size(groups.Sum(group => group.WastedBytes)));
        if (IsOfSystem)
            _about = Words.T("This folder belongs to the system. Nothing in it can be deleted here.");
        foreach (var group in groups.Take(MostGroups))
        {
            _groups.Children.Add(WindowParts.Heading(Words.T("{0} copies, {1} each", Words.Number(group.Paths.Count), Words.Size(group.Size)), first: _groups.Children.Count == 0));
            var all = new List<CheckBox>();
            bool oneStays = group.Paths.Any(SystemPlaces.Current.MustStay);
            foreach (string path in group.Paths)
            {
                var name = new TextBlock { Text = Path.GetFileName(path), FontSize = Sizes.Text, TextTrimming = TextTrimming.CharacterEllipsis };
                var place = new TextBlock { Text = Words.Place(Path.GetDirectoryName(path) ?? ""), FontSize = Sizes.SmallText, TextTrimming = TextTrimming.CharacterEllipsis };
                place.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
                var texts = new StackPanel { Children = { name, place }, Margin = new Thickness(4, 0, 0, 0) };
                LocalizationService.SetSkipContentLocalization(texts, true);
                var box = new CheckBox { Content = texts, ToolTip = path, VerticalAlignment = VerticalAlignment.Center, IsEnabled = !SystemPlaces.Current.MustStay(path) };
                if (!box.IsEnabled)
                {
                    System.Windows.Controls.ToolTipService.SetShowOnDisabled(box, true);
                    box.ToolTip = path + "\n" + Words.T("It belongs to the system and has to stay.");
                }

                AutomationProperties.SetName(box, path);
                box.Checked += (_, _) => KeepOne(all, oneStays);
                box.Unchecked += (_, _) => KeepOne(all, oneStays);
                // One that has to stay is the one of each that does.
                if (box.IsEnabled)
                {
                    all.Add(box);
                    _boxes.Add((box, path, group, all));
                }

                var show = SearchWindow.IconButton(Icons.Folder, "Show in folder", () => Go(path, FileActions.ShowInFolder));
                var line = new DockPanel { MinHeight = 44 };
                DockPanel.SetDock(show, Dock.Right);
                line.Children.Add(show);
                line.Children.Add(box);
                _groups.Children.Add(line);
            }
        }

        if (groups.Count > MostGroups)
            _groups.Children.Add(new TextBlock { Text = Words.T("The {0} largest are shown. Delete some and look again for the rest.", MostGroups), FontSize = Sizes.SmallText, Margin = new Thickness(0, 16, 0, 0), TextWrapping = TextWrapping.Wrap });
        ShowDelete();
    }

    /// <summary>The last copy can't be chosen: whatever is ticked, one of each stays.</summary>
    /// <param name="oneStays">Another one can't be ticked anyway.</param>
    private void KeepOne(List<CheckBox> all, bool oneStays)
    {
        int left = all.Count(box => box.IsChecked != true);
        foreach (var box in all)
            box.IsEnabled = box.IsChecked == true || left > 1 || oneStays;
        ShowDelete();
    }

    private void ShowDelete()
    {
        var rows = _page == SpacePage.Duplicates ? [] : _list.Chosen;
        int chosen = _page == SpacePage.Duplicates ? _boxes.Count(one => one.Box.IsChecked == true) : rows.Count;
        // Never offered, however it was chosen.
        var stays = rows.FirstOrDefault(row => SystemPlaces.Current.MustStay(row.Path));
        _status.Text = stays is null ? _about : Words.T(SystemPlaces.Current.Has(stays.Path) ? "{0} belongs to the system and has to stay." : "{0} has to stay. Choose something inside it.", stays.Name);
        _delete.Visibility = _page == SpacePage.Duplicates && _found is not { Count: > 0 } ? Visibility.Collapsed : Visibility.Visible;
        _delete.IsEnabled = chosen > 0 && stays is null;
        _delete.Content = chosen > 1 ? Words.T("Delete {0}", Words.Number(chosen)) : Words.T("Delete");
    }

    private async void DeleteChosen()
    {
        var paths = _page == SpacePage.Duplicates ? _boxes.Where(one => one.Box.IsChecked == true).Select(one => one.Path).ToList() : _list.Chosen.Select(row => row.Path).ToList();
        if (paths.Count == 0 || paths.Any(SystemPlaces.Current.MustStay))
            return;
        string what = paths.Count == 1 ? Path.GetFileName(paths[0]) : Words.T("{0} files and folders", Words.Number(paths.Count));
        string where = Words.T(Words.OnWindows ? "You can get it back from the Recycle Bin." : "You can get it back from the Trash.");
        if (!ThemedConfirmDialog.Confirm(this, paths.Count == 1 ? "Delete this?" : "Delete these?", what + "\n\n" + where, "Delete", "Cancel"))
            return;
        string? problem = null;
        var (page, found) = (_page, _found);
        if (page == SpacePage.Duplicates && await Task.Run(() => paths.Where(path => !AnotherCopyIsThere(found!, path, paths)).ToList()) is { Count: > 0 } last)
        {
            problem = Words.T("{0} was kept, because its other copy has changed since.", Path.GetFileName(last[0]));
            paths = [.. paths.Except(last)];
        }

        try
        {
            if (paths.Count > 0)
                await FileActions.DeleteAsync(paths);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            problem = ex.Message;
        }

        int gone = 0;
        await Task.Run(() =>
        {
            gone = paths.Count(path => !File.Exists(path) && !Directory.Exists(path));
            foreach (string path in paths)
                _finder.Engine.RefreshEntry(path);
            if (page == SpacePage.Duplicates)
                found = [.. found!.Select(group => group with { Paths = [.. group.Paths.Where(File.Exists)] }).Where(group => group.Paths.Count > 1)];
        });
        if (page != _page)
            return; // somebody looks at something else already
        if (page == SpacePage.Duplicates)
        {
            _found = found;
            FillGroups();
            _status.Text = problem ?? Words.T("{0} deleted.", Words.Number(gone)) + " " + _about;
        }
        else if (problem is not null)
        {
            _status.Text = problem;
        }
        else
        {
            Load();
        }
    }

    /// <summary>Time went by since they were compared. A copy only goes while one that stays is still there with the same size.</summary>
    private static bool AnotherCopyIsThere(IReadOnlyList<DuplicateGroup> found, string path, List<string> going)
    {
        var group = found.First(one => one.Paths.Contains(path));
        return new FileInfo(path) is { Exists: true } mine && mine.Length == group.Size
            && group.Paths.Any(other => !going.Contains(other) && new FileInfo(other) is { Exists: true } theirs && theirs.Length == group.Size);
    }

    private void OpenMenu(UIElement from)
    {
        if (_list.Current is not { } row)
            return;
        var menu = new ContextMenu { PlacementTarget = from };
        menu.SetResourceReference(StyleProperty, "HistoryActionsMenuStyle");
        foreach (var (name, action) in ((string, Action)[])[("Open", () => Go(row.Path, FileActions.Open)), ("Show in folder", () => Go(row.Path, FileActions.ShowInFolder)), ("Copy path", () => FileActions.CopyText(row.Path)), ("Delete", DeleteChosen)])
        {
            var item = new System.Windows.Controls.MenuItem { Header = Words.T(name) };
            item.SetResourceReference(StyleProperty, "HistoryActionsMenuItem");
            item.Click += (_, _) => Try(action);
            item.IsEnabled = action != DeleteChosen || _delete.IsEnabled;
            menu.Items.Add(item);
        }

        menu.IsOpen = true;
    }

    /// <summary>To see what it is before it is deleted.</summary>
    private void ShowQuickPreview() => new QuickPreview(new PreviewedResults(_list, () => { if (_list.Current is { } row) Go(row.Path, FileActions.Open); })) { Owner = this }.Show();

    private void KeyPressed(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            if (_running is { IsCancellationRequested: false } running && _progress.Visibility == Visibility.Visible)
                running.Cancel();
            else
                Close();
            return;
        }

        if (_page == SpacePage.Duplicates || e.OriginalSource is Button && e.Key == Key.Enter)
            return;
        bool shift = Keyboard.Modifiers == ModifierKeys.Shift;
        Action? action = e.Key switch
        {
            Key.Down => () => _list.Move(1, shift),
            Key.Up => () => _list.Move(-1, shift),
            Key.PageDown => () => _list.Move(_list.PageSize, shift),
            Key.PageUp => () => _list.Move(-_list.PageSize, shift),
            Key.Space when _list.Current is not null => ShowQuickPreview,
            Key.Delete => DeleteChosen,
            Key.Enter when _list.Current is { } row => () => Go(row.Path, FileActions.Open),
            _ => null,
        };
        if (action is null)
            return;
        e.Handled = true;
        Try(action);
    }

    /// <summary>Beside the window, which must not wait for a disk.</summary>
    private async void Go(string path, Action<string> how)
    {
        try
        {
            await Task.Run(() => how(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _status.Text = ex.Message;
        }
    }

    private void Try(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            _status.Text = ex.Message;
        }
    }
}
