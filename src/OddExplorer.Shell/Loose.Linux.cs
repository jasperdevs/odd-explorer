using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace OddExplorer.Shell;

/// <summary>
/// The data of X11 is asked for by name. A program that has no file yet but would write one offers XdndDirectSave0: it is told
/// the place, and says when it is done. https://www.freedesktop.org/wiki/Specifications/direct-save/
/// </summary>
public sealed class LinuxLoose : LooseSource
{
    private const string DirectSave = "XdndDirectSave0", Bytes = "application/octet-stream", MozUrl = "text/x-moz-url", Netscape = "_NETSCAPE_URL", Plain = "text/plain";

    private readonly Func<string, byte[]?> _get;
    private readonly Func<string?> _nameOf;
    private readonly Func<string, bool> _tellPlace;

    /// <param name="has">Whether a format is offered. Asked often.</param>
    /// <param name="get">The bytes of a format, or null. "text/plain" in UTF-8.</param>
    [SupportedOSPlatform("linux")]
    public LinuxLoose(Func<string, bool> has, Func<string, byte[]?> get) : this(has, get, X.NameOf, X.TellPlace) { }

    internal LinuxLoose(Func<string, bool> has, Func<string, byte[]?> get, Func<string?> nameOf, Func<string, bool> tellPlace)
    {
        (_get, _nameOf, _tellPlace) = (get, nameOf, tellPlace);
        var kinds = new List<LooseKind>();
        if (has(DirectSave))
            kinds.Add(LooseKind.Files);
        if (has("image/png") || has("image/jpeg"))
            kinds.Add(LooseKind.Picture);
        if (has(MozUrl) || has(Netscape) || has(FileClipboardFormats.UriList))
            kinds.Add(LooseKind.Address);
        if (has(Plain))
            kinds.Add(LooseKind.Text);
        Kinds = kinds;
    }

    public override IReadOnlyList<LooseKind> Kinds { get; }

    private protected override void Read(LooseFolder folder)
    {
        if (_nameOf() is not { Length: > 0 } name)
        {
            WriteLink(Address(), folder);
            return;
        }

        folder.Expect(1, -1);
        folder.FileAt(name, -1, null, null, path =>
        {
            byte[]? answer = _tellPlace(FileClipboardFormats.ToUri(path)) ? _get(DirectSave) : null;
            switch (answer is { Length: > 0 } ? (char)answer[0] : 'E')
            {
                case 'S': break; // it has written the file, and whether that is there is looked at next
                case 'F' when _get(Bytes) is { Length: > 0 } bytes: // it can't write there, but gives the content
                    using (var output = folder.Create(path))
                        output.Write(bytes);
                    break;
                default: throw new LooseException(LooseTrouble.BrokeOff);
            }
        });
    }

    public override (byte[] Data, string Extension)? Picture() =>
        _get("image/png") is { } png && WebLinks.IsPng(png) ? (png, ".png") : _get("image/jpeg") is [0xFF, 0xD8, ..] and var jpeg ? (jpeg!, ".jpg") : null;

    public override (string Address, string? Title)? Address() => WebLinks.ReadPair(_get(MozUrl)) ?? WebLinks.ReadPair(_get(Netscape)) ?? WebLinks.ReadList(_get(FileClipboardFormats.UriList))
        ?? (Text() is { } text && WebLinks.IsAddress(text) ? (text.Trim(), null) : null);

    public override string? Text() => _get(Plain) is { } text ? Encoding.UTF8.GetString(text) : null;

    /// <summary>
    /// The two steps of direct save that are not asking for data: they read and write a property of the window that is dragged from.
    /// The toolkit keeps that window to itself, so it is found as the owner of the drag, over a connection of our own.
    /// </summary>
    [SupportedOSPlatform("linux")]
    private static class X
    {
        private const string Library = "libX11.so.6";
        [DllImport(Library)] private static extern nint XOpenDisplay(string? name);
        [DllImport(Library)] private static extern int XCloseDisplay(nint display);
        [DllImport(Library)] private static extern nint XInternAtom(nint display, string name, int onlyIfExists);
        [DllImport(Library)] private static extern nint XGetSelectionOwner(nint display, nint selection);
        [DllImport(Library)] private static extern int XGetWindowProperty(nint display, nint window, nint property, nint offset, nint length, int delete, nint wanted, out nint type, out int format, out nint count, out nint left, out nint data);
        [DllImport(Library)] private static extern int XChangeProperty(nint display, nint window, nint property, nint type, int format, int mode, byte[] data, int count);
        [DllImport(Library)] private static extern int XSync(nint display, int discard);
        [DllImport(Library)] private static extern int XFree(nint data);

        private static T With<T>(Func<nint, nint, nint, T> work, T otherwise) => Quiet.Try(() =>
        {
            nint display = XOpenDisplay(null);
            if (display == 0)
                return otherwise;
            try
            {
                nint window = XGetSelectionOwner(display, XInternAtom(display, "XdndSelection", 0));
                return window == 0 ? otherwise : work(display, window, XInternAtom(display, DirectSave, 0));
            }
            finally { _ = XCloseDisplay(display); }
        }, otherwise);

        internal static string? NameOf() => With((display, window, property) =>
        {
            if (XGetWindowProperty(display, window, property, 0, 1024, 0, 0, out _, out int format, out nint count, out _, out nint data) != 0 || data == 0)
                return null;
            byte[] name = new byte[format == 8 ? (int)count : 0];
            Marshal.Copy(data, name, 0, name.Length);
            _ = XFree(data);
            return Encoding.UTF8.GetString(name).TrimEnd('\0');
        }, null);

        internal static bool TellPlace(string uri) => With((display, window, property) =>
        {
            byte[] bytes = Encoding.UTF8.GetBytes(uri);
            _ = XChangeProperty(display, window, property, XInternAtom(display, Plain, 0), 8, 0, bytes, bytes.Length);
            _ = XSync(display, 0); // it has to be there before the program is asked to save
            return true;
        }, false);
    }
}
