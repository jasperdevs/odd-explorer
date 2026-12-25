using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using OddExplorer.Files;
using OddExplorer.Services;
using OddExplorer.UI;
using OddSnap.UI;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = Wpf.Ui.Controls.TextBox;

namespace OddExplorer.Explorer;

/// <summary>Another name for many files at once. What each will be called stands beside what it is called now, before anything happens.</summary>
internal sealed class RenameManyWindow : Window
{
    private const int MostShown = 500;
    private readonly IReadOnlyList<Item> _items;
    private readonly Action<IReadOnlyList<(string Path, string NewName)>> _rename;
    private readonly StackPanel _list = new();
    private readonly TextBlock _about = new() { FontSize = Sizes.SmallText, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _find = Box("Find"), _replace = Box("Replace with"), _before = Box("Text in front"), _after = Box("Text at the end"), _start = Box("Start at"), _digits = Box("Digits");
    private readonly CheckBox _number = new(), _drop = new(), _date = new(), _regex = new(), _capitalsCount = new();
    private readonly ComboBox _capitals = new() { Height = Sizes.ControlHeight, FontSize = Sizes.Text };
    private readonly Wpf.Ui.Controls.Button _do, _copy;
    private IReadOnlyList<RenamePreview> _preview = [];
    private int _turn;

    public RenameManyWindow(IReadOnlyList<Item> items, Action<IReadOnlyList<(string Path, string NewName)>> rename)
    {
        (_items, _rename) = (items, rename);
        Title = Words.T("Rename {0} files", Words.Number(items.Count));
        Width = 860;
        Height = 640;
        MinWidth = 640;
        MinHeight = 420;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(FontFamilyProperty, "UiFontFamily");
        SetResourceReference(ForegroundProperty, "TextFillColorPrimaryBrush");
        OddSnapWindowChrome.Apply(this);
        AutomationProperties.SetLiveSetting(_about, AutomationLiveSetting.Polite);

        var title = new TextBlock { Text = Title, FontSize = Sizes.Subtitle, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12) };
        var rules = new StackPanel { Width = 264, Margin = new Thickness(0, 0, 24, 0) };
        Add("Find", _find);
        Add("Replace with", _replace);
        Check(_capitalsCount, "Match case");
        Check(_regex, "Regular expression");
        Add("Text in front", _before);
        Add("Text at the end", _after);
        foreach (string name in (string[])["Leave as they are", "lower case", "CAPITALS", "Capital For Each Word", "Capital at the start"])
            _capitals.Items.Add(Words.T(name));
        _capitals.SelectedIndex = 0;
        _capitals.SelectionChanged += (_, _) => Update();
        AutomationProperties.SetName(_capitals, Words.T("Capitals"));
        Add("Capitals", _capitals);
        Check(_number, "Number them");
        _start.Text = "1";
        _digits.Text = "1";
        var numbers = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        numbers.ColumnDefinitions.Add(new ColumnDefinition());
        numbers.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        numbers.ColumnDefinitions.Add(new ColumnDefinition());
        var digits = Named("Digits", _digits);
        Grid.SetColumn(digits, 2);
        numbers.Children.Add(Named("Start at", _start));
        numbers.Children.Add(digits);
        rules.Children.Add(numbers);
        numbers.Visibility = Visibility.Collapsed;
        _number.Checked += (_, _) => numbers.Visibility = Visibility.Visible;
        _number.Unchecked += (_, _) => numbers.Visibility = Visibility.Collapsed;
        Check(_drop, "Leave the old name out");
        Check(_date, "Put the date in front");

        LocalizationService.SetSkipContentLocalization(_list, true);
        var frame = new Border { CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), Child = new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false } };
        frame.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        frame.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        var body = new DockPanel { Margin = WindowParts.Edge };
        DockPanel.SetDock(title, Dock.Top);
        var left = new ScrollViewer { Content = rules, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        DockPanel.SetDock(left, Dock.Left);
        body.Children.Add(title);
        body.Children.Add(left);
        body.Children.Add(frame);

        _do = WindowParts.Answer("Rename", Rename, does: true);
        _copy = WindowParts.Answer("Copy as command", CopyCommand);
        _copy.Visibility = Installation.CanHaveCommand ? Visibility.Visible : Visibility.Collapsed;
        var footer = WindowParts.Footer(_about, _copy, WindowParts.Answer("Cancel", Close, cancels: true), _do);
        var root = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(body);
        var border = new Border { Child = root, BorderThickness = Look.Outline };
        border.SetResourceReference(Border.BorderBrushProperty, "SurfaceStrokeColorFlyoutBrush");
        Content = border;
        LocalizationService.ApplyTo(this);
        UiScale.ApplyToWindow(this, border, scaleWindowBounds: true);
        foreach (var box in (TextBox[])[_find, _replace, _before, _after, _start, _digits])
            box.TextChanged += (_, _) => Update();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        Loaded += (_, _) => _find.Focus();
        Update();

        void Add(string name, FrameworkElement part) => rules.Children.Add(Named(name, part));

        void Check(CheckBox box, string name)
        {
            box.Content = Words.T(name);
            box.FontSize = Sizes.Text;
            box.Margin = new Thickness(0, 8, 0, 0);
            box.Click += (_, _) => Update();
            rules.Children.Add(box);
        }
    }

    private static StackPanel Named(string name, FrameworkElement part)
    {
        var label = new TextBlock { Text = Words.T(name), FontSize = Sizes.SmallText, Margin = new Thickness(0, 8, 0, 4) };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        return new StackPanel { Children = { label, part } };
    }

    private static TextBox Box(string name)
    {
        var box = new TextBox { Height = Sizes.ControlHeight, FontSize = Sizes.Text, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(10, 4, 10, 4) };
        AutomationProperties.SetName(box, Words.T(name));
        LocalizationService.SetSkipContentLocalization(box, true);
        return box;
    }

    internal RenameRules Rules => new()
    {
        Find = _find.Text,
        Replace = _replace.Text,
        UseRegex = _regex.IsChecked == true,
        MatchCapitals = _capitalsCount.IsChecked == true,
        Before = _before.Text,
        After = _after.Text,
        Capitals = (Capitals)Math.Max(0, _capitals.SelectedIndex),
        Number = _number.IsChecked == true,
        NumberStart = int.TryParse(_start.Text, out int start) ? start : 1,
        NumberDigits = int.TryParse(_digits.Text, out int digits) ? Math.Clamp(digits, 1, 9) : 1,
        DropOldName = _drop.IsChecked == true,
        DateFormat = _date.IsChecked == true ? "yyyy-MM-dd" : ""
    };

    internal void Set(string find, string replace, bool number)
    {
        (_find.Text, _replace.Text, _number.IsChecked) = (find, replace, number);
        Update();
    }

    internal IReadOnlyList<RenamePreview> Preview => _preview;
    internal Task Updated { get; private set; } = Task.CompletedTask;

    private void Update() => Updated = UpdateAsync();

    private async Task UpdateAsync()
    {
        int turn = ++_turn;
        var rules = Rules;
        if (rules.Mistake is { } mistake)
        {
            _about.Text = mistake;
            _do.IsEnabled = _copy.IsEnabled = false;
            return;
        }

        var files = _items.Select(item => (item.Path, item.Entry)).ToList();
        // Whether a name is free is asked on the disk.
        var preview = await Task.Run(() => rules.Preview(files));
        if (turn != _turn)
            return;
        _preview = preview;
        _list.Children.Clear();
        foreach (var one in preview.Take(MostShown))
        {
            var row = new Grid { Margin = new Thickness(12, 5, 12, 5) };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            var arrow = Icons.Of("\uE76C", 8);
            arrow.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
            string wrong = one.IsDuplicate ? Words.T("Two would have this name") : one.Problem is { } problem ? Commands.WhyNot(problem, one.NewName) : "";
            var after = Text(one.NewName, wrong.Length > 0 ? "SystemFillColorCriticalBrush" : one.IsChanged ? "TextFillColorPrimaryBrush" : "TextFillColorTertiaryBrush");
            if (wrong.Length > 0)
                after.ToolTip = wrong;
            Grid.SetColumn(arrow, 1);
            Grid.SetColumn(after, 2);
            row.Children.Add(Text(one.OldName, "TextFillColorSecondaryBrush"));
            row.Children.Add(arrow);
            row.Children.Add(after);
            AutomationProperties.SetName(row, Words.T("{0} becomes {1}", one.OldName, one.NewName) + (wrong.Length > 0 ? ". " + wrong : ""));
            _list.Children.Add(row);
        }

        int changed = preview.Count(one => one.IsChanged), bad = preview.Count(one => one.IsChanged && !one.Works);
        _about.Text = bad > 0 ? Words.Count(bad, "One name does not work. Point at it to see why.", "{0} names do not work. Point at one to see why.")
            : changed == 0 ? Words.T("Nothing changes yet")
            : Words.Count(changed, "One file gets another name", "{0} files get another name") + (preview.Count > MostShown ? ". " + Words.T("The first {0} are shown.", Words.Number(MostShown)) : "");
        _about.SetResourceReference(TextBlock.ForegroundProperty, bad > 0 ? "SystemFillColorCriticalBrush" : "TextFillColorSecondaryBrush");
        _do.IsEnabled = _copy.IsEnabled = changed > 0 && bad == 0;

        static TextBlock Text(string text, string brush)
        {
            var made = new TextBlock { Text = text, FontSize = Sizes.Text, TextTrimming = TextTrimming.CharacterEllipsis };
            made.SetResourceReference(TextBlock.ForegroundProperty, brush);
            LocalizationService.SetIsLeftToRight(made, true);
            return made;
        }
    }

    internal void CopyCommand()
    {
        string line = CopyAsCommand.RenameMany(_items.Select(item => item.Path), Rules);
        bool fits = CopyAsCommand.Fits(line);
        if (fits)
            FileClipboard.Current.PutText(line);
        _about.Text = Words.T(fits ? "Copied the command" : "These are too many files for one line");
    }

    private async void Rename()
    {
        await Updated;
        if (!_do.IsEnabled)
            return;
        _rename([.. _preview.Where(one => one.IsChanged).Select(one => (one.Path, one.NewName))]);
        Close();
    }
}
