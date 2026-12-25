using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using OddExplorer.Engine;
using OddExplorer.Files;
using OddExplorer.Services;
using OddExplorer.Shell;
using OddExplorer.UI;
using OddSnap.UI;
using Button = Wpf.Ui.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Image = System.Windows.Controls.Image;
using TextBox = System.Windows.Controls.TextBox;

namespace OddExplorer.Explorer;

/// <summary>
/// What a file, a folder or several of them are, and who may do what with them. Linux has no window of the system for it that is
/// there on every desktop. What is chosen here is done at once, and what did not work is said below it.
/// </summary>
internal sealed class PropertiesWindow : Window
{
    private const double LabelWidth = 96, ChoiceWidth = 200, IconSize = 48;

    /// <summary>Windows and Macs have a window of their own, which people know.</summary>
    internal static bool IsUsed { get; set; } = OperatingSystem.IsLinux();

    /// <param name="File">null: the system says nothing about its permissions.</param>
    private sealed record Thing(string Path, Entry Entry, UnixFile? File, string Owner, string Group);

    private static readonly List<PropertiesWindow> Shown = [];
    private readonly IReadOnlyList<string> _paths;
    private readonly CancellationTokenSource _closed = new();
    private readonly Image _picture = new() { Width = IconSize, Height = IconSize, Stretch = Stretch.Uniform };
    private readonly KindIcon _icon = new() { Width = IconSize, Height = IconSize };
    private readonly TextBlock _name = new() { FontSize = Sizes.Subtitle, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 84 };
    private readonly TextBlock _kind = Text("TextFillColorSecondaryBrush");
    private readonly StackPanel _facts = new() { Margin = new Thickness(0, 16, 0, 0) }, _rights = new();
    private readonly TextBlock _size = Text(), _sizeMore = Text("TextFillColorSecondaryBrush", Sizes.SmallText);
    private readonly TextBlock _said = Text("TextFillColorSecondaryBrush", Sizes.SmallText);
    private readonly Dictionary<Who, (TextBlock Name, ComboBox Choice)> _choices = [];
    private readonly CheckBox _runs = new() { FontSize = Sizes.Text, Margin = new Thickness(0, 8, 0, 0) };
    private readonly Button _inside;
    private IReadOnlyList<Thing> _things = [];
    private CancellationTokenSource? _changing;
    private Task _work = Task.CompletedTask;
    private int _turn;
    private bool _isFilling;
    private string _problem = "";

    /// <summary>Opens it by the window it belongs to. The same files a second time bring the first one back.</summary>
    public static async void Open(Window? owner, IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
            return;
        if (Shown.FirstOrDefault(open => open._paths.SequenceEqual(paths)) is { } there)
        {
            there.Activate();
            return;
        }

        var window = new PropertiesWindow(paths) { Owner = owner };
        Shown.Add(window);
        // It opens with everything in it. A server that does not answer must not keep it away, and then the rest comes later.
        await Task.WhenAny(window.Known, Task.Delay(400));
        if (owner is { IsVisible: false })
        {
            Shown.Remove(window);
            return;
        }

        window.Show();
        window.Activate();
    }

    public PropertiesWindow(IReadOnlyList<string> paths)
    {
        _paths = paths;
        Title = Words.T("Properties");
        Width = 432;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(FontFamilyProperty, "UiFontFamily");
        SetResourceReference(ForegroundProperty, "TextFillColorPrimaryBrush");
        OddSnapWindowChrome.Apply(this);
        LocalizationService.SetSkipContentLocalization(this, true);

        LocalizationService.SetIsLeftToRight(_name, true);
        _name.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        _name.Text = paths.Count == 1 ? NameOf(paths[0]) : Words.T("{0} items", Words.Number(paths.Count));
        _name.ToolTip = paths.Count == 1 ? _name.Text : null;
        AutomationProperties.SetName(this, Words.T("Properties of {0}", _name.Text));
        _kind.Text = Words.T("Looking...");
        _icon.SetResourceReference(KindIcon.ForegroundProperty, "TextFillColorSecondaryBrush");
        _picture.Visibility = Visibility.Collapsed;
        var pictures = new Grid { Width = IconSize, Height = IconSize, Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Top, Children = { _icon, _picture } };
        DockPanel.SetDock(pictures, Dock.Left);
        var top = new DockPanel { Children = { pictures, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _name, _kind } } } };

        _inside = new Button { Height = Sizes.ControlHeight, FontSize = Sizes.Text, Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        _inside.Click += (_, _) => ChangeInside();
        AutomationProperties.SetLiveSetting(_said, AutomationLiveSetting.Polite);
        _said.Margin = new Thickness(0, 12, 0, 0);
        _said.Visibility = Visibility.Collapsed;
        BuildRights();

        var body = new StackPanel { Margin = new Thickness(Sizes.WindowEdge, 20, Sizes.WindowEdge, Sizes.WindowEdge), Children = { top, _facts, _rights } };
        var scroller = new ScrollViewer
        {
            Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false,
            MaxHeight = Math.Max(240, (WindowPlacement.WorkAreaOf(this).Height - 72) / UiScale.Current),
        };
        var border = new Border { Child = scroller, BorderThickness = Look.Outline };
        border.SetResourceReference(Border.BorderBrushProperty, "SurfaceStrokeColorFlyoutBrush");
        Content = border;
        UiScale.ApplyToWindow(this, border, scaleWindowBounds: true);

        PreviewKeyDown += (_, e) =>
        {
            // An open list takes the first one for itself.
            if (e.Key != Key.Escape || _choices.Values.Any(one => one.Choice.IsDropDownOpen))
                return;
            e.Handled = true;
            Close();
        };
        Loaded += (_, _) =>
        {
            // Several of them do not hide each other.
            int before = Shown.Count(open => open != this && open.IsVisible && open.Owner == Owner);
            if (before > 0 && !double.IsNaN(Left) && !double.IsNaN(Top))
                (Left, Top) = (Left + 28 * (before % 8), Top + 28 * (before % 8));
        };
        // What somebody said yes to goes on to its end. Only the counting has no use anymore.
        Closed += (_, _) =>
        {
            Shown.Remove(this);
            _closed.Cancel();
        };
        Known = LoadAsync();
    }

    /// <summary>Everything is shown but the size of folders, which takes as long as it takes.</summary>
    internal Task Known { get; }
    internal Task Counted { get; private set; } = Task.CompletedTask;
    internal Task Changed { get; private set; } = Task.CompletedTask;
    internal string Said => _said.Visibility == Visibility.Visible ? _said.Text : "";
    internal ComboBox ChoiceOf(Who who) => _choices[who].Choice;
    internal string NameOf(Who who) => _choices[who].Name.Text;
    internal CheckBox RunsBox => _runs;
    internal Button InsideButton => _inside;
    internal bool HasRights => _rights.Visibility == Visibility.Visible;
    internal string SizeText => _size.Text + "\n" + _sizeMore.Text;
    internal string Facts => string.Join("\n", _facts.Children.OfType<Grid>().Select(row => AutomationProperties.GetName(row)));

    private static string NameOf(string path) => Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) is { Length: > 0 } name ? name : path;

    // Reading

    private static Thing? Read(string path)
    {
        if (Folder.Get(path) is not { } entry)
            return null;
        var files = Permissions.Files;
        var file = files?.Read(path);
        return new Thing(path, entry, file, file?.Owner is { } owner ? files!.OwnerName(owner) : "", file?.Group is { } group ? files!.GroupName(group) : "");
    }

    private async Task LoadAsync()
    {
        // Threads of their own: a server that does not answer would hold up what else waits for one.
        var (things, target, app) = await Task.Factory.StartNew(() =>
        {
            var found = _paths.Select(Read).OfType<Thing>().ToList();
            string? leadsTo = found is [{ Entry.IsLink: true } link] ? Shortcuts.TargetOf(link.Path) : null;
            var opens = found is [{ Entry: { IsFolder: false, IsLink: false } } file] ? OpenWith.For(file.Path).FirstOrDefault(one => one.IsDefault) : null;
            return (found, leadsTo is null ? null : ((string Path, bool IsThere)?)(leadsTo, Path.Exists(leadsTo)), opens);
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        if (_closed.IsCancellationRequested)
            return;
        _things = things;
        if (things.Count == 0)
        {
            _kind.Text = Words.T(_paths.Count == 1 ? "It is not there anymore" : "They are not there anymore");
            return;
        }

        int folders = things.Count(thing => thing.Entry.IsFolder);
        var first = things[0];
        string? above = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(first.Path));
        var item = new Item(above ?? first.Path, first.Entry);
        if (_paths.Count == 1)
        {
            _kind.Text = first.Entry.IsLink ? Words.T(first.Entry.IsFolder ? "Link to a folder" : "Link") : Words.KindOf(item);
            _icon.Kind = item.Kind;
            ShowPicture(item);
        }
        else
        {
            _name.Text = Words.Things(things.Count, folders);
            _icon.Kind = things.Select(thing => thing.Entry.IsFolder ? FileKind.Folder : FileKinds.OfName(thing.Entry.Name)).Distinct().ToList() is [var kind] ? kind : FileKind.Other;
            _kind.Text = folders > 0 && folders < things.Count ? Words.T("{0} and {1}", Words.Things(things.Count - folders, 0), Words.Things(folders, folders)) : "";
            _kind.Visibility = _kind.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        var where = PathBox("Where", _paths.Count == 1 ? above ?? first.Path : CommonFolder(things.Select(thing => thing.Path)));
        if (_paths.Count == 1)
        {
            var copy = SearchWindow.IconButton(Icons.Copy, "Copy path", () => FileClipboard.Current.PutText(first.Path));
            // Its picture ends where the lists below end, and the row is no higher because of it.
            copy.Margin = new Thickness(4, -6, -8, -6);
            copy.VerticalAlignment = VerticalAlignment.Top;
            Add("Where", where.Text, where, copy);
        }
        else
        {
            Add("Where", where.Text, where);
        }

        if (first.Entry.IsLink && _paths.Count == 1)
        {
            ShowLink(target);
        }
        else
        {
            ShowSize(things);
            Add("Size", "", new StackPanel { Children = { _size, _sizeMore } });
        }

        if (_paths.Count == 1)
        {
            if (first.Entry.ModifiedTicksUtc > 0)
                AddDate("Changed", item.Modified);
            if (first.File?.CreatedUtc is { } created)
                AddDate("Created", created);
            // A folder is "opened" by everything that lists what is in it, and that says nothing.
            if (first.File is { IsFolder: false, IsLink: false, OpenedUtc: { } opened })
                AddDate("Last opened", opened);
            if (first.Entry is { IsFolder: false, IsLink: false } && (app is not null || first.File is null || !Permissions.IsProgram(first.File.Mode)))
                AddApp(app);
        }

        ShowRights();
        if (IsVisible)
            where.Focus();
        else
            Loaded += (_, _) => where.Focus();
    }

    /// <summary>The folder that all of them are in, somewhere below it.</summary>
    internal static string CommonFolder(IEnumerable<string> paths)
    {
        string? common = null;
        foreach (string path in paths)
        {
            string folder = Path.GetDirectoryName(path) ?? path;
            common ??= folder;
            while (common != folder && !folder.StartsWith(Path.EndsInDirectorySeparator(common) ? common : common + Path.DirectorySeparatorChar, StringComparison.Ordinal) && Path.GetDirectoryName(common) is { } above)
                common = above;
        }

        return common ?? "";
    }

    private void ShowPicture(Item item)
    {
        int size = (int)Math.Ceiling(IconSize * VisualTreeHelper.GetDpi(this).DpiScaleX * UiScale.Current);
        var (known, _, isFinal) = ItemPictures.Shared.Look(item, size, !item.IsFolder);
        if (known is not null)
            Set(known);
        if (!isFinal)
            ItemPictures.Shared.Ask(item, size, !item.IsFolder, () => !_closed.IsCancellationRequested, (picture, _) => Set(picture));

        void Set(ImageSource picture)
        {
            (_picture.Source, _picture.Visibility, _icon.Visibility) = (picture, Visibility.Visible, Visibility.Collapsed);
        }
    }

    // Facts

    private static TextBlock Text(string brush = "TextFillColorPrimaryBrush", double size = Sizes.Text)
    {
        var text = new TextBlock { FontSize = size, TextWrapping = TextWrapping.Wrap };
        text.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return text;
    }

    private void Add(string name, string said, FrameworkElement value, FrameworkElement? button = null)
    {
        var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(LabelWidth) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = Text("TextFillColorSecondaryBrush");
        label.Text = Words.T(name);
        Grid.SetColumn(value, 1);
        row.Children.Add(label);
        row.Children.Add(value);
        if (button is not null)
        {
            Grid.SetColumn(button, 2);
            row.Children.Add(button);
        }

        AutomationProperties.SetName(row, said.Length > 0 ? $"{label.Text}: {said}" : label.Text);
        _facts.Children.Add(row);
    }

    private void AddDate(string name, DateTime utc)
    {
        var value = Text();
        value.Text = Words.FullDate(utc);
        Add(name, value.Text, value);
    }

    /// <summary>It can be chosen with the mouse and the keys, and copied. A long one goes on in the next line.</summary>
    private static TextBox PathBox(string name, string path)
    {
        var box = new TextBox { Text = path, IsReadOnly = true, FontSize = Sizes.Text, TextWrapping = TextWrapping.Wrap };
        SearchWindow.TakeFrameAway(box);
        box.SetResourceReference(ForegroundProperty, "TextFillColorPrimaryBrush");
        LocalizationService.SetIsLeftToRight(box, true);
        AutomationProperties.SetName(box, Words.T(name));
        return box;
    }

    private void AddApp(AppChoice? app)
    {
        var name = Text(app is null ? "TextFillColorSecondaryBrush" : "TextFillColorPrimaryBrush");
        name.Text = app?.Name ?? Words.T("No app was found");
        if (app?.Icon is not { } icon)
        {
            Add("Opens with", name.Text, name);
            return;
        }

        var picture = new Image { Source = ItemPictures.ToPicture(icon), Width = 16, Height = 16, Margin = new Thickness(0, 2, 8, 0), VerticalAlignment = VerticalAlignment.Top };
        DockPanel.SetDock(picture, Dock.Left);
        Add("Opens with", name.Text, new DockPanel { Children = { picture, name } });
    }

    private void ShowLink((string Path, bool IsThere)? target)
    {
        if (target is not { } known)
            return;
        var parts = new StackPanel { Children = { PathBox("Leads to", known.Path) } };
        if (!known.IsThere)
        {
            var gone = Text("TextFillColorSecondaryBrush", Sizes.SmallText);
            gone.Text = Words.T("It is not there anymore");
            parts.Children.Add(gone);
        }

        Add("Leads to", known.Path, parts);
        if (!known.IsThere)
            return;
        var original = new Button { Content = Words.T("Properties of the original"), Height = Sizes.ControlHeight, FontSize = Sizes.Text, Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        original.Click += (_, _) => Open(Owner ?? this, [known.Path]);
        _original = original;
    }

    private Button? _original;
    internal Button? OriginalButton => _original;

    private void ShowSize(IReadOnlyList<Thing> things)
    {
        if (things.All(thing => !thing.Entry.IsFolder || thing.Entry.IsLink) || Permissions.Files is not { } files)
        {
            long all = things.Sum(thing => Math.Max(0, thing.Entry.Size));
            long? onDisk = things.Aggregate((long?)0, (sum, thing) => sum + thing.File?.OnDisk);
            _size.Text = Words.Size(all) + (all < 1000 ? "" : $" ({Words.T("{0} bytes", Words.Number(all))})");
            Say(onDisk is { } room ? Words.T("{0} on the disk", Words.Size(room)) : "");
            return;
        }

        // Two lines from the start, so that nothing below moves when the numbers come.
        _size.Text = Words.T("Counting...");
        Say(" \n ");
        Counted = CountAsync(files, [.. things.Select(thing => thing.Path)]);

        void Say(string more)
        {
            _sizeMore.Text = more;
            _sizeMore.Visibility = more.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private async Task CountAsync(IUnixFiles files, string[] paths)
    {
        bool isDone = false;
        try
        {
            var count = await Task.Factory.StartNew(() => Permissions.Count(files, paths, withThem: paths.Length > 1, now => Dispatcher.BeginInvoke(() =>
            {
                if (!isDone)
                    Show(now);
            }), _closed.Token), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            isDone = true;
            Show(count);
        }
        catch (OperationCanceledException)
        {
        }

        void Show(InsideCount now)
        {
            _size.Text = Words.Size(now.Bytes);
            string inside = now.Files + now.Folders == 0 ? Words.T("Nothing in it")
                : now.Folders == 0 ? Words.T("in {0}", Words.Things(now.Files, 0))
                : now.Files == 0 ? Words.T("in {0}", Words.Things(now.Folders, now.Folders))
                : Words.T("in {0} and {1}", Words.Things(now.Files, 0), Words.Things(now.Folders, now.Folders));
            string more = !isDone ? Words.T("Still counting") : now.OnDisk is { } room ? Words.T("{0} on the disk", Words.Size(room)) : " ";
            _sizeMore.Text = inside + "\n" + more + (isDone && now.Closed > 0 ? "\n" + Words.Count(now.Closed, "Without one folder that you may not look into", "Without {0} folders that you may not look into") : "");
        }
    }

    // Permissions

    private void BuildRights()
    {
        var line = new Border { Height = 1, Margin = new Thickness(0, 16, 0, 0) };
        line.SetResourceReference(Border.BackgroundProperty, "DividerStrokeColorDefaultBrush");
        _rights.Children.Add(line);
        var heading = WindowParts.Heading("Permissions");
        heading.Margin = new Thickness(0, 16, 0, 4);
        _rights.Children.Add(heading);
        foreach (var (who, name) in ((Who, string)[])[(Who.Owner, "Owner"), (Who.Group, "Group"), (Who.Others, "Others")])
        {
            var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(LabelWidth) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ChoiceWidth) });
            var label = Text("TextFillColorSecondaryBrush");
            label.Text = Words.T(name);
            var person = new TextBlock { FontSize = Sizes.Text, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 12, 0) };
            person.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            label.VerticalAlignment = person.VerticalAlignment = VerticalAlignment.Center;
            var choice = new ComboBox { Height = Sizes.ControlHeight, FontSize = Sizes.Text };
            choice.SelectionChanged += (_, _) =>
            {
                if (!_isFilling && choice.SelectedItem is ComboBoxItem { Tag: Access access } && access != Access.Other)
                    Change(file => Permissions.With(file.Mode, file.IsFolder, who, access));
            };
            Grid.SetColumn(person, 1);
            Grid.SetColumn(choice, 2);
            row.Children.Add(label);
            row.Children.Add(person);
            row.Children.Add(choice);
            _choices[who] = (person, choice);
            _rights.Children.Add(row);
        }

        _runs.Click += (_, _) =>
        {
            bool runs = _programs != true;
            _runs.IsChecked = runs;
            Change(file => file.IsFolder ? file.Mode : Permissions.WithProgram(file.Mode, runs));
        };
        _rights.Children.Add(_runs);
        _rights.Children.Add(_inside);
        _rights.Children.Add(_said);
        _rights.Visibility = Visibility.Collapsed;
    }

    /// <summary>Whether they can be run as programs. null: some of them.</summary>
    private bool? _programs;

    /// <summary>A link has none of its own: they are those of what it leads to, and that is never changed from here unnoticed.</summary>
    private List<Thing> Changeable => [.. _things.Where(thing => thing.File is { IsLink: false })];

    private void ShowRights()
    {
        var all = Changeable;
        bool isLink = all.Count == 0 && _things.Any(thing => thing.File is { IsLink: true });
        _rights.Visibility = all.Count > 0 || isLink ? Visibility.Visible : Visibility.Collapsed;
        foreach (UIElement row in _rights.Children.OfType<Grid>())
            row.Visibility = all.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (all.Count == 0)
        {
            _runs.Visibility = _inside.Visibility = Visibility.Collapsed;
            _said.Margin = new Thickness(0, 4, 0, 0);
            Tell(isLink ? Words.T(_things.Count == 1 ? "This is a link. Its permissions are those of what it leads to." : "These are links. Their permissions are those of what they lead to.") : "", isProblem: false);
            if (_original is { Parent: null })
                _rights.Children.Add(_original);
            return;
        }

        var why = all.Select(thing => (Thing: thing, Problem: Permissions.Files?.WhyNot(thing.File!))).FirstOrDefault(one => one.Problem is not null);
        bool mayChange = why.Problem is null, onlyFolders = all.All(thing => thing.File!.IsFolder);
        _isFilling = true;
        foreach (var (who, (name, choice)) in _choices)
        {
            string[] names = who == Who.Others ? [""] : [.. all.Select(thing => who == Who.Owner ? thing.Owner : thing.Group).Distinct()];
            name.Text = names.Length == 1 ? names[0] : Words.T("Different");
            name.ToolTip = name.Text.Length > 0 ? name.Text : null;
            Fill(choice, [.. all.Select(thing => Permissions.Of(thing.File!.Mode, thing.File.IsFolder, who)).Distinct()], onlyFolders);
            choice.IsEnabled = mayChange && _changing is null;
            string label = Words.T(who.ToString());
            AutomationProperties.SetName(choice, name.Text.Length > 0 ? $"{label}, {name.Text}" : label);
        }

        var programs = all.Where(thing => !thing.File!.IsFolder).Select(thing => Permissions.IsProgram(thing.File!.Mode)).Distinct().ToList();
        _programs = programs is [var same] ? same : null;
        _runs.Visibility = programs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _runs.IsChecked = _programs == true;
        _runs.IsEnabled = mayChange && _changing is null;
        _runs.Content = Words.T(programs.Count > 1 ? "Can be run as a program (some of them)" : "Can be run as a program");
        AutomationProperties.SetName(_runs, (string)_runs.Content);
        _isFilling = false;

        _inside.Visibility = mayChange && all.Any(thing => thing.File!.IsFolder) ? Visibility.Visible : Visibility.Collapsed;
        _inside.Content = Words.T(_changing is null ? "Use for everything inside" : "Cancel");
        if (_changing is not null)
            return;
        if (_problem.Length > 0)
            Tell(_problem, isProblem: true);
        else if (why.Problem is { } problem)
            Tell(all.Count > 1 ? Words.T("Not all of these belong to you, so nothing can be changed for them together.") : WhyNot(problem, why.Thing), isProblem: false);
        else
            Tell(all.Count < _things.Count ? Words.T("The links among them stay as they are.") : "", isProblem: false);
    }

    /// <summary>What they have now, when nobody can choose it, is a line of its own on top until something else is chosen.</summary>
    private static void Fill(ComboBox choice, Access[] now, bool areFolders)
    {
        choice.Items.Clear();
        if (now.Length > 1 || now[0] == Access.Other)
            Add(now.Length > 1 ? "Different" : "Something else", Access.Other);
        Add("Nothing", Access.Nothing);
        Add(areFolders ? "Look inside" : "Read only", Access.Read);
        Add(areFolders ? "Look inside and change" : "Read and write", Access.Write);
        choice.SelectedIndex = now.Length > 1 ? 0 : choice.Items.Cast<ComboBoxItem>().ToList().FindIndex(item => (Access)item.Tag! == now[0]);

        void Add(string name, Access access) => choice.Items.Add(new ComboBoxItem { Content = Words.T(name), Tag = access });
    }

    private static string WhyNot(PermissionProblem problem, Thing thing) => problem switch
    {
        PermissionProblem.NotOwner => thing.File?.Owner == 0 ? Words.T("This belongs to the system, so it can't be changed here.") : Words.T("This belongs to {0}, so only they can change it.", thing.Owner),
        PermissionProblem.WouldLoseSpecial => Words.T("This has a special right of the group {0}, and you are not in it. A change here would take that right away.", thing.Group),
        PermissionProblem.Locked => Words.T("This is locked, so nobody can change it."),
        PermissionProblem.ReadOnlyDrive => Words.T("This drive can only be read, so nothing on it can be changed."),
        PermissionProblem.NotKept => Words.T("That did not work. Some drives have no permissions, such as a stick from Windows."),
        PermissionProblem.Gone => Words.T("It is not there anymore"),
        _ => Words.T("That did not work.")
    };

    private void Tell(string sentence, bool isProblem)
    {
        _said.Text = sentence;
        _said.Visibility = sentence.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _said.SetResourceReference(TextBlock.ForegroundProperty, isProblem ? "SystemFillColorCriticalBrush" : "TextFillColorSecondaryBrush");
    }

    /// <summary>One after the other, also when somebody is quicker than the drive.</summary>
    private void Change(Func<UnixFile, UnixFileMode> wanted) => Changed = ChangeAsync(wanted);

    private async Task ChangeAsync(Func<UnixFile, UnixFileMode> wanted)
    {
        if (Permissions.Files is not { } files)
            return;
        int turn = ++_turn;
        if (_work.IsCompleted)
            _problem = "";
        var all = Changeable;
        var before = _work;
        var mine = Task.Run(async () =>
        {
            await before;
            return all.Select(thing => (Thing: thing, Problem: Permissions.Change(files, thing.Path, wanted))).Where(one => one.Problem is not null).ToList();
        });
        _work = mine;
        var not = await mine;
        if (not.Count > 0)
            _problem = (all.Count > 1 ? Words.T("{0} of {1} could not be changed.", Words.Number(not.Count), Words.Number(all.Count)) + " " : "") + WhyNot(not[0].Problem!.Value, not[0].Thing);
        if (turn == _turn)
            await ShowAgainAsync();
    }

    /// <summary>What is there now, and not what somebody wished for.</summary>
    private async Task ShowAgainAsync()
    {
        int turn = _turn;
        string[] paths = [.. _things.Select(thing => thing.Path)];
        var now = await Task.Run(() => paths.Select(Read).OfType<Thing>().ToList());
        if (turn != _turn || _closed.IsCancellationRequested)
            return;
        if (now.Count > 0)
            _things = now;
        ShowRights();
    }

    private void ChangeInside()
    {
        if (_changing is { } running)
        {
            running.Cancel();
            return;
        }

        string[] folders = [.. Changeable.Where(thing => thing.File!.IsFolder).Select(thing => thing.Path)];
        // What is different or something else is no choice, and stays as it is.
        var chosen = _choices.Where(one => one.Value.Choice.SelectedItem is ComboBoxItem { Tag: Access access } && access != Access.Other).ToDictionary(one => one.Key, one => (Access)((ComboBoxItem)one.Value.Choice.SelectedItem!).Tag!);
        if (folders.Length == 0 || chosen.Count == 0 || Permissions.Files is not { } files)
            return;
        string about = folders.Length == 1 ? Words.T("All files and folders in {0} get these permissions, and lose the ones they have now.", NameOf(folders[0])) : Words.T("All files and folders in these {0} folders get these permissions, and lose the ones they have now.", Words.Number(folders.Length));
        if (!(ExplorerWindow.EverybodySaysYes ?? ThemedConfirmDialog.Confirm(this, "Change everything inside?", about + "\n\n" + Words.T("Programs in there can still be run."), "Change all", "Cancel")))
            return;
        Changed = ChangeInsideAsync(files, folders, chosen);
    }

    private async Task ChangeInsideAsync(IUnixFiles files, string[] folders, Dictionary<Who, Access> chosen)
    {
        var changing = _changing = new CancellationTokenSource();
        _problem = "";
        ShowRights();
        Tell(Words.T("Changing..."), isProblem: false);
        var before = _work;
        var mine = Task.Factory.StartNew(() =>
        {
            before.Wait();
            return folders.Select(folder => Permissions.ChangeInside(files, folder, chosen, count => Dispatcher.BeginInvoke(() =>
            {
                if (_changing == changing)
                    Tell(Words.T("Changing... {0} so far", Words.Number(count)), isProblem: false);
            }), changing.Token)).ToList();
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        _work = mine.ContinueWith(_ => { }, TaskScheduler.Default);
        string said;
        bool isProblem = false;
        try
        {
            var done = await mine;
            long all = done.Sum(one => one.All), not = done.Sum(one => one.NotDone), closed = done.Sum(one => one.Closed), drives = done.Sum(one => one.OtherDrives);
            isProblem = not + closed > 0;
            said = not > 0 ? Words.T("{0} of {1} could not be changed.", Words.Number(not), Words.Number(all)) + " " + done.Select(one => one.Why).First(why => why is not null) switch
                {
                    PermissionProblem.NotOwner => Words.T("They belong to someone else."),
                    PermissionProblem.Locked => Words.T("They are locked."),
                    PermissionProblem.WouldLoseSpecial => Words.T("They belong to a group that you are not in."),
                    PermissionProblem.ReadOnlyDrive => Words.T("This drive can only be read, so nothing on it can be changed."),
                    _ => Words.T("Some drives have no permissions, such as a stick from Windows.")
                }
                : all == 0 && closed == 0 ? Words.T("There is nothing in it.")
                : Words.T("Everything inside has these permissions now.");
            if (closed > 0)
                said = (not > 0 ? said + " " : "") + Words.Count(closed, "One folder could not be looked into, and what is in it is as it was.", "{0} folders could not be looked into, and what is in them is as it was.");
            if (drives > 0)
                said += " " + Words.T("Other drives that are in there stay as they are.");
        }
        catch (OperationCanceledException)
        {
            said = Words.T("Stopped. What was changed until then stays changed.");
        }

        _changing = null;
        if (_closed.IsCancellationRequested)
            return;
        await ShowAgainAsync();
        Tell(said, isProblem);
    }
}
