using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Odd.Commands;
using OddExplorer.Services;

namespace OddExplorer.Commands;

/// <summary>What is about the app itself: its windows, its updates, and what is on its last page.</summary>
internal sealed partial class AppCommands(Home home)
{
    public const string Repository = "https://github.com/jasperdevs/odd-explorer", Website = "https://jasperdevs.github.io/odd-explorer/", Discord = "https://discord.gg/SbqR2C2wBC", Donate = "https://ko-fi.com/T6T71X9ZAM";

    private static readonly (string Option, string What)[] Pages =
        [("--settings", "open-settings"), ("--large-files", "large-files"), ("--large-folders", "large-folders"), ("--duplicates", "duplicates")];

    public Command Open => new("open [FILE...]", "Opens folders in the window, and files with their app. The only command that opens a window.", OpenAsync)
    {
        Options =
        [
            new("--show", "show files in their folder instead of opening them"), new("--with APP", "open files with this app instead of the usual one"), new("--new-window", "a window of its own instead of a tab"), new("--search TEXT", "open the search with these words"),
            new("--settings", "open Settings"), new("--large-files", "open the page with the largest files"), new("--large-folders", "open the page with the largest folders"), new("--duplicates", "open the page with files that are there more than once"),
            Option.FilesFrom, Option.Quiet,
        ],
        Examples = ["open", "open Pictures", "open report.pdf --show", "open photo.jpg --with GIMP", "open --search \"budget 2026\""],
    };

    public Command Quit => new("quit", "Closes OddExplorer, also where it waits for its shortcut.", QuitAsync)
    {
        Options = [Option.Yes, Option.Quiet],
        Examples = ["quit"],
    };

    public Command Update => new("update", "Gets the newest version of OddExplorer.", UpdateAsync)
    {
        Options = [new("--check", "only say whether there is one"), Option.Json, Option.Quiet],
        Examples = ["update", "update --check"],
    };

    public Command News => new("news [VERSION]", "Shows what changed in this version, or in another one.", NewsAsync)
    {
        Options = [Option.Json, Option.Quiet],
        Examples = ["news", "news 0.1.0"],
    };

    public Command About => new("about", "Shows the version, where OddExplorer keeps its things, and where to get help.", run =>
    {
        run.Result(new AboutRow(run.Program.Version, home.Data, home.Index, home.Logs, Website, Repository, Discord, Donate), RowJson.Rows.AboutRow, row => string.Join(Environment.NewLine,
            "Version   " + row.Version, "Data      " + row.Data, "Index     " + row.Index, "Log       " + row.Log, "Website   " + row.Website, "Source    " + row.Source, "Help      " + row.Help, "Support   " + row.Support));
        return Task.CompletedTask;
    })
    {
        Options = [Option.Json, Option.Quiet],
        Examples = ["about"],
    };

    private async Task OpenAsync(Run run)
    {
        var pages = Pages.Where(page => run.Has(page.Option)).ToList();
        string? words = run.Value("--search");
        if (pages.Count + (words is null ? 0 : 1) > 1)
            throw new Mistake("Only one page at a time.");
        bool hasFiles = run.Words.Count > 0 || run.Has(Option.FilesFrom);
        if (hasFiles && pages.Count + (words is null ? 0 : 1) > 0)
            throw new Mistake("Either files or a page.");
        if (run.Has("--with") && (!hasFiles || run.Has("--show")))
            throw new Mistake("--with needs files to open.");
        if (run.Has("--show") && !hasFiles)
            throw new Mistake("FILE is missing.");
        if (pages.Count == 1 || words is not null)
        {
            await AppProgram.TellAsync(run, home, words is null ? new AppMessage(pages[0].What, []) : new AppMessage("search", [words])).ConfigureAwait(false);
            return;
        }

        var files = Working.Existing(run);
        if (files.Count == 0)
        {
            if (!hasFiles)
                await AppProgram.TellAsync(run, home, new AppMessage(run.Has("--new-window") ? "new-window" : "open", [])).ConfigureAwait(false);
            return;
        }

        if (run.Value("--with") is { } app)
        {
            foreach (string file in files)
                OpenWith(run, file, app);
            return;
        }

        var shown = run.Has("--show") ? files : files.Where(file => Working.Look(file) is { IsFolder: true }).ToList();
        if (shown.Count > 0)
            await AppProgram.TellAsync(run, home, new AppMessage(run.Has("--show") ? "show" : run.Has("--new-window") ? "new-window" : "open", shown)).ConfigureAwait(false);
        foreach (string file in files.Except(shown))
        {
            if (home.Opens is { } opens)
                opens(file);
            else
                OpenWithItsApp(file);
        }
    }

    /// <summary>One of the apps that the window offers for this file.</summary>
    private static void OpenWith(Run run, string file, string name)
    {
        var apps = Shell.OpenWith.For(file);
        var app = apps.FirstOrDefault(one => one.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase)) ?? apps.FirstOrDefault(one => one.Name.Contains(name, StringComparison.CurrentCultureIgnoreCase));
        if (app is null)
            Working.NotDone(run, file, "not-found", apps.Count == 0 ? "No app for it was found." : $"No such app opens it. These do: {string.Join(", ", apps.Take(12).Select(one => one.Name))}.");
        else
            app.Open([file]);
    }

    private static void OpenWithItsApp(string file)
    {
        if (OperatingSystem.IsWindows())
        {
            Process.Start(new ProcessStartInfo(file) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(file) })?.Dispose();
            return;
        }

        var start = new ProcessStartInfo("/bin/sh", ["-c", "nohup \"$0\" \"$1\" > /dev/null 2>&1 < /dev/null &", OperatingSystem.IsMacOS() ? "/usr/bin/open" : "xdg-open", file]) { UseShellExecute = false };
        AppProgram.Clean(start);
        Process.Start(start)?.Dispose();
    }

    private async Task QuitAsync(Run run)
    {
        if (await AppTalk.AskAsync(home.Data, new AppMessage("quit", run.Has(Option.Yes) ? ["now"] : []), run.Stop).ConfigureAwait(false) is not { } reply)
            run.Note("OddExplorer is not open.");
        else if (reply.Problem is { } problem)
            throw new IOException(problem);
    }

    private async Task UpdateAsync(Run run)
    {
        string newest = await NewestAsync(run).ConfigureAwait(false);
        string now = run.Program.Version;
        bool isNewer = Number(newest) > Number(now);
        var row = new UpdateRow(now, newest, isNewer);
        if (run.Has("--check") || !isNewer)
        {
            run.Result(row, RowJson.Rows.UpdateRow, one => one.IsNewer ? $"There is a newer version: {one.Newest}. You have {one.Version}." : $"You have the newest version, {one.Version}.");
            return;
        }

        run.Progress(0, 0, $"Getting {newest}");
        // The app does it, because only it knows whether files are still being copied, and it starts again by itself.
        if (await AppTalk.AskAsync(home.Data, new AppMessage("update", []), run.Stop).ConfigureAwait(false) is { } reply)
        {
            if (reply.Problem is { } problem)
                throw new IOException(problem);
        }
        else
        {
            string app = AppProgram.FindOr(home);
            // Without a window. It waits for the end of this program before it replaces it.
            using var update = Process.Start(new ProcessStartInfo(app, ["--update", Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture)]) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })
                ?? throw new IOException("OddExplorer could not be started.");
            var said = update.StandardError.ReadToEndAsync(run.Stop);
            _ = update.StandardOutput.ReadToEndAsync(run.Stop);
            try
            {
                await update.WaitForExitAsync(run.Stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                update.Kill();
                throw;
            }

            if (update.ExitCode != 0)
                throw new IOException((await said.ConfigureAwait(false)).Trim() is { Length: > 0 } why ? why : $"The new version did not come. It is also on {Website}.");
        }

        run.Result(row, RowJson.Rows.UpdateRow, one => $"{one.Newest} is installed in a moment.");
    }

    /// <summary>A plain download, as in the app: the list of files that belong to the newest release.</summary>
    private async Task<string> NewestAsync(Run run)
    {
        string system = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux", processor = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64";
        string feed = await GetAsync(run, new Uri($"{Repository}/releases/latest/download/releases.{system}-{processor}.json")).ConfigureAwait(false) ?? throw new IOException("There is no release yet.");
        try
        {
            using var json = JsonDocument.Parse(feed.TrimStart('\uFEFF'));
            return json.RootElement.GetProperty("Assets").EnumerateArray().Select(asset => asset.GetProperty("Version").GetString()!).MaxBy(Number) ?? throw new IOException("There is no release yet.");
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new IOException("GitHub answered something that is not a list of versions.");
        }
    }

    private static Version Number(string version) => Version.TryParse(version.TrimStart('v').Split('-', '+')[0], out var number) ? number : new Version(0, 0);

    /// <returns>Null: there is no such page.</returns>
    private async Task<string?> GetAsync(Run run, Uri address)
    {
        using var http = home.Web is { } web ? new HttpClient(web, disposeHandler: false) : new HttpClient();
        http.Timeout = TimeSpan.FromSeconds(20);
        http.MaxResponseContentBufferSize = 4 * 1024 * 1024;
        http.DefaultRequestHeaders.UserAgent.ParseAdd("OddExplorer");
        try
        {
            using var response = await http.GetAsync(address, run.Stop).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return null;
            if (!response.IsSuccessStatusCode)
                throw new IOException($"GitHub answered {(int)response.StatusCode}. Try it again later.");
            return await response.Content.ReadAsStringAsync(run.Stop).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            throw new IOException("GitHub could not be reached.");
        }
        catch (OperationCanceledException) when (!run.Stop.IsCancellationRequested)
        {
            throw new IOException("GitHub does not answer.");
        }
    }

    private async Task NewsAsync(Run run)
    {
        string version = run.Words.Count > 0 ? run.Words[0].TrimStart('v') : run.Program.Version;
        if (!Version.TryParse(version, out _))
            throw new Mistake($"\"{run.Words[0]}\" is no version.");
        string? release = await GetAsync(run, new Uri($"https://api.github.com/repos/jasperdevs/odd-explorer/releases/tags/v{version}")).ConfigureAwait(false)
            ?? await GetAsync(run, new Uri($"https://api.github.com/repos/jasperdevs/odd-explorer/releases/tags/{version}")).ConfigureAwait(false);
        if (release is null)
            throw new NothingFound($"There is no release {version}.");
        using var json = JsonDocument.Parse(release);
        string text = WhatsNew(json.RootElement.GetProperty("body").GetString() ?? "");
        if (text.Length == 0)
            throw new NothingFound($"Nothing was written about {version}.");
        run.Result(new NewsRow(version, text), RowJson.Rows.NewsRow, one => one.Text);
    }

    /// <summary>The part under "What's new", without the marks for links and bold text. As in the window.</summary>
    internal static string WhatsNew(string body)
    {
        var lines = new List<string>();
        bool changes = false;
        foreach (string line in body.Split('\n').Select(line => line.TrimEnd()))
        {
            if (line.StartsWith("## ", StringComparison.Ordinal))
                changes = line == "## What's new";
            else if (changes && (line.StartsWith("### ", StringComparison.Ordinal) || line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal)))
                lines.Add(Link().Replace(line.Replace("### ", "").Replace("`", "").Replace("**", ""), "$1"));
        }

        return string.Join(Environment.NewLine, lines);
    }

    [GeneratedRegex(@"\[([^\]]+)\]\([^)]+\)")]
    private static partial Regex Link();
}
