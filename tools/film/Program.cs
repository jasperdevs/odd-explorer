using Film;

// film <OddExplorer> <folder for the result> [--size 1920x1080] [--percent 150] [--only name,name]
string program = Path.GetFullPath(args[0]), result = Path.GetFullPath(args[1]);
string? Option(string name) => Array.IndexOf(args, name) is >= 0 and var at && at + 1 < args.Length ? args[at + 1] : null;
Directory.CreateDirectory(result);
if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
{
    Console.Error.WriteLine("This takes the mouse and the keyboard, so it only runs on GitHub Actions.");
    return 2;
}

if (OperatingSystem.IsWindows())
{
    var size = (Option("--size") ?? "1920x1080").Split('x').Select(int.Parse).ToArray();
    WindowsHands.Prepare(size[0], size[1], int.Parse(Option("--percent") ?? "100"));
}

string files = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Files");
var clock = System.Diagnostics.Stopwatch.StartNew();
MadeUp.Make(files);
Console.WriteLine($"The files were made in {clock.Elapsed.TotalSeconds:0} s");

IScreen screen = OperatingSystem.IsWindows() ? new WindowsScreen() : new XScreen();
Hands hands = OperatingSystem.IsWindows() ? new WindowsHands() : new LinuxHands();
Console.WriteLine($"Filming {screen.Width}x{screen.Height}");
var scenes = new Scenes(program, files, result, new Recorder(screen), hands);
scenes.RunAll(Option("--only")?.Split(',', StringSplitOptions.RemoveEmptyEntries));
return 0;
