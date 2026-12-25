using System.IO;
using System.Runtime.InteropServices;
using OddExplorer.Services;
using OddExplorer.Shell;

namespace OddExplorer.Explorer;

/// <remarks>
/// Whoever has the clipboard open, or gave what is on it, keeps everybody waiting who asks. So a thread of its own asks. It has a
/// message loop, because Windows talks to the thread that put something there.
/// </remarks>
internal sealed class SystemClipboard : FileClipboard
{
    private static readonly Lazy<System.Windows.Threading.Dispatcher> Asker = new(() =>
    {
        var ready = new TaskCompletionSource<System.Windows.Threading.Dispatcher>();
        var thread = new Thread(() =>
        {
            ready.SetResult(System.Windows.Threading.Dispatcher.CurrentDispatcher);
            System.Windows.Threading.Dispatcher.Run();
        }) { IsBackground = true, Name = "Clipboard" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task.Result;
    });

    [DllImport("user32")] private static extern bool IsClipboardFormatAvailable(uint format);

    public override Task Put(IReadOnlyList<string> paths, bool cut) => Ask(() =>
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

    /// <summary>Windows knows that without asking anybody.</summary>
    public override bool HasFiles => IsClipboardFormatAvailable(15);

    public override (IReadOnlyList<string> Paths, bool Cut)? Get()
    {
        IsBusy = false;
        try
        {
            var asked = Ask<(IReadOnlyList<string>, bool)?>(() =>
            {
                if (!System.Windows.Clipboard.ContainsFileDropList())
                    return null;
                var data = System.Windows.Clipboard.GetDataObject();
                var files = data?.GetData(System.Windows.DataFormats.FileDrop) as string[];
                bool cut = data?.GetData(FileClipboardFormats.WindowsEffect) is MemoryStream effect && effect.ReadByte() is var wish && (wish & 3) == 2;
                return files is { Length: > 0 } ? (files, cut) : null;
            });
            if (asked.Wait(1500))
                return asked.Result;
        }
        catch (AggregateException ex) when (ex.InnerException is IOException)
        {
        }

        IsBusy = true;
        return null;
    }

    public override void PutText(string text) => FileActions.CopyText(text);

    public override void Moved()
    {
        Asker.Value.BeginInvoke(() =>
        {
            FileClipboardFormats.TellSourceItWasMoved();
            try { System.Windows.Clipboard.Clear(); } catch (COMException) { }
        });
    }

    private static Task<T> Ask<T>(Func<T> what) => Asker.Value.InvokeAsync(() => Try(what)).Task;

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
