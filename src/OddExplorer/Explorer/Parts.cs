using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using OddExplorer.Services;
using OddExplorer.Shell;
using OddSnap.UI;

namespace OddExplorer.Explorer;

/// <summary>A line between two parts that can be moved.</summary>
internal sealed class Splitter : Border
{
    private double _from;
    private readonly Border _line = new() { Width = 1, HorizontalAlignment = System.Windows.HorizontalAlignment.Center };

    /// <param name="moved">By how much since it was taken hold of, and whether it was let go.</param>
    public Splitter(string name, Action started, Action<double, bool> moved)
    {
        Width = 7;
        Margin = new Thickness(-3, 0, -3, 0);
        Background = System.Windows.Media.Brushes.Transparent;
        Cursor = System.Windows.Input.Cursors.SizeWE;
        System.Windows.Controls.Panel.SetZIndex(this, 5);
        _line.SetResourceReference(BackgroundProperty, "DividerStrokeColorDefaultBrush");
        Child = _line;
        AutomationProperties.SetName(this, Words.T(name));
        double X(System.Windows.Input.MouseEventArgs e) => e.GetPosition((FrameworkElement)Parent).X;
        MouseLeftButtonDown += (_, e) => { e.Handled = true; _from = X(e); started(); CaptureMouse(); };
        MouseMove += (_, e) => { if (IsMouseCaptured) moved(X(e) - _from, false); };
        MouseLeftButtonUp += (_, e) =>
        {
            if (!IsMouseCaptured)
                return;
            e.Handled = true;
            double by = X(e) - _from;
            ReleaseMouseCapture();
            moved(by, true);
        };
    }

    /// <summary>Where the two parts differ in color, no line is needed.</summary>
    public bool HasLine { set => _line.Visibility = value ? Visibility.Visible : Visibility.Hidden; }
}

/// <summary>What is known about the chosen file, beside the list: a look inside and the facts.</summary>
internal sealed class DetailsPane : Border
{
    private readonly FileView _view = new(isLarge: false);
    private readonly TextBlock _name = new() { FontSize = Sizes.Text, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, MaxHeight = 60, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly StackPanel _facts = new() { Margin = new Thickness(0, 8, 0, 0) };
    private readonly Border _frame;
    private CancellationTokenSource _loading = new();

    public DetailsPane()
    {
        LocalizationService.SetSkipContentLocalization(this, true);
        LocalizationService.SetIsLeftToRight(_name, true);
        _name.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        _frame = new Border { CornerRadius = new CornerRadius(4), ClipToBounds = true, Child = _view, MinHeight = 160 };
        _frame.SetResourceReference(BackgroundProperty, "SubtleFillColorTertiaryBrush");
        var about = new StackPanel { Margin = new Thickness(0, 12, 0, 0), Children = { _name, _facts } };
        var rows = new Grid { Margin = new Thickness(16, 8, 16, 16) };
        rows.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        rows.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var scroller = new ScrollViewer { Content = about, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        Grid.SetRow(scroller, 1);
        rows.Children.Add(_frame);
        rows.Children.Add(scroller);
        Child = rows;
    }

    /// <param name="around">After a search for words inside files: the words around the first of them.</param>
    public async void Show(IReadOnlyList<Item> chosen, Func<string, string?>? around = null)
    {
        _loading.Cancel();
        var ct = (_loading = new CancellationTokenSource()).Token;
        _facts.Children.Clear();
        _view.Show(chosen.Count == 1 ? chosen[0] : null);
        _frame.Visibility = chosen.Count == 1 ? Visibility.Visible : Visibility.Hidden;
        if (chosen.Count != 1)
        {
            _name.Text = chosen.Count == 0 ? "" : Words.T("{0} selected", Words.Number(chosen.Count));
            if (chosen.Count > 1 && chosen.Where(item => item.Size > 0).Sum(item => item.Size) is > 0 and var together)
                Add("Together", Words.Size(together));
            return;
        }

        var item = chosen[0];
        _name.Text = item.ShownName;
        Add("Kind", Words.KindOf(item));
        if (item.Note is { } note)
            Add("Room", note);
        if (item.Size >= 0)
            Add("Size", Words.Size(item.Size));
        if (item.Entry.ModifiedTicksUtc > 0)
            Add("Changed", Words.FullDate(item.Modified));
        if (item.Entry.CreatedTicksUtc > 0)
            Add("Created", Words.FullDate(item.Created));
        if (item.IsFolder || item.IsOnlineOnly || item.Label is not null || item.InZip is not null || item.OnPhone is not null)
            return;
        try
        {
            await Task.Delay(120, ct);
            if (around is not null && await Task.Run(() => around(item.Path), ct) is { Length: > 0 } words)
                Add("Found", words);
            foreach (var (name, value) in await Task.Run(() => FileFacts.Read(item.Path, ct), ct))
                if (!ct.IsCancellationRequested)
                    Add(name == "Size" ? "Pixels" : name, value);
        }
        catch (OperationCanceledException)
        {
        }
    }

    internal string FactsForTests => string.Join("\n", _facts.Children.OfType<Grid>().Select(row => string.Join(": ", row.Children.OfType<TextBlock>().Select(text => text.Text))));

    private void Add(string name, string value)
    {
        var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(84) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        var left = new TextBlock { Text = Words.T(name), FontSize = Sizes.SmallText };
        var right = new TextBlock { Text = value, FontSize = Sizes.SmallText, TextWrapping = TextWrapping.Wrap };
        left.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        right.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        Grid.SetColumn(right, 1);
        row.Children.Add(left);
        row.Children.Add(right);
        _facts.Children.Add(row);
    }

    public void Close()
    {
        _loading.Cancel();
        _view.Close();
    }
}
