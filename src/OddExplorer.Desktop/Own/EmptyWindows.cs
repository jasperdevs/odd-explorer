using System.Runtime.InteropServices;
using static OddSnap.Platform.Linux.X11;

namespace OddSnap.Platform.Linux;

/// <summary>
/// The color that the server of X gives to those parts of a window that nothing was drawn in yet. Avalonia leaves it at
/// nothing, which is black where no compositor puts the windows together: menus open as a black box, and a window that gets
/// larger has black stripes. With a compositor nothing is what it should be, because the shadow around a window is see-through.
/// </summary>
internal sealed class EmptyWindows
{
    private readonly X11 _x;

    private EmptyWindows(X11 x) => _x = x;

    public static void Start()
    {
        if (OddSnap.Toolkit.Desktop.Current.BlendsWindows || X11.Open() is not { } x)
            return;
        var windows = new EmptyWindows(x);
        System.Windows.HostApp.FillEmpty = windows.Fill;
    }

    private void Fill(nint window, System.Windows.Media.Color color) => _x.Use(() =>
    {
        nuint pixel = 0xFF000000u | (uint)(color.R << 16 | color.G << 8 | color.B);
        XSetWindowBackground(_x.Display, window, pixel);
        // With OpenGL the picture is in a window of its own inside.
        if (XQueryTree(_x.Display, window, out _, out _, out var inside, out uint count) == 0 || inside == 0)
            return;
        for (int i = 0; i < count; i++)
            XSetWindowBackground(_x.Display, Marshal.ReadIntPtr(inside, i * nint.Size), pixel);
        XFree(inside);
    });

    [DllImport("libX11.so.6")] private static extern int XSetWindowBackground(nint display, nint window, nuint pixel);
}
