using OddExplorer.Shell;

namespace OddExplorer.Explorer;

/// <summary>Files that were copied or cut, here or in another program. Tests put a list of their own in its place.</summary>
internal abstract class FileClipboard
{
    public static FileClipboard Current { get; set; } = new SystemClipboard();

    /// <returns>Done when they are there. It fails with an IOException when another program keeps the clipboard to itself.</returns>
    public abstract Task Put(IReadOnlyList<string> paths, bool cut);
    /// <summary>For menus: whether Get would give files.</summary>
    public virtual bool HasFiles => Get() is not null;
    /// <summary>The last Get gave nothing because it got no answer.</summary>
    public bool IsBusy { get; protected set; }
    public abstract (IReadOnlyList<string> Paths, bool Cut)? Get();
    public abstract void PutText(string text);

    /// <summary>What is there without being a file: mails, pictures, text. null: nothing of that kind. Whoever asks closes it.</summary>
    public virtual LooseSource? GetLoose() => LooseData.Copied();

    /// <summary>What was cut arrived somewhere: nobody is to paste it a second time.</summary>
    public abstract void Moved();
}

internal sealed class MemoryClipboard : FileClipboard
{
    private (IReadOnlyList<string> Paths, bool Cut)? _files;
    public string? Text { get; private set; }
    public Func<LooseSource>? Loose { get; set; }
    public override LooseSource? GetLoose() => Loose?.Invoke();
    public override Task Put(IReadOnlyList<string> paths, bool cut)
    {
        (_files, Text) = ((paths, cut), null);
        return Task.CompletedTask;
    }

    public override (IReadOnlyList<string> Paths, bool Cut)? Get() => _files;
    public override void PutText(string text) => (_files, Text) = (null, text);
    public override void Moved() => _files = null;
}
