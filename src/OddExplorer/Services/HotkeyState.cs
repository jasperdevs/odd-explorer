namespace OddExplorer.Services;

/// <summary>Whether the shortcut that works everywhere does something. Nothing in the app promises it unless it does.</summary>
internal enum HotkeyState
{
    /// <summary>None was chosen.</summary>
    None,
    Works,
    /// <summary>Another program or the system has it.</summary>
    Taken,
    /// <summary>This copy is not the installed one, and leaves it to that.</summary>
    LeftAlone,
}
