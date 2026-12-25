using OddSnap.Toolkit;
using Desktop = OddSnap.Toolkit.Desktop;

namespace OddExplorer.Services;

internal static partial class FileActions
{
    private static void Reveal(string path) => Desktop.Current.ShowInFolder(path);
    private static void Discard(string path) => Desktop.Current.MoveToTrash(path);

    public static void CopyText(string text) => Set(() => Clipboards.SetText(text));
    public static void CopyFiles(IEnumerable<string> paths) => Set(() => Clipboards.Set(null, null, [.. paths]));

    private static void Set(Func<Task> copy)
    {
        try
        {
            Clipboards.Wait(async () =>
            {
                await copy();
                return true;
            });
        }
        catch (Exception ex)
        {
            throw new IOException(Words.T("The clipboard is busy. Try again in a moment."), ex);
        }
    }
}
