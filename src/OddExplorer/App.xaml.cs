using System.Windows;
using OddExplorer.Services;
using OddSnap.Services;
using OddSnap.UI;
using Velopack;

namespace OddExplorer;

public partial class App : Application
{
    [STAThread]
    public static void Main(string[] args)
    {
        var velopack = VelopackApp.Build();
        // Velopack removes its own files. What OddExplorer itself told Windows goes here, so nothing points at a program that is gone.
        if (OperatingSystem.IsWindows())
            velopack.OnBeforeUninstallFastCallback(_ =>
            {
                try { Installation.Forget(); } catch { }
                try { AppStoragePaths.RemoveAll(); } catch { }
            });
        velopack.Run();

        // A place of its own for everything, for tests and for pictures: nothing of the user is read or changed.
        if (Array.IndexOf(args, "--data") is >= 0 and var at && at + 1 < args.Length)
        {
            AppStoragePaths.Override = System.IO.Path.GetFullPath(args[at + 1]);
            args = [.. args[..at], .. args[(at + 2)..]];
        }

        PrepareSystem();
        var app = new App { _arguments = args };
        app.InitializeComponent();
        app.Run();
    }

    /// <summary>Nothing on Windows. Linux and macOS start here what their windows need.</summary>
    static partial void PrepareSystem();

    /// <summary>For tests, which only need its styles: WPF starts the app by itself as soon as the thread handles messages.</summary>
    internal bool OnlyHasResources { get; init; }

    private string[] _arguments = [];

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        if (!OnlyHasResources)
            Begin(_arguments);
    }
}
