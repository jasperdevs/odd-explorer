using System.Windows;
using DragDropEffects = System.Windows.DragDropEffects;
using System.Windows.Input;
using OddExplorer.Engine;
using OddExplorer.Explorer;
using OddExplorer.Services;
using OddExplorer.UI;
using OddSnap.Services;
using OddSnap.UI;
using Xunit;

namespace OddExplorer.Tests;

/// <summary>Faults that somebody found by using it, so that they stay away.</summary>
public class ReviewTests
{
    private const DragDropEffects Copy = DragDropEffects.Copy, Move = DragDropEffects.Move, Link = DragDropEffects.Link, All = Copy | Move | Link;

    [Fact]
    public void OnlyCopyMeansThatTheFileStays()
    {
        Assert.Equal(DropWish.Copy, Drops.Possible(DropWish.Move, Copy, ours: false));
        Assert.Equal(DropWish.Copy, Drops.Possible(DropWish.Ask, Copy, ours: false));
        Assert.Equal(DropWish.Move, Drops.Possible(DropWish.Move, All, ours: false));
        Assert.Null(Drops.Possible(DropWish.Copy, Link, ours: false));
        Assert.Equal(DropWish.Move, Drops.Possible(DropWish.Move, Copy, ours: true));
    }

    [Fact]
    public void NobodyIsToldThatFilesWereMoved()
    {
        foreach (DropWish wish in Enum.GetValues<DropWish>())
            for (int allowed = 0; allowed < 8; allowed++)
                Assert.Equal(DragDropEffects.None, Drops.Answered(wish, (DragDropEffects)allowed) & Move);
        Assert.Equal(Copy, Drops.Answered(DropWish.Move, All));
        Assert.Equal(Move, Drops.Shown(DropWish.Move, All));
        Assert.Equal(DragDropEffects.None, Drops.Shown(null, All));
    }

    [Fact]
    public void EveryDriveHasAName()
    {
        Assert.Equal("Computer", KnownPlaces.Named("/"));
        Assert.All(new KnownPlaces().Drives(), drive => Assert.NotEmpty(drive.Name));
    }

    [Theory]
    [InlineData(@"Could not find a part of the path 'C:\Users\ada\Divorce papers\a.txt'.")]
    [InlineData(@"Access to C:\Users\ada\Divorce papers is denied")]
    [InlineData("The JSON value could not be read. Path: $['/home/ada/Divorce papers'].View")]
    [InlineData("no such file: /home/ada/Divorce papers")]
    [InlineData(@"\\server\Divorce papers is offline")]
    [InlineData("“Divorce papers” is gone")]
    public void TheLogHasNoNames(string message)
    {
        string entry = AppDiagnostics.Entry("ERROR", "test", message, new IOException(message, new InvalidOperationException(message)));
        Assert.DoesNotContain("Divorce", entry, StringComparison.Ordinal);
        Assert.DoesNotContain("ada", entry, StringComparison.Ordinal);
        Assert.Contains("System.IO.IOException", entry, StringComparison.Ordinal);
    }

    private static void With(string folder, Action<ExplorerWindow, MadeUpFiles> test) => AppThread.Run(() =>
    {
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        using var files = new MadeUpFiles();
        var window = new ExplorerWindow(files.Space, [Location.Folder(files.PathOf(folder))]);
        window.Show();
        try
        {
            AppThread.Until(() => window.Active.Items.Count > 0, "The folder stayed empty.");
            test(window, files);
        }
        finally
        {
            window.Close();
            AppThread.Settle();
        }
    });

    private static void Choose(ExplorerWindow window, string name) => window.Active.Items.Select(window.Active.Items.Items.Where(item => item.Name == name));

    [Fact]
    public void WhatWasSkippedCanBePastedAgain() => With("Documents/Taxes", (window, files) =>
    {
        const string name = "Invoice 2026-02 Lindner.txt";
        File.WriteAllText(files.PathOf("Documents/Letters/" + name), "another");
        Choose(window, name);
        window.Commands.Copy(cut: true);
        window.Active.Go(Location.Folder(files.PathOf("Documents/Letters")));
        AppThread.Until(() => window.Active.Items.Items.Any(item => item.Name == name), "The other folder did not open.");
        int asked = 0;
        window.AnswerForTests = question => { asked++; question.Answer(OddExplorer.Files.Choice.Skip); };
        window.Commands.Paste();
        AppThread.Until(() => asked > 0 && files.Space.Jobs.All.All(job => job.IsFinished), "The question was not answered.");
        AppThread.Wait(200);
        Assert.True(File.Exists(files.PathOf("Documents/Taxes/" + name)));
        Assert.NotNull(files.Clipboard.Get());
        // Without the other one it works, and then there is nothing left to paste.
        File.Delete(files.PathOf("Documents/Letters/" + name));
        window.Commands.Paste();
        AppThread.Until(() => files.Clipboard.Get() is null, "What was moved can still be pasted.");
        Assert.False(File.Exists(files.PathOf("Documents/Taxes/" + name)));
    });

    [Fact]
    public void PuttingBackCanBeUndone() => With("Documents/Taxes", (window, files) =>
    {
        string path = files.PathOf("Documents/Taxes/Invoice 2026-02 Lindner.txt");
        files.Space.Jobs.Delete([path]);
        AppThread.Until(() => files.Trash.List().Count == 1 && !File.Exists(path), "It was not deleted.");
        window.Active.Go(Location.Trash);
        AppThread.Until(() => window.Active.Items.Count == 1, "The trash is not shown.");
        window.RestoreTrashed(window.Active, window.Active.Items.Items);
        AppThread.Until(() => File.Exists(path) && window.Active.Items.Count == 0, "It is not back.");
        window.Commands.Undo();
        AppThread.Until(() => !File.Exists(path) && files.Trash.List().Count == 1, "Undo did not work.");
    });

    [Fact]
    public void AWrongNameStaysToBeMadeRight() => With("Documents/Taxes", (window, files) =>
    {
        const string name = "Invoice 2026-02 Lindner.txt";
        Choose(window, name);
        var item = window.Active.Items.Current!;
        window.Commands.RenameTo(window.Active, window.Active.Items, item, "a/b.txt");
        AppThread.Until(() => window.Active.Items.RenameBox?.Text == "a/b.txt", "What was typed is gone.");
        Assert.True(File.Exists(files.PathOf("Documents/Taxes/" + name)));
    });

    [Fact]
    public void HalfAWindowKeepsDateAndSize() => With("Documents", (window, files) =>
    {
        var list = window.Active.Items;
        Assert.Contains(list.Header.Shown, column => column.Key == SortKey.Kind);
        window.OpenBeside(Location.Folder(files.PathOf("Pictures")));
        // Both sides get their room one after the other, on a slow computer over several turns.
        AppThread.Until(() => list.Header.Shown.Select(column => column.Key).SequenceEqual([SortKey.Name, SortKey.Modified, SortKey.Size]), "Half a window does not show the date and the size.");
        AppThread.Until(() => Math.Abs(list.ActualWidth - list.Header.Shown.Sum(column => column.Width)) < 40, "The columns are not as wide as the list.");
    });

    [Fact]
    public void ManyFoldersOpenOnlyAFewTabs() => With("Documents/Taxes", (window, files) =>
    {
        string many = files.PathOf("Many");
        for (int i = 0; i < 40; i++)
            Directory.CreateDirectory(Path.Combine(many, "Folder " + i));
        window.Active.Go(Location.Folder(many));
        AppThread.Until(() => window.Active.Items.Count == 40, "The folders are not there.");
        window.Active.Items.SelectAll();
        window.Active.Items.OpenChosen(elsewhere: false);
        Assert.Equal(16, window.Tabs.Count);
    });

    [Fact]
    public void ANewFolderInColumnsCanBeNamed() => With("Documents/Taxes", (window, files) =>
    {
        window.Active.Use(window.Active.View with { View = ViewKind.Columns });
        AppThread.Until(() => window.Active.Items.Count > 0, "The column stayed empty.");
        window.Commands.NewFolder();
        AppThread.Until(() => window.Active.Lists.Any(list => list.IsRenaming), "The new folder can't be named.");
        Assert.True(Directory.Exists(files.PathOf("Documents/Taxes/New folder")));
    });

    /// <summary>What is new goes where the address says, and the address says what the last column shows.</summary>
    [Fact]
    public void InColumnsNewThingsGoWhereTheAddressSays() => With("Documents", (window, files) =>
    {
        var pane = window.Active;
        pane.Use(pane.View with { View = ViewKind.Columns });
        AppThread.Until(() => pane.Items.Items.Any(item => item.Name == "Taxes"), "The column stayed empty.");
        string taxes = files.PathOf("Documents/Taxes");
        void ChooseTaxes()
        {
            var first = pane.Lists.ElementAt(1);
            first.Select([first.Items.First(item => item.Name == "Taxes")]);
            pane.Columns!.Clicked(pane.Columns.All[0]);
            AppThread.Until(() => pane.Lists.Count() == 3 && pane.Place.Path == taxes && pane.Lists.Last().Count > 0, "The second column stayed empty.");
        }

        ChooseTaxes();
        Assert.Equal(taxes, pane.Place.Path);
        Assert.Equal(taxes, pane.Folder);
        window.Commands.NewFolder();
        AppThread.Until(() => pane.Lists.Any(list => list.IsRenaming), "The new folder can't be named.");
        Assert.True(Directory.Exists(Path.Combine(taxes, "New folder")));
        Assert.False(Directory.Exists(files.PathOf("Documents/New folder")));
        pane.Lists.First(list => list.IsRenaming).EndRename(false);

        // A ZIP of it, and a folder with it inside, are beside it.
        ChooseTaxes();
        window.Commands.Compress();
        AppThread.Until(() => File.Exists(files.PathOf("Documents/Taxes.zip")), "There is no ZIP file beside the folder.");
        AppThread.Settle();
        ChooseTaxes();
        window.Commands.NewFolder(withChosen: true);
        AppThread.Until(() => Directory.Exists(files.PathOf("Documents/New folder/Taxes")), "The folder is not in the new one.");
    });

    [Fact]
    public void EnterGoesIntoTheNextColumn() => With("Documents", (window, _) =>
    {
        var pane = window.Active;
        pane.Use(pane.View with { View = ViewKind.Columns });
        AppThread.Until(() => pane.Items.Items.Any(item => item.Name == "Taxes"), "The column stayed empty.");
        var first = pane.Items;
        first.Select([first.Items.First(item => item.Name == "Taxes")]);
        AppThread.Until(() => pane.Lists.Count() == 3 && pane.Lists.Last().Count > 0, "The second column stayed empty.");
        first.OpenChosen(elsewhere: false);
        AppThread.Settle();
        Assert.Same(pane.Lists.Last(), pane.Items);
        Assert.Single(pane.Items.Chosen);
    });

    [Fact]
    public void TabsAreKeptWhenAnEmptyWindowClosesLast() => AppThread.Run(() =>
    {
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        using var files = new MadeUpFiles();
        var first = new ExplorerWindow(files.Space, [Location.Folder(files.PathOf("Documents")), Location.Folder(files.PathOf("Pictures"))]);
        first.Show();
        var second = new ExplorerWindow(files.Space, [Location.Home]);
        second.Show();
        first.Close();
        second.Close();
        AppThread.Settle();
        Assert.Equal(2, files.Space.Explorer.Tabs.Count);
    });

    [Fact]
    public void FilesGoToTheColumnUnderTheMouse() => With("Documents", (window, files) =>
    {
        window.Active.Use(window.Active.View with { View = ViewKind.Columns });
        AppThread.Until(() => window.Active.Items.Items.Any(item => item.Name == "Taxes"), "The column stayed empty.");
        window.Active.Items.Select([window.Active.Items.Items.First(item => item.Name == "Taxes")]);
        AppThread.Until(() => window.Active.Lists.Count() == 3 && window.Active.Lists.Last().Count > 0, "The second column stayed empty.");
        var (first, second) = (window.Active.Lists.ElementAt(1), window.Active.Lists.Last());
        string[] one = [second.Items.First(item => !item.IsFolder).Path];
        Assert.Equal(DropWish.Move, first.WhatWouldHappen!(null, one, null));
        Assert.Null(second.WhatWouldHappen!(null, one, null));
    });

    [Fact]
    public void TypingAPlaceGoesOnWhenADriveComes() => With("Documents", (window, _) =>
    {
        window.Address.StartTyping();
        window.Address.Box.Text = "C:/half a pa";
        window.Address.Show(Location.Folder(window.Active.Folder!));
        Assert.True(window.Address.IsTyping);
        Assert.Equal("C:/half a pa", window.Address.Box.Text);
        window.Address.Show(Location.Home);
        Assert.False(window.Address.IsTyping);
    });

    [Fact]
    public void WhatIsInTheTrashIsNotTheFileAtItsOldPlace()
    {
        var entry = new Files.Entry("a.txt", 1, 0, 0, Files.EntryFlags.None);
        Assert.Equal("/trash/1", new Item("/old", entry) { Trashed = new Files.TrashedItem("/trash/1", "/old/a.txt", DateTime.UtcNow, entry) }.ContentPath);
        var plain = new Item("/old", entry);
        Assert.Equal(plain.Path, plain.ContentPath);
    }

    [Fact]
    public void UninstallingTakesAllButWhatWasCutOff()
    {
        string folder = Directory.CreateTempSubdirectory("oddexplorer-test").FullName;
        string journal = Path.Combine(folder, "journal");
        void Fill()
        {
            Directory.CreateDirectory(Path.Combine(folder, "logs"));
            File.WriteAllText(Path.Combine(folder, "logs", "a.log"), "");
            File.WriteAllText(Path.Combine(folder, "settings.json"), "");
            Directory.CreateDirectory(journal);
            File.WriteAllText(Path.Combine(journal, "1.step"), "");
        }

        Fill();
        AppStoragePaths.Remove(folder);
        Assert.False(Directory.Exists(folder));
        Fill();
        File.WriteAllText(Path.Combine(journal, "2.job"), "");
        AppStoragePaths.Remove(folder);
        Assert.Equal([journal], Directory.GetFileSystemEntries(folder));
        Directory.Delete(folder, recursive: true);
    }

    [Fact]
    public void WhatIsOnlyLentNeverMoves() => With("Documents/Taxes", (window, files) =>
    {
        string documents = files.PathOf("Documents"), music = files.PathOf("Music");
        Assert.Equal(DropWish.Move, Commands.WishFor(music, [documents], null));
        Assert.Equal(DropWish.Link, Commands.WishFor(music, [documents], null, isLent: true));
        Assert.Equal(DropWish.Copy, Commands.WishFor(music, [documents], DropWish.Copy, isLent: true));
        Assert.Null(Commands.WishFor(music, [documents], DropWish.Move, isLent: true));
        Assert.Null(Commands.WishFor(files.PathOf(""), [documents], null, isLent: true)); // it is there already
        Assert.False(window.Active.Items.OnlyLends);
        window.Active.Go(Location.Home);
        Assert.True(window.Active.Items.OnlyLends);
    });

    [Fact]
    public void TheFirstFolderDoesNotTakeThePlaceOfAllDrives()
    {
        List<string> folders = [];
        SettingsWindow.Add(folders, "/more", ["/a", "/b"]);
        Assert.Equal(["/a", "/b", "/more"], folders);
        SettingsWindow.Add(folders, "/more", ["/a", "/b"]);
        Assert.Equal(3, folders.Count);
        List<string> contents = [];
        SettingsWindow.Add(contents, "/words", usual: null);
        Assert.Equal(["/words"], contents);
    }

    [Fact]
    public void TheListKeepsWhatWasChosen() => AppThread.Run(() =>
    {
        var list = new ResultList();
        list.Show([Row("b"), Row("c"), Row("d")], keepPlace: false);
        Assert.Equal("b", list.Current?.Name);
        // Only offered so far: the first one stays the first one.
        list.Show([Row("a"), Row("b"), Row("c"), Row("d")], keepPlace: true);
        Assert.Equal("a", list.Current?.Name);
        list.Move(1, extend: false);
        list.Move(1, extend: true);
        Assert.Equal(["b", "c"], list.Chosen.Select(row => row.Name));
        list.Show([Row("0"), Row("a"), Row("b"), Row("c"), Row("d")], keepPlace: true);
        Assert.Equal(["b", "c"], list.Chosen.Select(row => row.Name));
        Assert.Equal("c", list.Current?.Name);
        list.Show([Row("0"), Row("a"), Row("b"), Row("d")], keepPlace: true);
        Assert.Equal(["b"], list.Chosen.Select(row => row.Name));
        Assert.Equal("b", list.Current?.Name);

        static SearchRow Row(string name) => new() { Name = name, Folder = "folder" };
    });

    [Fact]
    public void SearchingWithoutTheListUnderstandsTheSameWords() => AppThread.Run(() =>
    {
        using var files = new MadeUpFiles();
        Assert.Equal(["Invoices overview.csv"], Found("*.csv"));
        Assert.Equal(["Invoice 2026-02 Lindner.txt"], Found("invoice lindner -03"));
        Assert.Equal(["Invoice photo.png"], Found("invoice kind:picture"));
        Assert.Equal(["Birthday.mov", "Lake trip, all of it.mp4"], Found("size:>20mb"));
        Assert.Equal(["Letter to the landlord.txt"], Found("\"to the landlord\""));
        Assert.False(FolderSearch.Can("oak", new Filters { InsideFiles = true }));
        Assert.True(FolderSearch.Can("oak", new Filters()));

        string[] Found(string text)
        {
            var found = new List<string>();
            FolderSearch.Find(files.Root, text, new Filters(), 1000, item => { lock (found) found.Add(item.Name); }, CancellationToken.None);
            return [.. found.Order(StringComparer.Ordinal)];
        }
    });

    [Fact]
    public void NothingCanBeDoneWithTheFilesOfTheFolderBefore() => With("Documents/Taxes", (window, files) =>
    {
        Choose(window, "Invoice 2026-02 Lindner.txt");
        Assert.Single(window.Active.Chosen);
        window.Active.Go(Location.Folder(files.PathOf("Documents/Letters")));
        // The new address stands there already, the new files do not.
        Assert.True(window.Active.IsLate);
        Assert.Empty(window.Active.Chosen);
        AppThread.Until(() => !window.Active.IsLate, "The other folder did not open.");
        Assert.Equal(["Letter to the landlord.txt"], window.Active.Items.Items.Select(item => item.Name));
    });

    [Fact]
    public void GoingBackChoosesTheSameFileOfOneName() => With("Documents", (window, files) =>
    {
        // Two files of one name in one search: going back chooses the one that was chosen.
        File.WriteAllText(files.PathOf("Documents/Letters/same name.txt"), "1");
        File.WriteAllText(files.PathOf("Documents/Recipes/same name.txt"), "2");
        Assert.True(files.Finder!.Engine.WhenIdleAsync().Wait(TimeSpan.FromSeconds(30)));
        window.Active.Go(new Location(PageKind.Search, files.PathOf("Documents"), "same name", new Filters { Folder = files.PathOf("Documents") }));
        AppThread.Until(() => window.Active.Items.Count == 2, "Both are not found.");
        string second = window.Active.Items.Items[1].Path;
        window.Active.Items.Select([window.Active.Items.Items[1]]);
        window.Active.Go(Location.Folder(files.PathOf("Music")));
        AppThread.Until(() => !window.Active.IsLate, "Music did not open.");
        window.Active.Back();
        AppThread.Until(() => !window.Active.IsLate && window.Active.Items.Count == 2, "The search did not come back.");
        AppThread.Until(() => window.Active.Chosen.Count > 0, "Nothing is chosen.");
        Assert.Equal([second], window.Active.Chosen.Select(item => item.Path));
    });

    [Fact]
    public void GoingBackChoosesTheSameInFoldersAndOnPages() => With("Documents/Taxes", (window, files) =>
    {
        for (int i = 0; i < 2; i++) // also the second time
        {
            window.Active.Go(Location.Home);
            AppThread.Until(() => !window.Active.IsLate && window.Active.Items.Count > 1, "The first page did not open.");
            string place = window.Active.Items.Items[1].Name;
            window.Active.Items.Select([window.Active.Items.Items[1]]);
            window.Active.Go(Location.Folder(files.PathOf("Documents/Taxes")));
            AppThread.Until(() => !window.Active.IsLate && window.Active.Items.Count == 3, "The folder did not open.");
            Choose(window, "Invoices overview.csv");
            window.Active.Back();
            AppThread.Until(() => window.Active.Chosen is [{ } one] && one.Name == place, "The first page forgot what was chosen.");
            window.Active.Forward();
            AppThread.Until(() => window.Active.Chosen is [{ Name: "Invoices overview.csv" }], "The folder forgot what was chosen.");
        }
    });

    [Fact]
    public void AFolderThatTheListLeavesOutIsSearchedOnTheSpot() => AppThread.Run(() =>
    {
        using var files = new MadeUpFiles();
        files.Settings.LeftOut = [files.PathOf("Music")];
        var window = new ExplorerWindow(files.Space, [Location.Folder(files.PathOf("Music"))]);
        window.Show();
        try
        {
            Assert.True(files.Finder!.Knows(files.PathOf("Documents")));
            Assert.False(files.Finder.Knows(files.PathOf("Music")));
            window.Active.Go(new Location(PageKind.Search, files.PathOf("Music"), "tide", new Filters { Folder = files.PathOf("Music") }));
            AppThread.Until(() => window.Active.Items.Items is [{ Name: "Ada Moreau - Slow Tide.mp3" }], "The song is not found.");
        }
        finally
        {
            window.Close();
            AppThread.Settle();
        }
    });

    [Fact]
    public void NothingFoundSaysThatWordsInsideFilesCanBeFoundToo() => With("Documents", (window, files) =>
    {
        int asked = 0;
        window.InsideFilesRequested += () => asked++;
        files.Service.Settings.ContentFolders = [];
        // Only written in a file, and nothing is called that.
        window.Active.Go(new Location(PageKind.Search, "", "planed", new Filters()));
        AppThread.Until(() => window.Active.MessageButton is not null, "Nothing is offered.");
        Click();
        Assert.Equal(1, asked); // everywhere: which folders is said in the settings

        var here = new Location(PageKind.Search, files.PathOf("Documents"), "planed", new Filters { Folder = files.PathOf("Documents") });
        window.Active.Go(here);
        AppThread.Until(() => !window.Active.IsLate && window.Active.MessageButton is not null, "Nothing is offered in a folder.");
        window.SaysYes = false;
        Click();
        Assert.Empty(files.Service.Settings.ContentFolders);
        window.SaysYes = true;
        Click();
        Assert.Equal([files.PathOf("Documents")], files.Service.Settings.ContentFolders);
        Assert.True(window.Active.Place.Filters?.InsideFiles);
        AppThread.Until(() => window.Active.Message is "Not found yet" or "" || window.Active.Items.Count > 0, "It says that there is nothing, and reads.");
        AppThread.Until(() => window.Active.Items.Items is [{ Name: "Invoice 2026-03 Lindner.txt" }], "What was read is not found by itself.");
        Assert.Equal(1, asked);
        // And where in the file it is.
        window.ToggleDetails();
        window.Active.Items.Select(window.Active.Items.Items);
        AppThread.Until(() => window.Details.FactsForTests.Contains("oak boards, planed", StringComparison.Ordinal), "The words around it are not shown.");

        // Everything is read now, so nothing means nothing.
        window.Active.Go(here with { Query = "zzzzqqqq", Filters = here.Filters! with { InsideFiles = true } });
        AppThread.Until(() => window.Active.Message == "Nothing found", "It does not say that there is nothing.");
        Assert.Null(window.Active.MessageButton);
        // A folder beside it is not read.
        window.Active.Go(new Location(PageKind.Search, files.PathOf("Projects"), "temperature", new Filters { Folder = files.PathOf("Projects"), InsideFiles = true }));
        AppThread.Until(() => window.Active.Message == "Words inside files are not searched here" && window.Active.MessageButton is not null, "It does not say that nobody looked.");

        void Click() => window.Active.MessageButton!.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    });

    [Fact]
    public void EscapeLeavesASearchAlsoAfterAFilterWasClicked() => With("Documents", (window, files) =>
    {
        window.Active.Go(new Location(PageKind.Search, files.PathOf("Documents"), "invoice", new Filters { Folder = files.PathOf("Documents") }));
        AppThread.Until(() => window.Active.Items.Count > 0, "Nothing was found.");
        window.Active.Go(window.Active.Place with { Filters = new Filters() });
        AppThread.Until(() => !window.Active.IsLate && window.Active.Items.Count > 0, "Nothing was found everywhere.");
        window.Active.Items.Select([window.Active.Items.Items[0]]);
        Assert.False(window.Press(Key.Escape, ModifierKeys.None)); // the list takes the selection away
        window.Active.Items.Select([]);
        Assert.True(window.Press(Key.Escape, ModifierKeys.None));
        AppThread.Until(() => window.Active.Folder == files.PathOf("Documents"), "The search is still there.");
    });

    [Fact]
    public void AMissingFolderHasNoNumberOfFiles() => With("Documents", (window, files) =>
    {
        window.Active.Go(Location.Folder(files.PathOf("Documents/not there")));
        AppThread.Until(() => window.Active.Message.Length > 0, "It is not said.");
        AppThread.Settle();
        Assert.DoesNotContain("item", window.Status, StringComparison.Ordinal);
    });

    [Fact]
    public void SizesOfFoldersGoAtOnceWithTheSetting() => With("Documents", (window, files) =>
    {
        AppThread.Until(() => window.Active.Items.Items.Any(item => item is { IsFolder: true, FolderSize: >= 0 }), "No folder has a size.");
        files.Space.Explorer.ShowFolderSizes = false;
        files.Space.Changed();
        AppThread.Settle();
        Assert.All(window.Active.Items.Items.Where(item => item.IsFolder), item => Assert.Null(item.FolderSize));
        files.Space.Explorer.ShowFolderSizes = true;
        files.Space.Changed();
        AppThread.Until(() => window.Active.Items.Items.Any(item => item is { IsFolder: true, FolderSize: >= 0 }), "They do not come back.");
    });

    [Fact]
    public void TheAddressKeepsItsRoomInANarrowWindow() => With("Documents/Taxes", (window, files) =>
    {
        for (double width = window.MinWidth; width <= 900; width += 10)
        {
            window.Width = width;
            AppThread.Settle();
            Assert.True(window.Address.ActualWidth >= 90, $"{window.Address.ActualWidth} of {width}");
        }
    });

    [Fact]
    public void TheWindowComesBackWhereItWas() => AppThread.Run(() =>
    {
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        using var files = new MadeUpFiles();
        var window = new ExplorerWindow(files.Space);
        window.Show();
        AppThread.Settle();
        var free = WindowPlacement.WorkAreaOf(window);
        (window.Width, window.Height) = (600, 400);
        WindowPlacement.Put(window, free.Left + 40, free.Top + 30);
        AppThread.Settle();
        window.Close();
        AppThread.Settle();
#if WINDOWS
        Assert.NotNull(files.Space.Explorer.Left);
#else
        // The windows of these tests have no handle there, so nobody can say where one was.
        (files.Space.Explorer.Left, files.Space.Explorer.Top) = ((int)free.Left + 40, (int)free.Top + 30);
#endif
        window = new ExplorerWindow(files.Space);
        window.Show();
        AppThread.Settle();
        Assert.Equal((free.Left + 40, free.Top + 30), (Math.Round(window.Left), Math.Round(window.Top)));
        window.Close();
        AppThread.Settle();
        // That screen is gone.
        (files.Space.Explorer.Left, files.Space.Explorer.Top) = (-30000, 20000);
        window = new ExplorerWindow(files.Space);
        window.Show();
        AppThread.Settle();
        Assert.InRange(window.Left, free.Left - 1, free.Right);
        Assert.InRange(window.Top, free.Top - 1, free.Bottom);
        window.Close();
        AppThread.Settle();
    });

    [Fact]
    public void InAMenuTheNamesBeginAtTheSamePlace() => AppThread.Run(() =>
    {
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        var menu = ItemMenu.New();
        menu.Items.Add(ItemMenu.Entry("Open", glyph: Icons.Open));
        menu.Items.Add(ItemMenu.Entry("Copy path"));
        var inside = ItemMenu.Entry("Group by", glyph: Icons.Sort);
        inside.Items.Add(ItemMenu.OneOf("Name", true, () => { }));
        inside.Items.Add(ItemMenu.OneOf("Kind", false, () => { }));
        menu.Items.Add(inside);
        menu.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.ContextMenu.OpenedEvent));
        inside.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.SubmenuOpenedEvent, inside));
        menu.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.ContextMenu.ClosedEvent)); // bubbles stay away while one is open
        Assert.All(menu.Items.OfType<System.Windows.Controls.MenuItem>(), entry => Assert.NotNull(entry.Icon));
        Assert.All(inside.Items.OfType<System.Windows.Controls.MenuItem>(), entry => Assert.True(entry.Icon is not null || entry.IsCheckable));
    });

    [Fact]
    public void ACopyThatMayBeTornIsNamedUntilSomebodyClosesTheLine() => AppThread.Run(() =>
    {
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        using var files = new MadeUpFiles();
        string copy = files.PathOf("Documents/Letters/Letter to the landlord.txt"), paper = Path.Combine(files.Home, "journal", "1.report");
        Directory.CreateDirectory(Path.GetDirectoryName(paper)!);
        var encode = typeof(OddExplorer.Files.FileJobs).Assembly.GetType("OddExplorer.Files.Journal")!.GetMethod("Encode", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!;
        File.WriteAllText(paper, (string)encode.Invoke(null, [new[] { "MayBeTorn", copy }])!);
        var window = new ExplorerWindow(files.Space, [Location.Folder(files.PathOf("Documents/Letters"))]);
        window.Show();
        try
        {
            AppThread.Until(() => Texts(window.Jobs).Contains("Letter to the landlord.txt"), "Nobody is told.");
            Assert.Contains("The power went away while files were copied", Texts(window.Jobs));
            Assert.DoesNotContain("Try these again", Parts(window.Jobs).OfType<System.Windows.Controls.Button>().Select(button => button.Content as string));
            Assert.True(File.Exists(paper));
            var close = Parts(window.Jobs).OfType<System.Windows.Controls.Button>().Single(button => System.Windows.Automation.AutomationProperties.GetName(button) == "Close");
            close.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            AppThread.Until(() => !File.Exists(paper) && !window.Jobs.IsVisible, "It comes again at the next start.");
            Assert.True(File.Exists(copy));
        }
        finally
        {
            window.Close();
            AppThread.Settle();
        }
    });

    [Fact]
    public void AButtonThatIsHeldKeepsTheKeyboardUntilItIsLetGo() => With("Documents/Letters", (window, _) =>
    {
        window.Active.FocusItems();
        AppThread.Settle();
        if (!window.Active.Items.IsKeyboardFocusWithin)
            Assert.Skip("The system does not give the keyboard to a window here.");
        var button = Parts(window).OfType<System.Windows.Controls.Button>().First(one => System.Windows.Automation.AutomationProperties.GetName(one) == "Side by side");
        var pressed = typeof(System.Windows.Controls.Primitives.ButtonBase).GetProperty("IsPressed")!;
        window.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseDownEvent });
        button.Focus();
        pressed.GetSetMethod(true)!.Invoke(button, [true]);
        AppThread.Wait(100);
        if (!window.IsActive)
            Assert.Skip("Another window of this computer came to the front.");
        Assert.True(button.IsKeyboardFocused && button.IsPressed, "The click comes to nothing.");
        pressed.GetSetMethod(true)!.Invoke(button, [false]);
        window.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent });
        AppThread.Until(() => window.Active.Items.IsKeyboardFocusWithin, "The arrow keys do not go on in the files.");
    });

    [Theory]
    [InlineData("in a new tab")]
    [InlineData("in a new window")]
    [InlineData("where it is open")]
    public void WhatIsShownInItsFolderIsInSight(string where) => AppThread.Run(() =>
    {
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        using var files = new MadeUpFiles();
        string folder = files.PathOf("Mixed");
        for (int i = 0; i < 30; i++)
            Directory.CreateDirectory(Path.Combine(folder, $"Folder {i:00}"));
        for (int i = 0; i < 270; i++)
            File.WriteAllText(Path.Combine(folder, $"Letter {i:000}.txt"), "Hello");
        var place = Location.Folder(folder);
        var window = new ExplorerWindow(files.Space, [where == "in a new tab" ? Location.Folder(files.PathOf("Documents")) : place]);
        window.Show();
        try
        {
            if (where != "in a new window")
                AppThread.Until(() => window.Active.Items.Count > 0, "The folder stayed empty.");
            if (where == "in a new tab")
                window.AddTab(place);
            window.Active.SelectWhenThere(["Letter 200.txt"]);
            AppThread.Until(() => window.Active.Items.Chosen.Count == 1, "It is not chosen.");
            AppThread.Wait(1000);
            var chosen = window.Active.Items.Chosen.Single();
            Assert.Contains(window.Active.Items.Cells, cell => cell.Item == chosen);
        }
        finally
        {
            window.Close();
            AppThread.Settle();
        }
    });

    /// <summary>The folder needs a moment until it is there. What is typed right away is its name.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheNameOfANewFolderCanBeTypedAtOnce(bool withEnter) => With("Documents/Taxes", (window, files) =>
    {
        var items = window.Active.Items;
        items.Focus();
        string before = files.PathOf("Documents/Taxes");
        window.Commands.NewFolder();
        Assert.True(window.Active.EarlyName.Type("Mx"), "Nobody keeps the letters.");
        Assert.True(window.Active.EarlyName.Press(System.Windows.Input.Key.Back));
        if (withEnter)
        {
            window.Active.EarlyName.Type("y papers");
            Assert.True(window.Active.EarlyName.Press(System.Windows.Input.Key.Enter));
        }
        else
        {
            AppThread.Until(() => items.IsRenaming, "The new folder can't be named.");
            Assert.Equal("M", items.NameBox!.Text);
            AppThread.Type(window, "y papers");
            AppThread.Press(window, "Enter");
        }

        AppThread.Until(() => Directory.Exists(Path.Combine(before, "My papers")), "It has another name.");
        AppThread.Until(() => !items.IsRenaming, "It is still being named.");
        Assert.False(Directory.Exists(Path.Combine(before, "New folder")));
        Assert.False(window.Active.EarlyName.Type("a"), "Typing does not choose files any more.");
    });

    [Fact]
    public void LettersInTheListGoToTheNameThatIsAwaited() => With("Documents/Taxes", (window, _) =>
    {
        window.Active.Items.Focus();
        window.Active.EarlyName.Await();
        AppThread.Type(window, "ab");
#if WINDOWS
        AppThread.Press(window, "Back");
#else
        AppThread.Press(window, "Backspace");
#endif
        Assert.Equal(PageKind.Folder, window.Active.Place.Kind);
        Assert.Equal("a", window.Active.EarlyName.Take());
    });

    [Theory]
    [InlineData(700)]
    [InlineData(1100)]
    public void TheOpenTabIsInSight(double width) => With("Documents", (window, files) =>
    {
        window.Width = width;
        AppThread.Settle();
        Assert.False(window.Strip.InSight.HasList);
        for (int i = 0; i < 30; i++)
            window.AddTab(Location.Folder(files.PathOf(i % 2 == 0 ? "Pictures" : "Documents")));
        AppThread.Settle();
        IsThere(30);
        for (int i = 0; i < 6; i++)
            window.CloseTab(0);
        IsThere(24);
        window.Choose(0);
        IsThere(0);
        window.Width = width - 40;
        window.Choose(24);
        IsThere(24);

        void IsThere(int index)
        {
            AppThread.Settle();
            var (first, count, hasList) = window.Strip.InSight;
            Assert.True(hasList && index >= first && index < first + count, $"Tab {index} is not one of the {count} from {first}.");
            foreach (var part in Parts(window.Strip).OfType<System.Windows.Controls.Border>().Where(part => part is UI.Spoken))
                Assert.True(part.TransformToAncestor(window.Strip).Transform(new System.Windows.Point(part.ActualWidth, 0)).X <= window.Strip.ActualWidth + 0.5, "A tab is cut off.");
        }
    });

    [Fact]
    public void WhatWasSaidGoesWithTheFolder() => With("Documents", (window, files) =>
    {
        window.Say("There is no folder of that name");
        window.Active.Refresh();
        AppThread.Settle();
        Assert.NotEqual("", window.Said);
        window.Active.Go(Location.Folder(files.PathOf("Pictures")));
        AppThread.Until(() => window.Said == "", "It is still said.");
    });

    [Fact]
    public void AFolderThatIsMadeAgainShowsByItself() => With("Documents/Taxes", (window, files) =>
    {
        string folder = files.PathOf("Documents/Taxes");
        Directory.Delete(folder, true);
        AppThread.Until(() => window.Active.Message.Length > 0, "Nobody says that it is gone.");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "new.txt"), "Hello");
        AppThread.Until(() => window.Active.Items.Count == 1, "It needs F5.");
    });

    [Fact]
    public void AStepOfTheWheelIsAsManyFilesAsTheSystemSays() => With("Documents", (window, files) =>
    {
        if (OperatingSystem.IsMacOS())
            return;
        string folder = files.PathOf("Many");
        Directory.CreateDirectory(folder);
        for (int i = 0; i < 200; i++)
            File.WriteAllText(Path.Combine(folder, $"{i:000}.txt"), "");
        window.Active.Go(Location.Folder(folder));
        var items = window.Active.Items;
        AppThread.Until(() => items.Count == 200, "The folder stayed empty.");
        AppThread.Settle();
        items.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, -120) { RoutedEvent = UIElement.PreviewMouseWheelEvent });
        AppThread.Settle();
        Assert.Equal(32.0 * SystemParameters.WheelScrollLines, items.Place, 1);
    });

    private static IEnumerable<string> Texts(DependencyObject from) => Parts(from).OfType<System.Windows.Controls.TextBlock>().Where(text => text.IsVisible).Select(text => text.Text);

    private static IEnumerable<DependencyObject> Parts(DependencyObject from)
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(from); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(from, i);
            yield return child;
            foreach (var inner in Parts(child))
                yield return inner;
        }
    }
}
