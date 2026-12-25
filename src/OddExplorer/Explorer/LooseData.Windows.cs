using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using OddExplorer.Services;
using OddExplorer.Shell;
using ComData = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace OddExplorer.Explorer;

internal static class LooseData
{
    public static LooseSource? Dragged(System.Windows.IDataObject data)
    {
        if (data is not ComData own)
            return null;
        // WPF passes on what it is asked for, but not that some programs can wait. The object behind it says that.
        nint pointer = Marshal.GetComInterfaceForObject<object, ComData>(Behind(own) ?? own);
        try
        {
            return WindowsLoose.From(pointer);
        }
        finally
        {
            Marshal.Release(pointer);
        }
    }

    public static LooseSource? Copied() => WindowsLoose.OnClipboard();

    /// <summary>WPF keeps it in a private field. When that has another place one day, only the waiting is lost.</summary>
    internal static object? Behind(object data)
    {
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        return Look(data, 0);

        object? Look(object item, int depth)
        {
            if (!seen.Add(item))
                return null;
            foreach (var field in item.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public))
            {
                if (field.FieldType.IsValueType || field.FieldType == typeof(string) || field.GetValue(item) is not { } value)
                    continue;
                if (Marshal.IsComObject(value))
                    return value is ComData ? value : null;
                if (depth < 2 && value.GetType().Assembly == typeof(System.Windows.DataObject).Assembly && Look(value, depth + 1) is { } found)
                    return found;
            }

            return null;
        }
    }

    /// <summary>Windows keeps pictures without packing them.</summary>
    public static (byte[] Data, string Extension) ToSave(byte[] data, string extension)
    {
        if (extension != ".bmp")
            return (data, extension);
        try
        {
            var frame = BitmapFrame.Create(new MemoryStream(data), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            // The fourth byte is mostly nothing there, and would make the whole picture see-through.
            var picture = new FormatConvertedBitmap(frame, System.Windows.Media.PixelFormats.Bgr24, null, 0);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(picture));
            using var file = new MemoryStream();
            png.Save(file);
            return (file.ToArray(), ".png");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new IOException(Words.T("The picture could not be read."), ex);
        }
    }
}
