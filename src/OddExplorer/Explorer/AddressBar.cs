using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using OddExplorer.Files;
using OddExplorer.Services;
using OddExplorer.UI;
using OddSnap.UI;
using Button = Wpf.Ui.Controls.Button;
using ControlAppearance = Wpf.Ui.Controls.ControlAppearance;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using TextBox = System.Windows.Controls.TextBox;

namespace OddExplorer.Explorer;

/// <summary>
/// The way to the folder. A click on a part goes there, files can be dropped on each, the small arrows show what else is
/// in it, and a click beside them turns it into a box to type in.
/// </summary>
internal sealed class AddressBar : Border
{
    private readonly StackPanel _parts = new() { Orientation = System.Windows.Controls.Orientation.Horizontal };
    private readonly TextBox _box = new() { FontSize = Sizes.Text, BorderThickness = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent, Padding = new Thickness(6, 0, 6, 0), MinHeight = 0, Height = 30, VerticalContentAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed, FocusVisualStyle = null };
    private readonly Popup _popup = new() { Placement = PlacementMode.Bottom, VerticalOffset = 4, StaysOpen = true, AllowsTransparency = true };
    private readonly StackPanel _suggested = new();
    private readonly System.Windows.Threading.DispatcherTimer _spring = new() { Interval = TimeSpan.FromMilliseconds(900) };
    private Location _place = Location.Home;
    private IReadOnlyList<string> _offers = [];
    private int _offer = -1, _asked;
    private string? _springsTo;
    private bool _completes;

    public AddressBar()
    {
        Height = Sizes.ControlHeight;
        CornerRadius = new CornerRadius(4);
        BorderThickness = new Thickness(1);
        ClipToBounds = true;
        SetResourceReference(BackgroundProperty, "ControlFillColorDefaultBrush");
        SetResourceReference(BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        LocalizationService.SetSkipContentLocalization(this, true);
        LocalizationService.SetIsLeftToRight(this, true);
        _box.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "TextFillColorPrimaryBrush");
        SearchWindow.TakeFrameAway(_box);
        _box.Padding = new Thickness(8, 0, 8, 0);
        AutomationProperties.SetName(_box, Words.T("Address"));
        AutomationProperties.SetName(this, Words.T("Address"));
        Child = new Grid { Children = { _parts, _box } };

        var list = new Border { Child = _suggested };
        MenuCard.Dress(list);
        _popup.Child = list;
        _popup.PlacementTarget = this;

        MouseLeftButtonDown += (_, e) =>
        {
            if (_box.Visibility == Visibility.Visible)
                return;
            e.Handled = true;
            StartTyping();
        };
        MouseRightButtonUp += (_, e) =>
        {
            // While somebody types, the box has a menu of its own.
            if (e.Handled || IsTyping)
                return;
            e.Handled = true;
            ShowMenu(PathNow);
        };
        SizeChanged += (_, _) => Build();
        _box.PreviewKeyDown += Typed;
        _box.TextChanged += (_, _) => Suggest();
        _box.LostKeyboardFocus += (_, _) => StopTyping();
        _spring.Tick += (_, _) =>
        {
            _spring.Stop();
            if (_springsTo is { } folder)
                Requested?.Invoke(Location.Folder(folder));
        };
    }

    public event Action<Location>? Requested;
    public event Action<Location>? ElsewhereRequested;

    /// <summary>What was typed is a file: it is shown in its folder.</summary>
    public event Action<string>? FileRequested;
    public event Action<string>? SearchRequested;
    public event Action<string>? TerminalRequested;
    public event Action<string>? CopyRequested;
    public event Action<string, IReadOnlyList<string>, DropWish>? Dropped;

    /// <summary>After typing the keyboard goes back to the files.</summary>
    public event Action? Left;
    public bool IsTyping => _box.Visibility == Visibility.Visible;
    internal TextBox Box => _box;
    internal IEnumerable<string> ShownParts => _parts.Children.OfType<Button>().Select(part => part.Tag as string).OfType<string>();

    public void Show(Location place)
    {
        // The drives were read again, and someone may be typing meanwhile.
        if (place != _place)
            StopTyping();
        _place = place;
        Build();
    }

    /// <summary>From the drive or the own folder down to here.</summary>
    internal static List<(string Name, string? Path)> PartsOf(Location place)
    {
        if (place.Kind is not (PageKind.Folder or PageKind.Zip or PageKind.Phone))
            return [(place.Title, null)];
        var parts = new List<(string, string?)>();
        if (place.Kind == PageKind.Phone)
        {
            for (var at = place; at is { Kind: PageKind.Phone }; at = at.Parent)
                parts.Insert(0, (at.Title, PhonePlace.PathOf(at.Path, at.Query)));
            return parts;
        }

        string home = Path.TrimEndingDirectorySeparator(Words.Home);
        string whole = place.Kind == PageKind.Zip ? Packed.PathOf(place.Path, place.Query) : place.Path;
        for (string? at = Path.TrimEndingDirectorySeparator(whole); at is { Length: > 0 }; at = Path.GetDirectoryName(at))
        {
            // "Home" stands for everything above the own folder, as on Linux and the Mac.
            bool isHome = Finder.Same(at, home);
            parts.Insert(0, (isHome ? NameOfHome() : Location.Folder(at).Title, at));
            if (isHome)
                break;
        }

        return parts;
    }

    /// <summary>Inside a ZIP file the last parts are no folders of the disk, and on a phone all of them.</summary>
    private Location To(string path) => _place.Kind == PageKind.Phone ? Location.Phone(_place.Path, path[PhonePlace.PathOf(_place.Path, "").Length..].Trim(Path.DirectorySeparatorChar).Replace(Path.DirectorySeparatorChar, '/')) : _place.Kind == PageKind.Zip && path.Length >= _place.Path.Length && path.StartsWith(_place.Path, StringComparison.Ordinal)
        ? Location.Zip(_place.Path, path[_place.Path.Length..].Trim(Path.DirectorySeparatorChar).Replace(Path.DirectorySeparatorChar, '/')) : Location.Folder(path);

    private static string NameOfHome() => KnownPlaces.Current.NameOfHome is { Length: > 0 } name ? name : Path.GetFileName(Path.TrimEndingDirectorySeparator(Words.Home));

    private void Build()
    {
        _parts.Children.Clear();
        var parts = PartsOf(_place);
        double room = ActualWidth - 64; // some empty place to click into always stays
        double used = 0;
        int first = parts.Count;
        for (int i = parts.Count - 1; i >= 0; i--)
        {
            // Its letters are only known once it is in the window.
            UIElement[] pair = [Part(parts[i].Name, parts[i].Path), Arrow(parts[i].Path)];
            for (int k = 0; k < pair.Length; k++)
            {
                _parts.Children.Insert(k, pair[k]);
                pair[k].Measure(new System.Windows.Size(double.PositiveInfinity, 30));
            }

            double width = pair.Sum(one => one.DesiredSize.Width);
            if (used + width + (i > 0 ? 36 : 0) > room && first < parts.Count)
            {
                _parts.Children.RemoveRange(0, pair.Length);
                break;
            }

            used += width;
            first = i;
        }

        if (first > 0)
        {
            Button more = null!;
            more = Small("\uE712", Words.T("Folders above"), () =>
            {
                var menu = ItemMenu.New();
                foreach (var (name, path) in parts.Take(first).Reverse())
                    menu.Items.Add(ItemMenu.Named(name, () => Requested?.Invoke(To(path!))));
                menu.PlacementTarget = more;
                menu.Placement = PlacementMode.Bottom;
                menu.IsOpen = true;
            });
            _parts.Children.Insert(0, more);
        }
    }

    private Button Part(string name, string? path)
    {
        var part = new Button { Content = new TextBlock { Text = name.Length > 32 ? name[..30].TrimEnd() + "…" : name, FontSize = Sizes.Text }, Appearance = ControlAppearance.Transparent, BorderThickness = new Thickness(0), Height = 28, MinWidth = 0, Padding = new Thickness(6, 0, 6, 0), Margin = new Thickness(1, 0, 0, 0), Focusable = false, Tag = name };
        AutomationProperties.SetName(part, name);
        if (path is null)
            return part;
        part.ToolTip = path;
        part.Click += (_, _) => Requested?.Invoke(To(path));
        part.MouseDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Middle)
                return;
            e.Handled = true;
            ElsewhereRequested?.Invoke(To(path));
        };
        part.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShowMenu(path);
        };
        if (To(path).Kind != PageKind.Folder)
            return part;
        DropTarget.Make(part, () => path, (files, wish) => Dropped?.Invoke(path, files, wish), over =>
        {
            _springsTo = over ? path : null;
            _spring.Stop();
            if (over)
                _spring.Start();
        });
        return part;
    }

    private Button Arrow(string? path)
    {
        Button arrow = null!;
        arrow = Small("\uE76C", Words.T("Folders in it"), () => _ = ShowFolders(arrow, path));
        arrow.Visibility = path is null || To(path).Kind != PageKind.Folder ? Visibility.Collapsed : Visibility.Visible;
        return arrow;
    }

    private static Button Small(string glyph, string name, Action clicked)
    {
        var button = new Button { Content = Icons.Of(glyph, 9), Appearance = ControlAppearance.Transparent, BorderThickness = new Thickness(0), Height = 28, Width = 20, MinWidth = 0, Padding = new Thickness(0), Focusable = false };
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => clicked();
        return button;
    }

    /// <summary>What stands here in letters. null for a page that is no place on the disk.</summary>
    private string? PathNow => PartsOf(_place)[^1].Path;

    private void ShowMenu(string? path)
    {
        var menu = ItemMenu.New();
        if (path is not null)
        {
            if (path != PathNow)
                menu.Items.Add(ItemMenu.Entry("Open", () => Requested?.Invoke(To(path))));
            menu.Items.Add(ItemMenu.Entry("Open in a new tab", () => ElsewhereRequested?.Invoke(To(path))));
            menu.Items.Add(ItemMenu.Entry("Copy path", () => CopyRequested?.Invoke(path)));
        }

        menu.Items.Add(ItemMenu.Entry("Type an address", () => StartTyping(), OperatingSystem.IsMacOS() ? "Ctrl+Shift+G" : "Ctrl+L"));
        menu.PlacementTarget = this;
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    private async Task ShowFolders(Button from, string? path)
    {
        if (path is null)
            return;
        var folders = await Task.Run(() => FoldersIn(path, "", 400));
        var menu = ItemMenu.New();
        menu.MaxHeight = 480;
        foreach (string name in folders)
            menu.Items.Add(ItemMenu.Named(name, () => Requested?.Invoke(Location.Folder(Path.Combine(path, name)))));
        if (folders.Count == 0)
            menu.Items.Add(ItemMenu.Entry("No folders in it", isEnabled: false));
        menu.PlacementTarget = from;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private static List<string> FoldersIn(string path, string start, int most)
    {
        var found = new List<string>();
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            Files.Folder.Read(path, portion => found.AddRange(portion.Where(entry => entry.IsFolder && ((entry.Flags & EntryFlags.Hidden) == 0 || start.StartsWith('.')) && entry.Name.StartsWith(start, StringComparison.CurrentCultureIgnoreCase)).Select(entry => entry.Name)), limit.Token);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException)
        {
            // What was found until then is better than nothing.
        }

        var order = new NaturalOrder(LocalizationService.CurrentCulture);
        found.Sort(order.Compare);
        return found.Count > most ? found[..most] : found;
    }

    // Typing

    public void StartTyping(string? text = null)
    {
        _parts.Visibility = Visibility.Collapsed;
        _box.Visibility = Visibility.Visible;
        _completes = false;
        _box.Text = text ?? (_place.Kind == PageKind.Folder ? _place.Path : _place.Kind == PageKind.Zip ? Packed.PathOf(_place.Path, _place.Query) : _place.Kind == PageKind.Phone ? PhonePlace.ShownPath(_place.Path, _place.Query) : "");
        SetResourceReference(BorderBrushProperty, "AccentFillColorDefaultBrush");
        _box.UpdateLayout();
        _box.Focus();
        if (text is null)
            _box.SelectAll();
        else
            _box.CaretIndex = _box.Text.Length;
        _completes = true;
    }

    private void StopTyping()
    {
        if (!IsTyping)
            return;
        _completes = false;
        _asked++;
        _popup.IsOpen = false;
        _box.Visibility = Visibility.Collapsed;
        _parts.Visibility = Visibility.Visible;
        SetResourceReference(BorderBrushProperty, "ControlStrokeColorDefaultBrush");
    }

    private void Typed(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                StopTyping();
                Left?.Invoke();
                break;
            case Key.Enter:
                Enter(_offer >= 0 && _popup.IsOpen ? _offers[_offer] : _box.Text);
                break;
            case Key.Down or Key.Up when _popup.IsOpen:
                _offer = (_offer + (e.Key == Key.Down ? 1 : -1) + _offers.Count + (_offer < 0 && e.Key == Key.Up ? 1 : 0)) % _offers.Count;
                Paint();
                break;
            case Key.Tab when _popup.IsOpen:
                _box.Text = _offers[Math.Max(0, _offer)] + Path.DirectorySeparatorChar;
                _box.CaretIndex = _box.Text.Length;
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    internal async void Enter(string text)
    {
        string folder = _place.Kind == PageKind.Folder ? _place.Path : "";
        StopTyping();
        Left?.Invoke();
        string typed = text.Trim();
        if (typed.Length == 0)
            return;
        // A server for the Mac to connect to. Its folders are among the drives after that.
        if (OperatingSystem.IsMacOS() && typed.Length > 6 && (typed.StartsWith("smb://", StringComparison.OrdinalIgnoreCase) || typed.StartsWith("afp://", StringComparison.OrdinalIgnoreCase)))
        {
            _ = Task.Run(() => Shell.SystemWindows.ConnectTo(typed));
            return;
        }

        if (Location.OnPhone(typed) is { } phone)
        {
            Requested?.Invoke(phone);
            return;
        }

        // Everything about the disk is asked beside the window: the address may lead to a computer that is off.
        int turn = ++_entered;
        bool isTerminal = folder.Length > 0 && typed.ToLowerInvariant() is "cmd" or "powershell" or "pwsh" or "wt" or "terminal" or "bash";
        var (path, isFile, isFolderHere, named, isMissing) = await Task.Run(() =>
        {
            try
            {
                if (isTerminal && Directory.Exists(Path.Combine(folder, typed)))
                    return (Path.Combine(folder, typed), false, true, null, false);
                string? read = isTerminal ? null : Shell.SystemWindows.FolderNamed(typed) ?? Location.Read(typed, folder);
                var entry = read is null ? null : Files.Folder.Get(read);
                if (read is null && !isTerminal && Location.Called(typed) is { } called)
                    return (null, false, false, called, false);
                var inZip = read is not null && entry is not { IsFolder: true } ? Location.InZip(read) : null;
                // Of a server only the shares are folders, and a drive can be asleep: the page says what is wrong there.
                bool missing = read is not null && entry is null && inZip is null && Path.GetPathRoot(read) is { } root && root != read && Directory.Exists(root);
                return (read, entry is { IsFolder: false }, false, inZip, missing);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return (Location.Read(typed, folder), false, false, null, false); // the page of the folder says what is wrong
            }
        });
        // Whoever went on meanwhile stays where they are.
        if (turn != _entered || IsTyping || (_place.Kind == PageKind.Folder ? _place.Path : "") != folder)
            return;
        if (isTerminal && !isFolderHere)
            TerminalRequested?.Invoke(folder);
        else if (named is not null)
            Requested?.Invoke(named);
        else if (path is null)
            SearchRequested?.Invoke(typed);
        else if (isMissing)
            Missing?.Invoke(typed, path);
        else if (isFile)
            FileRequested?.Invoke(path);
        else
            Requested?.Invoke(Location.Folder(path));
    }

    private int _entered;

    /// <summary>What was typed, and the folder that is not there. Whoever typed it stays where they are, and can make it right.</summary>
    public event Action<string, string>? Missing;


    internal void TypeForTests(string text)
    {
        _completes = true;
        _box.Text = text;
        _box.CaretIndex = text.Length;
    }

    internal IEnumerable<Border> Offered => _suggested.Children.OfType<Border>();

    /// <summary>The folders that start with what is typed.</summary>
    private async void Suggest()
    {
        if (!_completes)
            return;
        int turn = ++_asked;
        string text = _box.Text.Trim('"', ' ');
        int cut = text.LastIndexOfAny(OperatingSystem.IsWindows() ? ['\\', '/'] : ['/']);
        string current = _place.Kind == PageKind.Folder ? _place.Path : "";
        List<string> offers = cut < 0 ? [] : await Task.Run(() => Location.Read(text[..(cut + 1)], current) is { } folder ? FoldersIn(folder, text[(cut + 1)..], 8).Select(name => Path.Combine(folder, name)).ToList() : []);
        if (turn != _asked || !IsTyping)
            return;
        (_offers, _offer) = (offers, -1);
        _suggested.Children.Clear();
        foreach (string offer in offers)
        {
            var line = new Border { Padding = new Thickness(10, 6, 10, 6), CornerRadius = new CornerRadius(4), Background = System.Windows.Media.Brushes.Transparent, Child = new TextBlock { Text = Path.GetFileName(offer), FontSize = Sizes.Text } };
            line.MouseEnter += (_, _) => { _offer = Array.IndexOf([.. offers], offer); Paint(); };
            line.MouseLeftButtonDown += (_, e) => { e.Handled = true; Enter(offer); };
            _suggested.Children.Add(line);
        }

        _suggested.MinWidth = Math.Min(420, ActualWidth);
        _popup.IsOpen = offers.Count > 0;
    }

    private void Paint()
    {
        for (int i = 0; i < _suggested.Children.Count; i++)
            if (i == _offer)
                ((Border)_suggested.Children[i]).SetResourceReference(BackgroundProperty, "SubtleFillColorSecondaryBrush");
            else
                ((Border)_suggested.Children[i]).Background = System.Windows.Media.Brushes.Transparent;
    }
}

/// <summary>A button or line that stands for a folder and takes files that are let go over it.</summary>
internal static class DropTarget
{
    /// <param name="instead">Asked first, also when it is let go (the second value): true when this is not meant for the folder.</param>
    public static void Make(FrameworkElement part, Func<string?> folder, Action<IReadOnlyList<string>, DropWish> dropped, Action<bool>? hovered = null, Func<System.Windows.DragEventArgs, bool, bool>? instead = null)
    {
        part.AllowDrop = true;
        bool isOver = false;
        part.DragEnter += Over;
        part.DragOver += Over;
        part.DragLeave += (_, _) => Leave();
        part.Drop += (_, e) =>
        {
            Leave();
            if (instead?.Invoke(e, true) == true)
            {
                ItemsView.WasTaken = true;
                e.Handled = true;
                return;
            }

            if (folder() is not { } target || ItemsView.HeldIn(e) is not { } files || ItemsView.Possible(e, Commands.WishFor(target, files, ItemsView.WishOfKeys(), ItemsView.IsLent)) is not { } wish)
            {
                e.Effects = System.Windows.DragDropEffects.None;
                return;
            }

            e.Handled = true;
            e.Effects = Drops.Answered(wish, e.AllowedEffects);
            dropped(files, wish);
        };

        void Over(object sender, System.Windows.DragEventArgs e)
        {
            e.Handled = true;
            if (instead?.Invoke(e, false) == true)
            {
                if (isOver)
                    Leave();
                return;
            }

            if (!isOver)
            {
                isOver = true;
                part.Opacity = 0.6;
                hovered?.Invoke(true);
            }

            e.Effects = folder() is { } target && ItemsView.HeldIn(e) is { } files
                ? Drops.Shown(ItemsView.Possible(e, Commands.WishFor(target, files, ItemsView.WishOfKeys(), ItemsView.IsLent)), e.AllowedEffects)
                : System.Windows.DragDropEffects.None;
        }

        void Leave()
        {
            isOver = false;
            part.Opacity = 1;
            hovered?.Invoke(false);
        }
    }
}
