using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using OddExplorer.Services;
using OddExplorer.UI;
using OddSnap.UI;

namespace OddExplorer.Explorer;

/// <summary>
/// A large look at the chosen file, with the space bar. The arrows go on through the folder while it is open, and space or
/// Escape close it.
/// </summary>
internal sealed class QuickPreview : Window
{
    private readonly FileView _view = new(isLarge: true);
    private readonly TextBlock _name = new() { FontSize = Sizes.Text, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _facts = new() { FontSize = Sizes.SmallText, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Pane _pane;
    private Item? _item;

    public QuickPreview(Pane pane)
    {
        _pane = pane;
        Title = Words.T("Preview");
        Width = 860;
        Height = 640;
        MinWidth = 360;
        MinHeight = 280;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(FontFamilyProperty, "UiFontFamily");
        SetResourceReference(ForegroundProperty, "TextFillColorPrimaryBrush");
        LocalizationService.SetSkipContentLocalization(this, true);
        OddSnapWindowChrome.Apply(this);
        _facts.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        LocalizationService.SetIsLeftToRight(_name, true);

        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _name, _facts } };
        var buttons = WindowParts.Row(8, WindowParts.Answer("Open", () => { _pane.Items.OpenChosen(elsewhere: false); Close(); }), SearchWindow.IconButton(Icons.Close, "Close", Close, "Space"));
        DockPanel.SetDock(buttons, Dock.Right);
        var top = new DockPanel { Height = 52, Margin = new Thickness(20, 0, 12, 0), Background = System.Windows.Media.Brushes.Transparent, Children = { buttons, texts } };
        top.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed && !buttons.IsMouseOver) DragMove(); };
        var frame = new Border { Child = _view, Margin = new Thickness(12, 0, 12, 12), CornerRadius = new CornerRadius(6), ClipToBounds = true };
        frame.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorTertiaryBrush");
        DockPanel.SetDock(top, Dock.Top);
        var root = new DockPanel { Children = { top, frame } };
        var border = new Border { Child = root, BorderThickness = Look.Outline };
        border.SetResourceReference(Border.BorderBrushProperty, "SurfaceStrokeColorFlyoutBrush");
        Content = border;
        UiScale.ApplyToWindow(this, border, scaleWindowBounds: true);
        PreviewKeyDown += Pressed;
        pane.SelectionChanged += Follow;
        Closed += (_, _) =>
        {
            pane.SelectionChanged -= Follow;
            _view.Close();
        };
        Follow();
    }

    internal FileView View => _view;

    private void Follow()
    {
        var item = _pane.Items.Current;
        if (item is null || item == _item)
            return;
        _item = item;
        _name.Text = item.ShownName;
        _facts.Text = string.Join("   ", new[] { Words.KindOf(item), item.Size < 0 ? "" : Words.Size(item.Size), item.Entry.ModifiedTicksUtc > 0 ? Words.T("Changed {0}", Words.FullDate(item.Modified)) : "" }.Where(part => part.Length > 0));
        AutomationProperties.SetName(this, ItemCell.Said(item));
        _view.Show(item);
    }

    private void Pressed(object sender, System.Windows.Input.KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Space or Key.Escape:
                Close();
                break;
            case Key.Down or Key.Right:
                Go(1);
                break;
            case Key.Up or Key.Left:
                Go(-1);
                break;
            case Key.PageDown or Key.PageUp:
                _view.Scroll(e.Key == Key.PageDown ? 1 : -1);
                break;
            case Key.K when _view.IsMedia:
                _view.PlayOrPause();
                break;
            case Key.Enter:
                _pane.Items.OpenChosen(elsewhere: false);
                Close();
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    /// <summary>With several chosen it goes through those, otherwise through the folder.</summary>
    private void Go(int by)
    {
        var items = _pane.Items;
        if (_item is null)
            return;
        int row = items.RowOf(_item) + by;
        if (row < 0 || row >= items.Count)
            return;
        items.Select([items.Items[row]]);
    }
}
