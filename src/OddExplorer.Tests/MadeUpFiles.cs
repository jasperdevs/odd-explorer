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
    public AppSettings Settings { get; } = new() { HasSetUp = true, AutoCheckForUpdates = false };
    public SettingsService Service { get; }
    public Finder? Finder { get; private set; }
    public MemoryClipboard Clipboard { get; }
    public FolderTrash Trash { get; private set; } = null!;
    private Workspace? _space;

    /// <summary>For the explorer: all of it works on the made-up files, with a trash of its own.</summary>
    public Workspace Space => _space ??= new Workspace(Service, Finder ?? Start(), new FileJobsOptions { JournalFolder = Path.Combine(Home, "journal"), Trash = Trash = new FolderTrash(Path.Combine(Home, "trash")) });

    public MadeUpFiles()
    {
        Root = Path.Combine(Home, "Files");
        Service = new SettingsService(Path.Combine(Home, "settings.json"));
        Service.Load();
        AppStoragePaths.Override = Path.Combine(Home, "data");
        Words.Home = Root;
        KnownPlaces.Current = new MadeUpComputer(this);
        FileClipboard.Current = Clipboard = new MemoryClipboard();
        ItemMenu.SystemMenuIsOn = false;
        MediaView.StartsByItself = false;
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
