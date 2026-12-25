using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using OddExplorer.Explorer;
using OddExplorer.Files;
using Xunit;

namespace OddExplorer.Tests;

/// <summary>The folders in the sidebar and the order of the favorites, with made-up places.</summary>
public class TreeTests
{
    /// <summary>The made-up computer, with a server that answers when a test wants it to.</summary>
    private sealed class Computer(KnownPlaces inner) : KnownPlaces
    {
        public Func<string, List<Entry>?> Answer { get; set; } = _ => null;
        public List<Place> Servers { get; } = [];
        public (bool, string?) Leaves { get; set; } = (true, null);
        public override IReadOnlyList<Place> Standard() => inner.Standard();
        public override IReadOnlyList<Drive> Drives() => inner.Drives();
        public ManualResetEventSlim? Hangs { get; set; }
        public override IReadOnlyList<Place> Cloud() => Hangs is null ? inner.Cloud() : throw new IOException("made up");
        public override IReadOnlyList<Shell.Phone> Phones() => [];
        public override IReadOnlyList<Place> Network()
        {
            Hangs?.Wait();
            return Servers;
        }

        public override List<Entry> Folders(string path) => Answer(path) ?? base.Folders(path);
        public override (bool Works, string? Problem) Disconnect(Place place)
        {
            if (Leaves.Item1)
                Servers.Remove(place);
            return Leaves;
        }
    }

    private static Entry FolderOf(string name) => new(name, -1, 0, 0, EntryFlags.Folder);

    private static void With(Action<Sidebar, Window, MadeUpFiles, Computer> test, Action<Computer, MadeUpFiles>? before = null) => AppThread.Run(() =>
    {
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        using var files = new MadeUpFiles();
        var computer = new Computer(KnownPlaces.Current);
        KnownPlaces.Current = computer;
        before?.Invoke(computer, files);
        var sidebar = new Sidebar(files.Space);
        var window = new Window { Width = 280, Height = 600, Content = sidebar };
        window.Show();
        try
        {
            AppThread.Until(() => sidebar.ShownTree.Any() && computer.Servers.All(place => sidebar.LineOf(place.Path) is not null), "The places did not come.");
            AppThread.Settle();
            test(sidebar, window, files, computer);
        }
        finally
        {
            window.Close();
            sidebar.Close();
            AppThread.Settle();
        }
    });

    private static void Open(Sidebar sidebar, string path)
    {
        AppThread.Until(() => sidebar.LineOf(path)?.Open is not null, "The place is not in the sidebar.");
        sidebar.LineOf(path)!.Open!(true);
    }

    private static string[] Under(Sidebar sidebar, string place) => [.. sidebar.ShownTree.SkipWhile(name => name != place).Skip(1).TakeWhile(name => name.StartsWith(' '))];

    [Fact]
    public void ArrowsOpenWalkAndClose() => With((sidebar, window, files, _) =>
    {
        string documents = files.PathOf("Documents");
        Assert.Empty(Under(sidebar, "Documents"));
        sidebar.LineOf(documents)!.Focus();
        AppThread.Press(window, "Right");
        AppThread.Until(() => Under(sidebar, "Documents").Length > 3, "The folders did not come.");
        Assert.Equal([" Garden", " Letters", " Recipes", " Taxes"], Under(sidebar, "Documents")[..4]);
        AppThread.Press(window, "Right");
        AppThread.Press(window, "Down");
        Assert.Same(sidebar.LineOf(files.PathOf("Documents/Letters")), Keyboard.FocusedElement);
        AppThread.Press(window, "Right");
        AppThread.Until(() => Under(sidebar, "Documents").Contains("  No folders in it"), "Nothing says that it is empty.");
        AppThread.Press(window, "Down"); // over the sentence, which is no place
        Assert.Same(sidebar.LineOf(files.PathOf("Documents/Recipes")), Keyboard.FocusedElement);
        AppThread.Press(window, "Left");
        Assert.Same(sidebar.LineOf(documents), Keyboard.FocusedElement);
        AppThread.Press(window, "Left");
        Assert.Empty(Under(sidebar, "Documents"));
        Location? asked = null;
        sidebar.Requested += place => asked = place;
        AppThread.Press(window, "Right");
        AppThread.Press(window, "Right");
        AppThread.Press(window, "Enter");
        Assert.Equal(files.PathOf("Documents/Garden"), asked?.Path);
    });

    [Fact]
    public void ItFollowsWhatHappens() => With((sidebar, window, files, _) =>
    {
        string documents = files.PathOf("Documents");
        Open(sidebar, documents);
        AppThread.Until(() => Under(sidebar, "Documents").Length > 3, "The folders did not come.");
        sidebar.LineOf(files.PathOf("Documents/Garden"))!.Open!(true);
        AppThread.Until(() => Under(sidebar, "Documents").Contains("  No folders in it"), "It did not open.");
        AppThread.Wait(400); // until it is watched
        Directory.CreateDirectory(Path.Combine(documents, "Boats"));
        AppThread.Until(() => Under(sidebar, "Documents")[0] == " Boats", "The new folder is not there.");
        Directory.Move(Path.Combine(documents, "Garden"), Path.Combine(documents, "Yard"));
        AppThread.Until(() => Under(sidebar, "Documents").Contains(" Yard") && !Under(sidebar, "Documents").Contains(" Garden"), "The other name is not there.");
        Assert.Contains("  No folders in it", Under(sidebar, "Documents")); // still open
        sidebar.LineOf(files.PathOf("Documents/Boats"))!.Focus();
        Directory.Delete(Path.Combine(documents, "Boats"));
        AppThread.Until(() => !Under(sidebar, "Documents").Contains(" Boats"), "What was deleted is still there.");
        Assert.Same(sidebar.LineOf(documents), Keyboard.FocusedElement);
        // Nothing here holds a folder: the one above can still get another name.
        Directory.Move(files.PathOf("Documents/Letters"), files.PathOf("Documents/Post"));
        Directory.Move(documents, files.PathOf("Papers"));
        Directory.Move(files.PathOf("Papers"), documents);
    });

    [Fact]
    public void AnotherNameAtTheSamePlaceIsShown() => With((sidebar, window, files, _) =>
    {
        Open(sidebar, files.PathOf("Documents"));
        AppThread.Until(() => Under(sidebar, "Documents").Length > 3, "The folders did not come.");
        AppThread.Wait(400); // until it is watched
        Directory.Move(files.PathOf("Documents/Garden"), files.PathOf("Documents/Gardens"));
        AppThread.Until(() => Under(sidebar, "Documents")[0] == " Gardens", "The old name is still there.");
        Assert.NotNull(sidebar.LineOf(files.PathOf("Documents/Gardens")));
    });

    /// <summary>On Linux and a Mac the open folder itself is watched, and it says that it is gone before the one above says the new name.</summary>
    [Fact]
    public void AnOpenFolderWithAnotherNameIsNotGone() => With((sidebar, _, files, _) =>
    {
        Open(sidebar, files.PathOf("Documents"));
        AppThread.Until(() => Under(sidebar, "Documents").Length > 3, "The folders did not come.");
        for (int i = 0; i < 6; i++)
        {
            string from = files.PathOf("Documents/" + (i % 2 == 0 ? "Garden" : "Yard")), to = files.PathOf("Documents/" + (i % 2 == 0 ? "Yard" : "Garden"));
            sidebar.LineOf(from)!.Open!(true);
            AppThread.Until(() => Under(sidebar, "Documents").Contains("  No folders in it"), "It did not open.");
            AppThread.Wait(400); // until it is watched
            Directory.Move(from, to);
            AppThread.Until(() => sidebar.LineOf(to) is not null && sidebar.LineOf(from) is null, "The other name is not there.");
            AppThread.Until(() => Under(sidebar, "Documents").Contains("  No folders in it"), "It is taken for one that is gone.");
        }
    });

    [Fact]
    public void AServerThatHangsAndADriveThatFailsKeepNobodyAway()
    {
        using var hangs = new ManualResetEventSlim();
        AppThread.Run(() =>
        {
            AppThread.UseLook(AppThread.Looks[0], dark: true);
            using var files = new MadeUpFiles();
            var computer = new Computer(KnownPlaces.Current) { Hangs = hangs };
            computer.Servers.Add(new Place(PlaceKind.Network, "Office", files.PathOf("Server")));
            KnownPlaces.Current = computer;
            var sidebar = new Sidebar(files.Space);
            var window = new Window { Width = 280, Height = 600, Content = sidebar };
            window.Show();
            try
            {
                AppThread.Until(() => sidebar.LineOf(files.PathOf("Documents")) is not null, "One that hangs keeps all of them away.");
                Assert.Null(sidebar.LineOf(files.PathOf("Server")));
                Arranged? home = null;
                Task.Run(() => computer.All(places => home = HomePage.Build(places)));
                AppThread.Until(() => home?.Items.Length > 0, "The first page has nothing.");
                hangs.Set();
                AppThread.Until(() => sidebar.LineOf(files.PathOf("Server")) is not null, "It answered, and is not shown.");
            }
            finally
            {
                hangs.Set();
                window.Close();
                sidebar.Close();
                AppThread.Settle();
            }
        });
    }

    [Fact]
    public void AServerThatFailsOnceKeepsItsFolders() => With((sidebar, window, files, computer) =>
    {
        string server = files.PathOf("Server");
        bool isAway = false;
        computer.Answer = path => path == server ? isAway ? throw new FolderException(FolderProblem.Offline, path) : [FolderOf("Archive"), FolderOf("Projects")] : path.StartsWith(server, StringComparison.Ordinal) ? [FolderOf("Inner")] : null;
        sidebar.LineOf(server)!.Open!(true);
        AppThread.Until(() => Under(sidebar, "Office").Length == 2, "The folders did not come.");
        sidebar.LineOf(Path.Combine(server, "Archive"))!.Open!(true);
        AppThread.Until(() => Under(sidebar, "Office").Length == 3, "It did not open.");
        isAway = true;
        sidebar.LineOf(server)!.Open!(false);
        sidebar.LineOf(server)!.Open!(true);
        AppThread.Until(() => Under(sidebar, "Office").Length == 4, "Nothing says that the server is away.");
        Assert.Contains("  Inner", Under(sidebar, "Office"));
        isAway = false;
        sidebar.LineOf(server)!.Open!(false);
        sidebar.LineOf(server)!.Open!(true);
        AppThread.Until(() => Under(sidebar, "Office").Length == 3, "It still says that the server is away.");
    }, (computer, files) => computer.Servers.Add(new Place(PlaceKind.Network, "Office", files.PathOf("Server"))));

    [Fact]
    public void HiddenFoldersFollowTheSetting() => With((sidebar, window, files, _) =>
    {
        string hidden = Directory.CreateDirectory(files.PathOf("Documents/.kept")).FullName;
        if (OperatingSystem.IsWindows())
            File.SetAttributes(hidden, FileAttributes.Directory | FileAttributes.Hidden);
        Open(sidebar, files.PathOf("Documents"));
        AppThread.Until(() => Under(sidebar, "Documents").Length > 3, "The folders did not come.");
        Assert.DoesNotContain(" .kept", Under(sidebar, "Documents"));
        files.Space.Explorer.ShowHidden = true;
        files.Space.Changed();
        Assert.Contains(" .kept", Under(sidebar, "Documents"));
    });

    [Fact]
    public void AServerThatAnswersAfterFiveSecondsHoldsNothingUp() => EveryTime(AskSlowServer);

    /// <summary>On a busy PC everything is late now and then. What really holds the window up does so every time.</summary>
    internal static void EveryTime(Action test)
    {
        for (int left = 2; ; left--)
        {
            try
            {
                test();
                return;
            }
            catch (Xunit.Sdk.InRangeException) when (left > 0)
            {
            }
        }
    }

    private static void AskSlowServer() => With((sidebar, window, files, computer) =>
    {
        string server = files.PathOf("Server");
        int asked = 0;
        computer.Answer = path =>
        {
            if (path != server)
                return null;
            Interlocked.Increment(ref asked);
            Thread.Sleep(5000);
            return [FolderOf("Projects"), FolderOf("Archive")];
        };
        var clock = Stopwatch.StartNew();
        var line = sidebar.LineOf(server)!;
        line.Open!(true);
        line.Open!(false);
        line.Open!(true);
        long worst = 0;
        AppThread.Until(() => Under(sidebar, "Office") is ["  Opening the folder"] or [" Opening the folder"], "Nothing says that it is on its way.");
        Assert.InRange(clock.ElapsedMilliseconds, 0, 4000);
        // Meanwhile everything else goes on.
        sidebar.LineOf(files.PathOf("Documents"))!.Open!(true);
        AppThread.Until(() => Under(sidebar, "Documents").Length > 3, "Another folder has to wait.");
        Assert.InRange(clock.ElapsedMilliseconds, 0, 4500);
        while (Under(sidebar, "Office") is not [" Archive", " Projects"] && clock.ElapsedMilliseconds < 30_000)
        {
            long before = clock.ElapsedMilliseconds;
            AppThread.Settle();
            worst = Math.Max(worst, clock.ElapsedMilliseconds - before);
            Thread.Sleep(5);
        }

        Assert.Equal([" Archive", " Projects"], Under(sidebar, "Office"));
        Assert.InRange(worst, 0, 1000);
        Assert.InRange(asked, 1, 2);
    }, (computer, files) => computer.Servers.Add(new Place(PlaceKind.Network, "Office", files.PathOf("Server"))));

    [Fact]
    public void FiftyThousandFoldersAreOnlyAFewRows()
    {
        var output = TestContext.Current.TestOutputHelper;
        EveryTime(() => Open50000(line => output?.WriteLine(line)));
    }

    private static void Open50000(Action<string> say) => With((sidebar, window, files, computer) =>
    {
        string server = files.PathOf("Server");
        var many = Enumerable.Range(0, 50_000).Select(i => FolderOf($"Folder {(i * 7919L) % 50_000}")).ToList();
        computer.Answer = path => path == server ? many : null;
        var clock = Stopwatch.StartNew();
        sidebar.LineOf(server)!.Open!(true);
        long longest = 0;
        while (Under(sidebar, "Office").Length < 50_000 && clock.ElapsedMilliseconds < 60_000)
        {
            long before = clock.ElapsedMilliseconds;
            AppThread.Settle();
            longest = Math.Max(longest, clock.ElapsedMilliseconds - before);
        }

        long there = clock.ElapsedMilliseconds;
        Assert.Equal(" Folder 0", Under(sidebar, "Office")[0]);
        Assert.Equal(" Folder 10", Under(sidebar, "Office")[10]);
        AppThread.Until(() => sidebar.MadeRows > 0, "Nothing is drawn.");
        Assert.InRange(sidebar.MadeRows, 1, 40);
        sidebar.LineOf(server)!.Focus();
        AppThread.Press(window, "End");
        Assert.Same(sidebar.LineOf(Path.Combine(server, "Folder 49999")), Keyboard.FocusedElement);
        Assert.InRange(sidebar.MadeRows, 1, 40);
        say($"50,000 folders: there after {there} ms, walked to the last one after {clock.ElapsedMilliseconds} ms, the window waited {longest} ms at most");
        Assert.InRange(longest, 0, 2000);
    }, (computer, files) => computer.Servers.Add(new Place(PlaceKind.Network, "Office", files.PathOf("Server"))));

    [Fact]
    public void TheOpenFolderIsShown() => AppThread.Run(() =>
    {
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        using var files = new MadeUpFiles();
        files.Space.Explorer.Favorites = [files.PathOf("Documents"), files.PathOf("Projects")];
        var window = new ExplorerWindow(files.Space, [Location.Folder(files.PathOf("Projects/weather-station/src"))]);
        window.Show();
        try
        {
            AppThread.Until(() => window.Active.Items.Count > 0 && window.Sidebar.ShownTree.Any(), "The folder stayed empty.");
            AppThread.Wait(300);
            Assert.Empty(Under(window.Sidebar, "Projects")); // it stays calm until somebody wants it
            Assert.True(window.Press(Key.E, ModifierKeys.Control | ModifierKeys.Shift));
            AppThread.Until(() => window.Sidebar.MarkedPath == files.PathOf("Projects/weather-station/src"), "It is not shown in the tree.");
            Assert.Equal([" weather-station", "  src"], Under(window.Sidebar, "Projects"));

            files.Space.Explorer.TreeFollows = true;
            files.Space.Changed();
            window.Active.Go(Location.Folder(files.PathOf("Documents/Taxes")));
            AppThread.Until(() => window.Sidebar.MarkedPath == files.PathOf("Documents/Taxes"), "The tree did not follow.");
            // Somebody closes it again, and it does not open by itself.
            window.Sidebar.LineOf(files.PathOf("Documents"))!.Open!(false);
            window.Sidebar.Refresh();
            AppThread.Wait(300);
            Assert.Empty(Under(window.Sidebar, "Documents"));
        }
        finally
        {
            window.Close();
            AppThread.Settle();
        }
    });

    [Fact]
    public void FavoritesGetAnotherPlaceAndNewOnesGoBetween() => With((sidebar, window, files, _) =>
    {
        string One(string name) => files.PathOf(name);
        files.Space.Explorer.Favorites = [One("Documents"), One("Pictures"), One("Music")];
        sidebar.PutBefore([One("Music")], 0);
        Assert.Equal([One("Music"), One("Documents"), One("Pictures")], files.Space.Explorer.Favorites);
        sidebar.PutBefore([One("Music")], 2); // the line was between Documents and Pictures
        Assert.Equal([One("Documents"), One("Music"), One("Pictures")], files.Space.Explorer.Favorites);
        sidebar.PutBefore([One("Projects"), One("Videos")], 1);
        Assert.Equal([One("Documents"), One("Projects"), One("Videos"), One("Music"), One("Pictures")], files.Space.Explorer.Favorites);
        sidebar.PutBefore([One("Documents")], 5);
        Assert.Equal(One("Documents"), files.Space.Explorer.Favorites![^1]);
        AppThread.Until(() => sidebar.Shown.Skip(1).FirstOrDefault() == One("Projects"), "The sidebar shows the old order.");
    });

    [Fact]
    public void ReadingThePlacesAgainKeepsWhatIsOpen() => With((sidebar, window, files, _) =>
    {
        Open(sidebar, files.PathOf("Documents"));
        AppThread.Until(() => Under(sidebar, "Documents").Length > 3, "The folders did not come.");
        sidebar.LineOf(files.PathOf("Documents/Letters"))!.Focus();
        bool read = false;
        sidebar.DrivesRead += () => read = true;
        sidebar.Refresh();
        AppThread.Until(() => read, "The places were not read.");
        AppThread.Settle();
        Assert.True(Under(sidebar, "Documents").Length > 3);
        Assert.Same(sidebar.LineOf(files.PathOf("Documents/Letters")), Keyboard.FocusedElement);
    });

    [Theory]
    [InlineData(@"C:\", @"C:\Users\Ada", "Users/Ada")]
    [InlineData(@"C:\Users", @"C:\Users\", "")]
    [InlineData(@"C:\Users", @"C:\Users2\Ada", null)]
    [InlineData(@"\\server\share", @"\\server\share\a", "a")]
    public void TheWayBetweenTwoFolders(string from, string to, string? way)
    {
        if (OperatingSystem.IsWindows())
            Assert.Equal(way, FolderTree.Way(from, to) is { } names ? string.Join('/', names) : null);
    }
}
