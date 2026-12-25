using Odd.Commands;
using OddExplorer.Shell;

namespace OddExplorer.Commands;

/// <summary>What is kept here of a cloud. The program of the cloud does it, a moment after the command.</summary>
internal sealed class CloudCommands(Home home)
{
    public Command KeepHere => new("keep-here FILE...", "Downloads files of OneDrive, iCloud, and others. On Windows they stay here for good.", run => Act(run, !run.Has("--off")))
    {
        Options = [new("--off", "let the cloud take them away again when there is no room"), Option.DryRun, Option.FilesFrom, Option.Json, Option.Quiet],
        Examples = ["keep-here Holiday", "keep-here Holiday --off"],
    };

    public Command FreeUp => new("free-up FILE...", "Takes the content away here. It stays in the cloud.", run => Act(run, null))
    {
        Options = [Option.DryRun, Option.FilesFrom, Option.Json, Option.Quiet],
        Examples = ["free-up Holiday/Film.mp4"],
    };

    /// <summary>null when no cloud has it.</summary>
    internal static CloudFacts? Look(Home home, string file, bool isFolder)
    {
        if (home.Cloud is { } made)
            return made.Look(file);
        return Path.GetDirectoryName(file) is { } folder && CloudFiles.IsSynced(folder) && CloudFiles.Look(file, isFolder) is { State: not CloudState.None } facts ? facts : null;
    }

    internal static string Say(CloudState state) => state switch
    {
        CloudState.Online => "only online", CloudState.Kept => "always here", CloudState.Syncing => "not synced yet", _ => "here and in the cloud",
    };

    /// <param name="keep">null: free it up.</param>
    private Task Act(Run run, bool? keep) => Task.Run(() =>
    {
        foreach (string file in Working.Existing(run))
        {
            run.Stop.ThrowIfCancellationRequested();
            var facts = Look(home, file, Working.Look(file) is { IsFolder: true });
            string? wrong = facts is not { } known ? "It is not in a cloud that the system knows."
                : keep == false && !known.CanKeep ? "Here the cloud decides that itself."
                : keep is null && known.State == CloudState.Syncing ? "It is not in the cloud yet."
                : null;
            bool isNeeded = facts is { } now && (keep switch { true => now.CanKeep ? now.State != CloudState.Kept : now.CanDownload, false => now.State is CloudState.Kept or CloudState.Syncing, _ => now.CanFree });
            if (wrong is not null)
                Working.NotDone(run, file, "other", wrong);
            else if (!isNeeded || run.Has("--dry-run") || Do(file, keep))
                Working.Done(run, file, null);
            else
                Working.NotDone(run, file, "other", "The cloud did not take that.");
        }

        if (run.Has("--dry-run"))
            run.Note("Nothing was changed.");
    }, run.Stop);

    private bool Do(string file, bool? keep) => home.Cloud is { } made ? made.Act(file, keep) : keep is { } on ? CloudFiles.Keep(file, on) : CloudFiles.FreeUp(file);
}
