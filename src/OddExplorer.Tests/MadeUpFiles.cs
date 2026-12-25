using System.Text;
using OddExplorer.Explorer;
using OddExplorer.Files;
using OddExplorer.Services;
using OddSnap.Models;
using OddSnap.Services;

namespace OddExplorer.Tests;

/// <summary>A folder with files that nobody owns, settings of somebody new, and the engine on both. Nothing outside of it is read.</summary>
internal sealed class MadeUpFiles : IDisposable
{
    private static readonly byte[] Sunset = MakePicture(640, 420, (x, y) => ((byte)(250 - y * 90 / 420), (byte)(150 - y * 60 / 420 + x * 30 / 640), (byte)(90 + y * 110 / 420)));
    private static readonly byte[] Lake = MakePicture(600, 400, (x, y) => y < 210 ? ((byte)(150 + y / 5), (byte)(195 + y / 8), (byte)235) : ((byte)(30 + x / 20), (byte)(105 + y / 12), (byte)(140 + x / 24)));

    public string Home { get; } = Directory.CreateTempSubdirectory("oddexplorer-test-").FullName;
    public string Root { get; }
    public AppSettings Settings => Service.Settings;
    public SettingsService Service { get; }
    public Finder? Finder { get; private set; }
    public MemoryClipboard Clipboard { get; }
    public FolderTrash Trash { get; private set; } = null!;
    private Workspace? _space;

    /// <summary>For the explorer: all of it works on the made-up files, with a trash of its own.</summary>
    public Workspace Space => _space ??= new Workspace(Service, Finder ?? Start(), new FileJobsOptions { JournalFolder = Path.Combine(Home, "journal"), Trash = Trash = new FolderTrash(Path.Combine(Home, "trash")) });

    public MadeUpFiles()
    {
        // The whole app looks at this computer, so there can be one at a time.
        if (Thread.CurrentThread.Name != AppThread.Name)
            throw new InvalidOperationException("Made-up files belong into AppThread.Run: here they would take the computer from a test that is running.");
        Root = Path.Combine(Home, "Files");
        Service = new SettingsService(Path.Combine(Home, "settings.json"));
        (Settings.HasSetUp, Settings.AutoCheckForUpdates) = (true, false);
        Service.Load();
        AppStoragePaths.Override = Path.Combine(Home, "data");
        Words.Home = Root;
        KnownPlaces.Current = new MadeUpComputer(this);
        // It stays, so that no test ever asks a phone of this computer.
        Shell.Phones.Current = new(new MadeUpPhone { IsAway = true });
        FileClipboard.Current = Clipboard = new MemoryClipboard();
        ItemMenu.SystemMenuIsOn = false;
        MediaView.StartsByItself = false;
        ExplorerWindow.EverybodySaysYes = true; // nobody is there to answer
        var today = DateTime.Now.Date.AddHours(9).AddMinutes(41);
        if (today > DateTime.Now)
            today = today.AddDays(-1);
        Text("Documents/Taxes/Invoice 2026-03 Lindner.txt", 0, "Invoice 2026-03\nLindner & Sons, Harbour Street 12\n\n14 oak boards, planed        420.00\nDelivery                      35.00\nTotal                        455.00\n\nPayable within 14 days. Thank you for your order.\n");
        Text("Documents/Taxes/Invoice 2026-02 Lindner.txt", 24, "Invoice 2026-02\nLindner & Sons\nTotal 212.50\n");
        Text("Documents/Taxes/Invoices overview.csv", 30, "Month,Total\nJanuary,180.00\nFebruary,212.50\nMarch,455.00\n");
        Text("Documents/Garden/Planting plan spring.md", 60, "# Planting plan\n\nRow 1: peas and carrots\nRow 2: onions\nRow 3: beans, after the last frost\n");
        Text("Documents/Letters/Letter to the landlord.txt", 24 * 12, "Dear Ms Okafor,\n\nthe heating in the hall has been cold since Monday.\n");
        Text("Documents/Recipes/Sourdough bread.txt", 24 * 40, "500 g flour, 350 g water, 100 g starter, 10 g salt\n");
        Text("Projects/weather-station/readme.md", 5, "# Weather station\n\nMeasures the temperature every minute.\n");
        Text("Projects/weather-station/src/main.py", 3, "import time\n\n\ndef read_sensor(port):\n    \"\"\"Returns the temperature in degrees.\"\"\"\n    return port.read(2) / 16\n\n\nwhile True:\n    print(read_sensor(PORT))\n    time.sleep(60)\n");
        Text("Projects/weather-station/src/invoice_mail.py", 24 * 5, "def send(invoice):\n    pass\n");
        Data("Pictures/2026 Lake trip/Lake in the morning.png", 24 * 20, Lake);
        Data("Pictures/2026 Lake trip/Sunset from the boat.png", 24 * 20 + 3, Sunset);
        Data("Pictures/Invoice photo.png", 50, Lake);
        Room("Videos/Lake trip, all of it.mp4", 24 * 19, 48_000_000);
        Room("Videos/Birthday.mov", 24 * 90, 31_000_000);
        Room("Music/Ada Moreau - Slow Tide.mp3", 24 * 200, 5_400_000);
        Room("Downloads/invoice-app-setup.exe", 24 * 8, 12_000_000);
        Room("Downloads/fonts.zip", 24 * 9, 2_300_000);
        Data("Downloads/Lake in the morning (1).png", 24 * 7, Lake);
        Text("Documents/Русский/Счёт за март.txt", 24 * 3, "Счёт\n");
        Text("Documents/日本語/請求書 3月.txt", 24 * 3, "請求書\n");
        foreach (string folder in (string[])["Desktop", "Drives/System", "Drives/Archive", "Drives/Camera", "Nextcloud"])
            Directory.CreateDirectory(PathOf(folder));
        Directory.SetLastWriteTimeUtc(Path.Combine(Root, "Documents", "Taxes"), today.ToUniversalTime());

        void Text(string path, double hours, string text) => Data(path, hours, Encoding.UTF8.GetBytes(text));
        // Only takes the room: writing it all for every test would be gigabytes.
        void Room(string path, double hours, int size) => Data(path, hours, Encoding.UTF8.GetBytes(path), size);
        void Data(string path, double hours, byte[] data, int size = 0)
        {
            string full = Path.Combine(Root, path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            using (var file = File.Create(full))
            {
                file.Write(data);
                file.SetLength(Math.Max(size, data.Length));
            }

            File.SetLastWriteTime(full, today.AddHours(-hours));
        }
    }

    /// <summary>As much as a folder of somebody has, for the picture that stands in the README.</summary>
    public void AddMore()
    {
        var day = DateTime.Now.Date.AddHours(9).AddMinutes(41);
        (string Name, int Hours, int Size)[] documents =
        [
            ("Apartment contract.pdf", 24 * 60, 412_000), ("Bicycle insurance.pdf", 24 * 33, 188_000), ("Birthday list.txt", 24 * 2, 640), ("Budget 2026.xlsx", 26, 48_200),
            ("Curriculum vitae.docx", 24 * 17, 61_000), ("Garden sketch.svg", 24 * 9, 22_400), ("Meeting notes.md", 4, 3_100), ("Talk about birds.pptx", 24 * 5, 7_400_000), ("Travel insurance.pdf", 24 * 21, 240_000)
        ];
        foreach (var (name, hours, size) in documents)
        {
            string path = PathOf("Documents/" + name);
            using (var file = File.Create(path))
                file.SetLength(size);
            File.SetLastWriteTime(path, day.AddHours(-hours));
        }

        foreach (string foreign in (string[])["Русский", "日本語"])
            Directory.Delete(PathOf("Documents/" + foreign), recursive: true);

        (string Name, (int R, int G, int B) Top, (int R, int G, int B) Low, (int R, int G, int B) Hills, double At)[] views =
        [
            ("Blue hour", (28, 42, 92), (214, 142, 128), (18, 26, 52), 0.62), ("First snow", (176, 198, 220), (238, 240, 244), (92, 112, 136), 0.5), ("Fog over the lake", (188, 198, 204), (224, 226, 222), (124, 140, 146), 0.68),
            ("From the summit", (66, 134, 206), (190, 220, 238), (38, 84, 74), 0.7), ("Harbour at dusk", (92, 58, 120), (244, 156, 104), (44, 30, 62), 0.72), ("Hut in the woods", (138, 180, 164), (222, 230, 200), (30, 64, 48), 0.4),
            ("Red evening", (150, 44, 58), (250, 176, 96), (54, 18, 34), 0.66)
        ];
        int count = 0;
        foreach (var view in views)
        {
            double phase = count * 1.7;
            string path = PathOf($"Pictures/2026 Lake trip/{view.Name}.png");
            File.WriteAllBytes(path, MakePicture(480, 320, (x, y) =>
            {
                double far = 320 * view.At - 34 * Math.Sin(x / 71.0 + phase) - 13 * Math.Sin(x / 23.0 + phase * 2), near = 320 * (view.At + 0.17) - 22 * Math.Sin(x / 97.0 + phase * 3);
                double down = y / 320.0, share = y > near ? 1 : y > far ? 0.62 : 0;
                byte Mix(int top, int low, int hill) => (byte)((top + (low - top) * down) * (1 - share) + hill * share);
                return (Mix(view.Top.R, view.Low.R, view.Hills.R), Mix(view.Top.G, view.Low.G, view.Hills.G), Mix(view.Top.B, view.Low.B, view.Hills.B));
            }));
            File.SetLastWriteTime(path, day.AddDays(-20).AddMinutes(++count * 37));
        }
    }

    /// <summary>The engine, with everything already read.</summary>
    public Finder Start(bool contents = false)
    {
        Settings.Folders = [Root];
        if (contents)
            Settings.ContentFolders = [Path.Combine(Root, "Documents"), Path.Combine(Root, "Projects")];
        Finder = new Finder(Settings, new OddExplorer.Engine.EngineOptions());
        Finder.Engine.Start();
        if (!Finder.Engine.WhenIdleAsync().Wait(TimeSpan.FromSeconds(30)))
            throw new TimeoutException("The made-up files were not read in time.");
        return Finder;
    }

    public string PathOf(string path) => Path.Combine(Root, path.Replace('/', Path.DirectorySeparatorChar));

    public void Dispose()
    {
        _space?.Dispose();
        KnownPlaces.Current = new KnownPlaces();
        Finder?.Dispose();
        Service.Dispose();
        AppStoragePaths.Override = null;
        try
        {
            Directory.Delete(Home, true);
        }
        catch (IOException)
        {
            // A program that scans new files can hold one for a moment. The system empties its temp folder.
        }
    }

    private static byte[] MakePicture(int width, int height, Func<int, int, (byte R, byte G, byte B)> color)
    {
        using var picture = new System.Drawing.Bitmap(width, height);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                var (r, g, b) = color(x, y);
                picture.SetPixel(x, y, System.Drawing.Color.FromArgb(r, g, b));
            }

        using var file = new MemoryStream();
        picture.Save(file, System.Drawing.Imaging.ImageFormat.Png);
        return file.ToArray();
    }
}
