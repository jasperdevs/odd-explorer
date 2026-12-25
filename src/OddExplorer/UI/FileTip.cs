using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using OddExplorer.Services;
using OddSnap.UI;
using Point = System.Windows.Point;
using ToolTip = System.Windows.Controls.ToolTip;

namespace OddExplorer.UI;

/// <summary>
/// The bubble that says what the file under the mouse is. The one of the system waits for the mouse to leave, and so it stayed when the file
/// went away instead: with another folder, under a window that opened, while the list was scrolled. This one goes with the first thing
/// that anybody does, and only comes again when the mouse was moved.
/// </summary>
internal static class FileTip
{
    private static readonly DispatcherTimer Wait = new();
    private static FrameworkElement? _over;
    private static Func<string?>? _says;
    private static Window? _window;
    private static TextBlock? _text;
    private static Action? _close;
    private static long _closedAt;
    // Where the mouse was when something else was done. A list that moves under a mouse that lies still is no reason to say anything.
    private static Point? _still;
    private static readonly WeakReference<Window?> Last = new(null);
    private static int _menus;

    static FileTip()
    {
        Wait.Tick += (_, _) =>
        {
            Wait.Stop();
            Open();
        };
        // Before the windows hear it themselves, and also when something else has used the key.
        EventManager.RegisterClassHandler(typeof(Window), UIElement.PreviewKeyDownEvent, new System.Windows.Input.KeyEventHandler((_, _) => Interrupt()), true);
        EventManager.RegisterClassHandler(typeof(Window), UIElement.PreviewMouseDownEvent, new MouseButtonEventHandler((_, _) => Interrupt()), true);
        EventManager.RegisterClassHandler(typeof(Window), UIElement.PreviewMouseWheelEvent, new MouseWheelEventHandler((_, _) => Interrupt()), true);
    }

    /// <summary>What it says now, for tests. Null when it is not there.</summary>
    internal static string? Shown => _close is null ? null : _text?.Text;

    /// <summary>In tests the window of another program is the one that is used.</summary>
    internal static Func<Window, bool> IsUsed { get; set; } = window => window.IsActive;

    /// <summary>In tests nobody holds the real mouse still.</summary>
    internal static Func<Window, Point> Place { get; set; } = window => Mouse.GetPosition(window);

    /// <summary>The mouse is over this file. Called again whenever it moves there.</summary>
    /// <param name="says">Asked when the bubble comes, and by <see cref="Refresh"/>. Null: there is nothing to say.</param>
    public static void Over(FrameworkElement file, Func<string?> says)
    {
        if (Window.GetWindow(file) is not { } window)
            return;
        if (_still is { } still && Last.TryGetTarget(out var last) && last == window)
        {
            var now = Place(window);
            if (Math.Abs(now.X - still.X) < 2 && Math.Abs(now.Y - still.Y) < 2)
                return;
        }

        _still = null;
        Last.SetTarget(window);

        if (_over == file)
            return;
        Hide();
        if (!MayCome(window))
            return;
        (_over, _says, _window) = (file, says, window);
        Listen(window, true);
        // Right after another one the next comes at once.
        bool soon = Environment.TickCount64 - _closedAt < 300;
        Wait.Interval = TimeSpan.FromMilliseconds((int)file.GetValue(soon ? ToolTipService.BetweenShowDelayProperty : ToolTipService.InitialShowDelayProperty)!);
        Wait.Start();
    }

    /// <summary>The mouse has left this file, or the file has left the mouse.</summary>
    public static void Leave(FrameworkElement file)
    {
        if (_over == file)
            Hide();
    }

    /// <summary>Something else is done now. It is gone until the mouse moves.</summary>
    public static void Interrupt()
    {
        // A window that is closed has no place to ask about.
        if (Last.TryGetTarget(out var window) && window is { IsVisible: true })
            _still = Place(window);
        Hide();
    }

    /// <summary>More is known about the file.</summary>
    public static void Refresh(FrameworkElement file)
    {
        if (_over != file || _close is null || _text is null)
            return;
        if (_says?.Invoke() is { Length: > 0 } text)
            _text.Text = text;
        else
            Hide();
    }

    /// <summary>No bubble while this menu is open.</summary>
    public static void StayAwayFrom(ContextMenu menu)
    {
        bool isOpen = false;
        menu.Opened += (_, _) =>
        {
            Interrupt();
            if (!isOpen)
                _menus++;
            isOpen = true;
        };
        menu.Closed += (_, _) =>
        {
            if (isOpen)
                _menus--;
            isOpen = false;
        };
    }

    private static bool MayCome(Window window) => _menus == 0 && IsUsed(window) && Explorer.ItemsView.Dragged is null
        && Mouse.LeftButton != MouseButtonState.Pressed && Mouse.RightButton != MouseButtonState.Pressed && Mouse.MiddleButton != MouseButtonState.Pressed;

    private static void Open()
    {
        if (_over is not { IsVisible: true } file || _window is not { } window || !MayCome(window) || _says?.Invoke() is not { Length: > 0 } says)
        {
            Hide();
            return;
        }

        _text = new TextBlock { Text = says, MaxWidth = 420, TextWrapping = TextWrapping.Wrap, LineHeight = 18 };
        LocalizationService.SetSkipContentLocalization(_text, true);
        var tip = new ToolTip { Content = _text, Placement = System.Windows.Controls.Primitives.PlacementMode.Mouse };
#if WINDOWS
        (tip.PlacementTarget, tip.StaysOpen, tip.IsHitTestVisible) = (file, true, false);
        tip.IsOpen = true;
        _close = () => tip.IsOpen = false;
#else
        var popup = new System.Windows.Controls.Primitives.Popup { PlacementTarget = file, Placement = System.Windows.Controls.Primitives.PlacementMode.Mouse, Child = tip };
        popup.IsOpen = true;
        _close = () => (popup.IsOpen, popup.Child) = (false, null);
#endif
    }

    private static void Hide()
    {
        Wait.Stop();
        if (_window is { } window)
            Listen(window, false);
        (_over, _says, _window) = (null, null, null);
        if (_close is not { } close)
            return;
        _close = null;
        _closedAt = Environment.TickCount64;
        close();
    }

    private static readonly EventHandler LostFocus = (_, _) => Interrupt();
    private static readonly EventHandler WasClosed = (_, _) => Hide();

    private static void Listen(Window window, bool on)
    {
        window.Deactivated -= LostFocus;
        window.Closed -= WasClosed;
        if (!on)
            return;
        window.Deactivated += LostFocus;
        window.Closed += WasClosed;
    }
}
