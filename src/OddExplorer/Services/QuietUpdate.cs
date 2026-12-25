using System.Globalization;
using Velopack;
using Velopack.Locators;

namespace OddExplorer.Services;

/// <summary>"oddexplorer update" while the app is closed: it gets the newest version without a window, and says what is wrong in words.</summary>
internal static class QuietUpdate
{
    /// <summary>"OddExplorer --update 1234", with the number of the process that is waited for before anything is replaced.</summary>
    /// <returns>The exit code. Null: that is not what it was started for.</returns>
    public static int? Run(string[] arguments)
    {
        if (arguments is not ["--update", var typed] || !uint.TryParse(typed, NumberStyles.None, CultureInfo.InvariantCulture, out uint waitsFor))
            return null;
        try
        {
            if (!Updater.CanInstall)
                return Say("This copy can't replace itself. Get the newest version from https://jasperdevs.github.io/odd-explorer/.");
            return Task.Run(() => InstallAsync(waitsFor)).GetAwaiter().GetResult() ? 0 : Say("There is nothing newer.");
        }
        catch (Exception ex)
        {
            AppDiagnostics.LogError("update.quiet", ex);
            return Say(ex is TimeoutException or OperationCanceledException ? "GitHub does not answer." : ex.Message);
        }

        static int Say(string why)
        {
            Console.Error.WriteLine(why);
            return 1;
        }
    }

    private static async Task<bool> InstallAsync(uint waitsFor)
    {
        var manager = Updater.Manager();
        var update = await manager.CheckForUpdatesAsync().WaitAsync(Updater.Patience).ConfigureAwait(false);
        if (update is null)
            return false;
        using var stalled = new CancellationTokenSource(Updater.Patience);
        await manager.DownloadUpdatesAsync(update, _ => stalled.CancelAfter(Updater.Patience), stalled.Token).ConfigureAwait(false);
        // The command is in the folder that is replaced, so it has to end first. This process ends before it.
        UpdateExe.Apply(VelopackLocator.Current, update.TargetFullRelease, silent: true, waitsFor, restart: false);
        return true;
    }
}
