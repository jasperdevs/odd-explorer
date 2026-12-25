using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Xunit;

namespace OddExplorer.Tests;

/// <summary>Our own versions of files of the toolkit.</summary>
public class ToolkitTests
{
    /// <summary>Remembers how large it was in each picture.</summary>
    private sealed class Seen : FrameworkElement
    {
        public List<(Size Size, Point At)> Pictures { get; } = [];
        public Window? In { get; init; }
        protected override void OnRender(DrawingContext context) => Pictures.Add((RenderSize, TransformToAncestor(In!).Transform(new Point())));
    }

    [Fact]
    public void NothingIsDrawnBeforeItHasItsPlace() => AppThread.Run(() =>
    {
        AppThread.UseLook("linux", dark: true);
        var panel = new StackPanel { Children = { new Border { Height = 40 } } };
        var window = new Window { Width = 300, Height = 200, Content = panel };
        window.Show();
        try
        {
            AppThread.Settle();
            var seen = new Seen { Height = 30, In = window };
            // The picture is asked for first, as when something else moves at that moment.
            window.Surface!.Redraw();
            panel.Children.Add(seen);
            AppThread.Settle();
            Assert.NotEmpty(seen.Pictures);
            Assert.All(seen.Pictures, picture => Assert.Equal((new Size(300, 30), new Point(0, 40)), picture));
        }
        finally
        {
            window.Close();
            AppThread.Settle();
        }
    });

    /// <summary>A click beside a question must not give the keys to the files behind it.</summary>
    [Fact]
    public void AWindowBehindAQuestionTakesNoKeys() => AppThread.Run(() =>
    {
        AppThread.UseLook("linux", dark: true);
        var (box, answer) = (new TextBox(), new Button { Content = "Yes" });
        var window = new Window { Width = 300, Height = 200, Content = box };
        var question = new Window { Width = 200, Height = 100, Content = answer };
        window.Show();
        try
        {
            AppThread.Settle();
            box.Focus();
            // The windows of tests never hear that another one is active, so here it has not been yet.
            window.WasActivated(false);
            window.Host!.IsEnabled = false; // as ShowDialog does
            question.Show();
            question.Host!.Activate();
            AppThread.Settle();
            answer.Focus();
            question.WasActivated(false);
            window.Host.Activate();
            AppThread.Settle();
            Assert.False(window.IsActive);
            Assert.True(question.IsActive);
            Assert.NotSame(box, System.Windows.Input.Keyboard.FocusedElement);

            question.Close();
            window.Host.IsEnabled = true;
            window.Host.Activate();
            AppThread.Settle();
            Assert.True(window.IsActive);
            Assert.Same(box, System.Windows.Input.Keyboard.FocusedElement);
        }
        finally
        {
            question.Close();
            window.Close();
            AppThread.Settle();
        }
    });

    /// <summary>The system says that the window is active while the dialog still blocks it. Without the focus of Avalonia no key arrives.</summary>
    [Fact]
    public void TheKeysComeBackAfterADialog() => AppThread.Run(() =>
    {
        AppThread.UseLook("linux", dark: true);
        var box = new TextBox();
        var window = new Window { Width = 300, Height = 200, Content = box };
        window.Show();
        try
        {
            AppThread.Settle();
            window.Host!.Activate();
            AppThread.Settle();
            Assert.True(window.IsActive);
            box.Focus();
            var view = window.Host.Surface.View;
            Assert.True(view.IsFocused);
            window.Host.IsEnabled = false;
            AppThread.Settle();
            Assert.False(view.IsFocused);
            window.Host.IsEnabled = true;
            AppThread.Settle();
            Assert.True(view.IsFocused, "No key would reach the window.");
            Assert.Same(box, System.Windows.Input.Keyboard.FocusedElement);
        }
        finally
        {
            window.Close();
            AppThread.Settle();
        }
    });

    /// <summary>The bubble of a file asked where the mouse is in a window that was closed. Then no key worked in any other window, and no folder was shown.</summary>
    [Fact]
    public void TheBubbleForgetsAWindowThatWasClosed() => AppThread.Run(() =>
    {
        AppThread.UseLook("linux", dark: true);
        var isUsed = OddExplorer.UI.FileTip.IsUsed;
        OddExplorer.UI.FileTip.IsUsed = _ => true;
        var file = new Border { Background = Brushes.Black };
        var first = new Window { Width = 300, Height = 200, Content = file };
        var second = new Window { Width = 300, Height = 200, Content = new TextBox() };
        first.Show();
        second.Show();
        try
        {
            AppThread.Settle();
            System.Windows.Input.Mouse.Moved(first.Surface!, new Point(50, 50));
            OddExplorer.UI.FileTip.Over(file, () => "About it");
            System.Windows.Input.Mouse.Moved(second.Surface!, new Point(50, 50));
            first.Close();
            AppThread.Settle();
            OddExplorer.UI.FileTip.Interrupt();
        }
        finally
        {
            OddExplorer.UI.FileTip.IsUsed = isUsed;
            second.Close();
            AppThread.Settle();
        }
    });

    /// <summary>A menu opens right where the mouse is, and a tip below it: under the mouse it would close itself, again and again.</summary>
    [Theory]
    [InlineData(System.Windows.Controls.Primitives.PlacementMode.MousePoint, 0)]
    [InlineData(System.Windows.Controls.Primitives.PlacementMode.Mouse, 18)]
    public void WhatOpensAtTheMouseIsNotUnderIt(System.Windows.Controls.Primitives.PlacementMode placement, double below) => AppThread.Run(() =>
    {
        AppThread.UseLook("linux", dark: true);
        var window = new Window { Width = 400, Height = 300, Content = new Border { Background = Brushes.Black } };
        window.Show();
        var popup = new System.Windows.Controls.Primitives.Popup { PlacementTarget = (Border)window.Content, Placement = placement, Child = new Border { Width = 60, Height = 40 } };
        try
        {
            AppThread.Settle();
            // Only we are told. Avalonia keeps its own place of the mouse, which is off by the shadow around a window.
            System.Windows.Input.Mouse.Moved(window.Surface!, new Point(120, 90));
            popup.IsOpen = true;
            AppThread.Settle();
            var view = PopupSurface.All.Single().View;
            var at = Avalonia.VisualExtensions.TranslatePoint(view, new Avalonia.Point(), ((ViewSurface)window.Surface!).View);
            Assert.Equal(new Avalonia.Point(120, 91 + below), at);
        }
        finally
        {
            popup.IsOpen = false;
            window.Close();
            AppThread.Settle();
        }
    });

    /// <summary>With a real press of the mouse, as Avalonia tells it.</summary>
    [Theory]
    [InlineData(Avalonia.Input.MouseButton.Left)]
    [InlineData(Avalonia.Input.MouseButton.Right)]
    public void AClickBesideAMenuClosesIt(Avalonia.Input.MouseButton button) => AppThread.Run(() =>
    {
        AppThread.UseLook("linux", dark: true);
        int clicks = 0, rights = 0;
        var below = new System.Windows.Controls.Button { Width = 200, Height = 60, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        below.Click += (_, _) => clicks++;
        below.MouseRightButtonUp += (_, _) => rights++;
        var window = new Window { Width = 600, Height = 500, Content = new Border { Background = Brushes.Black, Child = below } };
        window.Show();
        var menu = OddExplorer.Explorer.ItemMenu.New();
        menu.Items.Add(OddExplorer.Explorer.ItemMenu.Entry("Open"));
        menu.PlacementTarget = window;
        try
        {
            AppThread.Settle();
            var host = Avalonia.Controls.TopLevel.GetTopLevel(((ViewSurface)window.Surface!).View)!;
            System.Windows.Input.Mouse.Moved(window.Surface!, new Point(300, 300));
            menu.IsOpen = true;
            AppThread.Settle();
            Click(320, 315); // the name in the menu, or its edge: it is not beside it
            AppThread.Settle();
            menu.IsOpen = true;
            AppThread.Settle();
            Assert.True(menu.IsOpen);
            Click(50, 30);
            Assert.False(menu.IsOpen, "The menu stays there.");
            Assert.Empty(PopupSurface.All);
            // The left button did only that. The right one also opens the menu of what it is on.
            Assert.Equal((0, button == Avalonia.Input.MouseButton.Right ? 1 : 0), (clicks, rights));
            Click(50, 30);
            Assert.Equal(button == Avalonia.Input.MouseButton.Right ? (0, 2) : (1, 0), (clicks, rights));

            // And what is open does not stay when its window goes.
            menu.IsOpen = true;
            AppThread.Settle();
            window.Close();
            AppThread.Settle();
            Assert.Empty(PopupSurface.All);

            void Click(double x, double y)
            {
                Avalonia.Headless.HeadlessWindowExtensions.MouseDown(host, new Avalonia.Point(x, y), button);
                Avalonia.Headless.HeadlessWindowExtensions.MouseUp(host, new Avalonia.Point(x, y), button);
                AppThread.Settle();
            }
        }
        finally
        {
            menu.IsOpen = false;
            window.Close();
            AppThread.Settle();
        }
    });

    /// <summary>Escape during a drag on X reaches into Avalonia by name. Look at DragEscape.cs when this fails after an update of it.</summary>
    [Fact]
    public void AvaloniaStillHasWhatEscapeNeedsDuringADrag()
    {
        var names = DragEscape.Names.Find();
        Assert.NotNull(names);
        // Everything but Escape goes on to Avalonia's own drag. This one has not begun, so it wants nothing.
        var hear = names.Hook.PropertyType.GetMethod("TryHandleEvent")!;
        object listener = DragEscape.Around(RuntimeHelpers.GetUninitializedObject(names.Drag), names, new TaskCompletionSource().Task);
        object moved = Activator.CreateInstance(names.Kind.DeclaringType!)!;
        names.Kind.SetValue(moved, Enum.ToObject(names.Kind.FieldType, 6));
        Assert.Equal(false, hear.Invoke(listener, BindingFlags.DoNotWrapExceptions, null, [moved], null));
    }

    /// <summary>The same for a window that gets the number of the one that was active last, and for the smallest size.</summary>
    [Fact]
    public void AvaloniaForgetsTheActiveWindowThatHadTheSameNumber()
    {
        Assert.NotNull(XWindows.Tracker);
        Assert.NotNull(XWindows.Active);
        object tracker = RuntimeHelpers.GetUninitializedObject(XWindows.Active.DeclaringType!);
        XWindows.Active.SetValue(tracker, (nint)7);
        XWindows.Forget(tracker, 8);
        Assert.Equal((nint)7, XWindows.Active.GetValue(tracker));
        XWindows.Forget(tracker, 7);
        Assert.Equal((nint)0, XWindows.Active.GetValue(tracker));
        Assert.NotNull(XWindows.Window);
        Assert.Equal(typeof(Avalonia.Thickness), XWindows.Edge?.PropertyType);
        Assert.Equal([typeof(Avalonia.Size), typeof(Avalonia.Size)], XWindows.Limits?.GetParameters().Select(one => one.ParameterType));
    }
}
