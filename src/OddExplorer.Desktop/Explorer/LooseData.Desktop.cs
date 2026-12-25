using System.Text;
using System.Windows;
using Avalonia.Input;
using Avalonia.Input.Platform;
using OddExplorer.Shell;
using OddSnap.Toolkit;

namespace OddExplorer.Explorer;

internal static class LooseData
{
    public static LooseSource? Dragged(System.Windows.IDataObject data)
    {
        if (OperatingSystem.IsMacOS())
            return MacLoose.Dragged();
        return OperatingSystem.IsLinux() ? new LinuxLoose(format => data.GetDataPresent(Named(format)), format => data.GetData(Named(format)) switch
        {
            byte[] bytes => bytes,
            string text => Encoding.UTF8.GetBytes(text),
            _ => null
        }) : null;
    }

    private static string Named(string format) => format == "text/plain" ? System.Windows.DataFormats.UnicodeText : format;

    public static LooseSource? Copied()
    {
        if (OperatingSystem.IsMacOS())
            return MacLoose.OnClipboard();
        if (!OperatingSystem.IsLinux() || SystemClipboard.Read(board => board.TryGetDataAsync()) is not { } data)
            return null;
        return new LinuxLoose(format => format == "text/plain" ? data.Formats.Contains(DataFormat.Text) : data.Formats.Any(one => one.Identifier == format),
            format => format == "text/plain" ? SystemClipboard.Read(_ => data.TryGetTextAsync()) is { } text ? Encoding.UTF8.GetBytes(text) : null
                : SystemClipboard.Read(_ => data.TryGetValueAsync(DataFormat.CreateBytesPlatformFormat(format))));
    }

    public static (byte[] Data, string Extension) ToSave(byte[] data, string extension) => (data, extension);
}
