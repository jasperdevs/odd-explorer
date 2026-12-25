using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using OddExplorer.Services;

namespace OddSnap.Platform;

/// <summary>
/// What a program in the Dock has on macOS: its menu next to the apple, a click on its icon, folders that are opened with it, and
/// Quit from anywhere. OddSnap has none of these, because it lives in the menu bar only.
/// </summary>
internal static class MacApp
{
    public static void UseDock()
    {
        var before = System.Windows.HostApp.Platform!;
        System.Windows.HostApp.Platform = builder => before(builder).With(new Avalonia.MacOSPlatformOptions { ShowInDock = true });
    }

    /// <param name="open">Called without a path when the icon in the Dock is clicked and no window is open.</param>
    /// <param name="quit">Quits when nothing speaks against it.</param>
    public static void Listen(Action<string?> open, Action settings, Action about, Action quit)
    {
        var app = Avalonia.Application.Current!;
        if (app.TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime life)
        {
            life.Activated += (_, e) =>
            {
                if (e is FileActivatedEventArgs files)
                {
                    foreach (var file in files.Files)
                    {
                        if (file.Path.IsFile)
                            open(file.Path.LocalPath);
                    }
                }
                else if (e.Kind == ActivationKind.Reopen)
                {
                    open(null);
                }
            };
        }

        var menu = new NativeMenu();
        Add("About OddExplorer", about, null);
        menu.Items.Add(new NativeMenuItemSeparator());
        Add("Settings...", settings, new KeyGesture(Key.OemComma, KeyModifiers.Meta));
        NativeMenu.SetMenu(app, menu);
        AskBeforeQuitting(quit);

        void Add(string text, Action does, KeyGesture? keys)
        {
            var item = new NativeMenuItem(Words.T(text)) { Gesture = keys };
            item.Click += (_, _) => does();
            menu.Items.Add(item);
        }
    }

    /// <summary>Quit in the menu, in the Dock or when the Mac shuts down. Avalonia only tells its own kind of app about it, which this is not.</summary>
    private static void AskBeforeQuitting(Action quit)
    {
        try
        {
            var types = typeof(Avalonia.Application).Assembly.GetTypes();
            var kind = types.First(type => type.Name == "IPlatformLifetimeEventsImpl");
            var locator = AppDomain.CurrentDomain.GetAssemblies().Select(one => one.GetType("Avalonia.AvaloniaLocator")).First(type => type is not null)!;
            object current = locator.GetProperty("Current", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(null)!;
            object? events = current.GetType().GetMethod("GetService", [typeof(Type)])!.Invoke(current, [kind]);
            kind.GetEvent("ShutdownRequested")!.AddEventHandler(events, new EventHandler<ShutdownRequestedEventArgs>((_, e) =>
            {
                e.Cancel = true;
                System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(quit);
            }));
        }
        catch (Exception ex)
        {
            OddSnap.Services.AppDiagnostics.LogError("mac.quit", ex);
        }
    }
}
