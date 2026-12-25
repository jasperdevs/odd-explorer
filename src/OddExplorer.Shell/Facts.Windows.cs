using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace OddExplorer.Shell;

/// <summary>What Explorer shows in its columns.</summary>
[SupportedOSPlatform("windows")]
internal static unsafe class WindowsFacts
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Key(string group, uint id) { public Guid Group = new(group); public uint Id = id; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Value { public ushort Kind; public ushort R1, R2, R3; public nint A, B; }

    [DllImport("shell32", CharSet = CharSet.Unicode)] private static extern int SHGetPropertyStoreFromParsingName(string path, nint context, int flags, Guid* id, nint* store);
    [DllImport("propsys")] private static extern int PropVariantToStringAlloc(Value* value, nint* text);
    [DllImport("propsys")] private static extern int PropVariantToInt64(Value* value, long* number);
    [DllImport("propsys")] private static extern int PropVariantToFileTime(Value* value, int flags, long* time);
    [DllImport("ole32")] private static extern int PropVariantClear(Value* value);

    private const string Image = "6444048f-4c8b-11d1-8b70-080036b11a03", Video = "64440491-4c8b-11d1-8b70-080036b11a03", Sound = "64440490-4c8b-11d1-8b70-080036b11a03",
        Photo = "14b81da1-0135-4d31-96d9-6cbfc9671a99", Document = "f29f85e0-4ff9-1068-ab91-08002b27b3d9", Music = "56a3372e-ce9c-11d2-9f0e-006097c686f6", Program = "0cef7d53-fa64-11d1-a203-0000f81fedee", Maker = "d5cdd502-2e9c-101b-9397-08002b2cf9ae";

    private static readonly ShellThreads Threads = new("Facts", 2, TimeSpan.FromSeconds(10));

    internal static Dictionary<string, string> Read(string path, CancellationToken ct) => Threads.Run(() =>
    {
        var facts = new Dictionary<string, string>();
        Guid id = Win.PropertyStore;
        nint pointer = 0;
        // 0x40: what can be had, even if one part of it fails.
        if (SHGetPropertyStoreFromParsingName(path.Replace('/', '\\'), 0, 0x40, &id, &pointer) < 0) return facts;
        using var store = new Com(pointer);
        if (Number(store, new Key(Image, 3)) is > 0 and var width && Number(store, new Key(Image, 4)) is > 0 and var height) facts["Size"] = Words.Size(width, height);
        else if (Number(store, new Key(Video, 3)) is > 0 and var across && Number(store, new Key(Video, 4)) is > 0 and var down) facts["Size"] = Words.Size(across, down);
        if (Number(store, new Key(Sound, 3)) is > 0 and var length) facts["Length"] = Words.Length(TimeSpan.FromTicks(length));
        if (Number(store, new Key(Document, 14)) is > 0 and var pages) facts["Pages"] = pages.ToString();
        if (Date(store, new Key(Photo, 36867)) is { } taken) facts["Taken"] = Words.Date(taken);
        foreach (var (name, key) in (ReadOnlySpan<(string, Key)>)[("Title", new(Document, 2)), ("Author", new(Document, 4)), ("Artist", new(Music, 2)), ("Album", new(Music, 4)),
                     ("Camera", new(Photo, 272)), ("Company", new(Maker, 15)), ("Version", new(Program, 4))])
            if (Text(store, key) is { Length: > 0 } text) facts[name] = text;
        return facts;
    }, ct) ?? [];

    private static bool Get(Com store, Key key, Value* value)
    {
        *value = default;
        return ((delegate* unmanaged<nint, Key*, Value*, int>)store[5])(store.Pointer, &key, value) >= 0 && value->Kind != 0;
    }

    private static long Number(Com store, Key key)
    {
        Value value;
        long number = 0;
        if (Get(store, key, &value) && PropVariantToInt64(&value, &number) < 0) number = 0;
        PropVariantClear(&value);
        return number;
    }

    private static DateTime? Date(Com store, Key key)
    {
        Value value;
        long time = 0;
        // Cameras write their own local time. Windows made UTC of it, so this gives back what the camera wrote.
        bool found = Get(store, key, &value) && PropVariantToFileTime(&value, 0, &time) >= 0 && time > 0;
        PropVariantClear(&value);
        return found ? DateTime.FromFileTimeUtc(time).ToLocalTime() : null;
    }

    private static string? Text(Com store, Key key)
    {
        Value value;
        nint text = 0;
        string? result = Get(store, key, &value) && PropVariantToStringAlloc(&value, &text) >= 0 ? Win.TakeString(text) : null;
        PropVariantClear(&value);
        return result;
    }
}
