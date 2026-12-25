using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Film;

internal readonly record struct Box(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
}

/// <param name="Shadow">How far the window goes on around what is seen of it.</param>
internal sealed record AppWindow(nint Id, string Title, Box Box, double Scale, int Shadow = 0);

/// <summary>A mouse and a keyboard as the system sees them, and the windows of the app.</summary>
internal abstract class Hands
{
    public int X { get; private set; }
    public int Y { get; private set; }

    /// <summary>Where the mouse was when. It is not in the pictures, so it is drawn into them.</summary>
    public List<(long At, int X, int Y)> Way { get; } = [];

    public void Jump(int x, int y)
    {
        PutMouse(x, y);
        (X, Y) = (x, y);
        Way.Add((Stopwatch.GetTimestamp(), x, y));
    }

    /// <summary>As a hand does it: quickly, and through everything in between.</summary>
    public void Move(int x, int y, int milliseconds = 120)
    {
        var (fromX, fromY) = (X, Y);
        var clock = Stopwatch.StartNew();
        double part;
        do
        {
            Thread.Sleep(8);
            part = Math.Min(1, clock.ElapsedMilliseconds / (double)Math.Max(1, milliseconds));
            double eased = part * part * (3 - 2 * part);
            Jump((int)(fromX + (x - fromX) * eased), (int)(fromY + (y - fromY) * eased));
        }
        while (part < 1);
    }

    protected abstract void PutMouse(int x, int y);
    public abstract void Button(int button, bool down);
    public abstract void Wheel(int notches);
    /// <summary>One key with what is held, as "ctrl+shift+n". The names are those of X.</summary>
    public abstract void Key(string keys);
    public abstract void Hold(string key, bool down);
    public abstract void Letter(char letter);
    public abstract List<AppWindow> Windows();
    public abstract void SetDark(bool dark);
    /// <summary>The window that hears the keys.</summary>
    public abstract nint Focus();

    public void Click(int button = 1)
    {
        Button(button, true);
        Thread.Sleep(20);
        Button(button, false);
    }

    protected static string Run(string program, params string[] arguments)
    {
        var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (string argument in arguments)
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        string said = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return said;
    }
}

internal sealed unsafe class LinuxHands : Hands
{
    // One line to the X server that stays open: a program started for every key takes longer than a quick hand.
    private readonly nint _display = XOpenDisplay(null);

    protected override void PutMouse(int x, int y) => Sent(XTestFakeMotionEvent(_display, -1, x, y, 0));
    public override void Button(int button, bool down) => Sent(XTestFakeButtonEvent(_display, (uint)button, down ? 1 : 0, 0));

    public override void Wheel(int notches)
    {
        for (int i = 0; i < Math.Abs(notches); i++)
        {
            Button(notches > 0 ? 4 : 5, true);
            Button(notches > 0 ? 4 : 5, false);
        }
    }

    public override void Key(string keys)
    {
        string[] all = keys.Split('+');
        foreach (string key in all)
            Hold(key, true);
        foreach (string key in all.Reverse())
            Hold(key, false);
    }

    public override void Hold(string key, bool down) => Press(XKeysymToKeycode(_display, XStringToKeysym(key switch { "ctrl" => "Control_L", "shift" => "Shift_L", "alt" => "Alt_L", _ => key })), down, key);

    public override void Letter(char letter)
    {
        byte code = XKeysymToKeycode(_display, letter); // the plain letters have their own numbers
        bool shift = XkbKeycodeToKeysym(_display, code, 0, 0) != letter;
        if (shift)
            Hold("shift", true);
        Press(code, true, letter.ToString());
        Press(code, false, letter.ToString());
        if (shift)
            Hold("shift", false);
    }

    private void Press(byte code, bool down, string key) => Sent(code == 0 ? throw new ArgumentException(key) : XTestFakeKeyEvent(_display, code, down ? 1 : 0, 0));
    private void Sent(int done) => XFlush(_display);

    public override nint Focus()
    {
        nint window;
        int how;
        XGetInputFocus(_display, &window, &how);
        return window;
    }

    [DllImport("libX11.so.6")] private static extern nint XOpenDisplay(string? name);
    [DllImport("libX11.so.6")] private static extern int XFlush(nint display);
    [DllImport("libX11.so.6")] private static extern int XGetInputFocus(nint display, nint* window, int* how);
    [DllImport("libX11.so.6")] private static extern nint XStringToKeysym(string name);
    [DllImport("libX11.so.6")] private static extern byte XKeysymToKeycode(nint display, nint symbol);
    [DllImport("libX11.so.6")] private static extern nint XkbKeycodeToKeysym(nint display, byte code, uint group, uint level);
    [DllImport("libXtst.so.6")] private static extern int XTestFakeMotionEvent(nint display, int screen, int x, int y, nuint delay);
    [DllImport("libXtst.so.6")] private static extern int XTestFakeButtonEvent(nint display, uint button, int down, nuint delay);
    [DllImport("libXtst.so.6")] private static extern int XTestFakeKeyEvent(nint display, uint code, int down, nuint delay);

    public override List<AppWindow> Windows()
    {
        var found = new List<AppWindow>();
        foreach (var process in Process.GetProcessesByName("OddExplorer"))
        {
            foreach (string id in Run("xdotool", "search", "--onlyvisible", "--pid", $"{process.Id}").Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var facts = Run("xdotool", "getwindowgeometry", "--shell", id).Split('\n').Select(line => line.Split('=')).Where(parts => parts.Length == 2).ToDictionary(parts => parts[0], parts => parts[1]);
                if (!facts.TryGetValue("WIDTH", out string? width) || int.Parse(width) < 2)
                    continue;
                string title = Run("xdotool", "getwindowname", id).Trim();
                // With a compositor the shadow is a part of the window: left, right, top, bottom.
                int[] shadow = [.. Run("xprop", "-id", id, "_GTK_FRAME_EXTENTS").Split('=').ElementAtOrDefault(1)?.Split(',').Select(int.Parse) ?? []];
                if (shadow is not [_, _, _, _])
                    shadow = [0, 0, 0, 0];
                if (found.All(one => one.Id != nint.Parse(id)))
                    found.Add(new AppWindow(nint.Parse(id), title, new Box(int.Parse(facts["X"]) + shadow[0], int.Parse(facts["Y"]) + shadow[2], int.Parse(width) - shadow[0] - shadow[1], int.Parse(facts["HEIGHT"]) - shadow[2] - shadow[3]), 1, shadow[1]));
            }
        }

        return found;
    }

    // tools/film/portal.py stands in for the desktop and reads this file.
    public override void SetDark(bool dark) => File.WriteAllText(Path.Combine(Path.GetTempPath(), "film-scheme"), dark ? "1" : "2");
}

internal sealed unsafe class WindowsHands : Hands
{
    public override nint Focus() => GetForegroundWindow();

    private const uint KeyUp = 2, Unicode = 4, Scan = 8, Extended = 1;

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct Input
    {
        [FieldOffset(0)] public uint Kind;
        [FieldOffset(8)] public int X;
        [FieldOffset(12)] public int Y;
        [FieldOffset(16)] public int Wheel;
        [FieldOffset(20)] public uint MouseHow;
        [FieldOffset(8)] public ushort Key;
        [FieldOffset(10)] public ushort Code;
        [FieldOffset(12)] public uint KeyHow;
    }

    private static void Send(Input input)
    {
        if (SendInput(1, &input, sizeof(Input)) != 1)
            throw new InvalidOperationException($"SendInput did not work ({Marshal.GetLastPInvokeError()}).");
    }

    protected override void PutMouse(int x, int y)
    {
        double width = GetSystemMetrics(0), height = GetSystemMetrics(1);
        Send(new Input { X = (int)Math.Ceiling(x * 65536 / width), Y = (int)Math.Ceiling(y * 65536 / height), MouseHow = 0x8001 });
    }

    public override void Button(int button, bool down) => Send(new Input { MouseHow = button switch { 1 => down ? 2u : 4u, 2 => down ? 0x20u : 0x40u, _ => down ? 8u : 0x10u } });
    public override void Wheel(int notches) => Send(new Input { MouseHow = 0x800, Wheel = notches * 120 });

    public override void Key(string keys)
    {
        string[] all = keys.Split('+');
        foreach (string key in all)
            Hold(key, true);
        foreach (string key in all.Reverse())
            Hold(key, false);
    }

    public override void Hold(string key, bool down)
    {
        ushort code = key switch
        {
            "ctrl" => 0x11, "shift" => 0x10, "alt" => 0x12, "Return" => 0x0D, "space" => 0x20, "Escape" => 0x1B, "Tab" => 9, "BackSpace" => 8, "Delete" => 0x2E,
            "Up" => 0x26, "Down" => 0x28, "Left" => 0x25, "Right" => 0x27, "Home" => 0x24, "End" => 0x23, "Page_Up" => 0x21, "Page_Down" => 0x22, "comma" => 0xBC,
            "plus" => 0xBB, "minus" => 0xBD, "Insert" => 0x2D, "Menu" => 0x5D, "Super_L" => 0x5B,
            ['F', '1', >= '0' and <= '2'] => (ushort)(0x79 + key[2] - '0'),
            ['F', >= '1' and <= '9'] => (ushort)(0x70 + key[1] - '1'),
            [>= 'a' and <= 'z'] => (ushort)(key[0] - 32),
            [>= '0' and <= '9'] => key[0],
            _ => throw new ArgumentException(key)
        };
        bool far = code is >= 0x21 and <= 0x28 or 0x2D or 0x2E or 0x5B or 0x5D;
        Send(new Input { Kind = 1, Key = code, Code = (ushort)MapVirtualKeyW(code, 0), KeyHow = (down ? 0 : KeyUp) | (far ? Extended : 0) });
    }

    public override void Letter(char letter)
    {
        short key = VkKeyScanW(letter);
        if (key == -1)
        {
            Send(new Input { Kind = 1, Code = letter, KeyHow = Unicode });
            Send(new Input { Kind = 1, Code = letter, KeyHow = Unicode | KeyUp });
            return;
        }

        bool shift = (key & 0x100) != 0;
        ushort code = (ushort)(key & 0xFF);
        if (shift)
            Hold("shift", true);
        Send(new Input { Kind = 1, Key = code, Code = (ushort)MapVirtualKeyW(code, 0) });
        Send(new Input { Kind = 1, Key = code, Code = (ushort)MapVirtualKeyW(code, 0), KeyHow = KeyUp });
        if (shift)
            Hold("shift", false);
    }

    public override List<AppWindow> Windows()
    {
        var ids = Process.GetProcessesByName("OddExplorer").Select(process => (uint)process.Id).ToHashSet();
        var found = new List<AppWindow>();
        EnumWindows((window, _) =>
        {
            uint process;
            GetWindowThreadProcessId(window, &process);
            if (!ids.Contains(process) || IsWindowVisible(window) == 0)
                return 1;
            int* box = stackalloc int[4];
            if (DwmGetWindowAttribute(window, 9, box, 16) != 0) // without the shadow around it
                GetWindowRect(window, box);
            var text = stackalloc char[300];
            int length = GetWindowTextW(window, text, 300);
            if (box[2] - box[0] > 2)
                found.Add(new AppWindow(window, new string(text, 0, length), new Box(box[0], box[1], box[2] - box[0], box[3] - box[1]), GetDpiForWindow(window) / 96.0));
            return 1;
        }, 0);
        return found;
    }

    public override void SetDark(bool dark)
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        key.SetValue("AppsUseLightTheme", dark ? 0 : 1, Microsoft.Win32.RegistryValueKind.DWord);
        key.SetValue("SystemUsesLightTheme", dark ? 0 : 1, Microsoft.Win32.RegistryValueKind.DWord);
        // As Settings does it: every window hears it.
        fixed (char* what = "ImmersiveColorSet")
            SendMessageTimeoutW(0xFFFF, 0x1A, 0, what, 2, 5000, null);
    }

    /// <summary>A larger screen, and larger letters on it. What did not work is said.</summary>
    public static void Prepare(int width, int height, int percent)
    {
        SetProcessDpiAwarenessContext(-4);
        byte* mode = stackalloc byte[220]; // DEVMODEW
        var sizes = new List<string>();
        bool exists = false;
        for (uint i = 0; ; i++)
        {
            new Span<byte>(mode, 220).Clear();
            *(ushort*)(mode + 68) = 220;
            if (EnumDisplaySettingsW(null, i, mode) == 0)
                break;
            var (w, h) = (*(int*)(mode + 172), *(int*)(mode + 176));
            exists |= w == width && h == height;
            sizes.Add($"{w}x{h}");
        }

        Console.WriteLine("Sizes of the screen: " + string.Join(" ", sizes.Distinct()));
        if (exists)
        {
            new Span<byte>(mode, 220).Clear();
            *(ushort*)(mode + 68) = 220;
            *(uint*)(mode + 72) = 0x180000; // width and height
            (*(int*)(mode + 172), *(int*)(mode + 176)) = (width, height);
            Console.WriteLine($"Setting {width}x{height}: {ChangeDisplaySettingsW(mode, 0)}"); // 0 is good
            Thread.Sleep(2000);
        }

        if (percent != 100)
        {
            int steps = percent switch { 125 => 1, 150 => 2, 175 => 3, _ => 4 };
            int done = SystemParametersInfoW(0x9F, unchecked((uint)steps), null, 1); // what the slider in Settings does
            Console.WriteLine($"Setting {percent} %: {done}");
            Thread.Sleep(3000);
        }

        SystemParametersInfoW(0x25, 1, null, 0); // a window that is made larger shows itself, not only a frame: a server leaves that out
        // The window with the log of the runner lies behind everything and blinks.
        EnumWindows((window, _) =>
        {
            var text = stackalloc char[2];
            if (IsWindowVisible(window) != 0 && GetWindowTextW(window, text, 2) > 0 && window != GetShellWindow())
                ShowWindow(window, 6);
            return 1;
        }, 0);
        Thread.Sleep(1000);
        Console.WriteLine($"The screen is {GetSystemMetrics(0)}x{GetSystemMetrics(1)} at {GetDpiForSystem()} dpi, for new windows {DpiOfScreen()}");
    }

    private static uint DpiOfScreen()
    {
        uint x = 0, y = 0;
        return GetDpiForMonitor(MonitorFromPoint(0, 1), 0, &x, &y) == 0 ? x : 0;
    }

    private delegate int Found(nint window, nint more);
    [DllImport("user32", SetLastError = true)] private static extern uint SendInput(uint count, Input* inputs, int size);
    [DllImport("user32")] private static extern uint MapVirtualKeyW(uint code, uint how);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern short VkKeyScanW(char letter);
    [DllImport("user32")] private static extern int GetSystemMetrics(int which);
    [DllImport("user32")] private static extern int EnumWindows(Found found, nint more);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint window, uint* process);
    [DllImport("user32")] private static extern int IsWindowVisible(nint window);
    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern int ShowWindow(nint window, int how);
    [DllImport("user32")] private static extern nint GetShellWindow();
    [DllImport("user32")] private static extern int GetWindowRect(nint window, int* box);
    [DllImport("user32")] private static extern int GetWindowTextW(nint window, char* text, int length);
    [DllImport("user32")] private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32")] private static extern uint GetDpiForSystem();
    [DllImport("user32")] private static extern nint MonitorFromPoint(long point, uint how);
    [DllImport("shcore")] private static extern int GetDpiForMonitor(nint monitor, int kind, uint* x, uint* y);
    [DllImport("user32")] private static extern int SetProcessDpiAwarenessContext(nint how);
    [DllImport("dwmapi")] private static extern int DwmGetWindowAttribute(nint window, uint what, void* value, uint size);
    [DllImport("user32")] private static extern nint SendMessageTimeoutW(nint window, uint message, nint first, char* second, uint how, uint milliseconds, nint* result);
    [DllImport("user32")] private static extern int EnumDisplaySettingsW(char* device, uint number, void* mode);
    [DllImport("user32")] private static extern int ChangeDisplaySettingsW(void* mode, uint how);
    [DllImport("user32")] private static extern int SystemParametersInfoW(uint what, uint number, void* value, uint how);
}
