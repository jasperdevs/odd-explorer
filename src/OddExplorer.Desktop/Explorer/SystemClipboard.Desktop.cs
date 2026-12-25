using Avalonia.Input;
using Avalonia.Input.Platform;
using OddExplorer.Services;
using OddExplorer.Shell;
using OddSnap.Toolkit;

namespace OddExplorer.Explorer;

/// <summary>With the same names for copied and cut files that the explorers of Linux and the Finder use.</summary>
internal sealed class SystemClipboard : FileClipboard
{
    private static Avalonia.Controls.Window? s_window;
    private static IClipboard Board => (s_window ??= new Avalonia.Controls.Window()).Clipboard ?? throw new IOException(Words.T("The clipboard is busy. Try again in a moment."));

    // The Finder does not say that files were cut. What was cut here is remembered here.
    private static string[] s_cut = [];

    public override Task Put(IReadOnlyList<string> paths, bool cut) => Task.FromResult(Try(async () =>
    {
        s_cut = cut ? [.. paths] : [];
        if (OperatingSystem.IsMacOS())
        {
            await Clipboards.Set(null, null, [.. paths]);
            return true;
        }

        var item = new DataTransferItem();
        foreach (var (format, bytes) in FileClipboardFormats.Make(paths, cut))
            item.Set(DataFormat.CreateBytesPlatformFormat(format), bytes);
        item.SetText(string.Join('\n', paths));
        var data = new DataTransfer();
        data.Add(item);
        await Board.SetDataAsync(data);
        return true;
    }));

    public override (IReadOnlyList<string> Paths, bool Cut)? Get()
    {
        try
        {
            return Try<(IReadOnlyList<string>, bool)?>(async () =>
            {
                if (!OperatingSystem.IsMacOS() && await Board.TryGetDataAsync() is { } data)
                {
                    var found = new Dictionary<string, byte[]?>();
                    foreach (string format in FileClipboardFormats.Formats)
                        found[format] = await data.TryGetValueAsync(DataFormat.CreateBytesPlatformFormat(format));
                    if (FileClipboardFormats.Read(found.GetValueOrDefault) is { } files)
                        return files;
                }

                string[] all = await Clipboards.GetFiles();
                return all.Length == 0 ? null : (all, all.Order().SequenceEqual(s_cut.Order()));
            });
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>For what is no file: see LooseData. null when another program has it open.</summary>
    internal static T? Read<T>(Func<IClipboard, Task<T?>> what) where T : class
    {
        try { return Try(() => what(Board)); } catch (IOException) { return null; }
    }

    public override void PutText(string text) => FileActions.CopyText(text);

    public override void Moved()
    {
        s_cut = [];
        try { Try(async () => { await Board.ClearAsync(); return true; }); } catch (IOException) { }
    }

    private static T Try<T>(Func<Task<T>> what)
    {
        try
        {
            return Clipboards.Wait(what);
        }
        catch (Exception ex) when (ex is not IOException)
        {
            throw new IOException(Words.T("The clipboard is busy. Try again in a moment."), ex);
        }
    }
}
