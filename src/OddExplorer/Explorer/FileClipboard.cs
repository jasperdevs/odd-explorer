using OddExplorer.Shell;

namespace OddExplorer.Explorer;

/// <summary>Files that were copied or cut, here or in another program. Tests put a list of their own in its place.</summary>
internal abstract class FileClipboard
{
    public static FileClipboard Current { get; set; } = new SystemClipboard();

    public abstract void Put(IReadOnlyList<string> paths, bool cut);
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
    public override void Put(IReadOnlyList<string> paths, bool cut) => (_files, Text) = ((paths, cut), null);
    public override (IReadOnlyList<string> Paths, bool Cut)? Get() => _files;
    public override void PutText(string text) => (_files, Text) = (null, text);
    public override void Moved() => _files = null;
}
