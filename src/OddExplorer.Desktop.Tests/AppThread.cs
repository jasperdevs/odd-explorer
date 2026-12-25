using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using System.Windows;
using Avalonia.Headless;
using Avalonia.Threading;
using OddSnap.Desktop.Tests;
using OddSnap.Helpers;
using OddSnap.Models;
using OddSnap.Services;
using SkiaSharp;

namespace OddExplorer.Tests;

/// <summary>The one thread that all windows of a program live on. They are only in memory.</summary>
internal static class AppThread
{
    private static readonly BlockingCollection<Action> Work = [];
    public static QuietDesktop Quiet { get; } = new();

    public const string Name = "Windows";

    static AppThread()
    {
        // Every test that waits for its turn holds one. What the app does beside its windows would wait for them.
        ThreadPool.SetMinThreads(128, 128);
        var thread = new Thread(() =>
        {
            HostApp.Platform = builder => builder.UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
            OddSnap.Toolkit.Desktop.Current = Quiet;
            HostApp.PopupsStayInside = true;
            HostApp.Start();
            foreach (var work in Work.GetConsumingEnumerable())
                work();
        })
        { IsBackground = true, Name = Name };
        thread.Start();
    }

    /// <summary>The looks that the pictures are made in: this program draws both systems everywhere.</summary>
    public static readonly string[] Looks = ["linux", "mac"];

    public static void Run(Action test, int minutes = 3)
    {
        Exception? problem = null;
        using var done = new ManualResetEventSlim();
        Work.Add(() =>
        {
            try
            {
                test();
            }
            catch (Exception ex)
            {
                problem = ex;
            }

            done.Set();
        });
        if (!done.Wait(TimeSpan.FromMinutes(minutes)))
            throw new TimeoutException("The window did not finish.");
        if (problem is not null)
            ExceptionDispatchInfo.Throw(problem);
    }

    public static void Settle()
    {
        for (int i = 0; i < 6; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    public static void Wait(int milliseconds)
    {
        var frame = new DispatcherFrame();
        using var end = new Timer(_ => Dispatcher.UIThread.Post(() => frame.Continue = false), null, milliseconds, Timeout.Infinite);
        Dispatcher.UIThread.PushFrame(frame);
        Settle();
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
        bool mac = look == "mac", isNew = System.Windows.Application.Current is null || SystemLook.IsMac != mac;
        if (Environment.GetEnvironmentVariable("ODDEXPLORER_TEST_GLASS") == "1")
            (OddExplorer.Services.Words.OnWindows, OddExplorer.Services.Words.OnMac) = (false, mac);
        SystemLook.IsMac = HotkeyFormatter.IsMacStyle = mac;
        LocalizationService.ForgetLanguages();
        LocalizationService.ApplyCurrentCulture("en");
        Quiet.IsDark = dark;
        if (Environment.GetEnvironmentVariable("ODDEXPLORER_TEST_GLASS") == "1")
            OddExplorer.Explorer.TopOfWindow.HasSidebarPanel = false; // as OddSnap's pictures show it
        Quiet.Glass = mac ? OddSnap.Toolkit.GlassKind.Liquid : OddSnap.Toolkit.GlassKind.None;
        Quiet.Accent = mac ? System.Drawing.Color.FromArgb(0, 122, 255) : System.Drawing.Color.FromArgb(0x35, 0x84, 0xE4);
        if (isNew)
        {
            var app = new App { OnlyHasResources = true };
            OddSnap.Presentation.Theme.OnSystemThemeChanged();
            App.ApplyFluentControlTheme();
            app.InitializeComponent();
        }

        OddSnap.Presentation.Theme.OnSystemThemeChanged();
        App.ApplyFluentControlTheme();
        Settle();
    }

    public static void Type(Window window, string text)
    {
        Avalonia.Controls.TopLevel.GetTopLevel(((ViewSurface)window.Surface!).View)!.KeyTextInput(text);
        Settle();
    }

    public static void Press(Window window, string key, bool control = false, bool shift = false)
    {
        var top = Avalonia.Controls.TopLevel.GetTopLevel(((ViewSurface)window.Surface!).View)!;
        var held = (control ? OperatingSystem.IsMacOS() ? Avalonia.Input.RawInputModifiers.Meta : Avalonia.Input.RawInputModifiers.Control : 0) | (shift ? Avalonia.Input.RawInputModifiers.Shift : 0);
        var physical = Enum.Parse<Avalonia.Input.PhysicalKey>(key switch { "Down" => "ArrowDown", "Up" => "ArrowUp", "Left" => "ArrowLeft", "Right" => "ArrowRight", _ => key });
        top.KeyPressQwerty(physical, held);
        // The key can have closed the window, and then it is let go somewhere else.
        if (window.IsVisible)
            top.KeyReleaseQwerty(physical, held);
        Settle();
    }

    /// <summary>A key comes up again over this.</summary>
    public static void LetGo(UIElement over, System.Windows.Input.Key key)
    {
        var before = new System.Windows.Input.KeyEventArgs(key, false) { RoutedEvent = UIElement.PreviewKeyUpEvent };
        over.RaiseEvent(before);
        over.RaiseEvent(new System.Windows.Input.KeyEventArgs(key, false) { RoutedEvent = UIElement.KeyUpEvent, Handled = before.Handled });
        Settle();
    }

    /// <summary>What a window looks like now, in the folder of ODDEXPLORER_TEST_PICTURES. Without that, only whether it can be drawn.</summary>
    public static void Save(Window window, string name)
    {
        Settle();
        double scale = Environment.GetEnvironmentVariable("ODDEXPLORER_TEST_SCALE") is { Length: > 0 } wanted ? double.Parse(wanted, System.Globalization.CultureInfo.InvariantCulture) : 1.5;
        var surface = window.Surface!;
        var size = surface.Root.RenderSize;
        using var picture = new SKBitmap((int)Math.Ceiling(size.Width * scale), (int)Math.Ceiling(size.Height * scale), SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(picture))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.Scale((float)(scale / surface.Scale));
            // For the pictures of the website the glass is left out, and what is behind the window is put there.
            if (Environment.GetEnvironmentVariable("ODDEXPLORER_TEST_GLASS") == "1")
                System.Windows.Media.Glass.Collect(() => surface.Draw(canvas));
            else
                surface.Draw(canvas);
        }

        if (Environment.GetEnvironmentVariable("ODDEXPLORER_TEST_PICTURES") is not { Length: > 0 } folder)
            return;
        Directory.CreateDirectory(folder);
        using var file = File.Create(Path.Combine(folder, name + ".png"));
        picture.Encode(file, SKEncodedImageFormat.Png, 100);
    }
}
