using System.Diagnostics;
using System.Runtime.InteropServices;

namespace OddExplorer.Shell.Tests;

/// <summary>The entries of other apps are only loaded and listed here, never invoked. What is invoked is a menu made for the test.</summary>
[Collection("Menu")]
public class MenuTests(ITestOutputHelper output) : IDisposable
{
    public void Dispose()
    {
        if (!OperatingSystem.IsWindows()) return;
        WindowsMenu.Forget();
        (WindowsMenu.WholeLimit, WindowsMenu.OneLimit) = (TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(3));
    }

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

    [Fact]
    public async Task FilesHaveTheEntriesOfTheSystemAndOfOtherApps()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows");
        // This is about the whole menu. A busy computer took more than the four seconds after which it is put together from its parts.
        WindowsMenu.WholeLimit = TimeSpan.FromSeconds(15);
        using var files = new TestFiles();
        string text = files.Text("a.txt"), other = files.Text(Path.Combine("deeper", "b.txt")), folder = Path.Combine(files.Folder, "deeper");
        foreach (var (name, paths, background) in new (string, string[], string?)[]
                 { ("one file", [text], null), ("the same again", [text], null), ("two folders apart", [text, other], null), ("a folder", [folder], null), ("the empty space", [], folder), ("a drive", [Path.GetPathRoot(files.Folder)!], null) })
        {
            var watch = Stopwatch.StartNew();
            using var session = await SystemMenu.OpenAsync(paths, background, false, default).WaitAsync(Limit);
            output.WriteLine($"--- {name}: {watch.ElapsedMilliseconds} ms");
            Assert.NotNull(session);
            if (name != "the same again") foreach (var entry in session.Entries) output.WriteLine(Describe(entry));
            Assert.Contains(session.Entries, entry => entry.Verb == "properties");
            if (paths.Length > 0) Assert.Contains(session.Entries, entry => entry.Verb == "copy");
            Assert.All(session.Entries, entry => Assert.Equal(entry.IsSeparator, entry.Text.Length == 0));
            Assert.DoesNotContain(session.Entries, entry => entry.Text.Contains('&') && !entry.Text.Contains(" & "));
            TestFiles.Keep("menu-" + name.Replace(' ', '-'), session.Entries.Select(entry => entry.Icon));
        }
    }

    [Fact]
    public async Task SubmenusAreLoadedWhenAsked()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows");
        using var files = new TestFiles();
        using var session = await SystemMenu.OpenAsync([], files.Folder, true, default).WaitAsync(Limit);
        Assert.NotNull(session);
        var parents = session.Entries.Where(entry => entry.HasChildren).ToArray();
        Assert.NotEmpty(parents);
        foreach (var parent in parents)
        {
            var watch = Stopwatch.StartNew();
            // On a busy computer the first look can come too early.
            for (int i = 0; i < 3 && parent.Children.Count == 0; i++) await Task.Delay(100);
            output.WriteLine($"{parent.Text}: {string.Join(", ", parent.Children.Select(child => child.Text))} ({watch.ElapsedMilliseconds} ms)");
        }
        Assert.Contains(parents, parent => parent.Children.Count > 0);
    }

    [Fact]
    public async Task EveryExtensionAloneAlsoGivesAMenu()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows");
        using var files = new TestFiles();
        string text = files.Text("a.txt");
        var parts = MenuSources.Of([text], null);
        Assert.NotEmpty(parts);
        // As if the shell itself hung: then the extensions are asked one by one.
        WindowsMenu.WholeLimit = TimeSpan.FromSeconds(0.5);
        var hangs = new WindowsMenu.Source("", () => { Thread.Sleep(2000); return default; });
        var watch = Stopwatch.StartNew();
        using var session = await WindowsMenu.OpenAsync(hangs, () => parts, () => MenuSources.PlainEntries([text], null, false), files.Folder, true, false, default).WaitAsync(Limit);
        output.WriteLine($"{parts.Count} extensions, {watch.ElapsedMilliseconds} ms, slow: {string.Join(", ", parts.Where(part => WindowsMenu.IsSlow(part.Name)).Select(part => part.Name))}");
        foreach (var entry in session?.Entries ?? []) output.WriteLine(Describe(entry));
        Assert.NotNull(session);
    }

    [Fact]
    public async Task NothingForWhatIsGone()
    {
        using var files = new TestFiles();
        Assert.Null(await SystemMenu.OpenAsync([Path.Combine(files.Folder, "gone.txt")], null, false, default).WaitAsync(Limit));
        Assert.Null(await SystemMenu.OpenAsync([], Path.Combine(files.Folder, "gone"), false, default).WaitAsync(Limit));
        Assert.Null(await SystemMenu.OpenAsync([], null, false, default).WaitAsync(Limit));
        Assert.Null(await SystemMenu.OpenAsync([files.Text("a.txt")], null, false, new CancellationToken(true)).WaitAsync(Limit));
    }

    [Fact]
    public async Task AnEntryIsReadAndInvokedOnItsThread()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows");
        var menu = new PretendMenu();
        var session = await Open(menu);
        Assert.NotNull(session);
        output.WriteLine(string.Join(Environment.NewLine, session.Entries.Select(Describe)));
        TestFiles.Keep("menu-pretend", session.Entries.Select(entry => entry.Icon));
        Assert.Equal(["Pack & go", "", "Ticked", "Drawn by itself", "More"], session.Entries.Select(entry => entry.Text));
        var pack = session.Entries[0];
        Assert.Equal("pack", pack.Verb);
        Assert.True(pack is { IsDefault: true, IsEnabled: true, HasChildren: false, Icon: { Width: 16, Height: 16 } });
        // Drawn by the extension: orange, 12 x 12, to the left of its place.
        Assert.Equal((0, 128, 255, 255), TestFiles.At(pack.Icon!, .5, .5));
        Assert.Equal(0, pack.Icon!.Bgra[3]);
        Assert.True(session.Entries[2] is { IsChecked: true, IsEnabled: false, Verb: null });
        Assert.Equal(["Later", "Even later"], session.Entries[4].Children.Select(child => child.Text));

        pack.Invoke(0, 12, 34);
        session.Entries[4].Children[1].Invoke(0, 5, 6);
        session.Dispose();
        await Task.WhenAny(menu.InvokedTwice.Task, Task.Delay(5000));
        Assert.Equal([(0, 12, 34, @"C:\here"), (4, 5, 6, @"C:\here")], menu.Invoked);
        Assert.Single(menu.Threads);
        pack.Invoke(0, 0, 0);
        await Task.Delay(100);
        Assert.Equal(2, menu.Invoked.Count);
    }

    [Fact]
    public async Task WhatHangsIsLeftOutAndRemembered()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows");
        WindowsMenu.WholeLimit = WindowsMenu.OneLimit = TimeSpan.FromSeconds(1.5);
        string slow = Guid.NewGuid().ToString("B"), good = Guid.NewGuid().ToString("B");
        int asked = 0;
        WindowsMenu.Source[] parts =
        [
            new(slow, () => { asked++; Thread.Sleep(5000); return default; }),
            new("broken", () => throw new InvalidOperationException()),
            new(good, () => new PretendMenu().Pointer()),
        ];
        var hangs = new WindowsMenu.Source("", () => { Thread.Sleep(5000); return default; });
        for (int i = 0; i < 2; i++)
        {
            var watch = Stopwatch.StartNew();
            using var session = await WindowsMenu.OpenAsync(hangs, () => parts, () => [], null, true, false, default).WaitAsync(Limit);
            output.WriteLine($"{watch.ElapsedMilliseconds} ms");
            Assert.Contains(session!.Entries, entry => entry.Text == "Pack & go");
            Assert.True(WindowsMenu.IsSlow(slow));
            Assert.False(WindowsMenu.IsSlow(good));
            // The second time nobody waits for it any longer.
            Assert.True(watch.ElapsedMilliseconds < (i == 0 ? 4500 : 1000));
        }
        Assert.Equal(1, asked);
    }

    [Fact]
    public async Task TheSystemsCopyWorksForFilesOfTwoFolders()
    {
        // It replaces what is on the clipboard.
        Assert.SkipUnless(OperatingSystem.IsWindows() && TestFiles.OnDesktop, TestFiles.DesktopOnly);
        using var files = new TestFiles();
        string a = files.Text("a.txt"), b = files.Text(Path.Combine("deeper", "b.txt"));
        using (var session = await SystemMenu.OpenAsync([a, b], null, false, default).WaitAsync(Limit))
            session!.Entries.First(entry => entry.Verb == "copy").Invoke(0, 0, 0);
        // The system does it in its own time, and another program may have the clipboard open just then.
        var read = new ShellThreads("Clipboard", 1, Limit).Run(() =>
        {
            Assert.True(Win.OleInitialize(0) >= 0);
            IReadOnlyList<string>? paths = null;
            for (int i = 0; i < 40 && paths is not { Count: 2 }; i++)
            {
                Thread.Sleep(250);
                using var data = WindowsClipboard.Current();
                paths = FileClipboardFormats.Read(name => WindowsClipboard.Get(data, name))?.Paths;
            }

            return paths;
        });
        Assert.Equal([a, b], read);
    }

    [Theory, InlineData("&Open\tEnter", "Open"), InlineData("開く(&O)", "開く"), InlineData("A && B", "A & B"), InlineData("", "")]
    public void TextsAreClean(string text, string clean)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows");
        Assert.Equal(clean, MenuPart.Clean(text));
    }

    private static Task<MenuSession?> Open(PretendMenu menu) =>
        WindowsMenu.OpenAsync(new WindowsMenu.Source("", menu.Pointer), () => [], () => [], @"C:\here", true, false, default).WaitAsync(Limit);

    private static string Describe(MenuEntry entry) => entry.IsSeparator ? "  -----" :
        $"  {entry.Text}  [{entry.Verb}]{(entry.Icon is { } icon ? $" icon {icon.Width}x{icon.Height}" : "")}{(entry.HasChildren ? " >" : "")}{(entry.IsDefault ? " default" : "")}{(entry.IsEnabled ? "" : " off")}{(entry.IsChecked ? " ticked" : "")}";
}

[ComImport, Guid("bcfce0a0-ec17-11d0-8d10-00a0c90f2719"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal unsafe interface IContextMenu3
{
    [PreserveSig] int QueryContextMenu(nint menu, uint index, uint first, uint last, uint flags);
    [PreserveSig] int InvokeCommand(byte* info);
    [PreserveSig] int GetCommandString(nuint command, uint kind, uint* reserved, char* name, uint length);
    [PreserveSig] int HandleMenuMsg(uint message, nint w, nint l);
    [PreserveSig] int HandleMenuMsg2(uint message, nint w, nint l, nint* result);
}

/// <summary>An extension as they are: it draws its own pictures, fills its submenu late, and has an entry without a text.</summary>
[ComVisible(true)]
internal sealed unsafe class PretendMenu : IContextMenu3
{
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern bool AppendMenuW(nint menu, uint flags, nint id, string? text);
    [DllImport("user32")] private static extern bool AppendMenuW(nint menu, uint flags, nint id, nint data);
    [DllImport("user32")] private static extern nint CreatePopupMenu();
    [DllImport("user32")] private static extern bool SetMenuDefaultItem(nint menu, uint item, uint byPosition);
    [DllImport("user32")] private static extern bool SetMenuItemInfoW(nint menu, uint item, bool byPosition, byte* info);
    [DllImport("user32")] private static extern int FillRect(nint dc, int* rectangle, nint brush);
    [DllImport("gdi32")] private static extern nint CreateSolidBrush(uint color);
    [DllImport("gdi32")] private static extern bool DeleteObject(nint item);

    internal readonly List<(int Command, int X, int Y, string? Folder)> Invoked = [];
    internal readonly HashSet<int> Threads = [];
    internal readonly TaskCompletionSource InvokedTwice = new();
    private nint _late;
    private uint _first;

    // The first functions of this interface are those of IContextMenu, so the same pointer serves as that.
    internal Com Pointer() => new(Marshal.GetComInterfaceForObject<PretendMenu, IContextMenu3>(this));


    public int QueryContextMenu(nint menu, uint index, uint first, uint last, uint flags)
    {
        Threads.Add(Environment.CurrentManagedThreadId);
        _first = first;
        AppendMenuW(menu, 0, (nint)first, "&Pack && go\tCtrl+P");
        // MENUITEMINFO with only "the picture is drawn by me" in it.
        byte* info = stackalloc byte[80];
        new Span<byte>(info, 80).Clear();
        *(uint*)info = 80;
        *(uint*)(info + 4) = 0x80;
        *(nint*)(info + 72) = -1;
        SetMenuItemInfoW(menu, 0, true, info);
        SetMenuDefaultItem(menu, 0, 1);
        AppendMenuW(menu, 0x800, 0, null);
        AppendMenuW(menu, 0x800, 0, null);
        AppendMenuW(menu, 0x8 | 0x1, (nint)first + 1, "Ticked");
        AppendMenuW(menu, 0x100, (nint)first + 2, 0);
        AppendMenuW(menu, 0x10, _late = CreatePopupMenu(), "&More");
        AppendMenuW(menu, 0x800, 0, null);
        return 5;
    }

    public int InvokeCommand(byte* info)
    {
        Threads.Add(Environment.CurrentManagedThreadId);
        // CMINVOKECOMMANDINFOEX on 64 bits.
        Invoked.Add(((int)*(nint*)(info + 16), *(int*)(info + 96), *(int*)(info + 100), Marshal.PtrToStringUni(*(nint*)(info + 80))));
        if (Invoked.Count == 2) InvokedTwice.TrySetResult();
        return 0;
    }

    public int GetCommandString(nuint command, uint kind, uint* reserved, char* name, uint length)
    {
        string? text = (command, kind) switch { (0, 4) => "Pack", (2, 5) => "Drawn by itself", _ => null };
        if (text is null) return unchecked((int)0x80070057);
        (text + '\0').CopyTo(new Span<char>(name, (int)length));
        return 0;
    }

    public int HandleMenuMsg(uint message, nint w, nint l) => HandleMenuMsg2(message, w, l, null);

    public int HandleMenuMsg2(uint message, nint w, nint l, nint* result)
    {
        Threads.Add(Environment.CurrentManagedThreadId);
        if (message == 0x117 && w == _late)
        {
            AppendMenuW(_late, 0, (nint)_first + 3, "Later");
            AppendMenuW(_late, 0, (nint)_first + 4, "Even later");
        }
        else if (message == 0x2C) (((uint*)l)[3], ((uint*)l)[4]) = (18, 16);
        else if (message == 0x2B)
        {
            // DRAWITEMSTRUCT on 64 bits: the device at 32, the rectangle at 40.
            byte* draw = (byte*)l;
            int left = *(int*)(draw + 40) - 16;
            int* place = stackalloc int[] { left, 2, left + 12, 14 };
            nint brush = CreateSolidBrush(0x0080FF);
            FillRect(*(nint*)(draw + 32), place, brush);
            DeleteObject(brush);
        }
        return 0;
    }
}
