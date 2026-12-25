using Velopack;
using Velopack.Sources;

namespace OddExplorer.Services;

/// <summary>Gets a newer version from the releases on GitHub and starts it. Checking is UpdateService's part.</summary>
internal static class Updater
{
    internal static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    /// <summary>Only an installed copy can replace itself; a build folder can't.</summary>
    public static bool CanInstall
    {
        get
        {
            try
            {
                return !Installation.IsDevelopmentCopy && Manager().IsInstalled;
            }
            catch (Exception ex)
            {
                AppDiagnostics.LogWarning("update.installed", ex.Message);
                return false;
            }
        }
    }

    internal static UpdateManager Manager() => new(new SimpleWebSource(UpdateService.LatestFilesUrl), new UpdateOptions { ExplicitChannel = UpdateService.GetRuntimeChannel() });

    /// <summary>Downloads it and starts the new version. A slow download is fine; one that stands still for a minute is given up.</summary>
    /// <param name="mayLeave">Asks when files are still being copied. It comes before the updater starts, which would wait for the end of the app for hours.</param>
    /// <param name="startsWith">What the new version is started with.</param>
    /// <returns>False when there is nothing newer, or when it has to wait. Otherwise the app is about to close.</returns>
    public static async Task<bool> InstallAsync(Action<int> progress, Func<bool> mayLeave, Action leave, CancellationToken cancel, params string[] startsWith)
    {
        var manager = Manager();
        var update = await manager.CheckForUpdatesAsync().WaitAsync(Patience, cancel).ConfigureAwait(true);
        if (update is null)
            return false;
        using var stalled = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        stalled.CancelAfter(Patience);
        await manager.DownloadUpdatesAsync(update, percent =>
        {
            try
            {
                stalled.CancelAfter(Patience);
            }
            catch (ObjectDisposedException)
            {
            }

            progress(percent);
        }, stalled.Token).ConfigureAwait(true);
        stalled.Token.ThrowIfCancellationRequested();
        if (!mayLeave())
            return false;
        manager.WaitExitThenApplyUpdates(update, silent: true, restart: true, startsWith);
        leave();
        return true;
    }
}
