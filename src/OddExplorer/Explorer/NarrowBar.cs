using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using OddExplorer.Services;
using OddExplorer.UI;
using OddSnap.UI;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using TextBox = System.Windows.Controls.TextBox;

namespace OddExplorer.Explorer;

/// <summary>A line above the files. What is typed there leaves only the files of this folder that are called like that.</summary>
internal sealed class NarrowBar : Border
{
    private readonly TextBox _box = new() { FontSize = Sizes.Text, Width = 260, HorizontalAlignment = HorizontalAlignment.Left, VerticalContentAlignment = VerticalAlignment.Center };

    public NarrowBar()
    {
        Padding = new Thickness(12, 4, 12, 6);
        Visibility = Visibility.Collapsed;
        LocalizationService.SetSkipContentLocalization(_box, true);
        AutomationProperties.SetName(_box, Words.T("Only names with"));
        var hint = new TextBlock { Text = Words.T("Only names with"), FontSize = Sizes.Text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        var close = SearchWindow.IconButton(Icons.Close, "Show all files again", () => Left?.Invoke(true));
        Child = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Children = { hint, _box, close } };
        _box.TextChanged += (_, _) => { if (IsOpen) Changed?.Invoke(_box.Text.Trim()); };
        _box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Escape or Key.Enter or Key.Down))
                return;
            e.Handled = true;
            Left?.Invoke(e.Key == Key.Escape);
        };
    }

    public event Action<string>? Changed;

    /// <summary>The keyboard goes back to the files. true: and all of them are to be there again.</summary>
    public event Action<bool>? Left;

    public bool IsOpen => Visibility == Visibility.Visible;
    public string Text => IsOpen ? _box.Text.Trim() : "";
    internal TextBox Box => _box;

    public void Open()
    {
        Visibility = Visibility.Visible;
        UpdateLayout();
        _box.Focus();
        _box.SelectAll();
    }

    public void Close()
    {
        if (!IsOpen)
            return;
        Leave();
        Changed?.Invoke("");
    }

    /// <summary>Another folder comes, and it is shown whole anyway.</summary>
    public void Leave()
    {
        Visibility = Visibility.Collapsed;
        _box.Text = "";
    }
}
