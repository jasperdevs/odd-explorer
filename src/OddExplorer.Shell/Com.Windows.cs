using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace OddExplorer.Shell;

/// <summary>
/// One COM object. The functions are called by their place in the interface instead of through .NET's wrappers: those are released
/// whenever the garbage collector likes, on another thread, and until then an extension keeps the file open.
/// </summary>
[SupportedOSPlatform("windows")]
internal unsafe struct Com(nint pointer) : IDisposable
{
    internal nint Pointer = pointer;
    internal readonly bool IsNull => Pointer == 0;
    internal readonly void* this[int slot] => (*(void***)Pointer)[slot];

    /// <summary>The same object seen as another interface, or nothing.</summary>
    internal readonly Com As(Guid interfaceId)
    {
        nint result = 0;
        if (Pointer != 0) _ = ((delegate* unmanaged<nint, Guid*, nint*, int>)this[0])(Pointer, &interfaceId, &result);
        return new Com(result);
    }

    public void Dispose()
    {
        nint pointer = Pointer;
        Pointer = 0;
        if (pointer != 0) _ = ((delegate* unmanaged<nint, uint>)(*(void***)pointer)[2])(pointer);
    }
}

[SupportedOSPlatform("windows")]
internal static unsafe class Win
{
    internal static readonly Guid
        ShellItem = new("43826d1e-e718-42ee-bc55-a1e261c37bfe"),
        ShellItemImageFactory = new("bcc18b79-ba16-442f-80c4-8a59c30c463b"),
        ShellFolder = new("000214e6-0000-0000-c000-000000000046"),
        ContextMenu = new("000214e4-0000-0000-c000-000000000046"),
        ContextMenu2 = new("000214f4-0000-0000-c000-000000000046"),
        ContextMenu3 = new("bcfce0a0-ec17-11d0-8d10-00a0c90f2719"),
        ShellExtInit = new("000214e8-0000-0000-c000-000000000046"),
        DataObject = new("0000010e-0000-0000-c000-000000000046"),
        PropertyStore = new("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99");

    [StructLayout(LayoutKind.Sequential)]
    internal struct Bitmap { public int Type, Width, Height, WidthBytes; public ushort Planes, BitsPixel; public nint Bits; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BitmapHeader { public int Size, Width, Height; public ushort Planes, BitCount; public int Compression, SizeImage, XPerMeter, YPerMeter, Used, Important; public fixed int Colors[3]; }

    [DllImport("gdi32", EntryPoint = "GetObjectW")] internal static extern int GetObject(nint handle, int size, void* result);
    [DllImport("gdi32")] internal static extern int GetDIBits(nint dc, nint bitmap, uint start, uint lines, void* bits, BitmapHeader* info, uint usage);
    [DllImport("gdi32")] internal static extern nint CreateDIBSection(nint dc, BitmapHeader* info, uint usage, void** bits, nint section, uint offset);
    [DllImport("gdi32")] internal static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32")] internal static extern nint SelectObject(nint dc, nint item);
    [DllImport("gdi32")] internal static extern bool DeleteDC(nint dc);
    [DllImport("gdi32")] internal static extern bool DeleteObject(nint item);
    [DllImport("gdi32")] internal static extern bool GdiFlush();

    [DllImport("shell32", CharSet = CharSet.Unicode)] internal static extern int SHCreateItemFromParsingName(string path, nint bindContext, Guid* id, nint* item);
    [DllImport("shell32", CharSet = CharSet.Unicode)] internal static extern int SHParseDisplayName(string path, nint bindContext, nint* idList, uint ask, uint* got);
    [DllImport("shell32")] internal static extern int SHBindToObject(nint folder, nint idList, nint bindContext, Guid* id, nint* result);
    [DllImport("shell32")] internal static extern int SHBindToParent(nint idList, Guid* id, nint* folder, nint* child);
    [DllImport("shell32")] internal static extern int SHGetDesktopFolder(nint* folder);
    [DllImport("shell32")] internal static extern int SHCreateDataObject(nint folder, uint count, nint* children, nint inner, Guid* id, nint* result);
    [DllImport("shell32")] internal static extern int SHGetKnownFolderPath(Guid* id, uint flags, nint token, nint* path);
    [DllImport("ole32")] internal static extern int CreateBindCtx(uint reserved, nint* context);
    [DllImport("ole32")] internal static extern int CoCreateInstance(Guid* classId, nint outer, uint where, Guid* id, nint* result);
    [DllImport("ole32")] internal static extern int OleInitialize(nint reserved);
    [DllImport("shlwapi", CharSet = CharSet.Unicode)] internal static extern int SHLoadIndirectString(string source, char* result, int length, nint reserved);

    internal static string Long(string path) =>
        path.Length >= 248 && !path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\" + path : path;

    /// <summary>A string the system allocated for us.</summary>
    internal static string? TakeString(nint text)
    {
        string? result = Marshal.PtrToStringUni(text);
        Marshal.FreeCoTaskMem(text);
        return result;
    }

    /// <summary>"@shell32.dll,-8506" and "@{package?ms-resource...}" are texts in another file.</summary>
    internal static string Resolve(string text)
    {
        if (!text.StartsWith('@')) return text;
        char* buffer = stackalloc char[1024];
        return SHLoadIndirectString(text, buffer, 1024, 0) >= 0 ? new string(buffer) : text;
    }

    /// <summary>The pixels of a bitmap of any kind. The bitmap stays.</summary>
    internal static Pixels? ReadBitmap(nint handle)
    {
        Bitmap bitmap;
        if (handle == 0 || GetObject(handle, sizeof(Bitmap), &bitmap) == 0 || bitmap.Width <= 0 || bitmap.Height == 0) return null;
        int width = bitmap.Width, height = Math.Abs(bitmap.Height);
        // A negative height asks for the top line first, however the bitmap is stored.
        var header = new BitmapHeader { Size = 40, Width = width, Height = -height, Planes = 1, BitCount = 32 };
        byte[] pixels = new byte[checked(width * height * 4)];
        nint dc = CreateCompatibleDC(0);
        try
        {
            fixed (byte* bits = pixels)
                if (GetDIBits(dc, handle, 0, (uint)height, bits, &header, 0) != height) return null;
        }
        finally { DeleteDC(dc); }
        FixAlpha(pixels, bitmap.BitsPixel == 32);
        return new Pixels(width, height, pixels);
    }

    /// <summary>What GDI draws, as a see-through picture. paint can be called twice.</summary>
    internal static Pixels? Draw(int width, int height, Action<nint> paint)
    {
        byte[]? onBlack = Paint(0);
        if (onBlack is null) return null;
        bool hasAlpha = false;
        for (int i = 3; i < onBlack.Length && !hasAlpha; i += 4) hasAlpha = onBlack[i] != 0;
        if (hasAlpha) FixAlpha(onBlack, true);
        else
        {
            // Most of GDI does not know alpha. What looks the same on black and on white was painted, the rest shows the ground.
            if (Paint(255) is not { } onWhite) return null;
            for (int i = 0; i < onBlack.Length; i += 4) onBlack[i + 3] = (byte)Math.Clamp(255 - onWhite[i + 1] + onBlack[i + 1], 0, 255);
        }
        return new Pixels(width, height, onBlack);

        byte[]? Paint(byte ground)
        {
            var header = new BitmapHeader { Size = 40, Width = width, Height = -height, Planes = 1, BitCount = 32 };
            void* bits;
            nint dc = CreateCompatibleDC(0), bitmap = CreateDIBSection(dc, &header, 0, &bits, 0, 0);
            try
            {
                if (bitmap == 0) return null;
                new Span<byte>(bits, width * height * 4).Fill(ground);
                nint before = SelectObject(dc, bitmap);
                paint(dc);
                GdiFlush();
                byte[] pixels = new Span<byte>(bits, width * height * 4).ToArray();
                SelectObject(dc, before);
                return pixels;
            }
            finally
            {
                if (bitmap != 0) DeleteObject(bitmap);
                DeleteDC(dc);
            }
        }
    }

    /// <summary>Old bitmaps have no alpha (all zero), and a few extensions forget to multiply the colors with it.</summary>
    internal static void FixAlpha(byte[] pixels, bool hasAlpha)
    {
        bool any = false, straight = false;
        for (int i = 0; hasAlpha && i < pixels.Length; i += 4)
        {
            byte alpha = pixels[i + 3];
            any |= alpha != 0;
            straight |= pixels[i] > alpha || pixels[i + 1] > alpha || pixels[i + 2] > alpha;
        }
        if (!any) for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        else if (straight)
            for (int i = 0; i < pixels.Length; i += 4)
                for (int c = 0; c < 3; c++) pixels[i + c] = (byte)(pixels[i + c] * pixels[i + 3] / 255);
    }
}
