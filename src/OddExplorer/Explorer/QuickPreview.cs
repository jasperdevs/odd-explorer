using System.Windows;
using Size = System.Windows.Size;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using OddExplorer.Services;
using OddExplorer.UI;
using OddSnap.UI;

namespace OddExplorer.Explorer;

/// <summary>
/// A large look at the chosen file, with the space bar. It is as large as what it shows. The arrows go on through the folder
/// while it is open, and space or Escape close it. Who holds the space bar only peeks: letting go closes it.
/// </summary>
internal sealed class QuickPreview : Window
{
    private readonly FileView _view = new(isLarge: true);
    private readonly TextBlock _name = new() { FontSize = Sizes.Text, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _facts = new() { FontSize = Sizes.SmallText, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly IPreviewed _list;
    private readonly long _openedAt = Environment.TickCount64;
    private bool _isHeld = true, _isTheirs;
    private Size? _fitted;
    private readonly Wpf.Ui.Controls.Button _large;
    private Item? _item;

    public QuickPreview(IPreviewed list)
    {
        _list = list;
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

        _large = SearchWindow.IconButton("\uE740", "Full screen", SwitchLarge, "F");
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _name, _facts } };
        var buttons = WindowParts.Row(8, WindowParts.Answer("Open", OpenIt), _large, SearchWindow.IconButton(Icons.Close, "Close", Close, "Space"));
        DockPanel.SetDock(buttons, Dock.Right);
        var top = new DockPanel { Height = 52, Margin = new Thickness(20, 0, 12, 0), Background = System.Windows.Media.Brushes.Transparent, Children = { buttons, texts } };
        top.MouseLeftButtonDown += (_, e) => { 
            if (buttons.IsMouseOver)
                return;
            if (e.ClickCount == 2)
                SwitchLarge();
            else if (e.ButtonState == MouseButtonState.Pressed)
                DragMove();
        };
        var frame = new Border { Child = _view, Margin = new Thickness(12, 0, 12, 12), CornerRadius = new CornerRadius(6), ClipToBounds = true };
        frame.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorTertiaryBrush");
        DockPanel.SetDock(top, Dock.Top);
        var root = new DockPanel { Children = { top, frame } };
        var border = new Border { Child = root, BorderThickness = Look.Outline };
        border.SetResourceReference(Border.BorderBrushProperty, "SurfaceStrokeColorFlyoutBrush");
        Content = border;
        UiScale.ApplyToWindow(this, border, scaleWindowBounds: true);
        PreviewKeyDown += Pressed;
        PreviewKeyUp += (_, e) =>
        {
            if (e.Key != Key.Space || !_isHeld)
                return;
            _isHeld = false;
            if (Environment.TickCount64 - _openedAt > 600)
                Close();
        };
        // Another size than the one it gave itself: somebody pulled at the edge.
        SizeChanged += (_, _) => _isTheirs |= WindowState == WindowState.Normal && _fitted is { } fitted && (Math.Abs(ActualWidth - fitted.Width) > 4 && Math.Abs(Width - fitted.Width) > 4 || Math.Abs(ActualHeight - fitted.Height) > 4 && Math.Abs(Height - fitted.Height) > 4);
        _view.Sized += Fit;
        list.CurrentChanged += Follow;
        Closed += (_, _) =>
        {
            list.CurrentChanged -= Follow;
            _view.Close();
        };
        Follow();
    }

    internal FileView View => _view;

    private void OpenIt()
    {
        _list.Open();
        Close();
    }

    private void SwitchLarge()
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        ((TextBlock)_large.Content).Text = WindowState == WindowState.Maximized ? "\uE73F" : "\uE740";
    }

    /// <summary>As large as the picture, when that fits, and around the same middle. Not once somebody chose a size.</summary>
    private void Fit(Size? content)
    {
        if (_isTheirs || WindowState != WindowState.Normal)
            return;
        double scale = UiScale.Current, width = 860 * scale, height = 640 * scale;
        var room = WindowPlacement.WorkAreaOf(this);
        if (content is { Width: > 0, Height: > 0 } size)
        {
            // What is around the picture: the line with the name, and the edges.
            double sides = 26 * scale, above = 66 * scale;
            double fits = Math.Min(1, Math.Min((room.Width * 0.85 - sides) / size.Width, (room.Height * 0.85 - above) / size.Height));
            (width, height) = (size.Width * fits + sides, size.Height * fits + above);
        }

        width = Math.Clamp(width, Math.Min(480 * scale, room.Width), room.Width);
        height = Math.Clamp(height, Math.Min(320 * scale, room.Height), room.Height);
        _fitted = new Size(width, height);
        if (Math.Abs(width - Width) < 1 && Math.Abs(height - Height) < 1)
            return;
        if (IsVisible)
        {
            double left = Left + (Width - width) / 2, top = Top + (Height - height) / 2;
            (Width, Height) = (width, height);
            WindowPlacement.Put(this, Math.Clamp(left, room.Left, room.Right - width), Math.Clamp(top, room.Top, room.Bottom - height));
        }
        else
            (Width, Height) = (width, height);
    }

    private void Follow()
    {
        var item = _list.Current;
        if (item is null || item.Path == _item?.Path && item.Entry == _item.Entry)
            return;
        _item = item;
        _name.Text = item.ShownName;
        _facts.Text = string.Join("   ", new[] { Words.KindOf(item), item.Size < 0 ? "" : Words.Size(item.Size), item.Entry.ModifiedTicksUtc > 0 ? Words.T("Changed {0}", Words.FullDate(item.Modified)) : "" }.Where(part => part.Length > 0));
        AutomationProperties.SetName(this, ItemCell.Said(item));
        _view.Show(item);
    }

    private void Pressed(object sender, System.Windows.Input.KeyEventArgs e)
    {
        bool shift = Keyboard.Modifiers == ModifierKeys.Shift;
        switch (e.Key)
        {
            case Key.Space when e.IsRepeat:
                break; // still held from opening it
            case Key.Space or Key.Escape:
                Close();
                break;
            case Key.Left or Key.Right when shift && _view.IsMedia:
                _view.Jump(e.Key == Key.Right ? 5 : -5);
                break;
            case Key.Down or Key.Right:
                _list.Move(1);
                break;
            case Key.Up or Key.Left:
                _list.Move(-1);
                break;
            case Key.PageDown or Key.PageUp:
                _view.Scroll(e.Key == Key.PageDown ? 1 : -1);
                break;
            case Key.K when _view.IsMedia:
                _view.PlayOrPause();
                break;
            case Key.M when _view.IsMedia:
                _view.Mute();
                break;
            case Key.F or Key.F11:
                SwitchLarge();
                break;
            case Key.Enter:
                OpenIt();
                break;
            default:
                return;
        }

        e.Handled = true;
    }
}
