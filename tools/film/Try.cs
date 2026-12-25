using System.Diagnostics;
using System.Globalization;
using System.Text;
using SkiaSharp;

namespace Film;

/// <summary>
/// Somebody far away uses the app: steps come from the branch `try-steps`, are done here with a real mouse and real keys, and a picture of the screen
/// after each goes to the branch `try-pictures-…`. The other side of it is try.py, and docs-internal/TRY.md says which words there are.
/// </summary>
internal sealed class Try(string program, string files, string system, string begun, IScreen screen, Hands hands)
{
    private static readonly TimeSpan Longest = TimeSpan.FromHours(5), LongestIdle = TimeSpan.FromMinutes(30);
    private readonly Recorder _film = new(screen);

    public void Run()
    {
        var all = Stopwatch.StartNew();
        var idle = Stopwatch.StartNew();
        string done = begun;
        Do(begun, ["start"]);
        while (all.Elapsed < Longest && idle.Elapsed < LongestIdle)
        {
            Thread.Sleep(3000);
            string[] lines = Steps();
            // The first line is the time at which they were sent: what is older was for an earlier run.
            if (lines.Length == 0 || string.CompareOrdinal(lines[0], done) <= 0)
                continue;
            done = lines[0];
            bool ends = Do(done, lines[1..]);
            idle.Restart();
            if (ends)
                return;
        }
    }

    private string[] Steps() =>
        Git(null, "fetch", "-q", "--depth", "1", "--no-write-fetch-head", "origin", "+try-steps:refs/try/steps") is null ? []
            : (Git(null, "show", $"refs/try/steps:{system}.txt") ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <returns>Whether that was the end.</returns>
    private bool Do(string batch, string[] steps)
    {
        var log = new StringBuilder($"{batch}\n");
        var pictures = new List<string>();
        var sent = Task.CompletedTask;
        bool ends = false;
        for (int i = 0; i < steps.Length && !ends; i++)
        {
            ends = steps[i] == "end";
            string said = ends ? "the end" : DoOne(steps[i]);
            Console.WriteLine($"{steps[i]}: {said}");
            log.Append(CultureInfo.InvariantCulture, $"{i + 1:00} {steps[i]}: {said}\n");
            pictures.Add(Picture());
            // While one is on its way the next step is done already.
            if (sent.IsCompleted)
            {
                string soFar = log.ToString();
                string[] all = [.. pictures];
                sent = Task.Run(() => Send(soFar, all));
            }
        }

        sent.Wait();
        Send(log + "done\n", [.. pictures]);
        return ends;
    }

    private string DoOne(string step)
    {
        string more = "";
        long from = 0;
        _film.Begin();
        try
        {
            string[] words = step.Split(' ', 2, StringSplitOptions.TrimEntries);
            string rest = words.Length > 1 ? words[1] : "";
            var numbers = new List<int>();
            var held = new List<string>();
            if (words[0] is not ("type" or "shell" or "key" or "start"))
                foreach (string word in rest.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    if (int.TryParse(word, CultureInfo.InvariantCulture, out int number))
                        numbers.Add(number);
                    else
                        held.Add(KeyName(word));

            int At(int i) => i < numbers.Count ? numbers[i] : throw new ArgumentException("a number is missing");
            void Go()
            {
                if (numbers.Count == 1)
                    throw new ArgumentException("a place has two numbers");
                if (numbers.Count > 1)
                    hands.Move(numbers[0], numbers[1]);
                Thread.Sleep(150);
            }

            void Holding(Action what)
            {
                foreach (string key in held)
                    hands.Hold(key, true);
                from = Stopwatch.GetTimestamp();
                try { what(); }
                finally
                {
                    foreach (string key in held)
                        hands.Hold(key, false);
                }
            }

            switch (words[0])
            {
                case "move": from = Stopwatch.GetTimestamp(); Go(); break;
                case "click": Go(); Holding(() => hands.Click()); break;
                case "right": Go(); Holding(() => hands.Click(3)); break;
                case "middle": Go(); Holding(() => hands.Click(2)); break;
                case "double": Go(); Holding(() => { hands.Click(); Thread.Sleep(60); hands.Click(); }); break;
                case "press": Go(); from = Stopwatch.GetTimestamp(); hands.Button(1, true); break;
                case "release": Go(); from = Stopwatch.GetTimestamp(); hands.Button(1, false); break;
                case "drag":
                    var (x, y) = (At(2), At(3));
                    Go();
                    Holding(() =>
                    {
                        hands.Button(1, true);
                        Thread.Sleep(80);
                        hands.Move(x, y, 700);
                        Thread.Sleep(300);
                        from = Stopwatch.GetTimestamp();
                        hands.Button(1, false);
                        Thread.Sleep(100);
                    });
                    break;
                case "wheel": // notches, down is less than 0; with a place before it, the mouse goes there first
                    int notches = numbers.Count > 2 ? numbers[2] : At(0);
                    if (numbers.Count > 2)
                        Go();
                    Holding(() =>
                    {
                        for (int i = 0; i < Math.Min(100, Math.Abs(notches)); i++)
                        {
                            hands.Wheel(Math.Sign(notches));
                            Thread.Sleep(40);
                        }
                    });
                    break;
                case "key": from = Stopwatch.GetTimestamp(); hands.Key(string.Join('+', rest.Split('+').Select(KeyName))); break;
                case "type":
                    from = Stopwatch.GetTimestamp();
                    foreach (char letter in rest)
                    {
                        hands.Letter(letter);
                        Thread.Sleep(50);
                    }

                    break;
                case "wait": Thread.Sleep(Math.Clamp(At(0), 0, 60_000)); break;
                case "start": from = Stopwatch.GetTimestamp(); Start(rest); break;
                case "shell": from = Stopwatch.GetTimestamp(); more = Shell(rest); break;
                default: throw new ArgumentException("this word is not known");
            }

            // A start shows nothing for a while.
            long longest = words[0] == "start" ? 12_000 : 6000, still = words[0] switch { "start" => 2500, "wait" => 0, _ => 450 };
            var clock = Stopwatch.StartNew();
            while (words[0] == "start" && _film.Shots.Count == 0 && clock.Elapsed.TotalSeconds < 40)
                Thread.Sleep(20);
            longest += clock.ElapsedMilliseconds;
            Thread.Sleep((int)still);
            while (clock.ElapsedMilliseconds < longest && _film.SinceChange < still)
                Thread.Sleep(10);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            more = "NOT DONE, " + ex.Message;
        }

        _film.Finish();
        var after = _film.Shots.Where(shot => from > 0 && shot.At >= from).ToList();
        string said = from == 0 ? "" : after.Count == 0 ? "nothing changed" : string.Create(CultureInfo.InvariantCulture, $"first change {Recorder.Milliseconds(from, after[0].At):0} ms, still after {Recorder.Milliseconds(from, after[^1].At):0} ms");
        if (Process.GetProcessesByName("OddExplorer").Length == 0)
            more += " (the app is not running)";
        return string.Join(". ", new[] { said, more.Trim() }.Where(part => part.Length > 0));
    }

    /// <summary>As it says on the keys, or as X calls them.</summary>
    private static string KeyName(string word) => word.Trim().ToLowerInvariant() switch
    {
        "ctrl" or "control" => "ctrl", "enter" => "Return", "esc" => "Escape", "del" => "Delete", "space" => "space", "menu" => "Menu",
        "pageup" or "page_up" => "Page_Up", "pagedown" or "page_down" => "Page_Down", "backspace" => "BackSpace", "," => "comma", "win" or "super" => "Super_L",
        "plus" => "plus", "minus" => "minus", "comma" => "comma",
        [>= 'a' and <= 'z', _, ..] name and not ("shift" or "alt") => char.ToUpperInvariant(name[0]) + name[1..],
        var name => name
    };

    private void Start(string arguments)
    {
        var start = new ProcessStartInfo(program) { UseShellExecute = false, WorkingDirectory = files };
        // With its real folder for settings. In another one (--data) it is a copy that is tried out, which leaves the shortcut for searching everywhere alone.
        foreach (string argument in arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            start.ArgumentList.Add(argument);
        Process.Start(start);
    }

    private string Shell(string command)
    {
        var start = OperatingSystem.IsWindows() ? new ProcessStartInfo("pwsh", ["-NoProfile", "-Command", command]) : new ProcessStartInfo("bash", ["-c", command]);
        (start.WorkingDirectory, start.CreateNoWindow, start.RedirectStandardOutput, start.RedirectStandardError) = (files, true, true, true);
        using var process = Process.Start(start)!;
        var said = new StringBuilder();
        void Heard(object sender, DataReceivedEventArgs e)
        {
            lock (said)
                said.Append(e.Data).Append(' ');
        }

        process.OutputDataReceived += Heard;
        process.ErrorDataReceived += Heard;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        string end = process.WaitForExit(60_000) ? $"exit code {process.ExitCode}" : "still running after a minute";
        if (process.HasExited)
            process.WaitForExit(); // until all that it said is here
        lock (said)
            return $"{end}, {said.ToString(0, Math.Min(500, said.Length)).ReplaceLineEndings(" ")}";
    }

    /// <summary>The whole screen, with an arrow where the mouse is. Its tip is the place.</summary>
    private unsafe string Picture()
    {
        using var picture = SKSurface.Create(new SKImageInfo(screen.Width, screen.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using (var taken = SKImage.FromPixelCopy(new SKImageInfo(screen.Width, screen.Height, SKColorType.Bgra8888, SKAlphaType.Opaque), (nint)screen.Take(), screen.Width * 4))
            picture.Canvas.DrawImage(taken, 0, 0);
        using var arrow = SKPath.ParseSvgPathData("M0 0 L0 17 L4 13 L7 20 L10 19 L7 12 L12 12 Z");
        using var fill = new SKPaint { Color = SKColors.Red, IsAntialias = true };
        using var edge = new SKPaint { Color = SKColors.White, IsAntialias = true, IsStroke = true, StrokeWidth = 1.5f };
        picture.Canvas.Translate(hands.X, hands.Y);
        picture.Canvas.DrawPath(arrow, fill);
        picture.Canvas.DrawPath(arrow, edge);
        using var image = picture.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 90);
        string path = Path.Combine(Path.GetTempPath(), $"try-{Guid.NewGuid():N}.png");
        using (var file = File.Create(path))
            data.SaveTo(file);
        string? made = Git(null, "hash-object", "-w", "--no-filters", path);
        File.Delete(path);
        return made ?? throw new InvalidOperationException("git did not take the picture.");
    }

    /// <summary>One commit without a past, so that the branch does not grow.</summary>
    private void Send(string log, string[] pictures)
    {
        var tree = new StringBuilder($"100644 blob {Git(log, "hash-object", "-w", "--stdin")}\tlog.txt\n");
        for (int i = 0; i < pictures.Length; i++)
            tree.Append(CultureInfo.InvariantCulture, $"100644 blob {pictures[i]}\t{i + 1:00}.png\n");
        string? commit = Git(null, "commit-tree", Git(tree.ToString(), "mktree") ?? "", "-m", "Pictures");
        for (int i = 0; i < 3; i++)
        {
            if (Git(null, "push", "-q", "--force", "origin", $"{commit}:refs/heads/try-pictures-{system}") is not null)
                return;
            Thread.Sleep(2000);
        }
    }

    private static string? Git(string? input, params string[] arguments)
    {
        var start = new ProcessStartInfo("git", arguments) { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8, StandardInputEncoding = new UTF8Encoding(false) };
        foreach (string who in (string[])["AUTHOR", "COMMITTER"])
        {
            start.Environment[$"GIT_{who}_NAME"] = "github-actions[bot]";
            start.Environment[$"GIT_{who}_EMAIL"] = "41898282+github-actions[bot]@users.noreply.github.com";
        }

        using var process = Process.Start(start)!;
        process.StandardInput.Write(input);
        process.StandardInput.Close();
        string said = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode == 0 ? said.Trim() : null;
    }
}
