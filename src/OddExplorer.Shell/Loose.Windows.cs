using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace OddExplorer.Shell;

/// <summary>
/// A data object of Windows with files that are only a list of names (FileGroupDescriptor) and a content for each number
/// (FileContents): Outlook, browsers, zip files and phones in Explorer.
/// https://learn.microsoft.com/windows/win32/shell/clipboard
/// </summary>
[SupportedOSPlatform("windows")]
public sealed unsafe class WindowsLoose : LooseSource
{
    private const string Names = "FileGroupDescriptorW", NamesAnsi = "FileGroupDescriptor", Contents = "FileContents";
    private const uint Memory = 1, OnDisk = 2, AsStream = 4, AsStorage = 8;
    private const int Rejected = unchecked((int)0x80010001), Later = unchecked((int)0x8001010A), Abort = unchecked((int)0x80004004);
    private static readonly Guid AsyncCapability = new("3D8B0590-F691-11d2-8EA9-006097DF5BD4");

    [DllImport("ole32")] private static extern int CoMarshalInterThreadInterfaceInStream(Guid* id, nint item, nint* stream);
    [DllImport("ole32")] private static extern int CoUnmarshalInterface(nint stream, Guid* id, nint* item);
    [DllImport("ole32")] private static extern int CoReleaseMarshalData(nint stream);
    [DllImport("ole32", CharSet = CharSet.Unicode)] private static extern int StgCreateDocfile(string path, uint mode, uint reserved, nint* storage);
    [DllImport("user32")] private static extern uint GetClipboardSequenceNumber();

    private Com _data;       // of the window's thread
    private nint _forLater;  // the way for another thread to the same object
    private readonly bool _isClipboard;
    private readonly uint _turn;

    private WindowsLoose(Com data, bool isClipboard)
    {
        (_data, _isClipboard) = (data, isClipboard);
        if (isClipboard)
            _turn = GetClipboardSequenceNumber();
        Kinds = Look();
    }

    /// <param name="data">An IDataObject. It stays with its owner.</param>
    public static WindowsLoose? From(nint data)
    {
        var mine = new Com(data).As(Win.DataObject);
        return mine.IsNull ? null : new WindowsLoose(mine, false);
    }

    public static WindowsLoose? OnClipboard()
    {
        var data = WindowsClipboard.Current();
        return data.IsNull ? null : new WindowsLoose(data, true);
    }

    public override IReadOnlyList<LooseKind> Kinds { get; }

    private List<LooseKind> Look()
    {
        var kinds = new List<LooseKind>();
        // FileDrop counts too: a browser has a file of its own there, but gives it only after it was let go.
        if (Has(_data, Names) || Has(_data, NamesAnsi) || Has(_data, FileClipboardFormats.WindowsFiles))
            kinds.Add(LooseKind.Files);
        if (Has(_data, "PNG") || Has(_data, "image/png") || Has(_data, WindowsClipboard.Bitmap))
            kinds.Add(LooseKind.Picture);
        if (Has(_data, "UniformResourceLocatorW") || Has(_data, "UniformResourceLocator") || Has(_data, "text/x-moz-url") || Has(_data, FileClipboardFormats.UriList))
            kinds.Add(LooseKind.Address);
        if (Has(_data, WindowsClipboard.Unicode))
            kinds.Add(LooseKind.Text);
        return kinds;
    }

    private static bool Has(Com data, string name)
    {
        // Any way of giving it will do: contents are streams more often than memory.
        var format = WindowsClipboard.FormatOf(name) with { Medium = Memory | AsStream | AsStorage };
        return ((delegate* unmanaged<nint, WindowsClipboard.Format*, int>)data[5])(data.Pointer, &format) == 0;
    }

    public override bool Begin(LooseFolder folder)
    {
        if (_isClipboard)
            return true; // the other thread asks for the clipboard itself
        using var capability = _data.As(AsyncCapability);
        int can = 0;
        if (capability.IsNull || ((delegate* unmanaged<nint, int*, int>)capability[4])(capability.Pointer, &can) < 0 || can == 0)
            return false;
        var id = Win.DataObject;
        nint way = 0;
        if (CoMarshalInterThreadInterfaceInStream(&id, _data.Pointer, &way) < 0)
            return false;
        _forLater = way;
        if (((delegate* unmanaged<nint, nint, int>)capability[5])(capability.Pointer, 0) >= 0)
            return true;
        GiveUpLater();
        return false;
    }

    private void GiveUpLater()
    {
        if (_forLater == 0)
            return;
        _ = CoReleaseMarshalData(_forLater);
        new Com(_forLater).Dispose();
        _forLater = 0;
    }

    /// <summary>Another thread that was promised the object still gets it.</summary>
    public override void Dispose()
    {
        _data.Dispose();
        base.Dispose();
    }

    private protected override void Read(LooseFolder folder)
    {
        if (_isClipboard)
        {
            _ = Win.OleInitialize(0);
            using var now = WindowsClipboard.Current();
            if (now.IsNull || GetClipboardSequenceNumber() != _turn)
                throw new LooseException(LooseTrouble.BrokeOff);
            Read(now, folder, true);
        }
        else if (_forLater != 0)
        {
            var id = Win.DataObject;
            nint pointer = 0;
            int result = CoUnmarshalInterface(_forLater, &id, &pointer);
            new Com(_forLater).Dispose();
            _forLater = 0;
            if (result < 0)
                throw new LooseException(LooseTrouble.BrokeOff);
            using var data = new Com(pointer);
            int ended = Abort;
            try
            {
                Read(data, folder, true);
                ended = 0;
            }
            finally
            {
                using var capability = data.As(AsyncCapability);
                // Never "move": that would tell the other program to delete the original.
                if (!capability.IsNull)
                    _ = ((delegate* unmanaged<nint, int, nint, uint, int>)capability[7])(capability.Pointer, ended, 0, ended == 0 ? 1u : 0u);
            }
        }
        else
        {
            Read(_data, folder, false);
        }
    }

    // The files

    internal sealed record Described(string Name, bool IsFolder, long Size, DateTime? Modified, DateTime? Created);

    private static void Read(Com data, LooseFolder folder, bool canWait)
    {
        var files = WindowsClipboard.Get(data, Names) is { } wide ? ReadNames(wide, true) : [];
        if (files.Count == 0 && WindowsClipboard.Get(data, NamesAnsi) is { } ansi)
            files = ReadNames(ansi, false);
        string? zone = ZoneOf(data);
        if (files.Count == 0)
        {
            if (Has(data, FileClipboardFormats.WindowsFiles))
                TakeFiles(data, folder, zone, canWait);
            if (folder.Results.Count == 0 && folder.Problems.Count == 0)
                WriteLink(AddressOf(data), folder);
            return;
        }

        var contents = files.Where(file => !file.IsFolder).ToList();
        folder.Expect(contents.Count, contents.All(file => file.Size is >= 0 and < long.MaxValue / 1_000_000) ? contents.Sum(file => file.Size) : -1);
        for (int i = 0; i < files.Count; i++)
        {
            var file = files[i];
            if (file.IsFolder)
                folder.Folder(file.Name, file.Modified);
            else
                Take(data, i, files.Count, file, folder, zone);
        }
    }

    /// <summary>A number, and then for each file 72 bytes of facts and 260 letters for its name.</summary>
    internal static List<Described> ReadNames(byte[] bytes, bool wide)
    {
        const int facts = 72;
        int one = facts + 260 * (wide ? 2 : 1);
        var files = new List<Described>();
        if (bytes.Length < 4)
            return files;
        long count = Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(bytes), (bytes.Length - 4) / one);
        for (int i = 0; i < count; i++)
        {
            var file = bytes.AsSpan(4 + i * one, one);
            uint flags = BinaryPrimitives.ReadUInt32LittleEndian(file);
            string name = Until0((wide ? Encoding.Unicode : Ansi).GetString(file[facts..]));
            bool isFolder = (flags & 4) != 0 && (BinaryPrimitives.ReadUInt32LittleEndian(file[36..]) & 0x10) != 0;
            long size = (flags & 0x40) == 0 ? -1 : (long)((ulong)BinaryPrimitives.ReadUInt32LittleEndian(file[64..]) << 32 | BinaryPrimitives.ReadUInt32LittleEndian(file[68..]));
            files.Add(new(name, isFolder, Math.Max(size, -1), When(file[56..], flags & 0x20), When(file[40..], flags & 8)));
        }

        return files;

        static DateTime? When(ReadOnlySpan<byte> time, uint isThere)
        {
            long ticks = BinaryPrimitives.ReadInt64LittleEndian(time);
            return isThere != 0 && ticks > 0 && ticks < DateTime.MaxValue.Ticks - DateTime.FromFileTimeUtc(0).Ticks ? DateTime.FromFileTimeUtc(ticks) : null;
        }
    }

    /// <summary>The letters of this computer from before Unicode. .NET has them only when it is asked in this way.</summary>
    private static Encoding Ansi { get; } = CodePagesEncodingProvider.Instance.GetEncoding(0) ?? Encoding.Latin1;

    private static void Take(Com data, int index, int count, Described file, LooseFolder folder, string? zone) => folder.FileAt(file.Name, file.Size, file.Modified, file.Created, path =>
    {
        var medium = Open(data, index, count, folder);
        nint content = medium.Global;
        try
        {
            switch (medium.Kind)
            {
                case Memory: Write(path, folder, output => FromMemory(content, file.Size, output)); break;
                case AsStream: Write(path, folder, output => FromStream(new Com(content), output)); break;
                case AsStorage: FromStorage(new Com(content), path); break;
                case OnDisk when Marshal.PtrToStringUni(content) is { } from: CopyFile(from, path, folder); break;
                default: throw new LooseException(LooseTrouble.BrokeOff);
            }
        }
        finally
        {
            WindowsClipboard.ReleaseStgMedium(&medium);
        }

        Mark(path, zone);
    });

    /// <summary>Most give what they have when they are offered all ways at once. A few want to be asked for one after the other.</summary>
    private static WindowsClipboard.Medium Open(Com data, int index, int count, LooseFolder folder)
    {
        ushort id = WindowsClipboard.FormatOf(Contents).Id;
        foreach (int number in count == 1 ? (int[])[index, -1] : [index])
            foreach (uint ways in (uint[])[Memory | AsStream | AsStorage, AsStream, Memory, AsStorage, OnDisk])
                for (int attempt = 0; ; attempt++)
                {
                    var format = new WindowsClipboard.Format { Id = id, Aspect = 1, Index = number, Medium = ways };
                    WindowsClipboard.Medium medium = default;
                    int result = ((delegate* unmanaged<nint, WindowsClipboard.Format*, WindowsClipboard.Medium*, int>)data[3])(data.Pointer, &format, &medium);
                    if (result >= 0 && medium.Global != 0)
                        return medium;
                    // Outlook says so while it shows a dialog or is busy with its mails.
                    if (result is not (Rejected or Later) || attempt == 30)
                        break;
                    folder.Cancel.ThrowIfCancellationRequested();
                    Thread.Sleep(100);
                }

        throw new LooseException(LooseTrouble.BrokeOff);
    }

    private static void Write(string path, LooseFolder folder, Action<Stream> write)
    {
        using var output = folder.Create(path);
        write(output);
        output.Flush();
    }

    private static void FromMemory(nint memory, long size, Stream output)
    {
        // Windows may have made it a little larger than it was asked to.
        long length = (long)WindowsClipboard.GlobalSize(memory);
        if (size >= 0 && size < length)
            length = size;
        if (length == 0)
            return; // an empty file, which can't be locked
        byte* bytes = (byte*)WindowsClipboard.GlobalLock(memory);
        if (bytes == null)
            throw new LooseException(LooseTrouble.BrokeOff);
        try
        {
            for (long at = 0; at < length; at += 1 << 20)
                output.Write(new ReadOnlySpan<byte>(bytes + at, (int)Math.Min(1 << 20, length - at)));
        }
        finally
        {
            WindowsClipboard.GlobalUnlock(memory);
        }
    }

    private static void FromStream(Com stream, Stream output)
    {
        // Some leave it at its end. Others can't go back, and are at the beginning.
        ulong at;
        _ = ((delegate* unmanaged<nint, long, uint, ulong*, int>)stream[5])(stream.Pointer, 0, 0, &at);
        byte[] buffer = new byte[256 << 10];
        long done = 0;
        fixed (byte* bytes = buffer)
            while (true)
            {
                uint got = 0;
                if (((delegate* unmanaged<nint, byte*, uint, uint*, int>)stream[3])(stream.Pointer, bytes, (uint)buffer.Length, &got) < 0 || got > buffer.Length)
                    throw new LooseException(LooseTrouble.BrokeOff);
                if (got == 0)
                    break;
                output.Write(buffer, 0, (int)got);
                done += got;
            }

        // The stream itself knows best how long it is. An end before that is no end.
        Status status = default;
        if (((delegate* unmanaged<nint, Status*, uint, int>)stream[12])(stream.Pointer, &status, 1) >= 0 && status.Size > done)
            throw new LooseException(LooseTrouble.BrokeOff);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Status { public nint Name; public uint Kind; public long Size, Modified, Created, Used; public uint Mode, Locks; public Guid Class; public uint Bits, Reserved; }

    /// <summary>A mail of Outlook is a tree of folders in memory. As a file it is a "compound file", which is what a .msg is.</summary>
    private static void FromStorage(Com storage, string path)
    {
        const uint readWrite = 2, exclusive = 0x10; // and it fails when the name is taken
        nint pointer = 0;
        if (StgCreateDocfile(Win.Long(path), readWrite | exclusive, 0, &pointer) < 0)
            throw new LooseException(LooseTrouble.NotWritten);
        using var file = new Com(pointer);
        int result = ((delegate* unmanaged<nint, uint, Guid*, nint, nint, int>)storage[7])(storage.Pointer, 0, null, 0, file.Pointer);
        if (result >= 0)
            result = ((delegate* unmanaged<nint, uint, int>)file[9])(file.Pointer, 0);
        if (result < 0)
            throw new LooseException(result == unchecked((int)0x80030070) ? LooseTrouble.NoRoom : LooseTrouble.BrokeOff);
    }

    // Files that exist only after they were let go

    private static void TakeFiles(Com data, LooseFolder folder, string? zone, bool canWait)
    {
        // A browser loads it now. It says no as long as it has not noticed that the mouse was let go.
        string[] files = [];
        for (int attempt = 0; attempt < (canWait ? 60 : 1) && files.Length == 0; attempt++)
        {
            folder.Cancel.ThrowIfCancellationRequested();
            if (attempt > 0)
                Thread.Sleep(50);
            files = [.. FileClipboardFormats.ReadWindows(name => WindowsClipboard.Get(data, name)).Paths];
        }

        folder.Expect(files.Length, Quiet.Try(() => files.All(File.Exists) ? files.Sum(file => new FileInfo(file).Length) : -1, -1));
        foreach (string file in files)
            if (Directory.Exists(file))
                TakeFolder(new DirectoryInfo(file), Path.GetFileName(Path.TrimEndingDirectorySeparator(file)), folder, zone);
            else
                TakeFile(file, Path.GetFileName(file), folder, zone);
    }

    private static void TakeFolder(DirectoryInfo from, string name, LooseFolder folder, string? zone)
    {
        folder.Folder(name, from.LastWriteTimeUtc);
        foreach (var part in from.EnumerateFileSystemInfos())
            if (part is DirectoryInfo { LinkTarget: null } inner)
                TakeFolder(inner, name + '\\' + part.Name, folder, zone);
            else if (part is FileInfo { LinkTarget: null })
                TakeFile(part.FullName, name + '\\' + part.Name, folder, zone);
    }

    private static void TakeFile(string from, string name, LooseFolder folder, string? zone)
    {
        var facts = new FileInfo(from);
        folder.FileAt(name, facts.Exists ? facts.Length : -1, facts.Exists ? facts.LastWriteTimeUtc : null, facts.Exists ? facts.CreationTimeUtc : null, path =>
        {
            CopyFile(from, path, folder);
            Mark(path, Quiet.Try(() => File.Exists(from + ZoneStream) ? File.ReadAllText(from + ZoneStream) : null, null) ?? zone);
        });
    }

    private static void CopyFile(string from, string path, LooseFolder folder)
    {
        FileStream input;
        try { input = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new LooseException(LooseTrouble.BrokeOff); }
        using (input)
            Write(path, folder, output => input.CopyTo(output, 256 << 10));
    }

    // Where it came from

    private const string ZoneStream = ":Zone.Identifier";

    /// <summary>What Windows writes beside a file that came from the internet, or null.</summary>
    private static string? ZoneOf(Com data)
    {
        int zone = WindowsClipboard.Get(data, "ZoneIdentifier") is { Length: >= 4 } said ? BinaryPrimitives.ReadInt32LittleEndian(said) : -1;
        // Only browsers have these, and programs that are made of one.
        if (zone is < 0 or > 4 && ((string[])["UntrustedDragDrop", "text/x-moz-url", "chromium/x-renderer-taint", "Chromium Web Custom MIME Data Format", "DragContext"]).Any(name => Has(data, name)))
            zone = 3;
        return zone is 3 or 4 ? $"[ZoneTransfer]\r\nZoneId={zone}\r\n" : null;
    }

    private static void Mark(string path, string? zone)
    {
        if (zone is null)
            return;
        // Drives that have no such marks (FAT) just don't get one.
        Quiet.Try(() =>
        {
            // The browser made this file from the address of a page. Marked, Windows would warn each time it is opened.
            if (Path.GetExtension(path).Equals(".url", StringComparison.OrdinalIgnoreCase) && new FileInfo(path).Length < 1 << 16
                && File.ReadAllLines(path).Where(line => line.Contains('=')).ToList() is [var line] && line.StartsWith("URL=", StringComparison.OrdinalIgnoreCase) && WebLinks.IsAddress(line[4..]))
                return;
            File.WriteAllText(path + ZoneStream, zone, new UTF8Encoding(false));
        });
    }

    // Everything that is small

    public override (byte[] Data, string Extension)? Picture()
    {
        foreach (string name in (string[])["PNG", "image/png"])
            if (WindowsClipboard.Get(_data, name) is { } png && WebLinks.IsPng(png))
                return (png, ".png");
        return WindowsClipboard.Get(_data, WindowsClipboard.Bitmap) is { } bitmap && ToBmp(bitmap) is { } file ? (file, ".bmp") : null;
    }

    /// <summary>A picture on the clipboard is a .bmp file without its first 14 bytes.</summary>
    internal static byte[]? ToBmp(byte[] data)
    {
        if (data.Length < 40)
            return null;
        long header = BinaryPrimitives.ReadUInt32LittleEndian(data);
        int bits = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(14)), packing = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(16));
        long colors = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(32));
        if (colors == 0 && bits <= 8)
            colors = 1L << bits;
        long pixels = 14 + header + colors * 4 + (header == 40 ? packing switch { 3 => 12, 6 => 16, _ => 0 } : 0);
        if (header < 40 || pixels >= 14 + data.Length)
            return null;
        byte[] file = new byte[14 + data.Length];
        "BM"u8.CopyTo(file);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(2), file.Length);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(10), (int)pixels);
        data.CopyTo(file, 14);
        return file;
    }

    public override (string Address, string? Title)? Address() => AddressOf(_data);

    private static (string Address, string? Title)? AddressOf(Com data)
    {
        if (WebLinks.ReadPair(WindowsClipboard.Get(data, "text/x-moz-url")) is { } pair)
            return pair;
        string? address = WindowsClipboard.Get(data, "UniformResourceLocatorW") is { } wide ? Until0(Encoding.Unicode.GetString(wide))
            : WindowsClipboard.Get(data, "UniformResourceLocator") is { } narrow ? Until0(Ansi.GetString(narrow)) : null;
        if (address is null || !WebLinks.IsPage(address))
            return WebLinks.ReadList(WindowsClipboard.Get(data, FileClipboardFormats.UriList));
        return (address, null);
    }

    public override string? Text() => WindowsClipboard.Get(_data, WindowsClipboard.Unicode) is { } text ? Until0(Encoding.Unicode.GetString(text)) : null;

    private static string Until0(string text) => text.IndexOf('\0') is >= 0 and var end ? text[..end] : text;
}
