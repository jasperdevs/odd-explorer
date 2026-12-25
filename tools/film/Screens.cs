using System.Runtime.InteropServices;

namespace Film;

/// <summary>Copies what is on the screen, as BGRA rows from top to bottom.</summary>
internal unsafe interface IScreen
{
    int Width { get; }
    int Height { get; }

    /// <summary>The picture that was just taken. It stays valid until the next one.</summary>
    byte* Take();
}

/// <summary>BitBlt from the screen, without the taskbar: its clock is not what is looked at.</summary>
internal sealed unsafe class WindowsScreen : IScreen
{
    private readonly nint _screen, _memory;
    private readonly byte* _bits;

    public WindowsScreen()
    {
        int* area = stackalloc int[4];
        SystemParametersInfoW(0x0030, 0, area, 0); // SPI_GETWORKAREA
        (Width, Height) = (area[2], area[3]);
        _screen = GetDC(0);
        _memory = CreateCompatibleDC(_screen);
        int* header = stackalloc int[11];
        new Span<int>(header, 11).Clear();
        (header[0], header[1], header[2], header[3]) = (40, Width, -Height, 1 | 32 << 16);
        void* bits;
        nint bitmap = CreateDIBSection(_screen, header, 0, &bits, 0, 0);
        _bits = (byte*)bits;
        SelectObject(_memory, bitmap);
    }

    public int Width { get; }
    public int Height { get; }

    public byte* Take()
    {
        BitBlt(_memory, 0, 0, Width, Height, _screen, 0, 0, 0x40CC0020); // SRCCOPY | CAPTUREBLT
        GdiFlush();
        return _bits;
    }

    [DllImport("user32")] private static extern int SystemParametersInfoW(uint what, uint number, void* value, uint how);
    [DllImport("user32")] private static extern nint GetDC(nint window);
    [DllImport("gdi32")] private static extern nint CreateCompatibleDC(nint like);
    [DllImport("gdi32")] private static extern nint CreateDIBSection(nint dc, void* header, uint usage, void** bits, nint section, uint offset);
    [DllImport("gdi32")] private static extern nint SelectObject(nint dc, nint thing);
    [DllImport("gdi32")] private static extern int BitBlt(nint to, int x, int y, int width, int height, nint from, int fromX, int fromY, uint how);
    [DllImport("gdi32")] private static extern int GdiFlush();
}

/// <summary>The X screen through shared memory, the way ffmpeg's x11grab reads it, but with the time of each picture known.</summary>
internal sealed unsafe class XScreen : IScreen
{
    private readonly nint _display, _root;
    private readonly byte* _image;

    public XScreen()
    {
        _display = XOpenDisplay(null);
        if (_display == 0)
            throw new InvalidOperationException("There is no X display.");
        int screen = XDefaultScreen(_display);
        _root = XRootWindow(_display, screen);
        (Width, Height) = (XDisplayWidth(_display, screen), XDisplayHeight(_display, screen));
        var segment = (byte*)NativeMemory.AllocZeroed(32);
        _image = XShmCreateImage(_display, XDefaultVisual(_display, screen), (uint)XDefaultDepth(_display, screen), 2, null, segment, (uint)Width, (uint)Height);
        int bytesPerLine = *(int*)(_image + 44);
        if (bytesPerLine != Width * 4)
            throw new InvalidOperationException("The X screen has to have 24 bits of color.");
        int id = shmget(0, (nuint)(bytesPerLine * Height), 0x3FF);
        *(int*)(segment + 8) = id;
        *(void**)(segment + 16) = *(void**)(_image + 16) = shmat(id, null, 0);
        XShmAttach(_display, segment);
        XSync(_display, 0);
        shmctl(id, 0, null); // goes when nobody uses it any more
    }

    public int Width { get; }
    public int Height { get; }

    public byte* Take()
    {
        XShmGetImage(_display, _root, _image, 0, 0, ulong.MaxValue);
        return *(byte**)(_image + 16);
    }

    [DllImport("libX11.so.6")] private static extern nint XOpenDisplay(byte* name);
    [DllImport("libX11.so.6")] private static extern int XDefaultScreen(nint display);
    [DllImport("libX11.so.6")] private static extern nint XRootWindow(nint display, int screen);
    [DllImport("libX11.so.6")] private static extern int XDisplayWidth(nint display, int screen);
    [DllImport("libX11.so.6")] private static extern int XDisplayHeight(nint display, int screen);
    [DllImport("libX11.so.6")] private static extern nint XDefaultVisual(nint display, int screen);
    [DllImport("libX11.so.6")] private static extern int XDefaultDepth(nint display, int screen);
    [DllImport("libX11.so.6")] private static extern int XSync(nint display, int discard);
    [DllImport("libXext.so.6")] private static extern byte* XShmCreateImage(nint display, nint visual, uint depth, int format, void* data, void* segment, uint width, uint height);
    [DllImport("libXext.so.6")] private static extern int XShmAttach(nint display, void* segment);
    [DllImport("libXext.so.6")] private static extern int XShmGetImage(nint display, nint drawable, void* image, int x, int y, ulong planes);
    [DllImport("libc")] private static extern int shmget(int key, nuint size, int how);
    [DllImport("libc")] private static extern void* shmat(int id, void* at, int how);
    [DllImport("libc")] private static extern int shmctl(int id, int what, void* buffer);
}
