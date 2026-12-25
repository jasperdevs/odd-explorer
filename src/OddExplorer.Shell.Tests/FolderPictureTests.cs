namespace OddExplorer.Shell.Tests;

public class FolderPictureTests
{
    [Fact]
    public void TheBestOnesAreTried()
    {
        using var files = new TestFiles();
        Assert.Empty(FolderPictures.Inside(files.Folder));
        files.Text("a.txt");
        string video = files.Text("z.mp4");
        Assert.Equal([video], FolderPictures.Inside(files.Folder));
        string b = files.Text("b.JPG"), a = files.Text("a.png");
        files.Text(Path.Combine("deeper", "0.png"));
        Assert.Equal([a, b], FolderPictures.Inside(files.Folder));
        Assert.Equal([files.Text("Cover.jpg")], FolderPictures.Inside(files.Folder));
    }

    [Fact]
    public void APictureIsOnTheIcon()
    {
        if (OperatingSystem.IsLinux())
            return; // without a desktop there are no icons
        using var files = new TestFiles();
        string folder = Directory.CreateDirectory(Path.Combine(files.Folder, "Trip")).FullName;
        files.Text(Path.Combine("Trip", "notes.txt"));
        Assert.Null(FolderPictures.Of(folder, 128, default));
        files.Text(Path.Combine("Trip", "broken.png"));
        Assert.Null(FolderPictures.Of(folder, 128, default));
        files.Jpeg(Path.Combine("Trip", "photo.jpg")); // red on top, blue below, twice as high as wide
        files.PngPicture(Path.Combine("Trip", "second.png"), 300, 200);
        var picture = FolderPictures.Of(folder, 128, default);
        TestFiles.Keep("folder-pictures", picture);
        Assert.NotNull(picture);
        Assert.Equal((128, 128), (picture.Width, picture.Height));
        Assert.Contains(Enumerable.Range(0, 128 * 128), i => picture.Bgra[i * 4 + 2] > 200 && picture.Bgra[i * 4] < 60 && picture.Bgra[i * 4 + 1] < 60);
        Assert.Null(FolderPictures.Of(folder, 16, default));
        Assert.Null(FolderPictures.Of(Path.Combine(files.Folder, "nowhere"), 128, default));
        if (!OperatingSystem.IsWindows())
            return;
        // One with an icon of its own keeps it.
        files.Text(Path.Combine("Trip", "desktop.ini"), "[.ShellClassInfo]\nIconResource=C:\\x.ico,0\n");
        File.SetAttributes(folder, FileAttributes.ReadOnly);
        Assert.Null(FolderPictures.Of(folder, 128, default));
        files.Text(Path.Combine("Trip", "desktop.ini"), "[ViewState]\nMode=\n");
        Assert.NotNull(FolderPictures.Of(folder, 128, default));
        File.SetAttributes(folder, FileAttributes.Directory);
    }

    [Fact]
    public void DrawingStaysInsideThePicture()
    {
        var icon = new Pixels(32, 32, new byte[32 * 32 * 4]);
        byte[] red = new byte[40 * 40 * 4];
        for (int i = 0; i < red.Length; i += 4)
            (red[i + 2], red[i + 3]) = (255, 255);
        var drawn = FolderPictures.Draw(icon, [new Pixels(40, 40, red), new Pixels(40, 40, red)], 32); // larger than the whole
        Assert.Equal(32 * 32 * 4, drawn.Bgra.Length);
        Assert.Equal((0, 0, 255, 255), TestFiles.At(drawn, 0.5, 0.5));
        var small = FolderPictures.Draw(icon, [new Pixels(8, 8, red[..256])], 32);
        Assert.Equal((0, 0, 0, 0), TestFiles.At(small, 0, 0));
        Assert.Equal((0, 0, 255, 255), TestFiles.At(small, 0.5, 0.58));
    }
}
