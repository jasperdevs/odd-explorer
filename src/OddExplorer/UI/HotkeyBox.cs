using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using OddExplorer.Services;
using OddSnap.UI;
using TextBox = System.Windows.Controls.TextBox;

namespace OddExplorer.UI;

/// <summary>A box that takes the next keys as the shortcut that opens the search.</summary>
internal sealed class HotkeyBox : TextBox
{
    private readonly AppSettings _settings;
    private bool _records;

    /// <summary>Another shortcut was pressed.</summary>
    public event Action<uint, uint>? Chosen;

    public HotkeyBox(AppSettings settings)
    {
        _settings = settings;
        SetResourceReference(StyleProperty, "HotkeyBox");
        LocalizationService.SetIsLeftToRight(this, true);
        LocalizationService.SetSkipContentLocalization(this, true);
        AutomationProperties.SetName(this, Words.T("Shortcut that opens the search"));
        ToolTip = Words.T("Click and press the keys you want");
#if WINDOWS
        WindowsShortcutRecording.Attach(this);
#endif
        GotFocus += (_, _) => { _records = true; Text = Words.T("Press keys..."); };
        LostFocus += (_, _) => ShowCurrent();
        PreviewKeyDown += (_, e) => { if (!HotkeyFormatter.IsTab(e)) { e.Handled = true; Take(e); } };
        // Windows itself takes Print Screen when it goes down.
        PreviewKeyUp += (_, e) => { if (e.Key == Key.Snapshot) Take(e); };
        ShowCurrent();
    }

    public void ShowCurrent()
    {
        _records = false;
        Text = _settings.HotkeyKey == 0 ? Words.T("None") : HotkeyFormatter.Format(_settings.HotkeyModifiers, _settings.HotkeyKey);
    }

    private void Take(System.Windows.Input.KeyEventArgs e)
    {
        if (!_records)
            return;
        var key = HotkeyFormatter.NormalizeKey(e);
        if (key is Key.Escape)
        {
            Leave();
            return;
        }

        if (key is Key.None or Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin or Key.System)
            return;
        var (modifiers, code) = HotkeyFormatter.Parse(e);
        // A letter alone would open the search in the middle of every sentence.
        if (code == 0 || HotkeyFormatter.IsUnsafeModifierlessGlobalHotkey(modifiers, code))
        {
            Text = Words.T("Add Ctrl, Alt or Shift");
            return;
        }

        _records = false;
        Chosen?.Invoke(modifiers, code);
        ShowCurrent();
        Leave();
    }

    /// <summary>The keyboard goes back to the window. If nothing had it, no key would do anything, not even Escape to close it.</summary>
    private void Leave()
    {
        if (Window.GetWindow(this) is not { } window)
            return;
        window.FocusVisualStyle = null; // no frame around the whole window
#if WINDOWS
        FocusManager.SetFocusedElement(window, null); // or it would only give the keyboard back to this box
#endif
        window.Focus();
    }
}
