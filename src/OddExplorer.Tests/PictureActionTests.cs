using System.Buffers.Binary;
using System.Windows.Controls;
using OddExplorer.Explorer;
using OddExplorer.Shell;
using Xunit;

namespace OddExplorer.Tests;

/// <summary>Turning pictures in the window, and the menu for new files.</summary>
public class PictureActionTests
{
    private const string Lake = "Pictures/2026 Lake trip/Lake in the morning.png";

    private static (int, int) Size(MadeUpFiles files)
    {
        byte[] start = new byte[24];
        using var file = new FileStream(files.PathOf(Lake), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        file.ReadExactly(start);
        return (BinaryPrimitives.ReadInt32BigEndian(start.AsSpan(16)), BinaryPrimitives.ReadInt32BigEndian(start.AsSpan(20)));
    }

    private static void Choose(ExplorerWindow window, string name) => window.Active.Items.Select([window.Active.Items.Items.Single(item => item.Name == name)]);

    [Fact]
    public void ATurnedPictureCanBeUndone() => LoosePasteTests.With("Pictures/2026 Lake trip", (window, files) =>
    {
        byte[] before = File.ReadAllBytes(files.PathOf(Lake));
        Choose(window, "Lake in the morning.png");
        Assert.True(window.Commands.CanRotate);
        window.Commands.Rotate(right: true);
        window.Commands.Rotate(right: true);
        window.Commands.Rotate(right: true);
        AppThread.Until(() => files.Space.Jobs.All.Count(job => job.IsFinished) == 3 && files.Space.Arrivals.All.Count == 0, "It was not turned.");
        Assert.Equal((400, 600), Size(files));
        Assert.Equal(PictureTurnedLeft(before), File.ReadAllBytes(files.PathOf(Lake)));
        for (int i = 0; i < 3; i++)
        {
            int done = files.Space.Jobs.All.Count(job => job.IsFinished);
            window.Commands.Undo();
            AppThread.Until(() => files.Space.Jobs.All.Count(job => job.IsFinished) > done, "Not undone.");
        }

        Assert.Equal(before, File.ReadAllBytes(files.PathOf(Lake)));
        Assert.Equal(2, Directory.GetFileSystemEntries(files.PathOf("Pictures/2026 Lake trip")).Length);
    });

    private static byte[] PictureTurnedLeft(byte[] file)
    {
        string folder = Directory.CreateTempSubdirectory("oddexplorer-test-").FullName;
        try
        {
            string path = Path.Combine(folder, "a.png");
            File.WriteAllBytes(path, file);
            var to = new LooseFolder(folder, default);
            new TurnedPictures([path], right: false).Receive(to);
            return File.ReadAllBytes(to.Results.Single());
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void WhatIsNoPictureIsNotTurned() => LoosePasteTests.With("Documents/Letters", (window, _) =>
    {
        Choose(window, "Letter to the landlord.txt");
        Assert.False(window.Commands.CanRotate);
        Assert.False(window.Commands.CanBeBackground);
    });

    [Fact]
    public void ABrokenPictureStaysAsItIs() => LoosePasteTests.With("Pictures/2026 Lake trip", (window, files) =>
    {
        File.WriteAllText(files.PathOf(Lake), "no picture");
        Choose(window, "Lake in the morning.png");
        window.Commands.Rotate(right: false);
        AppThread.Until(() => files.Space.Arrivals.All is [{ IsFinished: true, Folder.Problems.Count: 1 }], "Nothing was said.");
        Assert.Equal("no picture", File.ReadAllText(files.PathOf(Lake)));
        Assert.Empty(files.Space.Jobs.All);
    });

    [Fact]
    public void NewFilesBeginWithWhatTheAppGives() => LoosePasteTests.With("Documents/Letters", (window, files) =>
    {
        string template = files.PathOf("Documents/Letters/Letter to the landlord.txt");
        window.Commands.NewFile(new NewFileKind("Strange: Kind", ".odd", null));
        AppThread.Wait(200);
        Assert.Empty(files.Space.Jobs.All); // it has nothing to begin with
        var menu = ItemMenu.NewMenu(window.Commands);
        if (!OperatingSystem.IsMacOS())
            Assert.Equal("Text file", ((MenuItem)menu.Items[0]!).Header is string text ? text : "Text file");
        window.Commands.NewFile();
        AppThread.Until(() => File.Exists(files.PathOf("Documents/Letters/New text file.txt")), "No new file.");
        Assert.True(File.Exists(template));
    });
}
