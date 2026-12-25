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
/// A large look at the chosen file, with the space bar. The arrows go on through the folder while it is open, and space or
/// Escape close it. Who holds the space bar only peeks: letting go closes it. It stays where it is and as it is: it only
/// grows when something needs more room, around the same middle, and never over the edge of the screen.
/// </summary>
internal sealed class QuickPreview : Window
{
    private readonly FileView _view = new(isLarge: true);
    private readonly TextBlock _name = new() { FontSize = Sizes.Text, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _facts = new() { FontSize = Sizes.SmallText, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly IPreviewed _list;
    private readonly long _openedAt = Environment.TickCount64;
    private bool _isHeld = true, _isTheirs;
    /// <summary>Where it put itself. Anywhere else, somebody moved it or pulled at the edge.</summary>
    private Rect? _put;
    private System.Windows.Point _middle;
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
        // On Linux and a Mac the window has its own buttons, and they stand in this row.
        var buttons = TopOfWindow.HasSystemButtons ? WindowParts.Row(8, WindowParts.Answer("Open", OpenIt)) : WindowParts.Row(8, WindowParts.Answer("Open", OpenIt), _large, SearchWindow.IconButton(Icons.Close, "Close", Close, "Space"));
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(buttons, true);
        const double height = 52;
        TopOfWindow.Join(this, height);
        DockPanel.SetDock(buttons, Dock.Right);
        var top = new DockPanel { Height = height, Margin = TopOfWindow.HasSystemButtons ? new Thickness(Math.Max(20, TopOfWindow.Left), 0, Math.Max(12, TopOfWindow.Right), 0) : new Thickness(20, 0, 12, 0), Background = System.Windows.Media.Brushes.Transparent, Children = { buttons, texts } };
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
        SizeChanged += (_, _) => _isTheirs |= WindowState == WindowState.Normal && _put is { } put && (Math.Abs(ActualWidth - put.Width) > 4 && Math.Abs(Width - put.Width) > 4 || Math.Abs(ActualHeight - put.Height) > 4 && Math.Abs(Height - put.Height) > 4);
        // In the middle of the window behind it, which can lie half outside of the screen.
        WindowPlacement.PlaceWhileOpening(this, () => Fit(_content));
        _view.Sized += Fit;
        _view.OpenRequested += OpenIt;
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

    private Size? _content;

    /// <summary>Large enough for the picture, when that fits. It never gets smaller again, and nothing changes once somebody chose a size.</summary>
    private void Fit(Size? content)
    {
        _content = content;
        if (_isTheirs || WindowState != WindowState.Normal || new System.Windows.Interop.WindowInteropHelper(this).Handle == IntPtr.Zero)
            return;
        double scale = UiScale.Current, width = 860 * scale, height = 640 * scale;
        var room = WindowPlacement.WorkAreaOf(this);
        if (content is { Width: > 0, Height: > 0 } size)
        {
            // What is around the picture: the line with the name, and the edges.
            double sides = 26 * scale, above = 66 * scale;
            double fits = Math.Min(1, Math.Min((room.Width * 0.85 - sides) / size.Width, (room.Height * 0.85 - above) / size.Height));
            (width, height) = (Math.Max(width, size.Width * fits + sides), Math.Max(height, size.Height * fits + above));
        }

        if (_put is { } before)
            (width, height) = (Math.Max(width, before.Width), Math.Max(height, before.Height));
        (width, height) = (Math.Min(width, room.Width), Math.Min(height, room.Height));
        // It has no place yet, and gets the one in the middle of its window with this size.
        if (double.IsNaN(Left) || double.IsNaN(Top))
        {
            (Width, Height) = (width, height);
            return;
        }

        // The middle is the one it had at first, not the one that the edge of the screen pushed it to.
        if (_put is not { } put || Math.Abs(Left - put.Left) > 2 || Math.Abs(Top - put.Top) > 2)
            _middle = new(Left + Width / 2, Top + Height / 2);
        var wanted = new Rect(Math.Clamp(_middle.X - width / 2, room.Left, room.Right - width), Math.Clamp(_middle.Y - height / 2, room.Top, room.Bottom - height), width, height);
        if (_put is { } now && Math.Abs(now.Width - width) < 1 && Math.Abs(now.Height - height) < 1 && Math.Abs(Left - wanted.Left) < 2 && Math.Abs(Top - wanted.Top) < 2)
            return;
        _put = wanted;
        (Width, Height) = (width, height);
        WindowPlacement.Put(this, wanted.Left, wanted.Top);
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
