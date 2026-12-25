using System.Buffers.Binary;
using System.IO.Compression;
using OddExplorer.Explorer;
using OddExplorer.Services;
using OddExplorer.UI;
using Xunit;

namespace OddExplorer.Tests;

/// <summary>The large look with the space bar, at every kind of file a folder can have.</summary>
public class PreviewTests
{
    // Two pictures of 2 x 1: red and blue, then only the left one becomes green. 50 ms each.
    private static readonly byte[] Moving = Convert.FromHexString("47494638396102000100910000FF00000000FF00FF0000000021F90404050000002C0000000002000100000202440A0021F90404050000002C00000000010001000002025401003B");

    private static void With(Action<ExplorerWindow, MadeUpFiles, string> test) => AppThread.Run(() =>
    {
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        using var files = new MadeUpFiles();
        string folder = files.PathOf("Look");
        Directory.CreateDirectory(Path.Combine(folder, "A folder"));
        File.WriteAllText(Path.Combine(folder, "A folder", "one.txt"), "12345");
        File.WriteAllBytes(Path.Combine(folder, "moving.gif"), Moving);
        File.WriteAllText(Path.Combine(folder, "words.txt"), "Some words");
        File.WriteAllBytes(Path.Combine(folder, "nothing.txt"), []);
        File.Copy(files.PathOf("Pictures/2026 Lake trip/Lake in the morning.png"), Path.Combine(folder, "wide.png"));
        using (var zip = ZipFile.Open(Path.Combine(folder, "packed.zip"), ZipArchiveMode.Create))
            using (var writer = new StreamWriter(zip.CreateEntry("inside/letter.txt").Open()))
                writer.Write("hello");
        var window = new ExplorerWindow(files.Space, [Location.Folder(folder)]);
        window.Show();
        try
        {
            AppThread.Until(() => window.Active.Items.Count == 6, "The folder is not complete.");
            test(window, files, folder);
        }
        finally
        {
            window.Close();
            AppThread.Settle();
        }
    });

    private static void Choose(ExplorerWindow window, string name) => window.Active.Items.Select(window.Active.Items.Items.Where(item => item.Name == name));

    [Fact]
    public void ShowsEveryKind() => With((window, _, _) =>
    {
        Choose(window, "words.txt");
        window.ShowQuickPreview();
        var view = window.Quick!.View;
        AppThread.Until(() => view.Text == "Some words" && view.HasContent, "The words are missing.");
        Choose(window, "packed.zip");
        AppThread.Until(() => view.Text.StartsWith("inside/letter.txt", StringComparison.Ordinal), "The names in the archive are missing.");
        Choose(window, "A folder");
        AppThread.Until(() => view.Note.Contains("1 file", StringComparison.Ordinal), "What is in the folder is missing.");
        Choose(window, "nothing.txt");
        AppThread.Until(() => view.Note == "This file is empty.", "It does not say that the file is empty.");
        Choose(window, "moving.gif");
        AppThread.Until(() => view.Moves, "The picture does not move.");
        Choose(window, "wide.png");
        AppThread.Until(() => view.HasContent && !view.Moves, "The next picture is missing.");
        window.ShowQuickPreview();
        AppThread.Until(() => window.Quick is null, "It did not close.");
    });

    [Fact]
    public void IsAsLargeAsThePicture() => With((window, _, _) =>
    {
        Choose(window, "words.txt");
        window.ShowQuickPreview();
        var quick = window.Quick!;
        AppThread.Until(() => quick.View.HasContent, "Nothing is shown.");
        AppThread.Settle();
        // The machines of GitHub have a small screen and large text.
        var room = OddSnap.UI.WindowPlacement.WorkAreaOf(quick);
        Assert.Equal(Math.Min(room.Width, 860 * OddSnap.UI.UiScale.Current), quick.Width, 1.0);
        Choose(window, "wide.png");
        AppThread.Until(() => quick.View.HasContent, "The picture is missing.");
        AppThread.Settle();
        double pixel = 1 / System.Windows.Media.VisualTreeHelper.GetDpi(quick).DpiScaleX, scale = OddSnap.UI.UiScale.Current;
        Assert.Equal(Math.Max(480 * scale, 600 * pixel + 26 * scale), quick.Width, 1.0);
        Assert.Equal(Math.Max(320 * scale, 400 * pixel + 66 * scale), quick.Height, 1.0);
    });

    /// <summary>Only where the system has a player: Windows without its media parts and Linux without GStreamer do not.</summary>
    [Fact]
    public void PlaysVideos() => With((window, _, folder) =>
    {
        if (Environment.GetEnvironmentVariable("ODDEXPLORER_TEST_DESKTOP") != "1" || !MediaView.CanPlay)
            return;
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Videos", "colors.mp4"), Path.Combine(folder, "colors.mp4"));
        AppThread.Until(() => window.Active.Items.Items.Any(item => item.Name == "colors.mp4"), "The video is not listed.");
        Choose(window, "colors.mp4");
        window.ShowQuickPreview();
        var view = window.Quick!.View;
        AppThread.Until(() => view.IsMedia && view.MediaLength > TimeSpan.Zero || OperatingSystem.IsWindows() && view.Note.Length > 0, "The video did not open.");
        if (!view.IsMedia)
            return; // Windows Server has no media parts, and the preview says so
        view.PlayOrPause();
        AppThread.Until(() => view.MediaPosition > TimeSpan.FromMilliseconds(200), "The video does not go on.");
        view.PlayOrPause();
        // It can be renamed while it is shown.
        window.Commands.RenameTo(window.Active, window.Active.Items, window.Active.Items.Items.First(item => item.Name == "colors.mp4"), "many colors.mp4");
        AppThread.Until(() => File.Exists(Path.Combine(folder, "many colors.mp4")), "The shown video was not renamed.");
        window.ShowQuickPreview();
        AppThread.Until(() => window.Quick is null, "It did not close.");
        AppThread.Until(() => { try { File.Delete(Path.Combine(folder, "many colors.mp4")); return true; } catch (IOException) { return false; } }, "The closed video is still held.");
    });

    [Fact]
    public void MovingPicturesKeepWhatDidNotChange() => AppThread.Run(() =>
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, Moving);
            var pictures = MovingPicture.Read(path, CancellationToken.None);
            Assert.Equal(2, pictures!.Count);
            Assert.Equal(50, pictures[1].Time.TotalMilliseconds);
            Assert.Equal([0xFFFF0000, 0xFF0000FF], Colors(pictures[0].Picture));
            Assert.Equal([0xFF00FF00, 0xFF0000FF], Colors(pictures[1].Picture));
        }
        finally
        {
            File.Delete(path);
        }
    });

    private static uint[] Colors(System.Windows.Media.Imaging.BitmapSource picture)
    {
        uint[] colors = new uint[picture.PixelWidth * picture.PixelHeight];
        picture.CopyPixels(colors, picture.PixelWidth * 4, 0);
        return colors;
    }

    /// <summary>What the eight notes mean: the corner that is the first pixel of the file.</summary>
    [Theory]
    [InlineData(1, new uint[] { 1, 2, 3, 4, 5, 6 }, 3)]
    [InlineData(2, new uint[] { 3, 2, 1, 6, 5, 4 }, 3)]
    [InlineData(3, new uint[] { 6, 5, 4, 3, 2, 1 }, 3)]
    [InlineData(4, new uint[] { 4, 5, 6, 1, 2, 3 }, 3)]
    [InlineData(5, new uint[] { 1, 4, 2, 5, 3, 6 }, 2)]
    [InlineData(6, new uint[] { 4, 1, 5, 2, 6, 3 }, 2)]
    [InlineData(7, new uint[] { 6, 3, 5, 2, 4, 1 }, 2)]
    [InlineData(8, new uint[] { 3, 6, 2, 5, 1, 4 }, 2)]
    public void PhotosStandUpright(int turn, uint[] expected, int width) => AppThread.Run(() =>
    {
        uint[] pixels = [.. Enumerable.Range(1, 6).Select(number => 0xFF000000 | (uint)number)];
        var picture = System.Windows.Media.Imaging.BitmapSource.Create(3, 2, 96, 96, System.Windows.Media.PixelFormats.Pbgra32, null, pixels, 12);
        var upright = Upright.Turn(picture, Upright.Read(new MemoryStream(Note(turn))));
        Assert.Equal(width, upright.PixelWidth);
        Assert.Equal(expected, Colors(upright).Select(color => color & 0xFF));
    });

    /// <summary>The first bytes of a photo with this note in it.</summary>
    private static byte[] Note(int turn)
    {
        byte[] bytes = [0xFF, 0xD8, 0xFF, 0xE0, 0, 4, 0, 0, 0xFF, 0xE1, 0, 34, .. "Exif\0\0MM\0*"u8, 0, 0, 0, 8, 0, 1, 0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0];
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(36), (ushort)turn);
        return bytes;
    }

    [Fact]
    public void DamagedNotesDoNoHarm()
    {
        byte[] good = Note(6);
        Assert.Equal(6, Upright.Read(new MemoryStream(good)));
        for (int length = 0; length < good.Length - 8; length++)
            Assert.InRange(Upright.Read(new MemoryStream(good[..length])), 1, 8);
        var random = new Random(4);
        for (int i = 0; i < 2000; i++)
        {
            byte[] bad = (byte[])good.Clone();
            for (int n = 0; n < 4; n++)
                bad[2 + random.Next(bad.Length - 2)] = (byte)random.Next(256);
            Assert.InRange(Upright.Read(new MemoryStream(bad)), 1, 8);
        }
    }
}
