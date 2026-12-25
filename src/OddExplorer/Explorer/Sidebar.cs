using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using OddExplorer.Files;
using OddExplorer.Services;
using OddExplorer.UI;
using OddSnap.UI;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace OddExplorer.Explorer;

/// <summary>The places someone goes to most, the drives, the cloud and the network. Files can be dropped on each, and each opens to show its folders.</summary>
internal sealed partial class Sidebar : Border
{
    private readonly Workspace _space;
    private readonly StackPanel _lines = new() { Margin = new Thickness(8, 4, 8, 8) };
    private readonly List<Row> _all = [];
    private readonly System.Windows.Threading.DispatcherTimer _spring = new() { Interval = TimeSpan.FromMilliseconds(900) };
    private Location _current = Location.Home;
    private Row? _springsTo;
    private Spoken? _pressedLine;
    private int _turn;

    public Sidebar(Workspace space)
    {
        _space = space;
        AutomationProperties.SetName(this, Words.T("Places"));
        _over.Children.Add(_mark);
        _mark.SetResourceReference(BackgroundProperty, "AccentFillColorDefaultBrush");
        _scroller.Content = new Grid { Children = { _lines, _over } };
        Child = _scroller;
        _spring.Tick += (_, _) =>
        {
            _spring.Stop();
            if (_springsTo is not { } row)
                return;
            if (row.Node is { } node)
                _tree.Open(node);
            Request(row);
        };
        FollowTree();
        Refresh();
    }

    public event Action<Location>? Requested;
    public event Action<Location>? ElsewhereRequested;
    public event Action<string, IReadOnlyList<string>, DropWish>? Dropped;
    public event Action<IReadOnlyList<string>>? Trashed;
    public event Action<string, bool>? FavoriteChanged;
    public event Action<string>? Said;
    public event Action? EmptyRequested;

    /// <summary>The names of the drives are known now, or they are others.</summary>
    public event Action? DrivesRead;
    public bool IsBuilt => _all.Count > 0;
    internal IEnumerable<string> Shown => _all.Select(line => line.Place.Kind == PageKind.Folder ? line.Place.Path : line.Place.Title);

    /// <summary>The favorites. Until someone changes them they are the folders that every system has.</summary>
    public static List<string> Favorites(ExplorerSettings settings) => settings.Favorites ?? [.. KnownPlaces.Current.Standard().Where(place => place.Kind != PlaceKind.Trash).Select(place => place.Path)];

    /// <summary>Drives are asked about beside the window, because one of them may sleep.</summary>
    public void Refresh()
    {
        int turn = ++_turn;
        Task.Run(() => (Favorites: Favorites(_space.Explorer), Standard: KnownPlaces.Current.Standard(), Drives: KnownPlaces.Current.Drives(), Phones: KnownPlaces.Current.Phones(), Cloud: KnownPlaces.Current.Cloud(), Network: KnownPlaces.Current.Network()))
            .ContinueWith(found => Dispatcher.BeginInvoke(() =>
            {
                if (turn != _turn || !found.IsCompletedSuccessfully)
                    return;
                var (favorites, standard, drives, phones, cloud, network) = found.Result;
                (Location.Drives, Location.Phones) = (drives, phones);
                Build(favorites, standard, drives, phones, cloud, network);
                DrivesRead?.Invoke();
            }), TaskScheduler.Default);
    }

    private void Build(List<string> favorites, IReadOnlyList<Place> standard, IReadOnlyList<Drive> drives, IReadOnlyList<Shell.Phone> phones, IReadOnlyList<Place> cloud, IReadOnlyList<Place> network)
    {
        var before = _all.ToList();
        var focused = Focused();
        _lines.Children.Clear();
        _all.Clear();
        _favorites = favorites;
        Line(Location.Home, Words.T("Home"), "\uE80F");
        var favoritesTitle = Title("Favorites");
        // A folder that is let go here becomes one. It is not moved.
        favoritesTitle.AllowDrop = true;
        favoritesTitle.DragOver += (_, e) => { e.Handled = true; e.Effects = Drops.Shown(ItemsView.FilesIn(e) is null ? null : DropWish.Link, e.AllowedEffects); };
        favoritesTitle.Drop += (_, e) =>
        {
            e.Handled = true;
            e.Effects = Drops.Answered(DropWish.Link, e.AllowedEffects);
            if (ItemsView.FilesIn(e) is not { } files)
                return;
            // Looked at beside the window: they can be on a drive that sleeps.
            Task.Run(() => files.Where(Directory.Exists).ToList()).ContinueWith(folders => Dispatcher.BeginInvoke(() =>
            {
                foreach (string folder in folders.Result)
                    FavoriteChanged?.Invoke(folder, true);
            }), TaskScheduler.Default);
        };
        foreach (string path in favorites)
        {
            var known = standard.FirstOrDefault(place => Finder.Same(place.Path, path));
            Line(Location.Folder(path), known is null ? Location.Folder(path).Title : HomePage.NameOf(known), SymbolOf(known?.Kind), "favorite", menu: menu =>
            {
                menu.Items.Add(new Separator());
                menu.Items.Add(ItemMenu.Entry("Move up", () => Move(path, -1), isEnabled: favorites.IndexOf(path) > 0));
                menu.Items.Add(ItemMenu.Entry("Move down", () => Move(path, 1), isEnabled: favorites.IndexOf(path) < favorites.Count - 1));
                menu.Items.Add(ItemMenu.Entry("Remove from favorites", () => FavoriteChanged?.Invoke(path, false)));
            });
        }

        Line(Location.Trash, Location.TrashName, Icons.Delete, menu: menu =>
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(ItemMenu.Entry(Words.OnWindows ? "Empty the Recycle Bin" : "Empty the Trash", () => EmptyRequested?.Invoke()));
        });
        var local = drives.Where(drive => drive.Kind != DriveKind.Network).ToList();
        if (local.Count + phones.Count > 0)
            Title("Drives");
        foreach (var drive in local)
            Line(Location.Folder(drive.Path), drive.Name, SymbolOf(drive), "drive", drive, menu =>
            {
                if (!drive.CanEject)
                    return;
                menu.Items.Add(new Separator());
                menu.Items.Add(ItemMenu.Entry("Eject", () => Eject(drive), glyph: "\uF847"));
            });
        foreach (var phone in phones)
            Line(PhonePage.PlaceOf(phone), Location.NameOf(phone), PhonePage.SymbolOf(phone), "phone");
        if (cloud.Count > 0)
            Title("Cloud");
        foreach (var place in cloud)
            Line(Location.Folder(place.Path), place.Name, "\uE753", "cloud");
        if (network.Count > 0)
            Title("Network");
        foreach (var place in network)
            Line(Location.Folder(place.Path), place.Name, "\uE968", "network", menu: menu =>
            {
                menu.Items.Add(new Separator());
                menu.Items.Add(ItemMenu.Entry("Disconnect", () => Disconnect(place)));
            });
        KeepTree(before, focused);
    }

    public static string SymbolOf(Drive drive) => drive.Kind switch { DriveKind.Removable => "\uE88E", DriveKind.Optical => "\uE958", _ => "\uEDA2" };
    public static string SymbolOf(PlaceKind? kind) => kind switch
    {
        PlaceKind.Home => "\uE77B",
        PlaceKind.Desktop => "\uE7F4",
        PlaceKind.Documents => "\uE8A5",
        PlaceKind.Downloads => "\uE896",
        PlaceKind.Pictures => "\uE91B",
        PlaceKind.Music => "\uE8D6",
        PlaceKind.Videos => "\uE714",
        _ => "\uE8B7"
    };

    private void Move(string path, int by)
    {
        int at = Favorites(_space.Explorer).FindIndex(one => Finder.Same(one, path));
        if (at >= 0)
            PutBefore([path], by < 0 ? at - 1 : at + 2);
    }

    /// <summary>Folders become favorites at a certain place, or get another one.</summary>
    internal void PutBefore(IReadOnlyList<string> folders, int place)
    {
        List<string> all = [.. Favorites(_space.Explorer)];
        bool IsOne(string path) => folders.Any(folder => Finder.Same(folder, path));
        string? next = all.Skip(Math.Max(0, place)).FirstOrDefault(path => !IsOne(path));
        all.RemoveAll(IsOne);
        all.InsertRange(next is null ? all.Count : all.IndexOf(next), folders);
        _space.Explorer.Favorites = all;
        _space.Settings.Save();
        Refresh();
    }

    /// <summary>For F6: the line of the open folder, or the first one.</summary>
    public bool FocusCurrent() => _all.Count > 0 && FocusOn(_marked ?? (object?)_all.FirstOrDefault(IsMarked) ?? _all[0]);

    /// <summary>Copies to it are finished first. That can take a while, and then somebody has to know why nothing happens.</summary>
    private async Task LetGo(string path)
    {
        var letGo = _space.Jobs.LetGo(path);
        if (await Task.WhenAny(letGo, Task.Delay(500)) != letGo)
            Said?.Invoke(Words.T("Finishing the copies first"));
        await letGo;
    }

    public async void Eject(Drive drive)
    {
        await LetGo(drive.Path);
        await EjectNow(drive);
    }

    private Task EjectNow(Drive drive) => Task.Run(() => (Works: Places.Eject(drive, out string? problem), Problem: problem)).ContinueWith(done => Dispatcher.BeginInvoke(() =>
        Said?.Invoke(done is { IsCompletedSuccessfully: true, Result.Works: true } ? Words.T("You can take {0} out now", drive.Name)
            : done.IsCompletedSuccessfully && done.Result.Problem is { Length: > 0 } problem ? problem : Words.T("{0} is still in use. Close what uses it and try again.", drive.Name))), TaskScheduler.Default);

    private async void Disconnect(Place place)
    {
        await LetGo(place.Path);
        await DisconnectNow(place);
    }

    private Task DisconnectNow(Place place) => Task.Run(() => KnownPlaces.Current.Disconnect(place)).ContinueWith(done => Dispatcher.BeginInvoke(() =>
    {
        Said?.Invoke(done is { IsCompletedSuccessfully: true, Result.Works: true } ? Words.T("{0} is disconnected", place.Name)
            : done.IsCompletedSuccessfully && done.Result.Problem is { Length: > 0 } problem ? problem : Words.T("Files on {0} are still open. Close them and try again.", place.Name));
        Refresh();
    }), TaskScheduler.Default);

    private Border Title(string text)
    {
        var title = new TextBlock { Text = Words.T(text), FontSize = Sizes.SmallText, Margin = new Thickness(8, 12, 0, 4) };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
        var line = new Border { Child = title, Background = System.Windows.Media.Brushes.Transparent };
        _lines.Children.Add(line);
        return line;
    }

    private void Line(Location place, string name, string glyph, string section = "", Drive? drive = null, Action<ContextMenu>? menu = null)
    {
        var node = place.Kind == PageKind.Folder ? RootFor(section, place.Path, name) : null;
        var row = Make(place, name, glyph, node, drive, menu);
        _all.Add(row);
        _lines.Children.Add(row.Line);
        if (section == "favorite")
            CanBeMoved(row);
        if (node is not null)
            _lines.Children.Add(BranchOf(node));
    }

    /// <summary>A line of the sidebar, or of the folders under one.</summary>
    private Row Make(Location place, string name, string glyph, TreeNode? node, Drive? drive = null, Action<ContextMenu>? menu = null)
    {
        double left = 8 + 14 * Math.Min(node?.Depth ?? 0, 12);
        var icon = Icons.Of(glyph, Sizes.Icon);
        icon.Width = 20;
        var text = new TextBlock { Text = name, FontSize = Sizes.Text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(10, 0, 4, 0) };
        icon.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        LocalizationService.SetSkipContentLocalization(text, true);
        var row = new DockPanel { Margin = new Thickness(left, 0, 0, 0), Children = { icon } };
        string said = name;
        Row made = null!;
        var arrow = node is null ? null : MakeArrow(left);
        var line = new Spoken(SpokenKind.Line, name, () => IsMarked(made), () => Request(made)) { IsOpen = node is null ? null : () => node.IsOpen, Open = open => Open(node!, open), Child = arrow is null ? row : new Grid { Children = { row, arrow } }, Height = 30, CornerRadius = new CornerRadius(4), Background = System.Windows.Media.Brushes.Transparent, Margin = new Thickness(0, 1, 0, 1), Focusable = true, FocusVisualStyle = (Style?)TryFindResource("DefaultControlFocusVisualStyle") };
        if (drive is { IsReady: true, Total: > 0 })
        {
            // How full it is, as a thin line under the name.
            var bar = new Grid { Height = 3, Margin = new Thickness(10, 2, 8, 0) };
            double full = Math.Clamp(1 - (double)drive.Free / drive.Total, 0, 1);
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.01, full), GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.001, 1 - full), GridUnitType.Star) });
            var back = new Border { CornerRadius = new CornerRadius(1.5) };
            back.SetResourceReference(BackgroundProperty, "ControlStrongStrokeColorDisabledBrush");
            var used = new Border { CornerRadius = new CornerRadius(1.5) };
            used.Tag = full > 0.92 ? "SystemFillColorCriticalBrush" : "AccentFillColorDefaultBrush";
            Grid.SetColumnSpan(back, 2);
            bar.Children.Add(back);
            bar.Children.Add(used);
            text.VerticalAlignment = VerticalAlignment.Bottom;
            row.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { text, bar } });
            line.Height = 38;
            line.ToolTip = said = $"{name}, {Words.T("{0} free of {1}", Words.Size(drive.Free), Words.Size(drive.Total))}";
        }
        else
        {
            row.Children.Add(text);
            if (place.Kind == PageKind.Folder)
                line.ToolTip = place.Path;
        }

        AutomationProperties.SetName(line, said);
        made = new Row(place, line, row, arrow, node);
        line.MouseEnter += (_, _) => Paint(made);
        line.MouseLeave += (_, _) => Paint(made);
        line.GotKeyboardFocus += (_, _) => Paint(made);
        line.LostKeyboardFocus += (_, _) => Paint(made);
        line.MouseLeftButtonDown += (_, _) => _pressedLine = line;
        line.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            bool beganHere = _pressedLine == line;
            _pressedLine = null;
            if (!beganHere)
                return;
            if (node is not null && e.GetPosition(line).X is var x && x < left + 2 && x > left - 18)
                Open(node, !node.IsOpen);
            else if (Keyboard.Modifiers == ModifierKeys.Control)
                ElsewhereRequested?.Invoke(place);
            else
                Request(made);
        };
        line.MouseDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Middle)
                return;
            e.Handled = true;
            ElsewhereRequested?.Invoke(place);
        };
        line.KeyDown += (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Space)
            {
                e.Handled = true;
                Request(made);
            }
            else if (e.Key == Key.Apps || (e.Key == Key.System ? e.SystemKey : e.Key) == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift)
            {
                e.Handled = true;
                OpenMenu(System.Windows.Controls.Primitives.PlacementMode.Bottom);
            }
            else if (Keyboard.Modifiers == ModifierKeys.None && Walk(made, e.Key))
            {
                e.Handled = true;
            }
        };
        line.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            OpenMenu(System.Windows.Controls.Primitives.PlacementMode.MousePoint);
        };

        void OpenMenu(System.Windows.Controls.Primitives.PlacementMode at)
        {
            var shown = ItemMenu.New();
            shown.Items.Add(ItemMenu.Entry("Open", () => Request(made)));
            shown.Items.Add(ItemMenu.Entry("Open in a new tab", () => ElsewhereRequested?.Invoke(place)));
            menu?.Invoke(shown);
            if (_current.Kind == PageKind.Folder && node is not null)
            {
                shown.Items.Add(new Separator());
                shown.Items.Add(ItemMenu.Entry("Show the open folder", ShowOpenFolder, "Ctrl+Shift+E"));
            }

            shown.PlacementTarget = line;
            shown.Placement = at;
            shown.IsOpen = true;
        }

        if (place.Kind == PageKind.Folder)
        {
            line.DragOver += (_, e) => ScrollWhileDragging(e);
            line.DragLeave += (_, _) => { _mark.Visibility = Visibility.Collapsed; _scrollOn.Stop(); };
            line.Drop += (_, _) => { _mark.Visibility = Visibility.Collapsed; _scrollOn.Stop(); };
            DropTarget.Make(line, () => place.Path, (files, wish) => Dropped?.Invoke(place.Path, files, wish), over =>
            {
                _springsTo = over ? made : null;
                _spring.Stop();
                if (over)
                    _spring.Start();
            }, (e, letGo) => Between(made, e, letGo));
        }
        else if (place.Kind == PageKind.Trash)
        {
            line.AllowDrop = true;
            line.DragOver += (_, e) => { e.Handled = true; e.Effects = CanTrash(e) ? Drops.Shown(DropWish.Move, e.AllowedEffects) : System.Windows.DragDropEffects.None; };
            line.Drop += (_, e) =>
            {
                e.Handled = true;
                bool can = CanTrash(e);
                e.Effects = can ? Drops.Answered(DropWish.Move, e.AllowedEffects) : System.Windows.DragDropEffects.None;
                if (can)
                    Trashed?.Invoke(ItemsView.FilesIn(e)!);
            };

            // A program that only lets its files be copied does not want them deleted.
            static bool CanTrash(System.Windows.DragEventArgs e) => ItemsView.FilesIn(e) is not null && ItemsView.Possible(e, DropWish.Move) == DropWish.Move;
        }

        return made;
    }

    public void Show(Location place)
    {
        bool isOther = place.Kind != _current.Kind || place.Path != _current.Path;
        _current = place;
        Mark();
        if (isOther && _space.Explorer.TreeFollows)
            ShowOpenFolder();
    }

    /// <summary>What stands on the color of the system is white.</summary>
    private static void Color(object part, bool bright)
    {
        if (part is TextBlock text)
            text.SetResourceReference(TextBlock.ForegroundProperty, bright ? "TextOnAccentFillColorPrimaryBrush" : text.Width == 20 ? "TextFillColorSecondaryBrush" : "TextFillColorPrimaryBrush");
        else if (part is StackPanel { Children: [TextBlock name, Grid { Children: [_, Border { Tag: string color } used] }] })
        {
            Color(name, bright);
            used.SetResourceReference(BackgroundProperty, bright ? "TextOnAccentFillColorPrimaryBrush" : color);
        }
    }

    private void Paint(Row row)
    {
        bool isCurrent = IsMarked(row), bright = isCurrent && TopOfWindow.HasBrightPlace;
        foreach (var part in row.Content.Children)
            Color(part, bright);
        if (isCurrent)
            row.Line.SetResourceReference(BackgroundProperty, bright ? "AccentFillColorDefaultBrush" : "SubtleFillColorSecondaryBrush");
        else if (row.Line.IsMouseOver)
            row.Line.SetResourceReference(BackgroundProperty, "SubtleFillColorSecondaryBrush");
        else
            row.Line.Background = System.Windows.Media.Brushes.Transparent;
        Marks.Outline(row.Line, isCurrent);
        PaintArrow(row, bright);
        AutomationProperties.SetHelpText(row.Line, Help(row, isCurrent));
    }
}
