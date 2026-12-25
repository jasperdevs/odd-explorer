using System.Text.Json;
using Odd.Commands;
using OddExplorer.Engine;
using OddExplorer.Files;
using OddExplorer.Services;
using OddSnap.Models;
using OddSnap.Services;

namespace OddExplorer.Commands;

/// <summary>The settings, and the lists of folders in them. A running app changes them itself, so there is always only one who writes.</summary>
internal sealed class SettingCommands(Home home, FindCommands find)
{
    private const string UseInTerminal = "terminal", OpenFoldersHere = "open-folders-here";

    public Command Settings => new("settings [NAME] [VALUE]", "Shows all settings, shows one, or changes one.", SettingsAsync)
    {
        Options = [new("--export FILE", "save the settings in a file, for another computer"), new("--import FILE", "use the settings from such a file"), new("--reset", "every setting as it was at the start. Files, tabs, and favorites stay"), new("--forget-views", "show every folder in the usual way again"), Option.Yes, Option.Json, Option.Quiet],
        Examples = ["settings", "settings check-copies on", "settings --export settings.json"],
    };

    public Command Index => new("index [build]", "Shows what is in the list of your files, or brings it up to date with build.", IndexAsync)
    {
        Options = [new("--full", "with build, look into every folder again"), Option.Json, Option.Quiet],
        Examples = ["index", "index build", "index build --full"],
    };

    public Command Folders => ListOf("folders", "Lists the folders and drives that are searched, or changes them with add and remove. With none, all drives are.", settings => settings.Folders, ["folders", "folders add Projects", "folders remove Projects"]);
    public Command LeftOut => ListOf("left-out", "Lists the folders in which nothing is found, or changes them with add and remove.", settings => settings.LeftOut, ["left-out", "left-out add Projects/Old"]);
    public Command InsideFiles => ListOf("inside-files", "Lists the folders in which the words inside files are searched, or changes them.", settings => settings.ContentFolders, ["inside-files", "inside-files add Documents"]);
    public Command FavoriteFolders => ListOf("favorites", "Lists the folders in the sidebar, or changes them with add and remove.", Favorites, ["favorites", "favorites add Projects --at 1"],
        new Option("--at NUMBER", "where it stands in the list. 1 is the top. Also moves one that is there"));

    /// <summary>What the sidebar shows while nobody changed it is what the system has: Desktop, Documents, and so on.</summary>
    internal static List<string> Favorites(AppSettings settings) => settings.Explorer.Favorites
        ?? [.. Places.Standard().Where(place => place.Kind != PlaceKind.Trash).Select(place => place.Path)];

    private Command ListOf(string name, string about, Func<AppSettings, List<string>> get, string[] examples, params Option[] more) => new($"{name} [DO] [FOLDER...]", about, run => ListAsync(run, name, get))
    {
        Options = [.. more, Option.FilesFrom, Option.Json, Option.Quiet],
        Examples = examples,
    };

    private async Task ListAsync(Run run, string name, Func<AppSettings, List<string>> get)
    {
        if (run.Words.Count == 0)
        {
            var now = get(home.ReadSettings().Settings);
            var shown = name == "folders" && now.Count == 0 ? EngineDefaults.Roots() : now;
            foreach (string folder in shown)
                run.Result(new FolderRow(folder), RowJson.Rows.FolderRow, one => one.Folder);
            if (name == "folders" && now.Count == 0)
                run.Note("Nobody chose folders, so these are all.");
            else if (shown.Count == 0)
                run.Note("There are none.");
            return;
        }

        string what = run.Words[0].ToLowerInvariant();
        if (what is not ("add" or "remove"))
            throw new Mistake($"{name} can add or remove, not \"{run.Words[0]}\".");
        var typed = run.Files(1);
        if (typed.Count == 0)
            throw new Mistake("FOLDER is missing.");
        int? at = name == "favorites" ? run.Number("--at", 1, 1000) : null;
        // A place in the network can take long, so that is before the others have to wait.
        var folders = typed.Select(Say.Full).Select(folder => (folder, IsThere: what == "remove" || Working.Look(folder) is { IsFolder: true })).ToList();
        using var service = home.ReadSettings(toChange: true);
        var next = get(service.Settings).ToList();
        // No folder means all drives, and they are still meant when one more comes to them.
        if (name == "folders" && next.Count == 0)
            next.AddRange(EngineDefaults.Roots());
        var changed = new List<string>();
        foreach (var (folder, isThere) in folders)
        {
            // The root of a drive has its separator behind it, everything else has none.
            int there = next.FindIndex(other => EngineSettings.Same(other, folder));
            if (what == "remove")
            {
                if (there < 0)
                {
                    Working.NotDone(run, folder, "not-found", "It is not in the list.");
                    continue;
                }

                changed.Add(next[there]);
                next.RemoveAt(there);
            }
            else if (!isThere)
            {
                Working.NotDone(run, folder, "not-found", "There is no such folder.");
            }
            else
            {
                if (there >= 0 && at is null)
                {
                    run.Note($"{folder} is in the list already.");
                    continue;
                }

                if (there >= 0)
                    next.RemoveAt(there);
                next.Insert(Math.Min(at - 1 ?? next.Count, next.Count), folder);
                at++;
                changed.Add(folder);
            }
        }

        if (changed.Count == 0)
            return;
        await ChangeAsync(run, service, name, JsonSerializer.Serialize(next, FolderList.Default.ListString)).ConfigureAwait(false);
        if (what == "remove" && name == "folders" && next.Count == 0)
            run.Note("With no folder in the list, all drives are searched.");
        foreach (string folder in changed)
            run.Result(new FolderRow(folder), RowJson.Rows.FolderRow, one => one.Folder);
        if (name != "favorites")
            run.Note(AppTalk.IsThere(home.Data) ? "OddExplorer reads the change now." : $"{run.Program.Name} index build reads the change now. OddExplorer does it when it is opened.");
    }

    /// <summary>Through the app when it is open, because it would write its own over the file. Otherwise in the file.</summary>
    /// <param name="service">Read to be changed, so nobody else does it meanwhile.</param>
    private async Task ChangeAsync(Run run, SettingsService service, string name, string value)
    {
        if (await AppTalk.AskAsync(home.Data, new AppMessage("change", [name, value]), run.Stop).ConfigureAwait(false) is { } reply)
        {
            if (reply.Problem is { } problem)
                throw new IOException(problem);
            return;
        }

        SettingList.Find(name)!.Set(service.Settings, value);
        if (service.SaveNow() is { } failure)
            throw new IOException(failure);
    }

    private async Task SettingsAsync(Run run)
    {
        if (run.Value("--export") is { } export)
        {
            string path = Say.Full(export);
            if (File.Exists(path))
                run.Confirm($"Replace {path}?");
            using var service = home.ReadSettings();
            service.Export(path);
            Working.Done(run, null, path);
            return;
        }

        if (run.Value("--import") is { } import)
        {
            string path = Say.Full(import);
            if (!File.Exists(path))
                throw new IOException($"{path}: There is no such file.");
            run.Confirm("Use the settings from this file instead of yours?");
            await WholeAsync(run, new AppMessage("import", [path]), service => service.Import(path) ? null : "This file has no settings of OddExplorer. Nothing was changed.").ConfigureAwait(false);
            return;
        }

        if (run.Has("--reset"))
        {
            run.Confirm("Reset all settings? Files, tabs, and favorites stay.");
            await WholeAsync(run, new AppMessage("reset", []), service => { service.Reset(); return null; }).ConfigureAwait(false);
            return;
        }

        if (run.Has("--forget-views"))
        {
            run.Confirm("Forget the views? Every folder is shown in the usual way again.");
            if (await AppTalk.AskAsync(home.Data, new AppMessage("forget-views", []), run.Stop).ConfigureAwait(false) is null)
                File.Delete(home.Views);
            return;
        }

        if (run.Words.Count == 0)
        {
            var now = home.ReadSettings().Settings;
            foreach (var setting in SettingList.All)
                Show(run, setting, setting.Get(now));
            foreach (var setting in OfTheSystem)
                Show(run, setting, setting.Get(now));
            return;
        }

        string name = run.Words[0];
        var chosen = SettingList.All.Concat(OfTheSystem).FirstOrDefault(setting => setting.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? throw new Mistake(SettingList.Lists.Any(list => list.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ? $"{name.ToLowerInvariant()} is a command of its own." : $"There is no setting \"{name}\". settings alone shows all.");
        if (run.Words.Count == 1)
        {
            run.Result(Row(chosen, chosen.Get(home.ReadSettings().Settings)), RowJson.Rows.SettingRow, one => one.Value);
            return;
        }

        string value = run.Words[1];
        if (!chosen.Set(new AppSettings(), value))
            throw new Mistake($"{chosen.Name} can be {chosen.Values}, not \"{value}\".");
        if (!OfTheSystem.Contains(chosen))
        {
            using var service = home.ReadSettings(toChange: true);
            await ChangeAsync(run, service, chosen.Name, value).ConfigureAwait(false);
        }

        run.Result(Row(chosen, chosen.Get(home.ReadSettings().Settings)), RowJson.Rows.SettingRow, one => one.Value);
        if (chosen.Name is "start-with-computer" && !AppTalk.IsThere(home.Data))
            run.Note("OddExplorer tells the system when it is opened the next time.");
        if (chosen.Name is "terminal" && TerminalPath.IsOn(SystemSettings.Program) && TerminalPath.NeedsProfile)
            run.Note($"Terminals don't look for it yet. Add this line to {TerminalPath.ProfileName}: export PATH=\"$HOME/.local/bin:$PATH\"");
    }

    private static SettingRow Row(Setting setting, string value) => new(setting.Name, value, setting.Values, setting.About);
    private static void Show(Run run, Setting setting, string value) => run.Result(Row(setting, value), RowJson.Rows.SettingRow, one => $"{one.Name,-20} {one.Value,-14} {one.About}");

    private async Task WholeAsync(Run run, AppMessage message, Func<SettingsService, string?> alone)
    {
        using var service = home.ReadSettings(toChange: true);
        string? problem = await AppTalk.AskAsync(home.Data, message, run.Stop).ConfigureAwait(false) is { } reply ? reply.Problem : alone(service) ?? service.SaveNow();
        if (problem is not null)
            throw new IOException(problem);
        run.Note("Done.");
    }

    /// <summary>These two are not in the file: the system has them. A copy that somebody only tries out changes neither.</summary>
    private Setting[] OfTheSystem => _ofTheSystem ??= [.. SystemSettings.Of(home)];
    private Setting[]? _ofTheSystem;

    private async Task IndexAsync(Run run)
    {
        if (run.Words.Count > 0 && run.Words[0] != "build")
            throw new Mistake($"index can build, not \"{run.Words[0]}\".");
        if (run.Words.Count == 0 && run.Has("--full"))
            throw new Mistake("--full only works with build.");
        AnswerStatus? status = null;
        bool isAppOpen = false;
        if (run.Words.Count == 0)
        {
            isAppOpen = await find.AskAsync(run, new EngineRequest(AskFor.Status), part => status = part.Status ?? status).ConfigureAwait(false);
        }
        else
        {
            var request = new EngineRequest(AskFor.LookAgain) { Full = run.Has("--full") };
            await Task.Run(async () =>
            {
                isAppOpen = RunningEngine.Ask(home.Index, request, Tell, run.Stop);
                if (isAppOpen)
                    return;
                var settings = home.ReadSettings().Settings;
                using var saved = SearchEngine.OpenSaved(home.Index);
                await saved.WhenIdleAsync(run.Stop).ConfigureAwait(false);
                EngineSettings.Apply(saved, settings);
                saved.Answer(request, Tell, run.Stop);
                if (settings.ContentFolders.Count > 0)
                {
                    var reading = Task.Run(() => saved.ReadInsideNow(run.Stop), CancellationToken.None);
                    while (await Task.WhenAny(reading, Task.Delay(100, CancellationToken.None)).ConfigureAwait(false) != reading)
                        if (saved.ContentStatus is { Pending: > 0 } inside)
                            run.Progress(inside.Indexed, inside.Indexed + inside.Pending, "Reading inside files");
                    await reading.ConfigureAwait(false);
                }

                status = status! with { Inside = saved.ContentStatus };
            }, run.Stop).ConfigureAwait(false);
        }

        if (status is null)
            return;
        var (names, inside, data) = status;
        run.Result(new StatusRow(names.State switch { EngineState.Ready or EngineState.Stopped => "ready", EngineState.Loading => "loading", _ => "reading" }, names.Files, names.Folders, names.UnreadableFolders,
            [.. names.Roots.Select(root => new SearchedRow(root.Path, !root.Offline, root.Watching))], new InsideRow(inside.Enabled, inside.Indexed, inside.Pending, inside.Skipped, inside.DatabaseBytes),
            (names.LastSavedUtc ?? home.Saved) is { } saved ? Say.Moment(saved) : null, data, isAppOpen, names.Warnings), RowJson.Rows.StatusRow, row =>
        {
            var lines = new List<string> { $"{Say.Number(row.Files)} files in {Say.Number(row.Folders)} folders" + (row.State == "ready" ? "." : ", and still reading.") };
            lines.AddRange(row.Searched.Select(one => "  " + one.Folder + (one.IsConnected ? "" : "  (not connected)")));
            if (row.Inside.IsOn)
                lines.Add($"Inside files: {Say.Number(row.Inside.Read)} read, {Say.Number(row.Inside.Waiting)} to go.");
            if (!row.IsAppOpen)
                lines.Add($"OddExplorer is not open, so this is the list as it was saved{(row.Saved is { } when ? " on " + Say.Date(when.UtcDateTime) : "")}.");
            lines.AddRange(row.Notes);
            return string.Join(Environment.NewLine, lines);
        });

        void Tell(EngineAnswer part)
        {
            status = part.Status ?? status;
            if (part.Progress is { } now)
                run.Progress(0, 0, $"{Say.Number(now.Done)} files and folders so far");
        }
    }
}
