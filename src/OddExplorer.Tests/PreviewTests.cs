using System.Buffers.Binary;
using System.IO.Compression;
using OddExplorer.Explorer;
using OddExplorer.Files;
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

    private static void Picture(string folder, string name, int width, int height)
    {
        using var picture = new System.Drawing.Bitmap(width, height);
        picture.Save(Path.Combine(folder, name), System.Drawing.Imaging.ImageFormat.Png);
    }

    /// <summary>The machines of GitHub have a small screen and large text.</summary>
    private static void IsOnTheScreen(QuickPreview quick)
    {
        var room = OddSnap.UI.WindowPlacement.WorkAreaOf(quick);
        Assert.InRange(quick.Left, room.Left - 1, room.Right - quick.Width + 1);
        Assert.InRange(quick.Top, room.Top - 1, room.Bottom - quick.Height + 1);
    }

    [Fact]
    public void StaysCalmWhileGoingOn() => With((window, files, folder) =>
    {
        Picture(folder, "wide large.png", 2400, 900);
        Picture(folder, "high large.png", 900, 2400);
        AppThread.Until(() => window.Active.Items.Count == 8, "The pictures are not listed.");
        Choose(window, "words.txt");
        window.ShowQuickPreview();
        var quick = window.Quick!;
        AppThread.Until(() => quick.View.HasContent, "Nothing is shown.");
        AppThread.Settle();
        IsOnTheScreen(quick);
        var first = Now();
        // Over its window, unless the edge of the screen is in the way.
        var all = OddSnap.UI.WindowPlacement.WorkAreaOf(quick);
        Assert.Equal(Math.Clamp(window.Left + window.ActualWidth / 2, all.Left + first.Width / 2, Math.Max(all.Left, all.Right - first.Width / 2)), first.Left + first.Width / 2, 12.0);
        System.Windows.Rect Now() => new(quick.Left, quick.Top, quick.Width, quick.Height);
        void Next(string name)
        {
            Choose(window, name);
            AppThread.Until(() => !quick.View.IsOld && (quick.View.HasContent || quick.View.Note.Length > 0), name + " is missing.");
            AppThread.Settle();
        }

        // None of these needs more room.
        foreach (string name in (string[])["wide.png", "moving.gif", "nothing.txt", "A folder", "packed.zip", "words.txt"])
        {
            Next(name);
            Assert.Equal(first, Now());
        }

        // Two that do. After them it is large enough for all, and goes nowhere.
        Next("wide large.png");
        IsOnTheScreen(quick);
        var room = OddSnap.UI.WindowPlacement.WorkAreaOf(quick);
        Assert.InRange(quick.Width, first.Width, Math.Max(first.Width, room.Width * 0.85) + 1);
        Next("high large.png");
        IsOnTheScreen(quick);
        var last = Now();
        foreach (string name in (string[])["words.txt", "wide large.png", "wide.png", "high large.png"])
        {
            Next(name);
            Assert.Equal(last, Now());
        }

        // Around the same middle, except where the edge of the screen is in the way.
        bool fits = last.Top > room.Top + 2 && last.Bottom < room.Bottom - 2 && last.Left > room.Left + 2 && last.Right < room.Right - 2;
        if (fits)
        {
            Assert.Equal(first.Left + first.Width / 2, last.Left + last.Width / 2, 2.0);
            Assert.Equal(first.Top + first.Height / 2, last.Top + last.Height / 2, 2.0);
        }
    });

    [Fact]
    public void NeverLiesOverTheEdgeOfTheScreen() => With((window, _, _) =>
    {
        (window.Left, window.Top) = (window.Left, -300);
        AppThread.Settle();
        Choose(window, "words.txt");
        window.ShowQuickPreview();
        var quick = window.Quick!;
        AppThread.Until(() => quick.View.HasContent, "Nothing is shown.");
        AppThread.Settle();
        IsOnTheScreen(quick);
        Choose(window, "wide.png");
        AppThread.Until(() => !quick.View.IsOld && quick.View.HasContent, "The picture is missing.");
        AppThread.Settle();
        IsOnTheScreen(quick);
    });

    /// <summary>The pane on the side is narrow, and in a low window it is as low as here.</summary>
    [Fact]
    public void ThePaneSaysItBelowTheIcon() => With((_, _, folder) =>
    {
        foreach (string name in (string[])["plan.skp", "broken.png"])
        {
            File.WriteAllBytes(Path.Combine(folder, name), new byte[3000]);
            var view = new FileView(isLarge: false);
            var window = new System.Windows.Window { Width = 400, Height = 400, ShowInTaskbar = false, ShowActivated = false, Content = new System.Windows.Controls.Border { Width = 210, Height = 160, Child = view } };
            window.Show();
            view.Show(new Item(folder, Folder.Get(Path.Combine(folder, name))!.Value));
            AppThread.Until(() => view.Note.Length > 0, "The pane does not say why nothing is there.");
            AppThread.Settle();
            Assert.True(view.RoomAboveNote >= 0, $"{view.Note} lies over the icon: {view.RoomAboveNote}");
            view.Close();
            window.Close();
        }
    });

    [Fact]
    public void SaysWhatItCanNotShow() => With((window, _, folder) =>
    {
        File.WriteAllBytes(Path.Combine(folder, "plan.skp"), new byte[3000]);
        File.WriteAllBytes(Path.Combine(folder, "broken.png"), new byte[3000]);
        AppThread.Until(() => window.Active.Items.Count == 8, "The files are not listed.");
        Choose(window, "plan.skp");
        window.ShowQuickPreview();
        var view = window.Quick!.View;
        AppThread.Until(() => view.Note == "There is no preview for this kind of file.", "It does not say why nothing is there.");
        Assert.StartsWith("plan.skp\nSKP", view.About);
        Assert.Contains(Words.Size(3000), view.About);
        Assert.Contains("Changed ", view.About);
        Assert.True(view.OpenButton.IsVisible);
        Choose(window, "broken.png");
        AppThread.Until(() => view.Note.StartsWith("This file can't be shown.", StringComparison.Ordinal), "It does not say that the picture is broken.");
        Choose(window, "words.txt");
        AppThread.Until(() => view.HasContent, "The words are missing.");
        Assert.Equal(("", ""), (view.Note, view.About));
        Assert.False(view.OpenButton.IsVisible);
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
