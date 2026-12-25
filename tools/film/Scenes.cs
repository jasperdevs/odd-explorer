using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Film;

/// <summary>What somebody does with the app. Every scene starts the app anew, so that one that goes wrong leaves the others alone.</summary>
internal sealed class Scenes(string program, string files, string result, Recorder film, Hands hands)
{
    private readonly string _data = Path.Combine(Path.GetTempPath(), "film-data");
    private readonly StringBuilder _table = new();
    private AppWindow _window = new(0, "", default, 1);
    private string? _wrong;
    private static bool OnWindows => OperatingSystem.IsWindows();

    public void RunAll(string[]? only)
    {
        (string Name, Action Play)[] all =
        [
            ("01-first-start", FirstStart), ("02-opening", Opening), ("03-large-folder", LargeFolder), ("04-pictures", Pictures), ("05-views", Views), ("06-thirty-folders", ThirtyFolders),
            ("07-search", Search), ("08-quick-preview", QuickPreview), ("09-new-folder", NewFolder), ("10-copy", Copy), ("11-delete-undo", DeleteUndo), ("12-another-program", AnotherProgram),
            ("13-menus", Menus), ("14-tabs", Tabs), ("15-two-sides", TwoSides), ("16-resize", Resize), ("17-settings", Settings), ("18-dark-light", DarkLight), ("19-quick-clicks", QuickClicks),
            ("20-slow-click", SlowClick), ("21-wheel-and-bar", WheelAndBar), ("22-back-menu", BackMenu), ("23-tree", Tree), ("24-filter", Filter), ("25-groups", Groups),
            ("26-boxes", Boxes), ("27-tab-torn-off", TornOff), ("28-columns-by-keys", ColumnsByKeys), ("29-held-over-a-folder", HeldOverFolder)
        ];
        hands.SetDark(!OnWindows); // one system dark, the other light: both are looked at
        foreach (var (name, play) in all)
        {
            if (only is { Length: > 0 } && !only.Any(one => name.Contains(one, StringComparison.OrdinalIgnoreCase)))
                continue;
            _wrong = null;
            Console.WriteLine($"{DateTime.Now:T} {name}");
            hands.Way.Clear();
            try
            {
                play();
                if (Process.GetProcessesByName("OddExplorer").Length == 0)
                    _wrong = "The app is not running any more";
            }
            catch (Exception ex)
            {
                _wrong = ex.Message;
                Console.WriteLine(ex);
            }

            try
            {
                film.Finish();
                string text = new Report(film, hands.Way, result).Write(name, _wrong);
                _table.Append(text);
                Console.WriteLine(text);
            }
            catch (Exception ex)
            {
                Console.WriteLine(ex);
                _table.AppendLine($"## {name}").AppendLine().AppendLine($"**No report: {ex.Message}**").AppendLine();
            }

            File.WriteAllText(Path.Combine(result, "times.md"), _table.ToString());
            KeepLog(name);
            Quit();
            GC.Collect();
        }
    }

    // The app

    private void Quit()
    {
        if (Process.GetProcessesByName("OddExplorer").Length > 0)
            Start("--quit");
        for (int i = 0; i < 40 && Process.GetProcessesByName("OddExplorer").Length > 0; i++)
            Thread.Sleep(200);
        foreach (var process in Process.GetProcessesByName("OddExplorer"))
        {
            Console.WriteLine("It did not quit by itself.");
            process.Kill();
            process.WaitForExit();
        }

        Thread.Sleep(300);
    }

    private void KeepLog(string scene)
    {
        string logs = Path.Combine(_data, "logs");
        if (!Directory.Exists(logs))
            return;
        foreach (string log in Directory.GetFiles(logs))
        {
            Directory.CreateDirectory(Path.Combine(result, "logs"));
            try
            {
                using var from = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var to = File.Create(Path.Combine(result, "logs", scene + "-" + Path.GetFileName(log)));
                from.CopyTo(to);
            }
            catch (IOException ex)
            {
                Console.WriteLine(ex.Message);
            }
        }
    }

    private void Start(params string[] arguments)
    {
        var start = new ProcessStartInfo(program) { UseShellExecute = false };
        foreach (string argument in (string[])["--data", _data, .. arguments])
            start.ArgumentList.Add(argument);
        Process.Start(start);
    }

    private void Fresh(object? explorer = null, bool isNew = false)
    {
        Quit();
        for (int i = 0; Directory.Exists(_data); i++)
        {
            try { Directory.Delete(_data, true); }
            catch (IOException) when (i < 20) { Thread.Sleep(200); }
        }

        Directory.CreateDirectory(_data);
        if (isNew)
        {
            // Still the first start, but it says in its log where the time went.
            File.WriteAllText(Path.Combine(_data, "settings.json"), JsonSerializer.Serialize(new { WriteDiagnosticLogs = true }));
            return;
        }

        // The large folder is not in the search: reading it would be filmed together with everything else.
        File.WriteAllText(Path.Combine(_data, "settings.json"), JsonSerializer.Serialize(new
        {
            HasSetUp = true, WriteDiagnosticLogs = true, AutoCheckForUpdates = false, StartWithSystem = false, Folders = new[] { files },
            Explorer = explorer ?? Look()
        }));
    }

    private object Look(object[]? tabs = null, int width = 1160, int height = 720)
    {
        double scale = Scale();
        return new { Width = Math.Min(width, film.Width / scale - 60), Height = Math.Min(height, film.Height / scale - 60), Tabs = tabs ?? [], CurrentTab = 0 };
    }

    private double _scale;
    private double Scale() => _scale > 0 ? _scale : 1;

    /// <summary>Opens the app with a folder and waits until it stands still, before the film starts.</summary>
    private void Open(string folder, object? explorer = null, bool touched = true)
    {
        Fresh(explorer);
        hands.Jump(4, film.Height - 4);
        Start(folder.Length == 0 ? files : Path.Combine(files, folder));
        Find("- OddExplorer");
        Thread.Sleep(2500);
        Find("- OddExplorer");
        if (touched && !OnWindows)
        {
            Go(-220, 16); // so that the keys are heard for sure
            hands.Click();
            Thread.Sleep(700);
        }

        if (film.IsRunning)
            Mark($"opened again: {folder}");
        else
            film.Begin();
        Thread.Sleep(300);
    }

    private AppWindow? Seen(string title) => hands.Windows().Where(window => window.Title.Contains(title, StringComparison.Ordinal)).MaxBy(window => window.Box.Width * window.Box.Height);

    /// <summary>What is clicked from now on is in this window.</summary>
    private void Find(string title, int seconds = 25)
    {
        var clock = Stopwatch.StartNew();
        while (Seen(title) is not { } window)
        {
            if (clock.Elapsed.TotalSeconds > seconds)
                throw new InvalidOperationException($"No window has \"{title}\" in its title, but: {string.Join(", ", hands.Windows().Select(one => $"\"{one.Title}\" {one.Box}"))}");
            Thread.Sleep(15);
        }

        _window = Seen(title) ?? _window;
        _scale = _window.Scale;
    }

    // What a hand does. Places are counted from the left and top of the window, or from the right and bottom when they are negative.

    private int X(double x) => (int)((x < 0 ? _window.Box.Right : _window.Box.X) + x * Scale());
    private int Y(double y) => (int)((y < 0 ? _window.Box.Bottom : _window.Box.Y) + y * Scale());
    private void Mark(string name)
    {
        film.Mark(name, _window.Box, Scale());
        nint focus = hands.Focus();
        Console.WriteLine($"  {name}: the keys go to {(focus == _window.Id ? "the window" : $"another, {focus:x}, and the window is {_window.Id:x}")}");
    }

    private void Go(double x, double y, int milliseconds = 120)
    {
        hands.Move(X(x), Y(y), milliseconds);
        Thread.Sleep(150); // what lights up under the mouse is not the answer to the click
    }

    private void Click(string step, double x, double y, int button = 1)
    {
        Go(x, y);
        Mark(step);
        hands.Click(button);
    }

    private void Key(string step, string keys)
    {
        Mark(step);
        hands.Key(keys);
    }

    private void Keys(string keys, int times, int pause)
    {
        for (int i = 0; i < times; i++)
        {
            hands.Key(keys);
            Thread.Sleep(pause);
        }
    }

    private void Type(string text, int pause = 70)
    {
        foreach (char letter in text)
        {
            hands.Letter(letter);
            Thread.Sleep(pause);
        }
    }

    private void Wheel(int notches, int pause)
    {
        for (int i = 0; i < Math.Abs(notches); i++)
        {
            hands.Wheel(Math.Sign(notches));
            Thread.Sleep(pause);
        }
    }

    private void Drag(double fromX, double fromY, double toX, double toY, int milliseconds, bool press = false)
    {
        if (press)
            Go(fromX, fromY);
        hands.Button(1, true);
        Thread.Sleep(60);
        hands.Move(X(toX), Y(toY), milliseconds);
        Thread.Sleep(60);
        hands.Button(1, false);
    }

    /// <summary>Until nothing has changed for a while.</summary>
    private void Calm(int longest = 4000, int still = 450)
    {
        var clock = Stopwatch.StartNew();
        Thread.Sleep(still);
        while (clock.ElapsedMilliseconds < longest && film.SinceChange < still)
            Thread.Sleep(10);
    }

    private void GoTo(string step, string folder)
    {
        hands.Key("ctrl+l");
        Thread.Sleep(250);
        hands.Key("ctrl+a");
        Type(Path.Combine(files, folder), 8);
        Thread.Sleep(500);
        Key(step, "Return");
    }

    /// <summary>As ExplorerWindow.ViewKeys has them. 1 details, 2 list, 3 grid, 4 columns.</summary>
    private static string ViewKey(int which) => OnWindows ? $"ctrl+shift+{which switch { 1 => 6, 2 => 5, 3 => 3, _ => 8 }}" : $"ctrl+{which switch { 2 => 3, 3 => 2, _ => which }}";
    private const double FirstRow = 144, Row = 32, InFiles = 330;

    // The scenes

    private void FirstStart()
    {
        Fresh(isNew: true);
        hands.Jump(4, film.Height - 4);
        film.Begin();
        Thread.Sleep(300);
        if (OnWindows)
            Yardstick();
        Mark("start");
        Start();
        Find("OddExplorer");
        Calm(6000, 1200);
        Find("OddExplorer");
        Click("Next", -80, -40);
        Calm();
        Click("Back", -184, -40);
        Calm();
        Click("Next again", -80, -40);
        Calm();
        Click("Get started", -80, -40);
        Find("- OddExplorer");
        Calm(8000, 1500);
        Find("- OddExplorer");
        Mark("after it");
        Calm();
    }

    /// <summary>
    /// An empty window that has nothing to do with the app, started for the first time on this computer. What this needs, too, is not the fault of the app.
    /// </summary>
    private void Yardstick()
    {
        Mark("an empty window of Windows PowerShell, to compare");
        var clock = Stopwatch.StartNew();
        using var other = Process.Start(new ProcessStartInfo("powershell", ["-NoProfile", "-Command", "Add-Type -AssemblyName PresentationFramework; [void](New-Object System.Windows.Window -Property @{ Width = 600; Height = 400; Title = 'Yardstick'; WindowStartupLocation = 'CenterScreen' }).ShowDialog()"]) { UseShellExecute = false, CreateNoWindow = true })!;
        for (; !other.HasExited && other.MainWindowHandle == 0 && clock.Elapsed.TotalSeconds < 60; other.Refresh()) // other things of Windows move, too
            Thread.Sleep(10);
        Calm(5000, 1000);
        other.Kill();
        other.WaitForExit();
        Calm(5000, 1000);
    }

    private void Opening()
    {
        Fresh();
        if (!OnWindows)
            Process.Start("sudo", ["sh", "-c", "sync; echo 3 > /proc/sys/vm/drop_caches"])?.WaitForExit();
        hands.Jump(4, film.Height - 4);
        film.Begin();
        Thread.Sleep(300);
        Mark(OnWindows ? "first start after others" : "start from the disk");
        Start();
        Find("- OddExplorer");
        Calm(8000, 1200);
        Find("- OddExplorer");
        Click("close the window", -23, 16);
        Calm();
        Quit();
        Mark("start with nothing open");
        Start();
        Find("- OddExplorer");
        Calm(8000, 1200);
        Quit();
        Fresh(Look([new { Left = Path.Combine(files, "Mixed") }, new { Left = Path.Combine(files, "Photos") }, new { Left = Path.Combine(files, "Large") }, new { Left = files, Right = Path.Combine(files, "Mixed") }]));
        Mark("start with four last tabs");
        Start();
        Find("- OddExplorer");
        Calm(8000, 1200);
        Find("- OddExplorer");
        Key("next tab, pictures", "ctrl+Tab");
        Calm();
        Key("next tab, large folder", "ctrl+Tab");
        Calm();
        Key("next tab, two sides", "ctrl+Tab");
        Calm();
    }

    private void LargeFolder()
    {
        Open("Mixed");
        GoTo("open 50,000 files", "Large");
        Calm(8000, 1000);
        Go(InFiles, 400);
        Mark("wheel down, 30 quick notches");
        Wheel(-30, 25);
        Calm();
        Mark("wheel up, 10 notches");
        Wheel(10, 60);
        Calm();
        double bar = -7;
        Key("back to the top", "ctrl+Home");
        Calm();
        Go(bar, 137);
        Thread.Sleep(600);
        Mark("scroll bar dragged to the middle");
        hands.Button(1, true);
        Thread.Sleep(60);
        hands.Move(X(bar), Y(400), 1200);
        Thread.Sleep(200);
        Mark("scroll bar dragged on, quickly up and down");
        hands.Move(X(bar), Y(640), 200);
        hands.Move(X(bar), Y(200), 200);
        hands.Move(X(bar), Y(500), 200);
        hands.Button(1, false);
        Calm();
        Click("a file chosen", InFiles, FirstRow + 5 * Row);
        Calm();
        Key("End", "End");
        Calm();
        Key("Home", "Home");
        Calm();
        Mark("Page Down, 20 times");
        Keys("Page_Down", 20, 30);
        Calm();
        Click("sorted by size", -60, 104);
        Calm(6000, 800);
        Click("sorted by name", InFiles, 104);
        Calm(6000, 800);
    }

    private void Pictures()
    {
        Open("Mixed");
        GoTo("open 2,000 pictures", "Photos");
        Calm(5000, 800);
        Key("as a grid", ViewKey(3));
        Calm(8000, 1000);
        Go(InFiles, 400);
        Mark("wheel, 40 quick notches");
        Wheel(-40, 20);
        Calm(8000, 1000);
        Key("End", "End");
        Calm(8000, 1000);
        Key("Home", "Home");
        Calm(8000, 1000);
        Mark("Page Down, 8 times");
        Keys("Page_Down", 8, 150);
        Calm(8000, 1000);
        GoTo("another folder", "Mixed");
        Calm();
        Key("back to the grid", "alt+Left");
        Calm(8000, 1000);
    }

    private void Views()
    {
        Open("Mixed");
        foreach (var (number, name) in ((int, string)[])[(2, "list"), (3, "grid"), (4, "columns"), (1, "details"), (3, "grid again"), (1, "details again")])
        {
            Key(name, ViewKey(number));
            Calm(5000, 700);
        }

        Mark("all of them, quickly");
        for (int i = 0; i < 12; i++)
        {
            hands.Key(ViewKey(i % 4 + 1));
            Thread.Sleep(120);
        }

        Calm(5000, 700);
        Key("columns", ViewKey(4));
        Calm();
        Mark("a folder in the columns");
        hands.Key("Home");
        Thread.Sleep(300);
        hands.Key("Down");
        Thread.Sleep(300);
        hands.Key("Down");
        Calm();
        Key("into it", "Right");
        Calm();
        Click("clicked in the columns", InFiles, 112 + 3 * Row);
        Calm();
        Key("Down after the click", "Down");
        Calm();
    }

    private void ThirtyFolders()
    {
        Open("Deep");
        Key("the first chosen", "Home");
        Calm();
        Mark("one opened");
        hands.Key("Return");
        Calm();
        hands.Key("Home");
        Thread.Sleep(200);
        Mark("29 more, one after another");
        for (int i = 0; i < 29; i++)
        {
            hands.Key("Return");
            Thread.Sleep(110);
            hands.Key("Home");
            Thread.Sleep(40);
        }

        Calm();
        Mark("back 30 times");
        Keys("alt+Left", 30, 60);
        Calm();
        Mark("forward 30 times");
        Keys("alt+Right", 30, 60);
        Calm();
        Click("Back button", BackAt, 64);
        Calm();
        Key("up", "alt+Up");
        Calm();
    }

    private void Search()
    {
        Open("Mixed");
        Key("into the box", "ctrl+f");
        Calm(1500);
        Mark("typed: invoice");
        Type("invoice", 110);
        Calm(5000, 800);
        Mark("typed on: garden");
        Type(" garden", 110);
        Calm(5000, 800);
        Mark("seven letters taken away");
        Keys("BackSpace", 7, 60);
        Calm(5000, 800);
        Mark("something that is not there");
        Type("qqqq", 80);
        Calm(5000, 800);
        Key("Escape", "Escape");
        Calm();
        GoTo("the folder around it", "");
        Calm();
        hands.Key("ctrl+f");
        Thread.Sleep(300);
        Mark("one letter in everything");
        Type("a");
        Calm(6000, 1000);
        Mark("one more");
        Type("r");
        Calm(6000, 1000);
        Key("the first result opened by Down", "Down");
        Calm();
    }

    private void QuickPreview()
    {
        Open("Looks", touched: false);
        Key("the first chosen", "Home");
        Calm();
        Key("Space: a picture", "space");
        Calm(5000, 1200);
        Key("Down: a text", "Down");
        Calm(5000, 1200);
        Key("Down: a video", "Down");
        Calm(5000, 1200);
        Key("Down: a PDF", "Down");
        Calm(6000, 1500);
        Key("Down: a high picture", "Down");
        Calm(5000, 1200);
        Key("Down: a page", "Down");
        Calm(5000, 1200);
        Key("Down: something unknown", "Down");
        Calm(5000, 1200);
        Mark("back up through all, quickly");
        Keys("Up", 6, 150);
        Calm(6000, 1200);
        Key("Space: closed", "space");
        Calm();
        Key("the preview at the side", "alt+p");
        Calm(5000, 1000);
        Key("Down with it", "Down");
        Calm(5000, 1000);
    }

    private void NewFolder()
    {
        Open("Mixed");
        Key("new folder", "ctrl+shift+n");
        Calm();
        Mark("its name typed");
        Type("Summer trip", 60);
        Calm();
        Key("Enter", "Return");
        Calm();
        Key("rename", "F2");
        Calm();
        Mark("another name");
        Type("Autumn trip", 60);
        Thread.Sleep(200);
        Mark("Enter again");
        hands.Key("Return");
        Calm();
        Key("undone", "ctrl+z");
        Calm();
        Key("undone twice", "ctrl+z");
        Calm();
    }

    private void Copy()
    {
        Open("Many");
        Key("all chosen", "ctrl+a");
        Calm();
        Key("copied", "ctrl+c");
        Calm();
        GoTo("the empty target", "Target");
        Calm();
        Key("pasted", "ctrl+v");
        Thread.Sleep(2500);
        // The panel is at the right and bottom, above the line with the numbers.
        Click("canceled in the panel", -48, -125);
        Calm(8000, 1500);
        Key("the part undone", "ctrl+z");
        Calm(20000, 2000);
        Key("pasted again", "ctrl+v");
        Calm(60000, 3000);
        Key("all undone", "ctrl+z");
        Calm(60000, 6000);
    }

    private void DeleteUndo()
    {
        Open("Undo");
        Click("a file", InFiles, FirstRow + 2 * Row);
        Calm();
        Mark("four more, with Shift");
        for (int i = 0; i < 4; i++)
            hands.Key("shift+Down");
        Calm();
        Key("Delete", "Delete");
        Calm();
        Key("Ctrl+Z", "ctrl+z");
        Calm();
        Key("everything chosen", "ctrl+a");
        Calm();
        Key("everything deleted", "Delete");
        Calm(8000, 1200);
        Key("everything back", "ctrl+z");
        Calm(8000, 1200);
    }

    private void AnotherProgram()
    {
        Open("Busy");
        string folder = Path.Combine(files, "Busy");
        Click("a file chosen", InFiles, FirstRow + 6 * Row);
        Calm();
        Mark("one file added at the top");
        File.WriteAllText(Path.Combine(folder, "A new one.txt"), "new");
        Calm();
        Mark("it grows, ten times");
        for (int i = 0; i < 10; i++)
        {
            File.AppendAllText(Path.Combine(folder, "A new one.txt"), new string('x', 5000));
            Thread.Sleep(100);
        }

        Calm();
        Mark("it gets another name");
        File.Move(Path.Combine(folder, "A new one.txt"), Path.Combine(folder, "File 03 b.txt"));
        Calm();
        Mark("200 files added");
        for (int i = 0; i < 200; i++)
        {
            File.WriteAllText(Path.Combine(folder, $"Extra {i:000}.txt"), "x");
            Thread.Sleep(5);
        }

        Calm();
        Mark("200 files deleted");
        for (int i = 0; i < 200; i++)
            File.Delete(Path.Combine(folder, $"Extra {i:000}.txt"));
        Calm();
        Mark("the chosen file deleted");
        File.Delete(Path.Combine(folder, "File 06.txt"));
        Calm();
        Mark("the folder itself deleted");
        Directory.Delete(folder, true);
        Calm();
    }

    private void Menus()
    {
        Open("Mixed");
        Click("right click on a folder", InFiles, FirstRow + 2 * Row, 3);
        Calm();
        Mark("down through it");
        Keys("Down", 6, 120);
        Calm();
        Key("Escape", "Escape");
        Calm();
        Click("right click on a file", InFiles, FirstRow + 14 * Row, 3);
        Calm();
        Click("right click on another, with it open", InFiles - 30, // on the right of the mouse is the menu
            FirstRow + 8 * Row, 3);
        Calm();
        Key("Escape again", "Escape");
        Calm();
        Click("the menu of the window", OnWindows ? -26 : -24, 64);
        Calm();
        Key("closed", "Escape");
        Calm();
        Click("the menu with the views", -162, 64);
        Calm();
        Key("closed again", "Escape");
        Calm();
        Key("right click by keyboard", "shift+F10");
        Calm();
        hands.Key("Escape");
        Calm();
    }

    private double BackAt => OnWindows ? 24 : 244;
    private double TabsAt => OnWindows ? 8 : 228;

    private void Tabs()
    {
        Open("Mixed");
        Key("new tab", "ctrl+t");
        Calm();
        GoTo("a folder in it", "Photos");
        Calm();
        Key("another", "ctrl+t");
        Calm();
        GoTo("a folder in that", "Large");
        Calm(6000, 800);
        Mark("through the tabs, quickly");
        Keys("ctrl+Tab", 12, 90);
        Calm();
        Click("the first tab", TabsAt + 60, 24);
        Calm();
        Mark("dragged to the right end");
        Drag(TabsAt + 60, 24, TabsAt + 560, 24, 900);
        Calm();
        Mark("eight new ones, quickly");
        Keys("ctrl+t", 8, 70);
        Calm();
        Mark("eight closed, quickly");
        Keys("ctrl+w", 8, 70);
        Calm();
        Click("one closed with the middle button", TabsAt + 60, 24, 2);
        Calm();
        Key("and opened again", "ctrl+shift+t");
        Calm(6000, 800);
        Click("the plus", TabsAt + 3 * 220 + 20, 24);
        Calm();
    }

    private void TwoSides()
    {
        Open("Mixed");
        Key("two sides", "F9");
        Calm();
        GoTo("another folder at one side", "Photos");
        Calm(5000, 800);
        Key("the other side", "F6");
        Calm();
        Click("a file at the left", InFiles, FirstRow + 5 * Row + 28);
        Calm();
        double middle = OnWindows ? 690 : 696;
        Go(middle, 400);
        Mark("the line between them dragged");
        Drag(middle, 400, middle + 160, 400, 700);
        Calm();
        int there = InMixed();
        Mark("a file held over the other side");
        Go(InFiles, FirstRow + 12 * Row + 28);
        hands.Button(1, true);
        Thread.Sleep(80);
        hands.Move(X(1000), Y(420), 700);
        Thread.Sleep(700);
        Mark("and taken back");
        hands.Key("Escape");
        Thread.Sleep(100);
        hands.Move(X(1040), Y(460), 200); // the button is still down, and that is not a new drag
        hands.Button(1, false);
        Calm();
        if (InMixed() != there)
            _wrong = "Escape did not stop the drag: the file was moved";
        Mark("dragged there and let go");
        Go(InFiles, FirstRow + 12 * Row + 28);
        hands.Button(1, true);
        Thread.Sleep(80);
        hands.Move(X(1000), Y(420), 700);
        Thread.Sleep(300);
        hands.Button(1, false);
        Calm();
        if (InMixed() == there)
            _wrong ??= "The file was not moved";
        Key("undone", "ctrl+z");
        Calm();
        Key("one side again", "F9");
        Calm();
        Mark("on and off, quickly");
        Keys("F9", 8, 120);
        Calm();
    }

    // What hands are used to from other explorers.

    private void SlowClick()
    {
        Open("Mixed");
        Click("a folder chosen", InFiles - 40, FirstRow + 4 * Row);
        Calm(4000, 1200);
        Mark("a second, slow click on its name");
        hands.Click();
        Calm(4000, 1000);
        Mark("another name typed");
        Type("Slowly clicked", 50);
        Calm();
        Key("Enter", "Return");
        Calm();
        Key("undone", "ctrl+z");
        Calm();
        Click("one click beside the names", 700, FirstRow + 6 * Row);
        Calm(4000, 1200);
        Mark("a second there: nothing to rename");
        hands.Click();
        Calm(4000, 1000);
    }

    private void WheelAndBar()
    {
        Open("Mixed");
        Go(InFiles + 200, 400);
        Mark("Ctrl and the wheel, larger");
        hands.Hold("ctrl", true);
        Wheel(5, 250);
        hands.Hold("ctrl", false);
        Calm(5000, 800);
        Mark("and smaller again");
        hands.Hold("ctrl", true);
        Wheel(-5, 250);
        hands.Hold("ctrl", false);
        Calm(5000, 800);
        Click("the first tab again", TabsAt + 60, 24);
        Go(-9, 145);
        Calm(3000, 1500); // on Linux it is gone by now
        Mark("the handle of the scroll bar, down");
        hands.Button(1, true);
        hands.Move(X(-9), Y(500), 900);
        Calm();
        Mark("and up, with the mouse a bit beside it");
        hands.Move(X(-60), Y(200), 700);
        hands.Button(1, false);
        Calm();
        Click("a click under the handle", -9, 560);
        Calm();
        Open("Large");
        Go(-9, 145);
        Mark("the same with 50,000 files");
        hands.Button(1, true);
        hands.Move(X(-9), Y(600), 1200);
        hands.Button(1, false);
        Calm();
    }

    private void BackMenu()
    {
        Open("Mixed");
        GoTo("another folder", "Photos");
        Calm(5000, 800);
        GoTo("and another", "Looks");
        Calm();
        Click("right click on Back", BackAt, 64, 3);
        Calm();
        Click("the last one in it", BackAt + 40, 64 + 28 + 32);
        Calm(5000, 800);
        Click("right click on Forward", BackAt + 34, 64, 3);
        Calm();
        Key("closed", "Escape");
        Calm();
    }

    private void Tree()
    {
        Open(Path.Combine("Deep", "Level 01", "Level 02"));
        Key("the open folder among the places", "ctrl+shift+e");
        Calm(6000, 900);
        GoTo("another folder", "Mixed");
        Calm(6000, 900);
        Key("and again", "ctrl+shift+e");
        Calm(6000, 900);
        Mark("the wheel over it");
        Go(110, 400);
        Wheel(-6, 60);
        Calm();
        Mark("the mouse through it, quickly");
        Go(110, 160);
        hands.Move(X(110), Y(600), 500);
        Calm();
        hands.Move(X(200), Y(400));
        hands.Click();
        Mark("a click in it");
        Calm(6000, 900);
        Mark("Up, Down, Left, Right");
        foreach (string key in (string[])["Up", "Up", "Right", "Down", "Left", "Left"])
        {
            hands.Key(key);
            Thread.Sleep(250);
        }

        Calm();
    }

    private void Filter()
    {
        Open("Mixed");
        Key("the filter", "ctrl+shift+f");
        Calm();
        Mark("typed: garden");
        Type("garden", 90);
        Calm();
        Mark("three letters taken away");
        Keys("BackSpace", 3, 90);
        Calm();
        Key("Down, into the files", "Down");
        Calm();
        Key("Escape", "Escape");
        Calm();
        Key("Escape again", "Escape");
        Calm();
        Key("in a large folder", "ctrl+l");
        hands.Key("Escape");
        GoTo("the large folder", "Large");
        Calm(6000, 900);
        hands.Key("ctrl+shift+f");
        Calm();
        Mark("typed there: harbor");
        Type("harbor", 90);
        Calm(6000, 900);
        Key("Escape there", "Escape");
        Calm();
    }

    private void Groups()
    {
        // 4 is the kind: see ViewSettings.
        Open("Mixed", With("Standard", new { Group = 4 }));
        Click("the arrow of the first group", InFiles - 330 + (OnWindows ? 242 : 246), FirstRow + 2);
        Calm();
        Click("and opened again", InFiles - 330 + (OnWindows ? 242 : 246), FirstRow + 2);
        Calm();
        Mark("double click on its name");
        Go(InFiles - 40, FirstRow + 2);
        hands.Click();
        Thread.Sleep(60);
        hands.Click();
        Calm();
        Click("right click on it", InFiles - 40, FirstRow + 2, 3);
        Calm();
        Key("closed", "Escape");
        Calm();
    }

    private void Boxes()
    {
        Open("Mixed", With("ShowCheckBoxes", true));
        for (int i = 1; i < 5; i++)
        {
            Click($"box {i}", OnWindows ? 246 : 250, FirstRow + i * 2 * Row);
            Calm(2000, 300);
        }

        Click("one of them off again", OnWindows ? 246 : 250, FirstRow + 4 * Row);
        Calm();
        Open("Mixed", With("SmallRows", true));
        Click("small rows, one chosen", InFiles, FirstRow + 100);
        Calm();
        Keys("Down", 8, 60);
        Calm();
        Open("Mixed", With("OpenWithOneClick", true));
        Go(InFiles, FirstRow + 2 * Row);
        Mark("held over a folder, opened with one click");
        Calm(3000, 900);
        hands.Click();
        Calm(5000, 800);
    }

    private void TornOff()
    {
        Open("Mixed");
        Key("new tab", "ctrl+t");
        Calm();
        GoTo("a folder in it", "Photos");
        Calm(5000, 800);
        int before = hands.Windows().Count(window => window.Title.Contains("- OddExplorer", StringComparison.Ordinal));
        Mark("the first tab pulled out of the row");
        Drag(TabsAt + 60, 24, TabsAt + 160, 330, 900, press: true);
        Calm(6000, 1200);
        if (hands.Windows().Count(window => window.Title.Contains("- OddExplorer", StringComparison.Ordinal)) <= before)
            _wrong = "There is no second window";
        Find("- OddExplorer");
        Mark("the new window moved");
        Go(700, 20);
        Drag(700, 20, 760, 90, 500);
        Calm();
        Key("closed", "ctrl+w");
        Calm();
    }

    private void ColumnsByKeys()
    {
        Open("Deep");
        Key("columns", ViewKey(4));
        Calm(5000, 800);
        Key("the first", "Home");
        Calm();
        foreach (string key in (string[])["Right", "Right", "Right", "Left", "Down", "Right"])
        {
            Key(key, key);
            Calm(3000, 400);
        }

        Mark("eight levels in, quickly");
        for (int i = 0; i < 8; i++)
        {
            hands.Key("Home");
            Thread.Sleep(40);
            hands.Key("Right");
            Thread.Sleep(120);
        }

        Calm(5000, 800);
        Mark("and back, quickly");
        Keys("Left", 8, 90);
        Calm(5000, 800);
    }

    private void HeldOverFolder()
    {
        Open("Mixed");
        Go(InFiles, FirstRow + 2 * Row);
        Mark("a folder held over another, half a second");
        hands.Button(1, true);
        Thread.Sleep(60);
        hands.Move(X(InFiles + 200), Y(FirstRow + 8 * Row), 400);
        Thread.Sleep(450);
        Mark("Escape, and the button still down");
        hands.Key("Escape");
        Calm(4000, 1500);
        if (Seen("Mixed - OddExplorer") is null)
            _wrong = "The folder opened after Escape";
        Mark("let go");
        hands.Button(1, false);
        Calm();
        if (Directory.GetDirectories(Path.Combine(files, "Mixed", "Folder 08")).Length > 0)
            _wrong = "The folder was moved in spite of Escape";
        Go(InFiles, FirstRow + 2 * Row);
        Mark("held until it opens");
        hands.Button(1, true);
        Thread.Sleep(60);
        hands.Move(X(InFiles + 200), Y(FirstRow + 8 * Row), 400);
        Calm(4000, 1500);
        Mark("Escape there");
        hands.Key("Escape");
        Calm();
        hands.Button(1, false);
        Calm();
    }

    /// <summary>As the app starts for the scenes, with one more setting.</summary>
    private Dictionary<string, object> With(string setting, object value)
    {
        double scale = Scale();
        return new() { ["Width"] = Math.Min(1160, film.Width / scale - 60), ["Height"] = Math.Min(720, film.Height / scale - 60), ["Tabs"] = Array.Empty<object>(), ["CurrentTab"] = 0, [setting] = value };
    }

    private int InMixed() => Directory.GetFileSystemEntries(Path.Combine(files, "Mixed")).Length;

    private void Resize()
    {
        Open("Mixed", Look(width: 900, height: 600));
        double empty = _window.Box.Width / Scale() - 220;
        Go(empty, 20);
        Mark("the window moved");
        hands.Button(1, true);
        Thread.Sleep(60);
        hands.Move((int)(empty * Scale()) + 6, (int)(26 * Scale()), 600);
        Thread.Sleep(80);
        hands.Button(1, false);
        Calm();
        Find("- OddExplorer");
        Corner("smaller, to the smallest", 300, 200, 1500);
        Corner("larger, to the whole screen", film.Width / Scale() - 10, film.Height / Scale() - 10, 2000);
        Corner("quickly smaller", 700, 450, 350);
        Corner("quickly larger", 1200, 700, 350);
        Mark("the whole screen by double click");
        double top = _window.Box.Width / Scale() - 220;
        hands.Move(X(top), Y(16));
        hands.Click();
        Thread.Sleep(60);
        hands.Click();
        Calm();
        Find("- OddExplorer");
        Mark("and back");
        hands.Move(X(_window.Box.Width / Scale() - 220), Y(16));
        hands.Click();
        Thread.Sleep(60);
        hands.Click();
        Calm();

        void Corner(string step, double x, double y, int milliseconds)
        {
            // Where there is a shadow, the edge is taken hold of in it, as everywhere on GNOME.
            int inwards = _window.Shadow > 0 ? -4 : OnWindows ? 2 : 3;
            hands.Move(_window.Box.Right - inwards, _window.Box.Bottom - inwards);
            Thread.Sleep(300);
            Mark(step);
            hands.Button(1, true);
            Thread.Sleep(80);
            hands.Move((int)(x * Scale()), (int)(y * Scale()), milliseconds);
            Thread.Sleep(80);
            hands.Button(1, false);
            Calm();
            Find("- OddExplorer");
        }
    }

    private void Settings()
    {
        Open("Mixed");
        Key("Settings opened", "ctrl+comma");
        Find("Settings", 10);
        Calm();
        Find("Settings");
        double pages = OnWindows ? 157 : 134;
        foreach (var (number, name) in ((double, string)[])[(1, "Folders"), (2, "Search"), (3, "Inside files"), (4.45, "About"), (0, "General")])
        {
            Click(name, 90, pages + number * 40);
            Calm();
            Go(500, 400);
            Mark(name + ", scrolled");
            Wheel(-12, 30);
            Calm();
            Wheel(12, 5);
        }

        Mark("through all, quickly");
        for (int i = 0; i < 8; i++)
        {
            hands.Move(X(90), Y(pages + i % 4 * 40), 60);
            hands.Click();
            Thread.Sleep(90);
        }

        Calm();
        Click("the search in Settings", 110, OnWindows ? 109 : 86);
        Calm();
        Mark("typed: hidden");
        Type("hidden");
        Calm();
        Key("Enter", "Return");
        Calm();
        Click("closed", -23, 16);
        Calm();
    }

    private void DarkLight()
    {
        Open("Mixed");
        hands.Key("ctrl+comma");
        Find("Settings", 10);
        Calm();
        bool dark = !OnWindows;
        for (int i = 0; i < 4; i++)
        {
            dark = !dark;
            Mark(dark ? "dark" : "light");
            hands.SetDark(dark);
            Calm(5000, 900);
        }

        Click("Settings closed", -23, 16);
        Calm();
        Find("- OddExplorer");
        Mark(!dark ? "dark, one window" : "light, one window");
        hands.SetDark(!dark);
        Calm(5000, 900);
        hands.SetDark(!OnWindows);
        Calm();
    }

    private void QuickClicks()
    {
        Open("Mixed");
        Go(InFiles, FirstRow + 2 * Row);
        Mark("a folder opened by a double click");
        Twice();
        Calm();
        Click("Back", BackAt, 64);
        Calm();
        Go(InFiles, FirstRow + 3 * Row);
        Mark("six clicks on one folder");
        for (int i = 0; i < 6; i++)
        {
            hands.Click();
            Thread.Sleep(50);
        }

        Calm();
        GoTo("the folder again", "Mixed");
        Calm();
        Mark("one click on each of ten files");
        for (int i = 0; i < 10; i++)
        {
            hands.Move(X(InFiles), Y(FirstRow + i * Row), 30);
            hands.Click();
            Thread.Sleep(40);
        }

        Calm();
        Go(-40, 64);
        Go(BackAt, 64);
        Mark("Back and Forward, quickly");
        for (int i = 0; i < 4; i++)
        {
            hands.Jump(X(BackAt), Y(64));
            Twice();
            hands.Jump(X(BackAt + 34), Y(64));
            Twice();
        }

        Calm();
        Mark("the button for two sides, ten clicks");
        Go(-94, 64);
        for (int i = 0; i < 10; i++)
        {
            hands.Click();
            Thread.Sleep(50);
        }

        Calm();

        void Twice()
        {
            hands.Click();
            Thread.Sleep(40);
            hands.Click();
        }
    }
}
