using System.IO;
using System.Windows;
using OddExplorer.Explorer;
using OddExplorer.Services;
using OddExplorer.UI;
using OddSnap.Services;
using OddSnap.UI;

namespace OddExplorer;

/// <summary>What the command "oddexplorer" wants from the app that runs. Each message gets an answer.</summary>
public partial class App
{
    private readonly CancellationTokenSource _commands = new();

    private void ListenToCommands() => AppTalk.Listen(AppStoragePaths.DataDirectory, message =>
    {
        var answer = new TaskCompletionSource<AppReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.BeginInvoke(async () => answer.SetResult(await AnswerAsync(message)));
        return answer.Task;
    }, ex => AppDiagnostics.LogWarning("commands.listen", ex.Message, ex), _commands.Token);

    private async Task<AppReply> AnswerAsync(AppMessage message)
    {
        try
        {
            return new(await DoAsync(message));
        }
        catch (Exception ex)
        {
            AppDiagnostics.LogError("commands." + message.What, ex);
            return new(ex.Message);
        }
    }

    /// <returns>Why it can't be done now. Null: it is done.</returns>
    private async Task<string?> DoAsync(AppMessage message)
    {
        if (_isClosing)
            return "OddExplorer is just closing.";
        var words = message.Words;
        string? problem;
        if (!_settings.Settings.HasSetUp && message.What is not ("quit" or "change" or "import" or "reset" or "forget-views"))
            return "OddExplorer is open and asks a few things first.";
        switch (message.What)
        {
            case "open" when words.Count == 0:
                OpenFolder(null);
                return null;
            case "open":
                foreach (string folder in words)
                    OpenPlace(Location.Folder(folder), []);
                return null;
            case "show":
                foreach (var group in words.GroupBy(file => Path.GetDirectoryName(file) ?? file))
                    OpenPlace(Location.Folder(group.Key), [.. group.Select(Path.GetFileName).OfType<string>()]);
                return null;
            case "new-window":
                OpenWindow(words.Count == 0 ? [Location.Home] : [.. words.Select(Location.Folder)]).Activate();
                return null;
            case "search":
                OpenSearch(string.Join(' ', words), toggles: false);
                return null;
            case "open-settings":
                OpenSettings();
                return null;
            case "large-files":
                OpenSpace(SpacePage.Files);
                return null;
            case "large-folders":
                OpenSpace(SpacePage.Folders);
                return null;
            case "duplicates":
                OpenSpace(SpacePage.Duplicates);
                return null;
            case "forget-views":
                _shared.Memory.Forget();
                _shared.Changed();
                return null;
            case "change" when words is [var name, var value]:
                if (SettingList.Find(name) is not { } setting || !setting.Set(_settings.Settings, value))
                    return $"{name} can't be \"{value}\".";
                problem = _settings.SaveNow(othersWait: true);
                ApplyOtherSettings();
                return problem;
            case "import" when words is [var file]:
                if (!_settings.Import(file))
                    return "This file has no settings of OddExplorer. Nothing was changed.";
                problem = _settings.SaveNow(othersWait: true);
                ApplyOtherSettings();
                return problem;
            case "reset":
                _settings.Reset();
                problem = _settings.SaveNow(othersWait: true);
                ApplyOtherSettings();
                return problem;
            case "quit":
                if (words is not ["now"] && _shared.Jobs.All.Any(job => !job.IsFinished))
                    return "Files are still being copied, moved, or deleted. Add --yes to stop that. OddExplorer offers to go on with the rest next time.";
                LeaveSoon();
                return null;
            case "update":
                if (!Updater.CanInstall)
                    return "This copy can't replace itself. Get the newest version from https://jasperdevs.github.io/odd-explorer/.";
                if (_shared.Jobs.All.Any(job => !job.IsFinished))
                    return "Files are still being copied, moved, or deleted. Try it again after that.";
                return await Updater.InstallAsync(_ => { }, () => !_shared.Jobs.All.Any(job => !job.IsFinished), LeaveSoon, _commands.Token, _windows.Count > 0 ? [] : ["--background"]) ? null : "There is nothing newer, or files are being copied. Nothing was changed.";
            default:
                return "The app and the command are not the same version. Start OddExplorer again.";
        }
    }

    /// <summary>After the answer is on its way.</summary>
    private async void LeaveSoon()
    {
        await Task.Delay(200);
        if (!_isClosing)
            Leave();
    }

    /// <summary>A Mac doesn't look where the command is. Its file for that belongs to the person, so they are asked.</summary>
    internal static void OfferTerminal(Window? owner)
    {
        try
        {
            if (Installation.HasCommand && !Installation.IsDevelopmentCopy && TerminalPath.NeedsProfile
                && ThemedConfirmDialog.Confirm(owner, "Use oddexplorer in the terminal?", Words.T("Terminals don't look for it yet. This adds a line to {0}.", TerminalPath.ProfileName), "Add it", "Not now", danger: false))
                TerminalPath.AddToProfile();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppDiagnostics.LogError("terminal.profile", ex);
        }
    }
}
