using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OddSnap.Services;

namespace OddExplorer.Tests;

/// <summary>The one thread that all windows of a program live on.</summary>
internal static class AppThread
{
    private static readonly BlockingCollection<Action> Work = [];

    public const string Name = "Windows";

    static AppThread()
    {
        // Every test that waits for its turn holds one. What the app does beside its windows would wait for them.
        ThreadPool.SetMinThreads(128, 128);
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            foreach (var work in Work.GetConsumingEnumerable())
                work();
        })
        { IsBackground = true, Name = Name };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    public static readonly string[] Looks = ["windows"];

    public static void Run(Action test, int minutes = 3)
    {
        Exception? problem = null;
        using var done = new ManualResetEventSlim();
        Work.Add(() =>
        {
            try
            {
                // Whichever test is the first: no window can be shown without the templates of the app.
                if (System.Windows.Application.Current is null)
                    UseLook(Looks[0], dark: true);
                test();
            }
            catch (Exception ex)
            {
                problem = ex;
            }

            done.Set();
        });
        if (!done.Wait(TimeSpan.FromMinutes(minutes)))
            throw new TimeoutException("The window did not finish. " + WhatIsOpen());
        if (problem is not null)
            ExceptionDispatchInfo.Throw(problem);
    }

    /// <summary>A dialog that nobody answers still says what it is. A thread that waits for something else does not.</summary>
    private static string WhatIsOpen()
    {
        string said = "Its thread is blocked.";
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            var windows = System.Windows.Application.Current.Windows.OfType<System.Windows.Window>().Where(window => window.IsVisible).ToList();
            said = "Open: " + string.Join(", ", windows.Select(window => $"{window.GetType().Name} \"{window.Title}\""));
            // The next tests can go on.
            foreach (var window in windows.Where(window => window.Owner is not null))
                window.Close();
        });
        Thread.Sleep(5000);
        return said;
    }

    public static void Settle() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);

    public static void Wait(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(milliseconds), DispatcherPriority.Background, (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
        Dispatcher.PushFrame(frame);
        timer.Stop();
    }

    public static void Until(Func<bool> done, string what)
    {
        for (int i = 0; !done(); i++)
        {
            if (i == 800)
                throw new TimeoutException(what);
            Wait(25);
        }
    }

    public static void UseLook(string look, bool dark)
    {
        LocalizationService.ApplyCurrentCulture("en");
        PrivateRegistry.UseDark(dark);
        if (System.Windows.Application.Current is null)
        {
            var app = new App { OnlyHasResources = true, ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.InitializeComponent();
        }

        // One of the contrast themes of Windows ("Night sky" is like it). The real switch would change the whole computer.
        if (Environment.GetEnvironmentVariable("ODDEXPLORER_TEST_CONTRAST") == "1")
        {
            static System.Windows.Media.Color C(uint color) => System.Windows.Media.Color.FromRgb((byte)(color >> 16), (byte)(color >> 8), (byte)color);
            OddSnap.Presentation.Theme.ReadContrast = () => new OddSnap.Presentation.ContrastPalette(C(0x000000), C(0xFFFFFF), C(0xD6B4FD), C(0x2B2B2B), C(0x8080FF), C(0xA6A6A6), C(0x000000), C(0xFFEE32));
        }

        OddSnap.Presentation.Theme.OnSystemThemeChanged();
        // Private in the file that is shared with OddSnap.
        typeof(App).GetMethod("ApplyFluentControlTheme", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.Invoke(null, null);
        Settle();
    }

    public static void Type(Window window, string text)
    {
        foreach (char letter in text)
            InputManager.Current.ProcessInput(new TextCompositionEventArgs(Keyboard.PrimaryDevice, new TextComposition(InputManager.Current, Keyboard.FocusedElement ?? FocusManager.GetFocusedElement(window) ?? window, letter.ToString())) { RoutedEvent = TextCompositionManager.TextInputEvent });
        Settle();
    }

    public static void Press(Window window, string key, bool control = false, bool shift = false)
    {
        // Held keys belong to the whole computer, so only keys without them are pressed here.
        if (control || shift)
            throw new NotSupportedException();
        var target = (UIElement?)(Keyboard.FocusedElement ?? FocusManager.GetFocusedElement(window)) ?? window;
        var pressed = new System.Windows.Input.KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, Enum.Parse<Key>(key)) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        target.RaiseEvent(pressed);
        if (!pressed.Handled)
        {
            pressed.RoutedEvent = Keyboard.KeyDownEvent;
            target.RaiseEvent(pressed);
        }

        Settle();
    }

    /// <summary>A key comes up again over this.</summary>
    public static void LetGo(UIElement over, Key key)
    {
        var up = new System.Windows.Input.KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(over)!, 0, key) { RoutedEvent = Keyboard.PreviewKeyUpEvent };
        over.RaiseEvent(up);
        up.RoutedEvent = Keyboard.KeyUpEvent;
        over.RaiseEvent(up);
        Settle();
    }

    /// <summary>What a window looks like now, in the folder of ODDEXPLORER_TEST_PICTURES. Without that, only whether it can be drawn.</summary>
    public static void Save(Window window, string name)
    {
        Settle();
        double scale = Environment.GetEnvironmentVariable("ODDEXPLORER_TEST_SCALE") is { Length: > 0 } wanted ? double.Parse(wanted, System.Globalization.CultureInfo.InvariantCulture) : 1.5;
        var root = (FrameworkElement)VisualTreeHelper.GetChild(window, 0);
        var size = new Size(window.ActualWidth, window.ActualHeight);
        var picture = new RenderTargetBitmap((int)(size.Width * scale), (int)(size.Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        var back = new DrawingVisual();
        using (var drawing = back.RenderOpen())
            drawing.DrawRectangle(window.Background, null, new Rect(size));
        picture.Render(back);
        picture.Render(root);
        if (Environment.GetEnvironmentVariable("ODDEXPLORER_TEST_PICTURES") is not { Length: > 0 } folder)
            return;
        Directory.CreateDirectory(folder);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(picture));
        using var file = File.Create(Path.Combine(folder, name + ".png"));
        png.Save(file);
    }
}
