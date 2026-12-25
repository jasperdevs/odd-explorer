using System.Windows;
using OddExplorer.Services;
using OddSnap.Services;
using OddSnap.UI;
using Desktop = OddSnap.Toolkit.Desktop;

namespace OddExplorer;

public partial class App
{
    /// <summary>The resources of the app take some of theirs from the look of the system, so that comes first.</summary>
    static partial void PrepareSystem()
    {
        // On a new account the folder for settings may not be there yet, and then .NET gives no path for it at all.
        Directory.CreateDirectory(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify));
        try
        {
            Desktop.Current = OddSnap.Platform.Systems.Open();
            if (OperatingSystem.IsMacOS())
                OddSnap.Platform.MacApp.UseDock();
            if (OperatingSystem.IsLinux())
                OddSnap.Platform.Linux.EmptyWindows.Start();
        }
        catch (InvalidOperationException ex)
        {
            // Without a screen there is only the terminal to say it in.
            Console.Error.WriteLine(ex.Message);
            Environment.Exit(1);
        }

        Theme.OnSystemThemeChanged();
        ApplyFluentControlTheme();
    }

    partial void ListenToSystem()
    {
        if (OperatingSystem.IsMacOS())
            OddSnap.Platform.MacApp.Listen(path => Do(AppRequest.Open, path), () => Do(AppRequest.Settings), OpenAbout, () => Do(AppRequest.Quit));
    }

    /// <summary>The controls look like those of the system, in its light or dark mode and its accent.</summary>
    internal static void ApplyFluentControlTheme()
    {
        SystemLook.Apply(Theme.IsDark, Theme.AccentFill);
        if (Current is null)
            return;
        Current.Resources[Look.OutlineKey] = Look.Outline;
        Theme.ApplyTo(Current.Resources);
    }
}
