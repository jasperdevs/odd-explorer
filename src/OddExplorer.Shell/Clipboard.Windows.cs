using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace OddExplorer.Shell;

[SupportedOSPlatform("windows")]
internal static unsafe class WindowsClipboard
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Format { public ushort Id; public nint Device; public uint Aspect; public int Index; public uint Medium; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Medium { public uint Kind; public nint Global, Owner; }

    [DllImport("ole32")] private static extern int OleGetClipboard(nint* data);
    [DllImport("ole32")] internal static extern void ReleaseStgMedium(Medium* medium);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormatW(string name);
    [DllImport("kernel32")] private static extern nint GlobalAlloc(uint flags, nuint size);
    [DllImport("kernel32")] private static extern nint GlobalFree(nint memory);
    [DllImport("kernel32")] internal static extern void* GlobalLock(nint memory);
    [DllImport("kernel32")] internal static extern bool GlobalUnlock(nint memory);
    [DllImport("kernel32")] internal static extern nuint GlobalSize(nint memory);

    internal static void TellSourceItWasMoved()
    {
        using var data = Current();
        if (!data.IsNull) TellSourceItWasMoved(data);
    }

    internal static Com Current()
    {
        nint pointer = 0;
        return OleGetClipboard(&pointer) >= 0 ? new Com(pointer) : default;
    }

    /// <summary>
    /// "Paste Succeeded" alone means: moved, and the files are gone from the old place already. Never "Performed DropEffect" = move
    /// as well: together they ask the source to delete its files.
    /// </summary>
    internal static bool TellSourceItWasMoved(Com data) => Set(data, "Paste Succeeded", [2, 0, 0, 0]);

    /// <summary>These two have a number of their own, like the files, and no name.</summary>
    internal const string Bitmap = "DeviceIndependentBitmap", Unicode = "UnicodeText";

    internal static Format FormatOf(string name) => new()
    {
        Id = name switch { FileClipboardFormats.WindowsFiles => 15, Bitmap => 8, Unicode => 13, _ => (ushort)RegisterClipboardFormatW(name) },
        Aspect = 1, Index = -1, Medium = 1
    };

    internal static bool Set(Com data, string name, byte[] bytes)
    {
        nint memory = GlobalAlloc(2, (nuint)bytes.Length);
        if (memory == 0) return false;
        bytes.CopyTo(new Span<byte>(GlobalLock(memory), bytes.Length));
        GlobalUnlock(memory);
        var format = FormatOf(name);
        var medium = new Medium { Kind = 1, Global = memory };
        // 1: the data object frees the memory. It does so only when it took it.
        if (((delegate* unmanaged<nint, Format*, Medium*, int, int>)data[7])(data.Pointer, &format, &medium, 1) >= 0) return true;
        GlobalFree(memory);
        return false;
    }

    internal static byte[]? Get(Com data, string name)
    {
        if (data.IsNull) return null; // another program has it open right now
        var format = FormatOf(name);
        Medium medium = default;
        if (((delegate* unmanaged<nint, Format*, Medium*, int>)data[3])(data.Pointer, &format, &medium) < 0) return null;
        byte[]? bytes = null;
        // Programs answer with other things than they were asked for.
        void* start = medium.Kind == 1 && medium.Global != 0 && GlobalSize(medium.Global) < int.MaxValue ? GlobalLock(medium.Global) : null;
        if (start != null)
        {
            bytes = new Span<byte>(start, (int)GlobalSize(medium.Global)).ToArray();
            GlobalUnlock(medium.Global);
        }
        ReleaseStgMedium(&medium);
        return bytes;
    }
}
