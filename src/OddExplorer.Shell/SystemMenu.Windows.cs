using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace OddExplorer.Shell;

/// <summary>
/// The classic context menu. Usually the shell puts it together itself, from all extensions at once. When that hangs, every extension
/// is asked on its own instead, the slow ones are found that way, and they are left out until the app ends.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class WindowsMenu
{
    internal static TimeSpan WholeLimit = TimeSpan.FromSeconds(4), OneLimit = TimeSpan.FromSeconds(3);

    /// <summary>An extension, or something else that fills a menu. Create is called on the menu's thread.</summary>
    internal sealed record Source(string Name, Func<Com> Create);

    private static readonly HashSet<string> Slow = new(StringComparer.OrdinalIgnoreCase);

    internal static bool IsSlow(string name) { lock (Slow) return Slow.Contains(name); }
    private static void Remember(string name) { lock (Slow) Slow.Add(name); }
    internal static void Forget() { lock (Slow) Slow.Clear(); _wholeLate = 0; }
    private static int _wholeLate;

    internal static async Task<MenuSession?> OpenAsync(IReadOnlyList<string> paths, string? background, bool extended, CancellationToken ct)
    {
        string? folder = paths.Count == 0 ? background : Path.GetDirectoryName(paths[0]);
        var whole = paths.Count == 0 ? new Source("", () => MenuSources.Background(background!)) : new Source("", () => Selection.Bind(paths, Selection.ForWindow, Win.ContextMenu));
        return await OpenAsync(whole, () => MenuSources.Of(paths, background), () => MenuSources.PlainEntries(paths, background, extended), folder, paths.Count > 0, extended, ct).ConfigureAwait(false);
    }

    internal static async Task<MenuSession?> OpenAsync(Source whole, Func<IReadOnlyList<Source>> parts, Func<IReadOnlyList<MenuEntry>> plain, string? folder, bool isSelection, bool extended, CancellationToken ct)
    {
        // The shell itself hung twice and nobody in particular was to blame: then it is not asked again.
        bool skipWhole = Volatile.Read(ref _wholeLate) >= 2;
        bool anySlow;
        lock (Slow) anySlow = Slow.Count > 0;
        // Only then does it cost anything to know which extensions there are.
        if (!skipWhole && (!anySlow || !parts().Any(part => IsSlow(part.Name))))
        {
            var (session, isLate) = await LoadAsync(whole, folder, isSelection, extended, WholeLimit, ct).ConfigureAwait(false);
            if (!isLate) return session is null ? null : new MenuSession(session.Entries, session.Close);
            Interlocked.Increment(ref _wholeLate);
        }

        var sessions = new List<MenuPart>();
        var entries = new List<MenuEntry>();
        // All at the same time, each on its own thread: together they take no longer than the slowest.
        var loads = parts().Where(part => !IsSlow(part.Name)).Select(async part =>
        {
            var (session, isLate) = await LoadAsync(part, folder, isSelection, extended, OneLimit, ct).ConfigureAwait(false);
            if (isLate) Remember(part.Name);
            return session;
        }).ToArray();
        foreach (var session in await Task.WhenAll(loads).ConfigureAwait(false))
        {
            if (session is null) continue;
            sessions.Add(session);
            Add(session.Entries);
        }
        Add(Quiet.Try(plain, []));
        var result = new MenuSession(MenuPart.Tidy(entries), () => sessions.ForEach(session => session.Close()));
        if (!ct.IsCancellationRequested && result.Entries.Count > 0) return result;
        result.Dispose();
        return null;

        void Add(IReadOnlyList<MenuEntry> more)
        {
            if (more.Count == 0) return;
            entries.Add(new MenuEntry("") { IsSeparator = true });
            entries.AddRange(more);
        }
    }

    private static async Task<(MenuPart? Session, bool IsLate)> LoadAsync(Source source, string? folder, bool isSelection, bool extended, TimeSpan limit, CancellationToken ct)
    {
        var thread = MenuThread.Free();
        try { return await thread.RunAsync(() => MenuPart.Load(thread, source.Create(), folder, isSelection, extended), limit, late => late.Close(), ct).ConfigureAwait(false); }
        finally { thread.Return(); }
    }
}

/// <summary>One filled menu and the object behind it. Everything but Close and the entries' own functions happens on its thread.</summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe class MenuPart
{
    private const uint First = 1, Last = 0x7FFF;
    private const uint InitPopup = 0x117, DrawItem = 0x2B, MeasureItem = 0x2C;
    private static readonly TimeSpan SubmenuLimit = TimeSpan.FromSeconds(3);

    [StructLayout(LayoutKind.Sequential)]
    private struct ItemInfo
    {
        public uint Size, Mask, Type, State, Id;
        public nint Submenu, Checked, Unchecked, Data, Text;
        public uint TextLength;
        public nint Bitmap;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MeasureInfo { public uint Kind, ControlId, ItemId, Width, Height; public nint Data; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DrawInfo { public uint Kind, ControlId, ItemId, Action, State; public nint Menu, Dc; public int Left, Top, Right, Bottom; public nint Data; }

    [StructLayout(LayoutKind.Sequential)]
    private struct InvokeInfo
    {
        public uint Size, Mask;
        public nint Owner, Verb, Parameters, Folder;
        public int Show;
        public uint HotKey;
        public nint Icon, Title, VerbW, ParametersW, FolderW, TitleW;
        public int X, Y;
    }

    [DllImport("user32")] private static extern nint CreatePopupMenu();
    [DllImport("user32")] private static extern bool DestroyMenu(nint menu);
    [DllImport("user32")] private static extern int GetMenuItemCount(nint menu);
    [DllImport("user32")] private static extern bool GetMenuItemInfoW(nint menu, uint item, bool byPosition, ItemInfo* info);

    private readonly MenuThread _thread;
    private readonly string? _folder;
    private Com _menu, _menu2, _menu3;
    private nint _handle;

    internal IReadOnlyList<MenuEntry> Entries { get; private set; } = [];

    private MenuPart(MenuThread thread, Com menu, string? folder)
    {
        _thread = thread;
        _menu = menu;
        _folder = folder;
        _menu2 = menu.As(Win.ContextMenu2);
        _menu3 = menu.As(Win.ContextMenu3);
        _handle = CreatePopupMenu();
    }

    /// <summary>Takes the object over. null when it has nothing to say.</summary>
    internal static MenuPart? Load(MenuThread thread, Com menu, string? folder, bool isSelection, bool extended)
    {
        if (menu.IsNull) return null;
        var part = new MenuPart(thread, menu, folder);
        // Normal and "can be renamed", for files "this is a menu of items", and what Shift shows.
        uint flags = (isSelection ? 0x80u | 0x10u : 0) | (extended ? 0x100u : 0);
        int result = ((delegate* unmanaged<nint, nint, uint, uint, uint, uint, int>)menu[3])(menu.Pointer, part._handle, 0, First, Last, flags);
        if (result >= 0) part.Entries = Quiet.Try(() => part.Read(part._handle, 0), []);
        if (part.Entries.Count > 0) return part;
        part.Free();
        return null;
    }

    /// <summary>Does one thing that the shell knows by name, with all files at once. On a thread for menus.</summary>
    internal static bool Do(IReadOnlyList<string> paths, string verb, nint owner)
    {
        using var menu = Selection.Bind(paths, Selection.ForWindow, Win.ContextMenu);
        if (menu.IsNull) return false;
        nint handle = CreatePopupMenu(), narrow = Marshal.StringToCoTaskMemAnsi(verb);
        try
        {
            if (((delegate* unmanaged<nint, nint, uint, uint, uint, uint, int>)menu[3])(menu.Pointer, handle, 0, First, Last, 0x80) < 0) return false;
            fixed (char* wide = verb, folder = Path.GetDirectoryName(paths[0]))
            {
                // Wide texts, and not in the background: the menu is gone after this.
                var info = new InvokeInfo { Size = (uint)sizeof(InvokeInfo), Mask = 0x4000 | 0x100, Owner = owner, Verb = narrow, VerbW = (nint)wide, FolderW = (nint)folder, Show = 1 };
                return ((delegate* unmanaged<nint, InvokeInfo*, int>)menu[4])(menu.Pointer, &info) >= 0;
            }
        }
        finally
        {
            Marshal.FreeCoTaskMem(narrow);
            DestroyMenu(handle);
        }
    }

    internal void Close() => _thread.Post(Free);

    private void Free()
    {
        if (_handle != 0) DestroyMenu(_handle);
        _handle = 0;
        _menu3.Dispose();
        _menu2.Dispose();
        _menu.Dispose();
    }

    private IReadOnlyList<MenuEntry> Read(nint menu, int position)
    {
        // Many fill or change their menu only when it is about to be seen.
        Tell(InitPopup, menu, position);
        var entries = new List<MenuEntry>();
        int count = GetMenuItemCount(menu);
        for (uint i = 0; i < count; i++)
            if (Quiet.Try(() => ReadEntry(menu, i), null) is { } entry) entries.Add(entry);
        return Tidy(entries);
    }

    private MenuEntry? ReadEntry(nint menu, uint position)
    {
        const int length = 512;
        char* text = stackalloc char[length];
        text[0] = '\0';
        // Type, state, number, submenu, check marks, data, text, picture.
        var info = new ItemInfo { Size = (uint)sizeof(ItemInfo), Mask = 0x100 | 0x1 | 0x2 | 0x4 | 0x8 | 0x20 | 0x40 | 0x80, Text = (nint)text, TextLength = length };
        if (!GetMenuItemInfoW(menu, position, true, &info)) return null;
        if ((info.Type & 0x800) != 0) return new MenuEntry("") { IsSeparator = true };

        bool isCommand = info.Submenu == 0 && info.Id is >= First and <= Last;
        string? verb = isCommand ? Name(info.Id - First, 4, 0) : null;
        string label = Clean(new string(text));
        // Drawn by the extension itself and without a text: then its description is the best there is.
        if (label.Length == 0) label = isCommand ? Clean(Name(info.Id - First, 5, 1) ?? verb ?? "") : "";
        if (label.Length == 0) return null;

        nint submenu = info.Submenu;
        var copy = info;
        uint command = info.Id - First;
        return new MenuEntry(label, verb?.ToLowerInvariant(), Quiet.Try(() => Picture(menu, copy), null),
            isCommand ? (owner, x, y) => _thread.Post(() => Invoke(command, owner, x, y)) : null,
            submenu != 0 ? Submenu(submenu, (int)position) : null)
        {
            IsEnabled = (info.State & 3) == 0,
            IsChecked = (info.State & 8) != 0,
            IsDefault = (info.State & 0x1000) != 0,
        };
    }

    /// <summary>Asked once, however often somebody looks: many extensions add their entries again each time. null when it is not there yet.</summary>
    private Func<IReadOnlyList<MenuEntry>?> Submenu(nint submenu, int position)
    {
        var loading = new Lazy<Task<IReadOnlyList<MenuEntry>>>(() =>
        {
            var done = new TaskCompletionSource<IReadOnlyList<MenuEntry>>(TaskCreationOptions.RunContinuationsAsynchronously);
            _thread.Post(() => done.TrySetResult(_handle == 0 ? [] : Quiet.Try(() => Read(submenu, position), [])));
            return done.Task;
        });
        return () => loading.Value.Wait(SubmenuLimit) ? loading.Value.Result : null;
    }

    private void Invoke(uint command, nint owner, int x, int y)
    {
        if (_handle == 0) return;
        fixed (char* folder = _folder)
        {
            // Wide texts, a place for dialogs, and it may go on in the background: this thread stays.
            var info = new InvokeInfo { Size = (uint)sizeof(InvokeInfo), Mask = 0x4000 | 0x20000000 | 0x100000, Owner = owner, Verb = (nint)command, VerbW = (nint)command, FolderW = (nint)folder, Show = 1, X = x, Y = y };
            _ = ((delegate* unmanaged<nint, InvokeInfo*, int>)_menu[4])(_menu.Pointer, &info);
        }
    }

    private bool Tell(uint message, nint w, nint l)
    {
        nint result = 0;
        if (!_menu3.IsNull) return ((delegate* unmanaged<nint, uint, nint, nint, nint*, int>)_menu3[7])(_menu3.Pointer, message, w, l, &result) >= 0;
        return !_menu2.IsNull && ((delegate* unmanaged<nint, uint, nint, nint, int>)_menu2[6])(_menu2.Pointer, message, w, l) >= 0;
    }

    /// <summary>What the extension calls the command. Old ones only know the way without Unicode.</summary>
    private string? Name(uint command, uint wide, uint narrow)
    {
        const int length = 512;
        char* buffer = stackalloc char[length];
        new Span<char>(buffer, length).Clear();
        var ask = (delegate* unmanaged<nint, nuint, uint, uint*, void*, uint, int>)_menu[5];
        if (ask(_menu.Pointer, command, wide, null, buffer, length - 1) == 0 && buffer[0] != 0) return new string(buffer);
        new Span<char>(buffer, length).Clear();
        return ask(_menu.Pointer, command, narrow, null, buffer, length - 1) == 0 && *(byte*)buffer != 0 ? Marshal.PtrToStringAnsi((nint)buffer) : null;
    }

    private Pixels? Picture(nint menu, ItemInfo info)
    {
        if (info.Bitmap == -1) return DrawPicture(menu, info);
        // 1 to 11 are signs for "close" and "minimize". Before Vista pictures were check marks.
        if (info.Bitmap is < 0 or > 11) return Win.ReadBitmap(info.Bitmap);
        return info.Bitmap == 0 && info.Unchecked != 0 && Win.ReadBitmap(info.Unchecked) is { Width: >= 12 } mark ? mark : null;
    }

    /// <summary>The extension wants to draw it. Some draw to the left of the place they are given, so there is room on both sides.</summary>
    private Pixels? DrawPicture(nint menu, ItemInfo info)
    {
        const int room = 32;
        var measure = new MeasureInfo { Kind = 1, ItemId = info.Id, Width = 16, Height = 16, Data = info.Data };
        if (!Tell(MeasureItem, 0, (nint)(&measure))) return null;
        int width = Math.Clamp((int)measure.Width, 16, 64), height = Math.Clamp((int)measure.Height, 16, 64);
        var canvas = Win.Draw(width + 2 * room, height, dc =>
        {
            var draw = new DrawInfo { Kind = 1, ItemId = info.Id, Action = 1, Menu = menu, Dc = dc, Left = room, Right = room + width, Bottom = height, Data = info.Data };
            Tell(DrawItem, 0, (nint)(&draw));
        });
        return canvas is null ? null : Crop(canvas);
    }

    /// <summary>What was drawn, in the middle of a square.</summary>
    internal static Pixels? Crop(Pixels canvas)
    {
        int left = canvas.Width, top = canvas.Height, right = -1, bottom = -1;
        for (int y = 0; y < canvas.Height; y++)
            for (int x = 0; x < canvas.Width; x++)
                if (canvas.Bgra[(y * canvas.Width + x) * 4 + 3] != 0)
                    (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x), Math.Max(bottom, y));
        if (right < 0) return null;
        int width = right - left + 1, height = bottom - top + 1, size = Math.Max(16, Math.Max(width, height));
        byte[] pixels = new byte[size * size * 4];
        for (int y = 0; y < height; y++)
            canvas.Bgra.AsSpan(((top + y) * canvas.Width + left) * 4, width * 4).CopyTo(pixels.AsSpan((((size - height) / 2 + y) * size + (size - width) / 2) * 4));
        return new Pixels(size, size, pixels);
    }

    /// <summary>"&amp;Open\tEnter" is "Open", "開く(&amp;O)" is "開く", and "A &amp;&amp; B" is "A &amp; B".</summary>
    internal static string Clean(string text)
    {
        int tab = text.IndexOf('\t');
        if (tab >= 0) text = text[..tab];
        int mark = text.IndexOf("(&", StringComparison.Ordinal);
        if (mark > 0 && mark + 3 < text.Length && text[mark + 3] == ')') text = text.Remove(mark, 4);
        return text.Replace("&&", "\0").Replace("&", "").Replace('\0', '&').Trim();
    }

    /// <summary>No separators at the ends and never two in a row.</summary>
    internal static IReadOnlyList<MenuEntry> Tidy(IReadOnlyList<MenuEntry> entries)
    {
        var tidy = new List<MenuEntry>();
        foreach (var entry in entries)
            if (!entry.IsSeparator || tidy.Count > 0 && !tidy[^1].IsSeparator) tidy.Add(entry);
        if (tidy.Count > 0 && tidy[^1].IsSeparator) tidy.RemoveAt(tidy.Count - 1);
        return tidy;
    }
}
