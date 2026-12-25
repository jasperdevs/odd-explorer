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

/// <summary>
/// Another name for many files at once: typing "Holiday" and Enter makes them Holiday 1, Holiday 2 and so on. All else that can
/// be done with names is behind one button. What each will be called stands beside what it is called now, before anything happens.
/// </summary>
internal sealed class RenameManyWindow : Window
{
    private const int MostShown = 500;
    private readonly IReadOnlyList<Item> _items;
    private readonly Action<IReadOnlyList<(string Path, string NewName)>> _rename;
    private readonly StackPanel _list = new();
    private readonly TextBlock _about = new() { FontSize = Sizes.SmallText, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _name = Box("New name"), _find = Box("Find"), _replace = Box("Replace with"), _before = Box("Text in front"), _after = Box("Text at the end"), _start = Box("Start at"), _digits = Box("Digits");
    private readonly CheckBox _number = new(), _drop = new(), _date = new(), _regex = new(), _capitalsCount = new();
    private readonly ComboBox _capitals = new() { Height = Sizes.ControlHeight, FontSize = Sizes.Text };
    private readonly Wpf.Ui.Controls.Button _do, _copy, _more;
    private readonly StackPanel _others = new() { Visibility = Visibility.Collapsed };
    private readonly Grid _numbers = new() { Margin = new Thickness(0, 4, 0, 0) };
    private (bool Number, bool Drop)? _chosenBefore;
    private bool _isDone;
    private IReadOnlyList<RenamePreview> _preview = [];
    private int _turn;

    public RenameManyWindow(IReadOnlyList<Item> items, Action<IReadOnlyList<(string Path, string NewName)>> rename)
    {
        (_items, _rename) = (items, rename);
        Title = Words.T("Rename {0}", Words.Things(items.Count, items.Count(item => item.IsFolder)));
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
        var hint = new TextBlock { Text = Words.T("Each one gets a number, such as {0}.", Words.T("Holiday") + " 1"), FontSize = Sizes.SmallText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        var sign = Icons.Of("\uE76C", 8);
        var moreName = new TextBlock { Text = Words.T("More ways to rename"), FontSize = Sizes.Text, Margin = new Thickness(8, 0, 0, 0) };
        sign.VerticalAlignment = moreName.VerticalAlignment = VerticalAlignment.Center;
        _more = new Wpf.Ui.Controls.Button
        {
            Content = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Children = { sign, moreName } }, Height = Sizes.ControlHeight, Margin = new Thickness(0, 16, 0, 0),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch, HorizontalContentAlignment = System.Windows.HorizontalAlignment.Left,
        };
        AutomationProperties.SetName(_more, Words.T("More ways to rename"));
        _more.Click += (_, _) =>
        {
            bool opens = _others.Visibility != Visibility.Visible;
            _others.Visibility = opens ? Visibility.Visible : Visibility.Collapsed;
            sign.Text = opens ? "\uE70D" : "\uE76C";
            AutomationProperties.SetHelpText(_more, opens ? Words.T("Open") : "");
            if (opens && _find.IsEnabled)
                Dispatcher.BeginInvoke(() => _find.Focus());
        };
        var rules = new StackPanel { Width = 264, Margin = new Thickness(0, 0, 24, 0), Children = { Named("New name", _name), hint, _more, _others } };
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
        _numbers.ColumnDefinitions.Add(new ColumnDefinition());
        _numbers.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        _numbers.ColumnDefinitions.Add(new ColumnDefinition());
        var digits = Named("Digits", _digits);
        Grid.SetColumn(digits, 2);
        _numbers.Children.Add(Named("Start at", _start));
        _numbers.Children.Add(digits);
        _others.Children.Add(_numbers);
        _numbers.Visibility = Visibility.Collapsed;
        _number.Checked += (_, _) => _numbers.Visibility = Visibility.Visible;
        _number.Unchecked += (_, _) => _numbers.Visibility = Visibility.Collapsed;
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
        var cancel = WindowParts.Answer("Cancel", Close, cancels: true);
        var footer = WindowParts.Footer(_about, _copy, cancel, _do);
        var root = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(body);
        var border = new Border { Child = root, BorderThickness = Look.Outline };
        border.SetResourceReference(Border.BorderBrushProperty, "SurfaceStrokeColorFlyoutBrush");
        Content = border;
        LocalizationService.ApplyTo(this);
        UiScale.ApplyToWindow(this, border, scaleWindowBounds: true);
        _name.TextChanged += (_, _) =>
        {
            FollowName();
            Update();
        };
        foreach (var box in (TextBox[])[_find, _replace, _before, _after, _start, _digits])
            box.TextChanged += (_, _) => Update();
        PreviewKeyDown += (_, e) =>
        {
            // An open list takes the first one for itself.
            if (e.Key is not (Key.Escape or Key.Enter) || _capitals.IsDropDownOpen || e.Key == Key.Enter && (_copy.IsKeyboardFocusWithin || _more.IsKeyboardFocusWithin || cancel.IsKeyboardFocusWithin))
                return;
            e.Handled = true;
            if (e.Key == Key.Escape)
                Close();
            else
                Rename();
        };
        Loaded += (_, _) => _name.Focus();
        Update();

        void Add(string name, FrameworkElement part) => _others.Children.Add(Named(name, part));

        void Check(CheckBox box, string name)
        {
            box.Content = Words.T(name);
            box.FontSize = Sizes.Text;
            box.Margin = new Thickness(0, 8, 0, 0);
            box.Click += (_, _) => Update();
            _others.Children.Add(box);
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

    /// <summary>The new name, without what is no part of it: blanks around it, and the ending, which each file keeps.</summary>
    private string NewName
    {
        get
        {
            string name = _name.Text.Trim();
            string ending = System.IO.Path.GetExtension(name);
            return ending.Length > 1 && _items.Any(item => !item.IsFolder && item.Name.EndsWith(ending, StringComparison.OrdinalIgnoreCase)) ? name[..^ending.Length].TrimEnd() : name;
        }
    }

    /// <summary>With a new name nothing is left of the old one, and all of them need a number.</summary>
    private void FollowName()
    {
        bool isNew = NewName.Length > 0;
        if (isNew == _chosenBefore is not null)
            return;
        foreach (UIElement part in (UIElement[])[_find, _replace, _capitalsCount, _regex, _capitals, _number, _drop])
            part.IsEnabled = !isNew;
        if (isNew)
            _chosenBefore = (_number.IsChecked == true, _drop.IsChecked == true);
        (_number.IsChecked, _drop.IsChecked) = isNew ? (true, true) : (_chosenBefore!.Value.Number, _chosenBefore.Value.Drop);
        if (!isNew)
            _chosenBefore = null;
    }

    private int FirstNumber => int.TryParse(_start.Text, out int start) ? start : 1;

    /// <summary>As many as the last number has, so that they sort: 01 to 12.</summary>
    private int LeastDigits => Math.Clamp(((long)FirstNumber + _items.Count - 1).ToString(System.Globalization.CultureInfo.InvariantCulture).TrimStart('-').Length, 1, 9);

    internal RenameRules Rules => NewName.Length > 0 ? new()
    {
        Before = _before.Text + NewName,
        After = _after.Text,
        Number = true,
        NumberStart = FirstNumber,
        NumberDigits = Digits,
        DropOldName = true,
        DateFormat = _date.IsChecked == true ? "yyyy-MM-dd" : "",
    } : new()
    {
        Find = _find.Text,
        Replace = _replace.Text,
        UseRegex = _regex.IsChecked == true,
        MatchCapitals = _capitalsCount.IsChecked == true,
        Before = _before.Text,
        After = _after.Text,
        Capitals = (Capitals)Math.Max(0, _capitals.SelectedIndex),
        Number = _number.IsChecked == true,
        NumberStart = FirstNumber,
        NumberDigits = Digits,
        DropOldName = _drop.IsChecked == true,
        DateFormat = _date.IsChecked == true ? "yyyy-MM-dd" : ""
    };

    private int Digits => Math.Max(LeastDigits, int.TryParse(_digits.Text, out int digits) ? Math.Clamp(digits, 1, 9) : 1);

    internal TextBox NameBox => _name;
    internal TextBox FindBox => _find;
    internal bool CanRename => _do.IsEnabled;
    internal CheckBox NumberBox => _number;

    internal void Set(string find, string replace, bool number)
    {
        if (_others.Visibility != Visibility.Visible)
            _more.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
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
        // Another letter can come while the last one is still being looked at.
        while (!Updated.IsCompleted)
            await Updated;
        if (!_do.IsEnabled || _isDone)
            return;
        _isDone = true;
        _rename([.. _preview.Where(one => one.IsChanged).Select(one => (one.Path, one.NewName))]);
        Close();
    }
}
