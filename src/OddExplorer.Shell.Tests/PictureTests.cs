namespace OddExplorer.Shell.Tests;

public class PictureTests
{
    [Fact]
    public void FilesOfOneKindShareTheirIcon()
    {
        using var files = new TestFiles();
        Assert.Equal(FilePictures.IconKey(files.Text("a.txt"), false), FilePictures.IconKey(files.Text("B.TXT"), false));
        Assert.NotEqual(FilePictures.IconKey("/x/a.txt", false), FilePictures.IconKey("/x/a.jpg", false));
        Assert.NotEqual(FilePictures.IconKey("/x/a.txt", false), FilePictures.IconKey("/x/a.txt", true));
        string plain = Directory.CreateDirectory(Path.Combine(files.Folder, "plain")).FullName;
        Assert.Equal("folder", FilePictures.IconKey(plain, true));
        Assert.NotEqual("folder", FilePictures.IconKey(Path.GetPathRoot(files.Folder)!, true));
    }

    [Fact]
    public void ProgramsHaveTheirOwnIcon()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows");
        Assert.NotEqual(FilePictures.IconKey(@"C:\a\one.exe", false), FilePictures.IconKey(@"C:\a\two.exe", false));
        Assert.NotEqual("folder", FilePictures.IconKey(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), true));
    }

    [Fact]
    public void IconsHaveTheSizeThatWasAskedFor()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() || TestFiles.OnDesktop, "Linux needs an icon theme");
        foreach (int size in (int[])[16, 20, 32, 48, 64, 96, 256])
        {
            var row = new List<Pixels?>();
            foreach (var (path, isFolder) in Examples())
            {
                var icon = FilePictures.Icon(path, isFolder, size);
                Assert.True(icon is not null, $"no icon for {path} at {size}");
                Assert.Equal((size, size, size * size * 4), (icon.Width, icon.Height, icon.Bgra.Length));
                Assert.Contains(Alpha(icon), a => a == 0);
                Assert.Contains(Alpha(icon), a => a == 255);
                AssertPremultiplied(icon);
                row.Add(icon);
            }
            TestFiles.Keep("icons-" + size, row);
        }

        static IEnumerable<(string, bool)> Examples()
        {
            string here = Path.GetTempPath();
            yield return (Path.Combine(here, "not-there"), true);
            foreach (string name in (string[])["a.txt", "a.jpg", "a.mp4", "a.pdf", "a.zip", "a.docx", "a.oddunknown", "none"]) yield return (Path.Combine(here, name), false);
            if (!OperatingSystem.IsWindows()) yield break;
            yield return (Path.Combine(Environment.SystemDirectory, "notepad.exe"), false);
            yield return (@"C:\", true);
            yield return (Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), true);
            yield return (Path.Combine(here, "gone.exe"), false);
        }
    }

    [Fact]
    public void ThumbnailsAreUprightAndKeepTheirColors()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() || TestFiles.OnDesktop, "Linux needs gdk-pixbuf");
        using var files = new TestFiles();
        var photo = FilePictures.Thumbnail(files.Jpeg("photo.jpg"), 32, false, default);
        Assert.NotNull(photo);
        TestFiles.Keep("thumbnail-photo", photo);
        Assert.True(photo.Height > photo.Width, "the photo lies on its side");
        Assert.True(TestFiles.At(photo, .5, .2) is { R: > 180, B: < 80 }, "red belongs on top");
        Assert.True(TestFiles.At(photo, .5, .8) is { B: > 180, R: < 80 }, "blue belongs below");

        var picture = FilePictures.Thumbnail(files.PngPicture("Grüße 日本 #1%.png", 600, 300), 128, false, default);
        Assert.NotNull(picture);
        TestFiles.Keep("thumbnail-png", [picture]);
        Assert.Equal((128, 64), (picture.Width, picture.Height));
        Assert.True(TestFiles.At(picture, .5, .1) is { R: > 200, G: > 200, B: < 60 }, "yellow belongs on top");
        Assert.True(TestFiles.At(picture, .8, .7) is { G: > 150, R: < 60, A: 255 });
        Assert.Equal(0, TestFiles.At(picture, .2, .7).A);
        AssertPremultiplied(picture);
    }

    [Fact]
    public void ThereIsNoThumbnailOfWhatHasNone()
    {
        using var files = new TestFiles();
        string gone = Path.Combine(files.Folder, "gone.jpg");
        foreach (string path in (string[])[gone, files.Text("broken.jpg", "not a picture"), files.Write("empty.png", []), files.Text("a.oddunknown"), ""])
            Assert.Null(FilePictures.Thumbnail(path, 96, false, default));
        string picture = files.PngPicture("fresh.png", 300, 300);
        Assert.Null(FilePictures.Thumbnail(picture, 96, onlyCached: true, default));
        Assert.Null(FilePictures.Thumbnail(picture, 96, false, new CancellationToken(true)));
    }

    [Fact]
    public void TheFileIsFreeAfterwards()
    {
        using var files = new TestFiles();
        foreach (string path in (string[])[files.PngPicture("a.png", 200, 200), files.Jpeg("a.jpg"), files.Text("a.txt")])
        {
            FilePictures.Thumbnail(path, 96, false, default);
            FilePictures.Icon(path, false, 32);
            FileFacts.Read(path, default);
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            File.Delete(path);
            Assert.False(File.Exists(path));
        }
    }

    internal static IEnumerable<int> Alpha(Pixels picture) => Enumerable.Range(0, picture.Width * picture.Height).Select(i => (int)picture.Bgra[i * 4 + 3]);

    internal static void AssertPremultiplied(Pixels picture)
    {
        for (int i = 0; i < picture.Bgra.Length; i += 4)
            Assert.True(Math.Max(picture.Bgra[i], Math.Max(picture.Bgra[i + 1], picture.Bgra[i + 2])) <= picture.Bgra[i + 3], "colors are not multiplied with alpha");
    }
}
