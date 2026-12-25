namespace OddExplorer.Shell;

/// <summary>One line of a menu that other apps filled.</summary>
public sealed class MenuEntry
{
    private readonly Func<IReadOnlyList<MenuEntry>?>? _load;
    private readonly Action<nint, int, int>? _invoke;
    private IReadOnlyList<MenuEntry>? _children;

    internal MenuEntry(string text, string? verb = null, Pixels? icon = null, Action<nint, int, int>? invoke = null, Func<IReadOnlyList<MenuEntry>?>? children = null)
    {
        Text = text;
        Verb = verb;
        Icon = icon;
        _invoke = invoke;
        _load = children;
    }

    /// <summary>Without &amp; marks. Empty for a separator.</summary>
    public string Text { get; }
    /// <summary>The system's own name of the command in small letters: open, cut, copy, paste, delete, rename, properties, link... null for most entries of other apps.</summary>
    public string? Verb { get; }
    public Pixels? Icon { get; }
    public bool IsSeparator { get; internal init; }
    public bool IsEnabled { get; internal init; } = true;
    public bool IsChecked { get; internal init; }
    public bool IsDefault { get; internal init; }
    /// <summary>Known without loading them, for the arrow.</summary>
    public bool HasChildren => _load is not null;
    /// <summary>
    /// Loaded when first asked, which can take a moment (at most three seconds): not on the window's thread. Empty when it takes
    /// longer; it goes on loading, and the next time they may be there.
    /// </summary>
    public IReadOnlyList<MenuEntry> Children => _children ?? (_load is null ? [] : (_children = Quiet.Try(_load, null)) ?? []);

    /// <summary>Runs it, without waiting. Dialogs of the other app belong to ownerWindow; x and y are screen pixels.</summary>
    public void Invoke(nint ownerWindow, int x, int y) => Quiet.Try(() => _invoke?.Invoke(ownerWindow, x, y));
}

/// <summary>Keeps the entries usable. Dispose it when the menu is closed; an entry that was invoked before that still runs.</summary>
public sealed class MenuSession : IDisposable
{
    private Action? _close;

    internal MenuSession(IReadOnlyList<MenuEntry> entries, Action? close = null)
    {
        Entries = entries;
        _close = close;
    }

    public IReadOnlyList<MenuEntry> Entries { get; }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _close, null) is { } close) Quiet.Try(close);
    }
}

public static class SystemMenu
{
    /// <summary>
    /// The entries of the system and of other apps for these files, or for the empty space of folderBackground when there are no paths.
    /// extended: what Shift + right click shows. null when there is nothing or it took too long.
    /// </summary>
    public static async Task<MenuSession?> OpenAsync(IReadOnlyList<string> paths, string? folderBackground, bool extended, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || paths.Count == 0 && string.IsNullOrEmpty(folderBackground)) return null;
        try
        {
            return OperatingSystem.IsWindows() ? await WindowsMenu.OpenAsync(paths, folderBackground, extended, ct).ConfigureAwait(false)
                 : OperatingSystem.IsMacOS() ? null
                 : await Task.Run(() => LinuxMenu.Open(paths, folderBackground), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }
}
