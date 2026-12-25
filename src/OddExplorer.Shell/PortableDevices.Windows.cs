using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace OddExplorer.Shell;

/// <summary>The calls to "Windows Portable Devices". The numbers are places in the interfaces of PortableDeviceApi.h.</summary>
[SupportedOSPlatform("windows")]
internal static unsafe class PortableDevices
{
    internal const string Root = "DEVICE";

    [StructLayout(LayoutKind.Sequential)]
    internal struct Key(Guid group, uint id) { public Guid Group = group; public uint Id = id; }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct Variant { [FieldOffset(0)] public ushort Type; [FieldOffset(8)] public double Date; [FieldOffset(8)] public long Whole; [FieldOffset(16)] private readonly long _more; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Filter { public int Size, Flags, Type, Reserved; public Guid Class; public fixed byte Rest[384]; }

    private static readonly Guid
        Interface = new("6ac27878-a6fa-4155-ba85-f98f491d4f33"),
        ManagerClass = new("0af10cec-2ecd-4b92-9581-34f6ae0637f3"), ManagerId = new("a1567595-4c2f-4574-a6fa-ecef917b9a40"),
        DeviceClass = new("f7c0039a-4762-488a-b4b3-760ef9a1ba9b"), DeviceId = new("625e2df8-6392-4cf0-9ad1-3cfa5f17775c"),
        ValuesClass = new("0c15d503-d017-47ce-9016-7b3f978721cc"), ValuesId = new("6848f6f2-3155-4f86-b6f5-263eeeab3143"),
        KeysClass = new("de2d022d-2480-43be-97f0-d1fa2cf98f4f"), KeysId = new("dada2357-e0ad-492e-98db-dd61c53ba353"),
        FolderContent = new("27e2e392-a111-48e0-ab0c-e17705a05f85"), StorageContent = new("99ed0160-17ff-4c44-9d98-1d7a6f941921"),
        Objects = new("ef6b490d-5cd8-437a-affc-da8b60ee4a3c"), Client = new("204d9f0c-2292-4080-9f42-40664e70f859");

    internal static readonly Key
        Name = new(Objects, 4), Content = new(Objects, 7), IsHidden = new(Objects, 9), Size = new(Objects, 11), FileName = new(Objects, 12),
        Created = new(Objects, 18), Modified = new(Objects, 19), Taken = new(Objects, 20);
    private static readonly Key
        ClientName = new(Client, 2), ClientMajor = new(Client, 3), ClientSecurity = new(Client, 8), ClientAccess = new(Client, 9),
        Whole = new(new("e81e79be-34f0-41bf-b53f-f1a06ae87842"), 0), Thumbnail = new(new("c7c407ba-98fa-46b5-9960-23fec124cfde"), 0);

    [DllImport("cfgmgr32", CharSet = CharSet.Unicode)] private static extern int CM_Get_Device_Interface_List_SizeW(uint* length, Guid* group, string? device, uint flags);
    [DllImport("cfgmgr32", CharSet = CharSet.Unicode)] private static extern int CM_Get_Device_Interface_ListW(Guid* group, string? device, char* names, uint length, uint flags);
    [DllImport("cfgmgr32")] private static extern int CM_Register_Notification(Filter* filter, nint context, delegate* unmanaged<nint, nint, int, nint, int, int> call, nint* watch);
    [DllImport("ole32")] private static extern int PropVariantClear(Variant* value);

    // Which there are

    /// <summary>What is connected and is no drive: a stick is in this list too, and has its letter already.</summary>
    internal static string[] Connected()
    {
        var group = Interface;
        // Another one can come between the two calls.
        for (int attempt = 0; attempt < 5; attempt++)
        {
            uint length;
            if (CM_Get_Device_Interface_List_SizeW(&length, &group, null, 0) != 0 || length <= 1)
                return [];
            char[] names = new char[length];
            fixed (char* first = names)
                if (CM_Get_Device_Interface_ListW(&group, null, first, length, 0) == 0)
                    return Chosen(new string(names));
        }

        return [];
    }

    internal static string[] Chosen(string names) => [.. names.Split('\0', StringSplitOptions.RemoveEmptyEntries).Where(id => !id.Contains("wpdbusenum", StringComparison.OrdinalIgnoreCase))];

    internal static List<Phone> Describe(string[] ids)
    {
        using var manager = Make(ManagerClass, ManagerId);
        _ = ((delegate* unmanaged<nint, int>)manager[4])(manager.Pointer); // otherwise it says what there was at first
        var phones = new List<Phone>();
        foreach (string id in ids)
        {
            uint type = 3, size = 4, form = 0;
            fixed (char* name = id, property = "PortableDeviceType")
                if (((delegate* unmanaged<nint, char*, char*, byte*, uint*, uint*, int>)manager[8])(manager.Pointer, name, property, (byte*)&type, &size, &form) < 0 || size != 4)
                    type = 3;
            string said = Text(manager, 5, id) is { Length: > 0 } friendly ? friendly : Text(manager, 6, id);
            phones.Add(new Phone(id, said, type switch { 1 or 4 => PhoneKind.Camera, 2 or 6 => PhoneKind.Player, _ => PhoneKind.Phone }));
        }

        return phones;
    }

    private static string Text(Com manager, int slot, string id)
    {
        var get = (delegate* unmanaged<nint, char*, char*, uint*, int>)manager[slot];
        fixed (char* name = id)
        {
            uint length = 0;
            _ = get(manager.Pointer, name, null, &length);
            if (length is 0 or > 2000)
                return "";
            char[] text = new char[length + 1];
            fixed (char* first = text)
                return get(manager.Pointer, name, first, &length) < 0 ? "" : new string(first).Trim();
        }
    }

    // One came or went. The system calls without any window, on a thread of its own, and wants to have it back at once.

    private static readonly object Gate = new();
    private static Action? s_changed;
    private static nint s_watch;

    internal static bool IsWatching => s_watch != 0;

    internal static event Action? Changed
    {
        add
        {
            lock (Gate)
            {
                s_changed += value;
                if (s_watch != 0)
                    return;
                var filter = new Filter { Size = sizeof(Filter), Class = Interface };
                nint watch;
                if (CM_Register_Notification(&filter, 0, &Happened, &watch) == 0)
                    s_watch = watch; // for as long as the app lives
            }
        }
        remove { lock (Gate) s_changed -= value; }
    }

    [UnmanagedCallersOnly]
    private static int Happened(nint watch, nint context, int action, nint data, int size)
    {
        if (action is 0 or 1 && s_changed is { } changed)
            ThreadPool.QueueUserWorkItem(_ => Quiet.Try(changed));
        return 0;
    }

    // One of them

    internal static WindowsPhones.Line Open(string phone)
    {
        var line = new WindowsPhones.Line();
        try
        {
            using var client = Make(ValuesClass, ValuesId);
            Put(client, ClientName, "OddExplorer");
            Put(client, ClientMajor, 1);
            Put(client, ClientSecurity, 0x20000); // the driver works with the rights of this person, not more
            Put(client, ClientAccess, 0x80000000); // only to read
            line.Device = Make(DeviceClass, DeviceId);
            fixed (char* id = phone)
                Check(((delegate* unmanaged<nint, char*, nint, int>)line.Device[3])(line.Device.Pointer, id, client.Pointer), isOpening: true);
            line.Content = Get(line.Device, 5);
            line.Properties = Get(line.Content, 4);
            line.Resources = Get(line.Content, 5);
            line.Keys = Make(KeysClass, KeysId);
            foreach (var key in (Key[])[Name, Content, IsHidden, Size, FileName, Created, Modified, Taken])
                Check(((delegate* unmanaged<nint, Key*, int>)line.Keys[5])(line.Keys.Pointer, &key));
            return line;
        }
        catch
        {
            line.Close();
            throw;
        }
    }

    internal static nint Children(WindowsPhones.Line line, string folder)
    {
        nint names = 0;
        fixed (char* id = folder)
            Check(((delegate* unmanaged<nint, uint, char*, nint, nint*, int>)line.Content[3])(line.Content.Pointer, 0, id, 0, &names));
        return names;
    }

    /// <summary>Empty at the end.</summary>
    internal static string[] Next(nint names)
    {
        const int most = 32;
        nint* found = stackalloc nint[most];
        uint count = 0;
        var all = new Com(names);
        Check(((delegate* unmanaged<nint, uint, nint*, uint*, int>)all[3])(names, most, found, &count));
        string[] ids = new string[Math.Min(count, most)];
        for (int i = 0; i < ids.Length; i++)
            ids[i] = Win.TakeString(found[i]) ?? "";
        return ids;
    }

    internal static PhoneItem Look(WindowsPhones.Line line, string id)
    {
        nint got = 0;
        fixed (char* name = id)
            Check(((delegate* unmanaged<nint, char*, nint, nint*, int>)line.Properties[5])(line.Properties.Pointer, name, line.Keys.Pointer, &got));
        using var values = new Com(got);
        return Read(id, values);
    }

    /// <summary>A phone leaves out what it does not know.</summary>
    internal static PhoneItem Read(string id, Com values)
    {
        Guid content = default;
        ulong size = 0;
        int hidden = 0;
        var (contentKey, sizeKey, hiddenKey) = (Content, Size, IsHidden);
        _ = ((delegate* unmanaged<nint, Key*, Guid*, int>)values[28])(values.Pointer, &contentKey, &content);
        bool isFolder = content == FolderContent || content == StorageContent;
        bool hasSize = ((delegate* unmanaged<nint, Key*, ulong*, int>)values[14])(values.Pointer, &sizeKey, &size) >= 0 && size <= long.MaxValue;
        bool isHidden = ((delegate* unmanaged<nint, Key*, int*, int>)values[24])(values.Pointer, &hiddenKey, &hidden) >= 0 && hidden != 0;
        string name = content != StorageContent && Text(values, FileName) is { Length: > 0 } file ? file : Text(values, Name);
        var created = Date(values, Created) ?? Date(values, Taken);
        return new PhoneItem(id, name.Length > 0 ? name : id, isFolder, isFolder || !hasSize ? -1 : (long)size, Date(values, Modified) ?? created, created, isHidden);
    }

    private static string Text(Com values, Key key)
    {
        nint text = 0;
        return ((delegate* unmanaged<nint, Key*, nint*, int>)values[8])(values.Pointer, &key, &text) >= 0 ? Win.TakeString(text) ?? "" : "";
    }

    /// <summary>A phone says the time that its own clock shows.</summary>
    private static DateTime? Date(Com values, Key key)
    {
        const ushort date = 7;
        Variant value = default;
        if (((delegate* unmanaged<nint, Key*, Variant*, int>)values[6])(values.Pointer, &key, &value) < 0)
            return null;
        // A few cameras say 0, which is the year 1899.
        DateTime? when = value.Type == date && value.Date is > 1 and < 2_958_465 ? DateTime.SpecifyKind(DateTime.FromOADate(value.Date), DateTimeKind.Local).ToUniversalTime() : null;
        _ = PropVariantClear(&value);
        return when;
    }

    /// <summary>For tests, which have no phone: what one would say about a file.</summary>
    internal static Com MakeValues(string name, bool isFolder, long size, DateTime? modified)
    {
        var values = Make(ValuesClass, ValuesId);
        Put(values, FileName, name);
        var (contentKey, sizeKey, modifiedKey) = (Content, Size, Modified);
        var content = isFolder ? FolderContent : Guid.NewGuid();
        Check(((delegate* unmanaged<nint, Key*, Guid*, int>)values[27])(values.Pointer, &contentKey, &content));
        Check(((delegate* unmanaged<nint, Key*, ulong, int>)values[13])(values.Pointer, &sizeKey, (ulong)size));
        if (modified is { } when)
        {
            var value = new Variant { Type = 7, Date = when.ToLocalTime().ToOADate() };
            Check(((delegate* unmanaged<nint, Key*, Variant*, int>)values[5])(values.Pointer, &modifiedKey, &value));
        }

        return values;
    }

    // What is in a file

    internal static nint OpenFile(WindowsPhones.Line line, string file) => OpenStream(line, file, Whole, out int result) is not 0 and var stream ? stream : throw Problem(result);

    /// <summary>0: it has none.</summary>
    internal static nint OpenPicture(WindowsPhones.Line line, string file) => OpenStream(line, file, Thumbnail, out _);

    private static nint OpenStream(WindowsPhones.Line line, string file, Key key, out int result)
    {
        uint best = 0;
        nint stream = 0;
        fixed (char* id = file)
            result = ((delegate* unmanaged<nint, char*, Key*, uint, uint*, nint*, int>)line.Resources[5])(line.Resources.Pointer, id, &key, 0, &best, &stream);
        return result < 0 ? 0 : stream;
    }

    // Small things

    private static Com Make(Guid type, Guid id)
    {
        const uint here = 1;
        nint made = 0;
        Check(Win.CoCreateInstance(&type, 0, here, &id, &made));
        return new Com(made);
    }

    private static Com Get(Com from, int slot)
    {
        nint got = 0;
        Check(((delegate* unmanaged<nint, nint*, int>)from[slot])(from.Pointer, &got));
        return new Com(got);
    }

    private static void Put(Com values, Key key, string text)
    {
        fixed (char* first = text)
            Check(((delegate* unmanaged<nint, Key*, char*, int>)values[7])(values.Pointer, &key, first));
    }

    private static void Put(Com values, Key key, uint number) => Check(((delegate* unmanaged<nint, Key*, uint, int>)values[9])(values.Pointer, &key, number));

    internal static void Check(int result, bool isOpening = false)
    {
        if (result < 0)
            throw Problem(result, isOpening);
    }

    internal static PhoneException Problem(int result, bool isOpening = false) => new((uint)result switch
    {
        0x80070005 or 0x80070015 or 0x800704EC => PhoneTrouble.Locked, // access denied, not ready
        0x8007048F or 0x800701B1 or 0x80070037 or 0x8007001F => PhoneTrouble.Gone, // not connected, no such device, a device that does not work
        0x80070057 when isOpening => PhoneTrouble.Gone, // the system knows no such phone (any more)
        0x80070002 or 0x80070003 or 0x80070490 => isOpening ? PhoneTrouble.Gone : PhoneTrouble.Missing,
        0x80070079 or 0x800705B4 => PhoneTrouble.NoAnswer, // it took too long
        _ => PhoneTrouble.BrokeOff
    }) { HResult = result };
}

/// <summary>What is in a file of a phone, from its beginning to its end.</summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe class PhoneStream : Stream
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Status { public nint Name; public uint Kind; public long Size, Modified, Created, Used; public uint Mode, Locks; public Guid Class; public uint Bits, Reserved; }

    private Com _stream;
    private readonly IDisposable? _use;

    internal PhoneStream(nint stream, IDisposable? use)
    {
        (_stream, _use) = (new Com(stream), use);
        Status status = default;
        Length = ((delegate* unmanaged<nint, Status*, uint, int>)_stream[12])(stream, &status, 1) >= 0 && status.Size > 0 ? status.Size : -1;
    }

    /// <summary>-1: the phone does not say it.</summary>
    public override long Length { get; }
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override int Read(Span<byte> buffer)
    {
        uint got = 0;
        fixed (byte* first = buffer)
            PortableDevices.Check(((delegate* unmanaged<nint, byte*, uint, uint*, int>)_stream[3])(_stream.Pointer, first, (uint)buffer.Length, &got));
        return got <= buffer.Length ? (int)got : throw new PhoneException(PhoneTrouble.BrokeOff);
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_stream.IsNull)
        {
            _stream.Dispose();
            _use?.Dispose();
        }

        base.Dispose(disposing);
    }
}
