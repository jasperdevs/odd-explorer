using System.Collections;
using OddExplorer.Shell;

namespace OddExplorer.Explorer;

/// <summary>
/// What is held over a window without being a file yet: a mail, an attachment, a picture of a web page, an address. It goes the
/// same way through the window as a list of files does, and is an empty one for whoever only wants files.
/// </summary>
internal sealed class Loose(Func<LooseSource?> open) : IReadOnlyList<string>
{
    private static WeakReference<object>? s_last;
    private static bool s_isLoose;

    /// <summary>Asked with each move of the mouse. Nothing is read from the other program for it.</summary>
    public static Loose? In(System.Windows.IDataObject data)
    {
        // Windows has the same object as long as something is held.
        if (s_last is null || !s_last.TryGetTarget(out var last) || last != data)
        {
            s_last = new(data);
            using var source = LooseData.Dragged(data);
            s_isLoose = source?.Kinds.Any(kind => kind != LooseKind.Text) == true;
        }

        return s_isLoose ? new Loose(() => LooseData.Dragged(data)) : null;
    }

    /// <summary>Once, when it was let go. Whoever opens it closes it.</summary>
    public LooseSource? Open() => open();

    public int Count => 0;
    public string this[int index] => throw new ArgumentOutOfRangeException(nameof(index));
    public IEnumerator<string> GetEnumerator() => Enumerable.Empty<string>().GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
