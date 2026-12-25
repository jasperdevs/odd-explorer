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

/// <summary>The places someone goes to most, the drives, the cloud and the network. Files can be dropped on each.</summary>
internal sealed class Sidebar : Border
{
    private readonly Workspace _space;
    private readonly StackPanel _lines = new() { Margin = new Thickness(8, 4, 8, 8) };
    private readonly List<(Location Place, Border Line)> _all = [];
    private readonly System.Windows.Threading.DispatcherTimer _spring = new() { Interval = TimeSpan.FromMilliseconds(900) };
    private Location _current = Location.Home;
    private Location? _springsTo;
    private int _turn;

    public Sidebar(Workspace space)
    {
        _space = space;
        AutomationProperties.SetName(this, Words.T("Places"));
        Child = new ScrollViewer { Content = _lines, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        _spring.Tick += (_, _) =>
        {
            _spring.Stop();
            if (_springsTo is { } place)
                Requested?.Invoke(place);
        };
        Refresh();
    }

    public event Action<Location>? Requested;
    public event Action<Location>? ElsewhereRequested;
    public event Action<string, IReadOnlyList<string>, DropWish>? Dropped;
    public event Action<IReadOnlyList<string>>? Trashed;
    public event Action<string, bool>? FavoriteChanged;
    public event Action<string>? Said;

    /// <summary>The names of the drives are known now, or they are others.</summary>
    public event Action? DrivesRead;
    internal IEnumerable<string> Shown => _all.Select(line => line.Place.Kind == PageKind.Folder ? line.Place.Path : line.Place.Title);

    /// <summary>The favorites. Until someone changes them they are the folders that every system has.</summary>
    public static List<string> Favorites(ExplorerSettings settings) => settings.Favorites ?? [.. KnownPlaces.Current.Standard().Where(place => place.Kind != PlaceKind.Trash).Select(place => place.Path)];

    /// <summary>Drives are asked about beside the window, because one of them may sleep.</summary>
    public void Refresh()
    {
        int turn = ++_turn;
        Task.Run(() => (Favorites: Favorites(_space.Explorer), Standard: KnownPlaces.Current.Standard(), Drives: KnownPlaces.Current.Drives(), Cloud: KnownPlaces.Current.Cloud(), Network: KnownPlaces.Current.Network()))
            .ContinueWith(found => Dispatcher.BeginInvoke(() =>
            {
                if (turn != _turn || !found.IsCompletedSuccessfully)
                    return;
                var (favorites, standard, drives, cloud, network) = found.Result;
                Location.Drives = drives;
                Build(favorites, standard, drives, cloud, network);
                DrivesRead?.Invoke();
            }), TaskScheduler.Default);
    }

    private void Build(List<string> favorites, IReadOnlyList<Place> standard, IReadOnlyList<Drive> drives, IReadOnlyList<Place> cloud, IReadOnlyList<Place> network)
    {
        _lines.Children.Clear();
        _all.Clear();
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
            Line(Location.Folder(path), known is null ? Location.Folder(path).Title : HomePage.NameOf(known), SymbolOf(known?.Kind), menu: menu =>
            {
                menu.Items.Add(new Separator());
                menu.Items.Add(ItemMenu.Entry("Move up", () => Move(path, -1), isEnabled: favorites.IndexOf(path) > 0));
                menu.Items.Add(ItemMenu.Entry("Move down", () => Move(path, 1), isEnabled: favorites.IndexOf(path) < favorites.Count - 1));
                menu.Items.Add(ItemMenu.Entry("Remove from favorites", () => FavoriteChanged?.Invoke(path, false)));
            });
        }

        Line(Location.Trash, Location.TrashName, Icons.Delete);
        var local = drives.Where(drive => drive.Kind != DriveKind.Network).ToList();
        if (local.Count > 0)
            Title("Drives");
        foreach (var drive in local)
            Line(Location.Folder(drive.Path), drive.Name, SymbolOf(drive), drive, menu =>
            {
                if (!drive.CanEject)
                    return;
                menu.Items.Add(new Separator());
                menu.Items.Add(ItemMenu.Entry("Eject", () => Eject(drive), glyph: "\uF847"));
            });
        if (cloud.Count > 0)
            Title("Cloud");
        foreach (var place in cloud)
            Line(Location.Folder(place.Path), place.Name, "\uE753");
        if (network.Count > 0)
            Title("Network");
        foreach (var place in network)
            Line(Location.Folder(place.Path), place.Name, "\uE968");
        Paint();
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
        var all = Favorites(_space.Explorer);
        int at = all.FindIndex(one => Finder.Same(one, path));
        if (at < 0 || at + by < 0 || at + by >= all.Count)
            return;
        (all[at], all[at + by]) = (all[at + by], all[at]);
        _space.Explorer.Favorites = all;
        _space.Settings.Save();
        Refresh();
    }

    private void Eject(Drive drive) => Task.Run(() => (Works: Places.Eject(drive, out string? problem), Problem: problem)).ContinueWith(done => Dispatcher.BeginInvoke(() =>
        Said?.Invoke(done is { IsCompletedSuccessfully: true, Result.Works: true } ? Words.T("You can take {0} out now", drive.Name)
            : done.IsCompletedSuccessfully && done.Result.Problem is { Length: > 0 } problem ? problem : Words.T("{0} is still in use. Close what uses it and try again.", drive.Name))), TaskScheduler.Default);

    private Border Title(string text)
    {
        var title = new TextBlock { Text = Words.T(text), FontSize = Sizes.SmallText, Margin = new Thickness(8, 12, 0, 4) };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
        var line = new Border { Child = title, Background = System.Windows.Media.Brushes.Transparent };
        _lines.Children.Add(line);
        return line;
    }

    private void Line(Location place, string name, string glyph, Drive? drive = null, Action<ContextMenu>? menu = null)
    {
        var icon = Icons.Of(glyph, Sizes.Icon);
        icon.Width = 20;
        var text = new TextBlock { Text = name, FontSize = Sizes.Text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(10, 0, 4, 0) };
        icon.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        LocalizationService.SetSkipContentLocalization(text, true);
        var row = new DockPanel { Margin = new Thickness(8, 0, 0, 0), Children = { icon } };
        string said = name;
        var line = new Spoken(SpokenKind.Line, name, () => IsCurrent(place), () => Requested?.Invoke(place)) { Child = row, Height = 30, CornerRadius = new CornerRadius(4), Background = System.Windows.Media.Brushes.Transparent, Margin = new Thickness(0, 1, 0, 1), Focusable = true, FocusVisualStyle = (Style?)TryFindResource("DefaultControlFocusVisualStyle") };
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
        line.MouseEnter += (_, _) => { if (!IsCurrent(place)) line.SetResourceReference(BackgroundProperty, "SubtleFillColorSecondaryBrush"); };
        line.MouseLeave += (_, _) => Paint();
        line.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (Keyboard.Modifiers == ModifierKeys.Control)
                ElsewhereRequested?.Invoke(place);
            else
                Requested?.Invoke(place);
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
                Requested?.Invoke(place);
            }
            else if (e.Key == Key.Apps || (e.Key == Key.System ? e.SystemKey : e.Key) == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift)
            {
                e.Handled = true;
                OpenMenu(System.Windows.Controls.Primitives.PlacementMode.Bottom);
            }
            else if (e.Key is Key.Down or Key.Up)
            {
                e.Handled = true;
                int to = _all.FindIndex(one => one.Line == line) + (e.Key == Key.Down ? 1 : -1);
                if (to >= 0 && to < _all.Count)
                    _all[to].Line.Focus();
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
            shown.Items.Add(ItemMenu.Entry("Open", () => Requested?.Invoke(place)));
            shown.Items.Add(ItemMenu.Entry("Open in a new tab", () => ElsewhereRequested?.Invoke(place)));
            menu?.Invoke(shown);
            shown.PlacementTarget = line;
            shown.Placement = at;
            shown.IsOpen = true;
        }

        if (place.Kind == PageKind.Folder)
        {
            DropTarget.Make(line, () => place.Path, (files, wish) => Dropped?.Invoke(place.Path, files, wish), over =>
            {
                _springsTo = over ? place : null;
                _spring.Stop();
                if (over)
                    _spring.Start();
            });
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

        _all.Add((place, line));
        _lines.Children.Add(line);
    }

    public void Show(Location place)
    {
        _current = place;
        Paint();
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

    private bool IsCurrent(Location place) => place.Kind == _current.Kind && (place.Kind != PageKind.Folder || Finder.Same(place.Path, _current.Path));

    private void Paint()
    {
        bool found = false; // the own folder can be a favorite and a drive at once: only the first is marked
        foreach (var (place, line) in _all)
        {
            bool isCurrent = !found && IsCurrent(place);
            found |= isCurrent;
            bool bright = isCurrent && TopOfWindow.HasBrightPlace;
            foreach (var part in ((DockPanel)line.Child!).Children)
                Color(part, bright);
            if (isCurrent)
                line.SetResourceReference(BackgroundProperty, bright ? "AccentFillColorDefaultBrush" : "SubtleFillColorSecondaryBrush");
            else
                line.Background = System.Windows.Media.Brushes.Transparent;
            Marks.Outline(line, isCurrent);
            AutomationProperties.SetHelpText(line, isCurrent ? Words.T("Open now") : "");
        }
    }
}
