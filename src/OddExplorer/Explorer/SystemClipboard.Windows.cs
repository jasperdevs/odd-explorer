using System.IO;
using System.Runtime.InteropServices;
using OddExplorer.Services;
using OddExplorer.Shell;

namespace OddExplorer.Explorer;

internal sealed class SystemClipboard : FileClipboard
{
    public override void Put(IReadOnlyList<string> paths, bool cut) => Try(() =>
    {
        var data = new System.Windows.DataObject();
        foreach (var (format, bytes) in FileClipboardFormats.Make(paths, cut))
            if (format != FileClipboardFormats.WindowsFiles)
                data.SetData(format, new MemoryStream(bytes));
        var list = new System.Collections.Specialized.StringCollection();
        list.AddRange([.. paths]);
        data.SetFileDropList(list);
        System.Windows.Clipboard.SetDataObject(data, copy: true); // it is still there after OddExplorer is closed
        return true;
    });

    public override (IReadOnlyList<string> Paths, bool Cut)? Get()
    {
        try
        {
            return Try<(IReadOnlyList<string>, bool)?>(() =>
            {
                if (!System.Windows.Clipboard.ContainsFileDropList())
                    return null;
                var data = System.Windows.Clipboard.GetDataObject();
                var files = data?.GetData(System.Windows.DataFormats.FileDrop) as string[];
                bool cut = data?.GetData(FileClipboardFormats.WindowsEffect) is MemoryStream effect && effect.ReadByte() is var wish && (wish & 3) == 2;
                return files is { Length: > 0 } ? (files, cut) : null;
            });
        }
        catch (IOException)
        {
            return null;
        }
    }

    public override void PutText(string text) => FileActions.CopyText(text);

    public override void Moved()
    {
        FileClipboardFormats.TellSourceItWasMoved();
        try { System.Windows.Clipboard.Clear(); } catch (COMException) { }
    }

    /// <summary>Another program can hold it for a moment.</summary>
    private static T Try<T>(Func<T> what)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return what();
            }
            catch (COMException ex)
            {
                if (attempt == 8)
                    throw new IOException(Words.T("The clipboard is busy. Try again in a moment."), ex);
                Thread.Sleep(30);
            }
        }
    }
}
