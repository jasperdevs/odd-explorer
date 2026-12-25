using Avalonia.Threading;
using OddSnap.Helpers;
using OddSnap.Services;
using Desktop = OddSnap.Toolkit.Desktop;

namespace OddExplorer.Services;

/// <summary>The one shortcut that works in every program.</summary>
internal sealed class HotkeyService : IDisposable
{
    private IDisposable? _registered;

    public event Action? Pressed;

    /// <summary>False when another program has these keys, or the system does not let programs have any.</summary>
    public bool Register(uint modifiers, uint key)
    {
        Unregister();
        if (key == 0 || HotkeyFormatter.IsUnsafeModifierlessGlobalHotkey(modifiers, key))
            return true;
        _registered = Desktop.Current.RegisterHotkey(modifiers, key, () => Dispatcher.UIThread.Post(() =>
        {
            try
            {
                Pressed?.Invoke();
            }
            catch (Exception ex)
            {
                AppDiagnostics.LogError("hotkey", ex);
            }
        }), "search");
        return _registered is not null;
    }

    public void Unregister()
    {
        _registered?.Dispose();
        _registered = null;
    }

    public void Dispose() => Unregister();
}
