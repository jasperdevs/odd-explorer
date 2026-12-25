namespace OddExplorer.Explorer;

/// <summary>
/// Who asks for a new folder types its name right away. On a busy drive it takes a moment until the folder is there and can be named:
/// what is typed meanwhile is kept for it, or it would choose other files.
/// </summary>
internal sealed class EarlyName
{
    private string? _typed;
    private long _until;

    public bool IsAwaited => _typed is not null && Environment.TickCount64 < _until;

    /// <summary>Enter was pressed already, so that is the name. After Escape it keeps the one that it was made with.</summary>
    public bool IsDone { get; private set; }

    public void Await() => (_typed, _until, IsDone) = ("", Environment.TickCount64 + 10_000, false);
    public void Forget() => _typed = null;

    public bool Type(string text)
    {
        if (!IsAwaited)
            return false;
        if (!IsDone)
            _typed += text;
        return true;
    }

    /// <returns>Whether the key was meant for the name.</returns>
    public bool Press(System.Windows.Input.Key key)
    {
        if (!IsAwaited)
            return false;
        switch (key)
        {
            case System.Windows.Input.Key.Enter:
                IsDone = true;
                return true;
            case System.Windows.Input.Key.Escape:
                (_typed, IsDone) = ("", true);
                return true;
            case System.Windows.Input.Key.Back:
                if (!IsDone && _typed!.Length > 0)
                    _typed = _typed[..^1];
                return true;
            default:
                return false;
        }
    }

    public string Take()
    {
        string typed = IsAwaited ? _typed! : "";
        if (!IsAwaited)
            IsDone = false;
        _typed = null;
        return typed;
    }
}
