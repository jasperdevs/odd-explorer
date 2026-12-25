using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace OddExplorer.Shell;

/// <summary>
/// Calls the frameworks of macOS, which speak Objective-C. Every call has to be made as a normal function call of its own shape.
/// https://developer.apple.com/documentation/objectivec/objective-c-runtime
/// </summary>
internal static unsafe class Apple
{
    private const string Runtime = "/usr/lib/libobjc.A.dylib", Foundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation", Graphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";

    [StructLayout(LayoutKind.Sequential)] internal readonly record struct Extent(double Width, double Height);
    [StructLayout(LayoutKind.Sequential)] internal readonly record struct Area(double X, double Y, double Width, double Height);

    [DllImport(Runtime)] private static extern nint objc_getClass(string name);
    [DllImport(Runtime)] private static extern nint sel_registerName(string name);
    [DllImport(Runtime)] private static extern nint objc_autoreleasePoolPush();
    [DllImport(Runtime)] private static extern void objc_autoreleasePoolPop(nint pool);
    [DllImport(Runtime, EntryPoint = "objc_msgSend")] private static extern nint Get(nint target, nint selector);
    [DllImport(Runtime, EntryPoint = "objc_msgSend")] private static extern nint Get(nint target, nint selector, nint a);
    [DllImport(Runtime, EntryPoint = "objc_msgSend")] private static extern nint Get(nint target, nint selector, nint a, nint b);
    [DllImport(Runtime, EntryPoint = "objc_msgSend")] private static extern nint Get(nint target, nint selector, nint a, nint b, nint c);
    [DllImport(Runtime, EntryPoint = "objc_msgSend")] private static extern nint Get(nint target, nint selector, nint a, nint b, nint c, nint d);
    [DllImport(Runtime, EntryPoint = "objc_msgSend")] private static extern nint Get(nint target, nint selector, nint a, Extent size, double scale, nint kinds);
    [DllImport(Runtime, EntryPoint = "objc_msgSend")] private static extern nint Get(nint target, nint selector, Area area, nint view, nint edge);
    [DllImport(Runtime, EntryPoint = "objc_msgSend")] private static extern Extent Convert(nint target, nint selector, Extent point, nint view);
    [DllImport(Runtime, EntryPoint = "objc_msgSend")] private static extern byte GetBool(nint target, nint selector, nint a);
    [DllImport(Runtime, EntryPoint = "objc_msgSend")] private static extern byte GetBool(nint target, nint selector, nint* a, nint b, nint c);
    [DllImport(Runtime, EntryPoint = "objc_msgSend")] private static extern double GetDouble(nint target, nint selector);
    [DllImport(Runtime, EntryPoint = "objc_msgSend")] private static extern nint GetNumber(nint target, nint selector, int value);
    [DllImport(Foundation)] private static extern void CFRelease(nint value);
    [DllImport(Foundation)] private static extern nint CFStringCreateWithCharacters(nint allocator, char* text, nint length);

    [DllImport(Graphics)] private static extern nint CGColorSpaceCreateWithName(nint name);
    [DllImport(Graphics)] private static extern nint CGBitmapContextCreate(byte* data, nint width, nint height, nint bits, nint bytesPerRow, nint colors, uint info);
    [DllImport(Graphics)] internal static extern void CGContextDrawImage(nint context, Area place, nint image);
    [DllImport(Graphics)] internal static extern nint CGImageGetWidth(nint image);
    [DllImport(Graphics)] internal static extern nint CGImageGetHeight(nint image);

    private static readonly ConcurrentDictionary<string, nint> Selectors = [], Classes = [];

    private static nint Selector(string name) => Selectors.GetOrAdd(name, sel_registerName);

    internal static string Framework(string name) => $"/System/Library/Frameworks/{name}.framework/{name}";

    /// <summary>Loads the framework it is in first.</summary>
    internal static nint Class(string name, string framework) => Classes.GetOrAdd(name, _ =>
    {
        NativeLibrary.TryLoad(Framework(framework), out nint _);
        return objc_getClass(name);
    });

    /// <summary>A constant text that a framework gives away by name, like the keys of its options.</summary>
    internal static nint Constant(string name, string framework) =>
        *(nint*)NativeLibrary.GetExport(NativeLibrary.Load(Framework(framework)), name);

    internal static nint Send(nint target, string selector) => Get(target, Selector(selector));
    internal static nint Send(nint target, string selector, nint a) => Get(target, Selector(selector), a);
    internal static nint Send(nint target, string selector, nint a, nint b) => Get(target, Selector(selector), a, b);
    internal static nint Send(nint target, string selector, nint a, nint b, nint c) => Get(target, Selector(selector), a, b, c);
    internal static nint Send(nint target, string selector, nint a, nint b, nint c, nint d) => Get(target, Selector(selector), a, b, c, d);
    internal static nint Send(nint target, string selector, nint a, Extent size, double scale, nint kinds) => Get(target, Selector(selector), a, size, scale, kinds);
    internal static bool Is(nint target, string selector, nint a) => GetBool(target, Selector(selector), a) != 0;
    internal static bool Is(nint target, string selector, nint* a, nint b, nint c) => GetBool(target, Selector(selector), a, b, c) != 0;
    internal static void Show(nint target, string selector, Area area, nint view, nint edge) => Get(target, Selector(selector), area, view, edge);
    /// <summary>A place in the window, as the view counts it.</summary>
    internal static Extent PlaceIn(nint view, Extent point) => Convert(view, Selector("convertPoint:fromView:"), point, 0);
    internal static double Number(nint target, string selector) => GetDouble(target, Selector(selector));
    internal static nint Number(int value) => GetNumber(Class("NSNumber", "Foundation"), Selector("numberWithInt:"), value);

    internal static void Release(nint value) { if (value != 0) CFRelease(value); }

    /// <summary>What the frameworks make for a moment goes away at the end of this, also on threads they do not know.</summary>
    internal static T Pool<T>(Func<T> work)
    {
        nint pool = objc_autoreleasePoolPush();
        try { return work(); }
        finally { objc_autoreleasePoolPop(pool); }
    }

    internal static nint Text(string text)
    {
        fixed (char* characters = text) return Send(CFStringCreateWithCharacters(0, characters, text.Length), "autorelease");
    }

    internal static string? Text(nint text) => text == 0 ? null : Marshal.PtrToStringUTF8(Send(text, "UTF8String"));

    internal static nint Url(string path) => Send(Class("NSURL", "Foundation"), "fileURLWithPath:", Text(path));

    internal static IEnumerable<nint> Items(nint list)
    {
        nint count = list == 0 ? 0 : Send(list, "count");
        for (nint i = 0; i < count; i++) yield return Send(list, "objectAtIndex:", i);
    }

    internal static nint List(IReadOnlyList<nint> items)
    {
        fixed (nint* first = items.ToArray()) return Send(Class("NSArray", "Foundation"), "arrayWithObjects:count:", (nint)first, items.Count);
    }

    internal static nint Map(params (nint Key, nint Value)[] pairs) =>
        Send(Class("NSDictionary", "Foundation"), "dictionaryWithObjects:forKeys:", List([.. pairs.Select(pair => pair.Value)]), List([.. pairs.Select(pair => pair.Key)]));

    /// <summary>What is painted on an empty picture. The origin is at the bottom, as everywhere in CoreGraphics; memory starts with the top line.</summary>
    internal static Pixels? Draw(int width, int height, Action<nint> paint)
    {
        byte[] pixels = new byte[checked(width * height * 4)];
        nint colors = CGColorSpaceCreateWithName(Constant("kCGColorSpaceSRGB", "CoreGraphics"));
        fixed (byte* data = pixels)
        {
            // Alpha first and multiplied, as little-endian numbers: blue, green, red, alpha in memory.
            nint context = CGBitmapContextCreate(data, width, height, 8, width * 4, colors, 2 | 2 << 12);
            Release(colors);
            if (context == 0) return null;
            try { paint(context); }
            finally { Release(context); }
        }
        return new Pixels(width, height, pixels);
    }

    /// <summary>The image stays with its owner. It is only made smaller, never larger.</summary>
    internal static Pixels? ToPixels(nint image, int size)
    {
        if (image == 0) return null;
        double width = CGImageGetWidth(image), height = CGImageGetHeight(image), scale = Math.Min(1, size / Math.Max(width, height));
        int w = Math.Max(1, (int)Math.Round(width * scale)), h = Math.Max(1, (int)Math.Round(height * scale));
        return Draw(w, h, context => CGContextDrawImage(context, new Area(0, 0, w, h), image));
    }

    // For videos. A result of more than 16 bytes comes back in another way on Intel, and has a function of its own there.

    /// <summary>CMTime: Value / Scale seconds.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Time(long Value, int Scale, uint Flags, long Epoch)
    {
        internal static Time At(TimeSpan time) => new(time.Ticks, (int)TimeSpan.TicksPerSecond, 1, 0);
        /// <summary>null when it is unknown or without end.</summary>
        internal TimeSpan? Span => (Flags & 0b11101) == 1 && Scale > 0 ? TimeSpan.FromSeconds((double)Value / Scale) : null;
    }

    [StructLayout(LayoutKind.Sequential)] internal readonly record struct Transform(double A, double B, double C, double D, double X, double Y);

    [DllImport(Runtime, EntryPoint = "objc_msgSend")] private static extern Time TimeArm(nint target, nint selector);
    [DllImport(Runtime, EntryPoint = "objc_msgSend_stret")] private static extern Time TimeIntel(nint target, nint selector);
    [DllImport(Runtime, EntryPoint = "objc_msgSend")] private static extern Transform TransformArm(nint target, nint selector);
    [DllImport(Runtime, EntryPoint = "objc_msgSend_stret")] private static extern Transform TransformIntel(nint target, nint selector);
    [DllImport(Runtime, EntryPoint = "objc_msgSend")] private static extern Extent ExtentOf(nint target, nint selector);
    [DllImport(Runtime, EntryPoint = "objc_msgSend")] private static extern float FloatOf(nint target, nint selector);
    [DllImport(Runtime, EntryPoint = "objc_msgSend")] private static extern void PutFloat(nint target, nint selector, float value);
    [DllImport(Runtime, EntryPoint = "objc_msgSend")] private static extern byte IsAt(nint target, nint selector, Time time);
    [DllImport(Runtime, EntryPoint = "objc_msgSend")] private static extern nint GetAt(nint target, nint selector, Time time, Time* shownAt);
    [DllImport(Runtime, EntryPoint = "objc_msgSend")] private static extern void GoTo(nint target, nint selector, Time time, Time before, Time after);
    [DllImport(Runtime, EntryPoint = "objc_msgSend")] private static extern void GoTo(nint target, nint selector, Time time, Time before, Time after, nint block);

    private static readonly bool IsIntel = RuntimeInformation.ProcessArchitecture == Architecture.X64;

    internal static Time GetTime(nint target, string selector) => IsIntel ? TimeIntel(target, Selector(selector)) : TimeArm(target, Selector(selector));
    internal static Transform GetTransform(nint target, string selector) => IsIntel ? TransformIntel(target, Selector(selector)) : TransformArm(target, Selector(selector));
    internal static Extent GetExtent(nint target, string selector) => ExtentOf(target, Selector(selector));
    internal static float GetFloat(nint target, string selector) => FloatOf(target, Selector(selector));
    internal static void SendFloat(nint target, string selector, float value) => PutFloat(target, Selector(selector), value);
    internal static bool HasPicture(nint output, Time time) => IsAt(output, Selector("hasNewPixelBufferForItemTime:"), time) != 0;
    /// <summary>The caller releases it.</summary>
    internal static nint CopyPicture(nint output, Time time) => GetAt(output, Selector("copyPixelBufferForItemTime:itemTimeForDisplay:"), time, null);

    /// <summary>To exactly there. The block is told when it arrived, or that another jump came first.</summary>
    internal static void Seek(nint player, Time time, nint block = 0)
    {
        var none = Time.At(TimeSpan.Zero);
        if (block == 0) GoTo(player, Selector("seekToTime:toleranceBefore:toleranceAfter:"), time, none, none);
        else GoTo(player, Selector("seekToTime:toleranceBefore:toleranceAfter:completionHandler:"), time, none, none, block);
    }

    // Functions that a framework calls back. https://clang.llvm.org/docs/Block-ABI-Apple.html

    [StructLayout(LayoutKind.Sequential)]
    private struct Block { public nint Class; public int Flags, Reserved; public nint Invoke; public BlockAbout* About; public nint Work; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BlockAbout { public nuint Reserved, Size; }

    private static readonly Lazy<(nint Class, nint About)> BlockParts = new(() =>
    {
        var about = (BlockAbout*)NativeMemory.AllocZeroed((nuint)sizeof(BlockAbout));
        about->Size = (nuint)sizeof(Block);
        return (NativeLibrary.GetExport(NativeLibrary.Load("/usr/lib/libSystem.B.dylib"), "_NSConcreteStackBlock"), (nint)about);
    });

    /// <summary>
    /// Makes a call with a block of two objects that is called exactly once. It is on the stack, as the compiler would do it: whoever
    /// wants to call it later makes a copy of its own.
    /// </summary>
    internal static void WithBlock(Action<nint, nint> work, Action<nint> call)
    {
        var block = new Block
        {
            Class = BlockParts.Value.Class,
            Invoke = (nint)(delegate* unmanaged<Block*, nint, nint, void>)&Answer,
            About = (BlockAbout*)BlockParts.Value.About,
            Work = GCHandle.ToIntPtr(GCHandle.Alloc(work)),
        };
        call((nint)(&block));
    }

    /// <summary>A block that can be called any number of times, also by many at once. It stays for good: nobody tells when the last call was.</summary>
    internal static nint KeptBlock(Action<nint, nint> work)
    {
        var block = (Block*)NativeMemory.AllocZeroed((nuint)sizeof(Block));
        *block = new Block
        {
            Class = NativeLibrary.GetExport(NativeLibrary.Load("/usr/lib/libSystem.B.dylib"), "_NSConcreteGlobalBlock"),
            Flags = 1 << 28, // global: it is not copied and not counted
            Invoke = (nint)(delegate* unmanaged<Block*, nint, nint, void>)&AnswerAgain,
            About = (BlockAbout*)BlockParts.Value.About,
            Work = GCHandle.ToIntPtr(GCHandle.Alloc(work)),
        };
        return (nint)block;
    }

    [UnmanagedCallersOnly]
    private static void AnswerAgain(Block* block, nint a, nint b) => Quiet.Try(() => ((Action<nint, nint>)GCHandle.FromIntPtr(block->Work).Target!)(a, b));

    [UnmanagedCallersOnly]
    private static void Answer(Block* block, nint a, nint b)
    {
        var handle = GCHandle.FromIntPtr(block->Work);
        var work = (Action<nint, nint>)handle.Target!;
        handle.Free();
        // An exception must not go through code that is not ours.
        Quiet.Try(() => work(a, b));
    }
}
