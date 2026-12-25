using System.Windows.Input;
using OddExplorer.Services;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace OddExplorer.Explorer;

/// <summary>The shortcuts that people know from the explorer of their system. On a Mac, Control here is the Command key.</summary>
internal sealed partial class ExplorerWindow
{
    private const ModifierKeys None = ModifierKeys.None, Control = ModifierKeys.Control, Shift = ModifierKeys.Shift, Alt = ModifierKeys.Alt, ControlShift = Control | Shift;

    private void Pressed(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var action = ForWindow(key, Keyboard.Modifiers);
        // While someone types, letters and arrows belong to the box.
        bool types = Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase;
        if (action is null && !types && !Active.Items.IsRenaming)
            action = IsForSomethingElse(key) ? null : ForFiles(key, Keyboard.Modifiers) ?? (OperatingSystem.IsWindows() ? Windows(key, Keyboard.Modifiers) : OperatingSystem.IsMacOS() ? Mac(key, Keyboard.Modifiers) : Linux(key, Keyboard.Modifiers));
        if (action is null)
            return;
        e.Handled = true;
        action();
    }

    /// <summary>
    /// On a button, a tab or a line of the sidebar, Enter presses that, and Delete and F2 do not mean files that were chosen
    /// before somewhere else.
    /// </summary>
    private bool IsForSomethingElse(Key key) =>
        (key is Key.Enter or Key.Delete or Key.F2 or Key.Apps or Key.F10 || key == Key.Back && OperatingSystem.IsMacOS())
        && Keyboard.FocusedElement is System.Windows.DependencyObject focused and not System.Windows.Window
        && !IsIn(focused, Active) && !(Other is { } other && IsIn(focused, other));

    private static bool IsIn(System.Windows.DependencyObject? part, System.Windows.DependencyObject whole)
    {
        while (part is not null && part != whole)
            part = System.Windows.Media.VisualTreeHelper.GetParent(part);
        return part is not null;
    }

    /// <summary>For tests: what a key would do, by the rules of this system.</summary>
    internal bool Press(Key key, ModifierKeys held)
    {
        var action = ForWindow(key, held) ?? ForFiles(key, held) ?? (OperatingSystem.IsWindows() ? Windows(key, held) : OperatingSystem.IsMacOS() ? Mac(key, held) : Linux(key, held));
        action?.Invoke();
        return action is not null;
    }

    private Action? ForWindow(Key key, ModifierKeys held) => (key, held) switch
    {
        (Key.T, Control) => () => AddTab(Location.Home),
        (Key.T, ControlShift) => ReopenTab,
        (Key.W, Control) => () => CloseTab(_tabs.IndexOf(_tab)),
        (Key.N, Control) => () => NewWindowRequested?.Invoke(),
        // The real Control key of a Mac comes as the Windows key.
        (Key.Tab, Control or ModifierKeys.Windows) => () => Choose((_tabs.IndexOf(_tab) + 1) % _tabs.Count),
        (Key.Tab, ControlShift or ModifierKeys.Windows | Shift) => () => Choose((_tabs.IndexOf(_tab) + _tabs.Count - 1) % _tabs.Count),
        (Key.L, Control) => () => _address.StartTyping(),
        (Key.F, Control) => () => { _search.Focus(); _search.SelectAll(); },
        (Key.OemComma, Control) => () => SettingsRequested?.Invoke(),
        _ => null
    };

    private Action? ForFiles(Key key, ModifierKeys held) => (key, held) switch
    {
        (Key.C, Control) => () => _commands.Copy(cut: false),
        (Key.X, Control) => () => _commands.Copy(cut: true),
        (Key.V, Control) => () => _commands.Paste(),
        (Key.C, ControlShift) => _commands.CopyPath,
        (Key.A, Control) => () => Active.Items.SelectAll(),
        (Key.Z, Control) => _commands.Undo,
        (Key.Z, ControlShift) => _commands.Redo,
        (Key.N, ControlShift) => () => _commands.NewFolder(),
        (Key.R, Control) or (Key.F5, None) => () => Active.Refresh(),
        (Key.F5, Shift) => () => _commands.ToOtherSide(move: false),
        (Key.F6, Shift) => () => _commands.ToOtherSide(move: true),
        (Key.F6, None) => () => { if (_tab.Other is { } other) { _tab.Activate(other); other.FocusItems(); } },
        (Key.F9, None) => ToggleSplit,
        (Key.Apps, None) or (Key.F10, Shift) => () => _menu.Open(Active, Active.Items.CellOfCurrent),
        _ => null
    };

    private Action? Windows(Key key, ModifierKeys held) => (key, held) switch
    {
        (Key.Enter, None) => () => Active.Items.OpenChosen(elsewhere: false),
        (Key.Enter, Control) => () => Active.Items.OpenChosen(elsewhere: true),
        (Key.Enter, Alt) => () => _commands.Properties(Handle),
        (Key.Up, Alt) => () => Active.Up(),
        (Key.Left, Alt) or (Key.Back, None) => () => Active.Back(),
        (Key.Right, Alt) => () => Active.Forward(),
        (Key.D, Alt) or (Key.F4, None) => () => _address.StartTyping(),
        (Key.E, Control) or (Key.F3, None) => () => { _search.Focus(); _search.SelectAll(); },
        (Key.F2, None) => _commands.Rename,
        (Key.Delete, None) or (Key.D, Control) => () => _commands.Delete(),
        (Key.Delete, Shift) => () => _commands.Delete(forever: true),
        (Key.Y, Control) => _commands.Redo,
        (Key.P, Alt) => ToggleDetails,
        (Key.H, Control) => ToggleHidden,
        (>= Key.D1 and <= Key.D4, ControlShift) => () => UseView(key - Key.D1),
        (>= Key.D1 and <= Key.D9, Control) => () => Choose(key == Key.D9 ? _tabs.Count - 1 : key - Key.D1),
        _ => null
    };

    private Action? Linux(Key key, ModifierKeys held) => (key, held) switch
    {
        (Key.Enter, None) or (Key.O, Control) or (Key.Down, Alt) => () => Active.Items.OpenChosen(elsewhere: false),
        (Key.Enter, Control) => () => Active.Items.OpenChosen(elsewhere: true),
        (Key.Enter, Alt) or (Key.I, Control) => () => _commands.Properties(Handle),
        (Key.Up, Alt) => () => Active.Up(),
        (Key.Left, Alt) or (Key.Back, None) => () => Active.Back(),
        (Key.Right, Alt) => () => Active.Forward(),
        (Key.Home, Alt) => () => Active.Go(Location.Folder(Words.Home)),
        (Key.F2, None) => _commands.Rename,
        (Key.Delete, None) => () => _commands.Delete(),
        (Key.Delete, Shift) => () => _commands.Delete(forever: true),
        (Key.Y, Control) => _commands.Redo,
        (Key.D, Control) => () => { if (Active.Folder is { } folder) SetFavorite(folder, true); },
        (Key.H, Control) => ToggleHidden,
        (Key.P, Alt) => ToggleDetails,
        (>= Key.D1 and <= Key.D4, Control) => () => UseView(key - Key.D1),
        (>= Key.D1 and <= Key.D9, Alt) => () => Choose(key - Key.D1),
        (Key.PageDown, Control) => () => Choose((_tabs.IndexOf(_tab) + 1) % _tabs.Count),
        (Key.PageUp, Control) => () => Choose((_tabs.IndexOf(_tab) + _tabs.Count - 1) % _tabs.Count),
        _ => null
    };

    private Action? Mac(Key key, ModifierKeys held) => (key, held) switch
    {
        (Key.Enter, None) => _commands.Rename,
        (Key.Down, Control) or (Key.O, Control) => () => Active.Items.OpenChosen(elsewhere: false),
        (Key.Up, Control) => () => Active.Up(),
        (Key.OemOpenBrackets, Control) => () => Active.Back(),
        (Key.OemCloseBrackets, Control) => () => Active.Forward(),
        (Key.G, ControlShift) => () => _address.StartTyping(),
        (Key.H, ControlShift) => () => Active.Go(Location.Folder(Words.Home)),
        (Key.Back or Key.Delete, Control) => () => _commands.Delete(),
        (Key.Back or Key.Delete, Control | Alt) => () => _commands.Delete(forever: true),
        (Key.V, Control | Alt) => () => _commands.Paste(move: true),
        (Key.D, Control) => _commands.Duplicate,
        (Key.D, ControlShift) => ToggleSplit,
        (Key.P, ControlShift) => ToggleDetails,
        (Key.Y, Control) => ShowQuickPreview,
        (Key.OemPeriod, ControlShift) => ToggleHidden,
        (>= Key.D1 and <= Key.D4, Control) => () => UseView(key - Key.D1),
        _ => null
    };

    private void UseView(int number)
    {
        var view = (ViewKind)number;
        if (Active.Place.Kind != PageKind.Home && (view != ViewKind.Columns || Active.Place.Kind == PageKind.Folder))
            Active.Use(Active.View with { View = view });
    }
}
