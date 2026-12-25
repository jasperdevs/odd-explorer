using System.IO.Compression;
using OddExplorer.Explorer;
using OddExplorer.Files;
using Xunit;

namespace OddExplorer.Tests;

/// <summary>A ZIP file is looked into like a folder, and what is copied or opened out of it is real files.</summary>
public class ZipTests
{
    private static void With(Action<ExplorerWindow, MadeUpFiles, string> test, Action<ZipArchive>? fill = null) => AppThread.Run(() =>
    {
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        using var files = new MadeUpFiles();
        files.Space.Explorer.FoldersFirst = true; // a Mac has them among the files
        string zip = files.PathOf("Documents/Trip.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            if (fill is not null)
            {
                fill(archive);
            }
            else
            {
                Put(archive, "Plan.txt", "The plan");
                Put(archive, "Tickets/Train.txt", "The train");
                Put(archive, "Tickets/Old/Bus.txt", "The bus");
            }
        }

        var before = FileClipboard.Current;
        FileClipboard.Current = new MemoryClipboard();
        var window = new ExplorerWindow(files.Space, [Location.Folder(files.PathOf("Documents"))]);
        window.Show();
        try
        {
            AppThread.Until(() => window.Active.Items.Items.Any(item => item.Name == "Trip.zip") && !window.Active.IsLate, "The folder did not come.");
            AppThread.Settle();
            test(window, files, zip);
        }
        finally
        {
            window.Close();
            AppThread.Settle();
            FileClipboard.Current = new MemoryClipboard();
            Unpacked.Close();
            FileClipboard.Current = before;
        }
    });

    private static void Put(ZipArchive archive, string name, string text)
    {
        using var writer = new StreamWriter(archive.CreateEntry(name).Open());
        writer.Write(text);
    }

    private static string[] NamesIn(ExplorerWindow window) => [.. window.Active.Items.Items.Select(item => item.Name)];

    private static void Choose(ExplorerWindow window, params string[] names)
    {
        Assert.True(window.Active.Items.SelectNames(names));
        Assert.Equal(names.Length, window.Active.Chosen.Count);
    }

    private static void GoInto(ExplorerWindow window, string name, params string[] then)
    {
        Choose(window, name);
        window.Active.Items.OpenChosen(elsewhere: false);
        AppThread.Until(() => !window.Active.IsLate && NamesIn(window).SequenceEqual(then), $"{name} did not open.");
        AppThread.Settle();
    }

    [Fact]
    public void ItOpensLikeAFolderAndUpLeadsBack() => With((window, _, zip) =>
    {
        var pane = window.Active;
        GoInto(window, "Trip.zip", "Tickets", "Plan.txt");
        Assert.Equal(("Trip.zip", PageKind.Zip), (pane.Place.Title, pane.Place.Kind));
        Assert.Equal(["Documents", "Trip.zip"], AddressBar.PartsOf(pane.Place).TakeLast(2).Select(part => part.Name));
        GoInto(window, "Tickets", "Old", "Train.txt");
        Assert.Equal(Path.Combine(zip, "Tickets"), AddressBar.PartsOf(pane.Place)[^1].Path);
        pane.Up();
        AppThread.Until(() => pane.Chosen is [{ Name: "Tickets" }], "Up did not choose where it came from.");
        pane.Up();
        AppThread.Until(() => pane.Chosen is [{ Name: "Trip.zip" }], "Up did not lead out of it.");
        pane.Back();
        AppThread.Until(() => NamesIn(window) is ["Tickets", "Plan.txt"], "Back did not lead into it.");
        // As an address that somebody typed or copied.
        Assert.Equal(Location.Zip(zip, "Tickets/Old"), Location.InZip(Path.Combine(zip, "Tickets", "Old")));
        Assert.Equal(Location.Zip(zip, "Tickets"), Location.FromSaved(Location.Zip(zip, "Tickets").Saved));
    });

    [Fact]
    public void WhatIsCopiedInItIsPastedHereAndElsewhere() => With((window, files, _) =>
    {
        var pane = window.Active;
        GoInto(window, "Trip.zip", "Tickets", "Plan.txt");
        Choose(window, "Tickets", "Plan.txt");
        window.Commands.Copy(cut: false);
        // Other programs get files that are there.
        AppThread.Until(() => FileClipboard.Current.Get() is { } now && now.Paths.All(Path.Exists), "There are no real files.");
        Assert.Equal("The bus", File.ReadAllText(Path.Combine(FileClipboard.Current.Get()!.Value.Paths.Single(Directory.Exists), "Old", "Bus.txt")));
        pane.Go(Location.Folder(files.PathOf("Downloads")));
        AppThread.Until(() => pane.Place.Kind == PageKind.Folder && !pane.IsLate, "The folder did not come.");
        window.Commands.Paste();
        AppThread.Until(() => File.Exists(files.PathOf("Downloads/Plan.txt")) && File.Exists(files.PathOf("Downloads/Tickets/Old/Bus.txt")), "It was not pasted.");
        AppThread.Until(() => files.Space.Jobs.All.All(job => job.IsFinished), "The job did not end.");
        Assert.Equal("The train", File.ReadAllText(files.PathOf("Downloads/Tickets/Train.txt")));
        window.Commands.Undo();
        AppThread.Until(() => !File.Exists(files.PathOf("Downloads/Plan.txt")) && !Directory.Exists(files.PathOf("Downloads/Tickets")), "Undo did not take it away.");
    });

    [Fact]
    public void NothingInItIsChanged() => With((window, _, zip) =>
    {
        GoInto(window, "Trip.zip", "Tickets", "Plan.txt");
        byte[] before = File.ReadAllBytes(zip);
        Choose(window, "Plan.txt");
        window.Commands.Delete();
        window.Commands.Rename();
        window.Commands.Copy(cut: true);
        window.Commands.NewFolder();
        window.Commands.Paste();
        window.Commands.Duplicate();
        AppThread.Wait(300);
        Assert.False(window.Active.Items.IsRenaming);
        Assert.Equal(before, File.ReadAllBytes(zip));
        Assert.Equal(["Tickets", "Plan.txt"], NamesIn(window));
    });

    [Fact]
    public void ExtractAllLeadsToWhatCameOut() => With((window, files, _) =>
    {
        GoInto(window, "Trip.zip", "Tickets", "Plan.txt");
        window.Commands.ExtractAll();
        AppThread.Until(() => window.Active.Chosen is [{ Name: "Trip", IsFolder: true }], "The new folder is not chosen.");
        Assert.Equal("The plan", File.ReadAllText(files.PathOf("Documents/Trip/Plan.txt")));
        // And back into one.
        window.Commands.Compress();
        AppThread.Until(() => window.Active.Chosen is [{ Name: "Trip (2).zip" }], "The new ZIP file is not chosen.");
        Assert.NotNull(ZipFolder.Read(files.PathOf("Documents/Trip (2).zip")).In("Trip/Tickets/Old"));
    });

    [Fact]
    public void WhatIsLetGoOverItIsAdded() => With((window, files, zip) =>
    {
        byte[] before = File.ReadAllBytes(zip);
        Assert.True(window.Active.Items.Items.First(item => item.Name == "Trip.zip").TakesFiles);
        window.Commands.AddToZip(window.Active, zip, [files.PathOf("Documents/Letters")]);
        AppThread.Until(() => files.Space.Jobs.All.Count > 0 && files.Space.Jobs.All.All(job => job.IsFinished), "The job did not end.");
        Assert.NotNull(ZipFolder.Read(zip).In("Letters"));
        GoInto(window, "Trip.zip", "Letters", "Tickets", "Plan.txt");
        window.Commands.Undo();
        AppThread.Until(() => File.Exists(zip) && File.ReadAllBytes(zip).SequenceEqual(before), "Undo did not bring the old one back.");
    });

    [Fact]
    public void AFileInItIsOpenedAsACopyThatIsOnlyToRead() => With((_, files, zip) =>
    {
        string file = Unpacked.One(zip, "Tickets/Train.txt");
        Assert.Equal("The train", File.ReadAllText(file));
        Assert.True(new FileInfo(file).IsReadOnly);
        Assert.Equal(file, Unpacked.One(zip, "Tickets/Train.txt"));
        Unpacked.Close();
        Assert.False(File.Exists(file));
        Assert.Equal(files.PathOf("Documents"), Unpacked.FolderFor(file));
    });

    [Fact]
    public void WhatIsNoZipSaysSo() => With((window, files, _) =>
    {
        File.WriteAllText(files.PathOf("Documents/Broken.zip"), "This is no ZIP file.");
        window.Active.Go(Location.Zip(files.PathOf("Documents/Broken.zip")));
        AppThread.Until(() => window.Active.Message.Length > 0, "It says nothing.");
        Assert.Contains("damaged", window.Active.Message);
        window.Active.Go(Location.Zip(files.PathOf("Documents/Gone.zip")));
        AppThread.Until(() => window.Active.Message.Contains("not there"), "It says nothing.");
    });

    [Fact]
    public void NamesThatLeadOutOfItStayInside() => With((window, files, zip) =>
    {
        GoInto(window, "Trip.zip", "Good.txt");
        var made = ZipFolder.Unpack(zip, ["Good.txt"], Directory.CreateDirectory(files.PathOf("Out")).FullName);
        Assert.Equal(files.PathOf("Out/Good.txt"), Assert.Single(made));
    }, archive => { Put(archive, "../../Bad.txt", "bad"); Put(archive, "/../Bad.txt", "bad"); Put(archive, "Good.txt", "good"); });
}
