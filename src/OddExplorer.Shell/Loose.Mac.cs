using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace OddExplorer.Shell;

/// <summary>
/// Mail, Photos and Safari promise files: they write them only when they are told where to.
/// https://developer.apple.com/documentation/appkit/nsfilepromisereceiver
/// The toolkit does not know promises, so the pasteboard of the drag is asked directly. It is the same one, and there until the drop has its answer.
/// </summary>
[SupportedOSPlatform("macos")]
public sealed class MacLoose : LooseSource
{
    private const string Address_ = "public.url", Title = "public.url-name", Png = "public.png", Tiff = "public.tiff", Plain = "public.utf8-plain-text";

    private readonly nint _board;
    private nint _receivers;
    private int _expected, _came;

    private MacLoose(nint board)
    {
        _board = Apple.Send(board, "retain");
        Kinds = Apple.Pool(Look);
    }

    /// <summary>What is held over a window, or was let go on it just now.</summary>
    public static MacLoose? Dragged() => Quiet.Try(() => Apple.Pool(() => new MacLoose(Apple.Send(Apple.Class("NSPasteboard", "AppKit"), "pasteboardWithName:", Apple.Text("Apple CFPasteboard drag")))), null);
    public static MacLoose? OnClipboard() => Quiet.Try(() => Apple.Pool(() => new MacLoose(Apple.Send(Apple.Class("NSPasteboard", "AppKit"), "generalPasteboard"))), null);

    private static nint Receiver => Apple.Class("NSFilePromiseReceiver", "AppKit");

    /// <summary>
    /// The toolkit takes only what macOS counts as "data", and a promise is none: without this a window is never told of it.
    /// window: an NSWindow.
    /// </summary>
    public static void AcceptPromises(nint window) => Quiet.Try(() => Apple.Pool(() =>
    {
        var promises = Apple.Items(Apple.Send(Receiver, "readableDraggedTypes")).ToList();
        Accept(Apple.Send(window, "contentView"));
        return true;

        void Accept(nint view)
        {
            if (view == 0)
                return;
            var known = Apple.Items(Apple.Send(view, "registeredDraggedTypes")).ToList();
            if (known.Count > 0)
                Apple.Send(view, "registerForDraggedTypes:", Apple.List([.. known, .. promises, Apple.Text(Address_)]));
            foreach (nint inner in Apple.Items(Apple.Send(view, "subviews")).ToList())
                Accept(inner);
        }
    }));

    public override IReadOnlyList<LooseKind> Kinds { get; }

    private List<LooseKind> Look()
    {
        var kinds = new List<LooseKind>();
        if (Has([.. Apple.Items(Apple.Send(Receiver, "readableDraggedTypes"))]))
            kinds.Add(LooseKind.Files);
        if (Has([Apple.Text(Png), Apple.Text(Tiff)]))
            kinds.Add(LooseKind.Picture);
        if (Has([Apple.Text(Address_)]))
            kinds.Add(LooseKind.Address);
        if (Has([Apple.Text(Plain)]))
            kinds.Add(LooseKind.Text);
        return kinds;
    }

    private bool Has(IReadOnlyList<nint> types) => types.Count > 0 && Apple.Send(_board, "availableTypeFromArray:", Apple.List(types)) != 0;

    /// <summary>The programs have to be told where during the drop. They write whenever they like, on a queue of the system.</summary>
    public override bool Begin(LooseFolder folder) => Quiet.Try(() => Apple.Pool(() =>
    {
        folder.Make();
        nint queue = Apple.Send(Apple.Send(Apple.Class("NSOperationQueue", "Foundation"), "alloc"), "init");
        _receivers = Apple.Send(Apple.Send(_board, "readObjectsForClasses:options:", Apple.List([Receiver]), 0), "retain");
        var all = Apple.Items(_receivers).ToList();
        // One type for each file: a receiver can stand for many of them, when the program is an old one.
        _expected = all.Sum(one => Math.Max(1, (int)Apple.Send(Apple.Send(one, "fileTypes"), "count")));
        folder.Expect(_expected, -1);
        nint reader = Apple.KeptBlock((file, error) =>
        {
            if (error == 0 && Apple.Text(Apple.Send(file, "path")) is { } path)
                folder.Found(path);
            else
                folder.Add(new(Apple.Text(Apple.Send(file, "lastPathComponent")) ?? "", LooseTrouble.BrokeOff));
            Interlocked.Increment(ref _came);
        });
        foreach (nint one in all)
            Apple.Send(one, "receivePromisedFilesAtDestination:options:operationQueue:reader:", Apple.Url(folder.Path), Apple.Map(), queue, reader);
        return _expected > 0;
    }), false);

    private protected override void Read(LooseFolder folder)
    {
        // Photos may have to load them from iCloud first, so there is no end to the waiting but Cancel.
        while (Volatile.Read(ref _came) < _expected)
        {
            folder.Cancel.ThrowIfCancellationRequested();
            Thread.Sleep(50);
        }

        if (_expected == 0)
            Apple.Pool(() => { WriteLink(Address(), folder); return true; });
        Apple.Send(_receivers, "release");
        _receivers = 0;
    }

    public override (byte[] Data, string Extension)? Picture() => Quiet.Try(() => Apple.Pool<(byte[], string)?>(() =>
    {
        if (Data(Apple.Send(_board, "dataForType:", Apple.Text(Png))) is { } png)
            return (png, ".png");
        // What macOS itself keeps is a TIFF. 4 is PNG.
        nint tiff = Apple.Send(_board, "dataForType:", Apple.Text(Tiff));
        nint picture = tiff == 0 ? 0 : Apple.Send(Apple.Class("NSBitmapImageRep", "AppKit"), "imageRepWithData:", tiff);
        return picture != 0 && Data(Apple.Send(picture, "representationUsingType:properties:", 4, Apple.Map())) is { } made ? (made, ".png") : null;
    }), null);

    private static byte[]? Data(nint data)
    {
        int length = data == 0 ? 0 : (int)Apple.Send(data, "length");
        if (length == 0)
            return null;
        byte[] bytes = new byte[length];
        Marshal.Copy(Apple.Send(data, "bytes"), bytes, 0, length);
        return bytes;
    }

    private string? String(string type) => Apple.Text(Apple.Send(_board, "stringForType:", Apple.Text(type)));

    public override (string Address, string? Title)? Address() => Quiet.Try(() => Apple.Pool<(string, string?)?>(() => String(Address_) is { } address && WebLinks.IsPage(address) ? (address, String(Title)) : null), null);
    public override string? Text() => Quiet.Try(() => Apple.Pool(() => String(Plain)), null);

    public override void Dispose()
    {
        Apple.Send(_board, "release");
        base.Dispose();
    }
}
