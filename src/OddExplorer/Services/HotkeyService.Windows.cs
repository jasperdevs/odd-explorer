using System.Windows.Interop;
using OddSnap.Helpers;
using OddSnap.Native;
using OddSnap.Services;

namespace OddExplorer.Services;

/// <summary>The one shortcut that works in every program.</summary>
internal sealed class HotkeyService : IDisposable
{
    private const int Id = 9101;
    // Keys that no keyboard has. One stands in for a shortcut that Windows or another app holds.
    private static readonly uint[] StandIns = [0x97, 0x98, 0x99, 0x9A, 0x9B, 0x9C];

    private bool _registered, _listens;
    private WindowsShortcutHook? _hook;

    public event Action? Pressed;

    /// <summary>False when another program has these keys.</summary>
    public bool Register(uint modifiers, uint key)
    {
        Unregister();
        if (key == 0 || HotkeyFormatter.IsUnsafeModifierlessGlobalHotkey(modifiers, key))
            return true;
        if (!_listens)
        {
            ComponentDispatcher.ThreadPreprocessMessage += OnMessage;
            _listens = true;
        }

        _registered = User32.RegisterHotKey(IntPtr.Zero, Id, modifiers | User32.MOD_NOREPEAT, key);
        if (!_registered && (modifiers & User32.MOD_WIN) != 0)
            _registered = TakeFromWindows(modifiers, key);
        return _registered;
    }

    /// <summary>
    /// Windows holds many shortcuts with the Windows key itself. A key hook exchanges the key for one that is free and
    /// registered here, so the window may come to the front, and letting go of the Windows key does not open Start.
    /// </summary>
    private bool TakeFromWindows(uint modifiers, uint key)
    {
        foreach (uint standIn in StandIns)
        {
            if (!User32.RegisterHotKey(IntPtr.Zero, Id, modifiers | User32.MOD_NOREPEAT, standIn))
                continue;
            _hook = WindowsShortcutHook.Install((pressedModifiers, pressedKey) =>
            {
                if (pressedModifiers != modifiers || pressedKey != key)
                    return false;
                User32.PressKey(standIn);
                return true;
            });
            if (_hook is not null)
                return true;
            User32.UnregisterHotKey(IntPtr.Zero, Id);
            return false;
        }

        return false;
    }

    public void Unregister()
    {
        _hook?.Dispose();
        _hook = null;
        if (_registered)
            User32.UnregisterHotKey(IntPtr.Zero, Id);
        _registered = false;
    }

    private void OnMessage(ref MSG message, ref bool handled)
    {
        if (message.message != User32.WM_HOTKEY || (int)message.wParam != Id)
            return;
        handled = true;
        try
        {
            Pressed?.Invoke();
        }
        catch (Exception ex)
        {
            AppDiagnostics.LogError("hotkey", ex);
        }
    }

    public void Dispose()
    {
        Unregister();
        if (_listens)
            ComponentDispatcher.ThreadPreprocessMessage -= OnMessage;
        _listens = false;
    }
}
