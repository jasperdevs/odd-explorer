using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OddExplorer.Explorer;
using OddExplorer.UI;
using Xunit;

namespace OddExplorer.Tests;

/// <summary>Where the keyboard is, and where a menu opens that was asked for with a key.</summary>
public class KeyboardTests
{
    private static void With(string folder, Action<ExplorerWindow, MadeUpFiles> test) => AppThread.Run(() =>
    {
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        using var files = new MadeUpFiles();
        Directory.CreateDirectory(files.PathOf("Documents/Nothing"));
        var window = new ExplorerWindow(files.Space, [Location.Folder(files.PathOf(folder))]);
        window.ShowWhenFilled();
        try
        {
            AppThread.Until(() => window.IsVisible, "The window did not come.");
            AppThread.Wait(300);
            test(window, files);
        }
        finally
        {
            window.Close();
            AppThread.Settle();
        }
    });

    [Fact]
    public void EscapeClosesSettingsAfterTheShortcutWasChanged() => AppThread.Run(() =>
    {
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        using var files = new MadeUpFiles();
        var window = (SettingsWindow)Rooms.Open("Settings", files);
        bool isClosed = false;
        window.Closed += (_, _) => isClosed = true;
        window.Keys.Focus();
        AppThread.Settle();
        if (!window.Keys.IsKeyboardFocusWithin)
        {
            window.Close();
            Assert.Skip("The system does not give the keyboard to a window here.");
        }

        AppThread.Press(window, "Escape"); // leaves the box
        Assert.False(isClosed);
        Assert.False(window.Keys.IsKeyboardFocusWithin);
        Assert.NotNull(Keyboard.FocusedElement);
        AppThread.Press(window, "Escape");
        Assert.True(isClosed, "Escape did not close Settings.");
    });

    [Fact]
    public void TheMenuOfAnEmptyFolderOpensAtItsTop() => With("Documents/Nothing", (window, _) =>
    {
        var items = window.Active.Items;
        var place = Assert.IsAssignableFrom<FrameworkElement>(items.CellOfCurrent);
        var at = place.TransformToAncestor(items).Transform(new System.Windows.Point());
        Assert.InRange(at.X, 1, 60);
        Assert.InRange(at.Y + place.ActualHeight, 1, 90);
    });

    [Fact]
    public void AMenuStaysWhenTheMenuKeyComesUp() => With("Documents/Letters", (window, _) =>
    {
        var menu = ItemMenu.New();
        menu.Items.Add(new MenuItem { Header = "One" });
        menu.PlacementTarget = window.Active;
        menu.IsOpen = true;
        AppThread.Settle();
        AppThread.LetGo(menu, Key.Apps);
        Assert.True(menu.IsOpen, "It was closed by the key that opened it.");
        menu.IsOpen = false;
        AppThread.Settle();
    });

    [Fact]
    public void AfterAMenuTheArrowKeysGoOnInTheFiles() => With("Documents/Letters", (window, _) =>
    {
        window.Active.FocusItems();
        AppThread.Settle();
        if (!window.Active.Items.IsKeyboardFocusWithin)
            Assert.Skip("The system does not give the keyboard to a window here.");
        var menu = ItemMenu.New();
        var delete = ItemMenu.Entry("Delete", () => { }, "Delete", glyph: Icons.Delete);
        menu.Items.Add(delete);
        menu.PlacementTarget = window.Active;
        menu.IsOpen = true;
        AppThread.Settle();
#if WINDOWS
        // The name and the key are the same word, and only the key is pale.
        var key = ItemMenu.KeyOf(delete, delete)!;
        Assert.True(key.TranslatePoint(new System.Windows.Point(), delete).X > delete.ActualWidth / 2, "That is not the key.");
#endif
        menu.Focus();
        menu.IsOpen = false;
        AppThread.Until(() => window.Active.Items.IsKeyboardFocusWithin, "Nobody has the keys now.");
    });

    [Fact]
    public void OnlyOneThingHasTheFrameOfTheKeyboard() => With("Documents/Letters", (window, _) =>
    {
        var items = window.Active.Items;
        items.Focus();
        AppThread.Settle();
        if (!items.IsKeyboardFocusWithin)
            Assert.Skip("The system does not give the keyboard to a window here.");
        AppThread.Press(window, "Down");
        Assert.Contains(items.Cells, cell => cell.HasFrame);
        Assert.True(items.Header.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)), "Nothing in the names of the columns takes the keyboard.");
        AppThread.Settle();
        Assert.True(items.Header.IsKeyboardFocusWithin);
        Assert.DoesNotContain(items.Cells, cell => cell.HasFrame);
    });

#if !WINDOWS
    [Fact]
    public void AMenuThatTheMouseOpenedInsideAnotherTakesTheKeys() => With("Documents", (window, files) =>
    {
        string chosen = "";
        var menu = ItemMenu.New();
        var inside = ItemMenu.Entry("Group by");
        foreach (string name in (string[])["Name", "Size", "Kind"])
            inside.Items.Add(ItemMenu.Entry(name, () => chosen = name));
        menu.Items.Add(inside);
        menu.Items.Add(ItemMenu.Entry("Large files", () => chosen = "Large files"));
        menu.PlacementTarget = window;
        menu.IsOpen = true;
        AppThread.Settle();
        inside.RaiseEvent(new System.Windows.Input.MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseMoveEvent });
        AppThread.Until(() => inside.IsSubmenuOpen, "It does not open.");
        foreach (var key in (Key[])[Key.Down, Key.Down, Key.Enter])
        {
            var before = new System.Windows.Input.KeyEventArgs(key, true) { RoutedEvent = UIElement.PreviewKeyDownEvent };
            menu.RaiseEvent(before);
            if (!before.Handled)
                menu.RaiseEvent(new System.Windows.Input.KeyEventArgs(key, true) { RoutedEvent = UIElement.KeyDownEvent });
            AppThread.Settle();
        }

        Assert.Equal("Size", chosen);
    });
#endif
}
