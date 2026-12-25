using SkiaSharp;

namespace Film;

/// <summary>Files that belong to nobody.</summary>
internal static class MadeUp
{
    private static readonly string[] Words = ["Harbor", "Invoice", "Garden", "Recipe", "Meeting", "Letter", "Plan", "Trip", "Budget", "Sketch", "Report", "Window", "Orchard", "Ticket", "Lesson", "Song"];
    private static readonly string[] Ends = [".txt", ".docx", ".pdf", ".jpg", ".mp3", ".zip", ".csv", ".html", ".xlsx", ".png"];

    public static void Make(string root)
    {
        if (Directory.Exists(root))
            return;
        var random = new Random(7);
        string Folder(params string[] parts) => Directory.CreateDirectory(Path.Combine([root, .. parts])).FullName;
        string Name(int i) => $"{Words[random.Next(Words.Length)]} {Words[random.Next(Words.Length)].ToLowerInvariant()} {i:00000}{Ends[random.Next(Ends.Length)]}";

        string large = Folder("Large");
        for (int i = 0; i < 50_000; i++)
            File.WriteAllBytes(Path.Combine(large, Name(i)), i % 7 == 0 ? new byte[i % 3000] : []);

        string pictures = Folder("Photos");
        var jpegs = Enumerable.Range(0, 200).AsParallel().Select(i => Picture(i, 1600, i % 3 == 0 ? 2000 : 1100)).ToArray();
        for (int i = 0; i < 2000; i++)
        {
            // Not one like the other, or what was read once would do for ten of them.
            using var file = File.Create(Path.Combine(pictures, $"Photo {i:0000}.jpg"));
            file.Write(jpegs[i % jpegs.Length]);
            file.Write(BitConverter.GetBytes(i));
        }

        string mixed = Folder("Mixed");
        for (int i = 0; i < 30; i++)
            File.WriteAllText(Path.Combine(Folder("Mixed", $"Folder {i:00}"), "Note.txt"), "A note");
        for (int i = 0; i < 270; i++)
            File.WriteAllBytes(Path.Combine(mixed, Name(i)), new byte[random.Next(200_000)]);
        for (int i = 0; i < 20; i++)
            File.WriteAllBytes(Path.Combine(mixed, $"Beach {i:00}.jpg"), jpegs[i]);

        // One in the other: Down and Enter thirty times goes to the end.
        string deep = Folder("Deep");
        for (int i = 1; i <= 32; i++)
        {
            for (int k = 0; k < 15 + i * 7 % 60; k++)
                File.WriteAllText(Path.Combine(deep, Name(k)), "x");
            deep = Directory.CreateDirectory(Path.Combine(deep, $"Level {i:00}")).FullName;
        }

        string looks = Folder("Looks");
        File.WriteAllBytes(Path.Combine(looks, "1 Picture.jpg"), jpegs[1]);
        File.WriteAllText(Path.Combine(looks, "2 Text.txt"), string.Join("\n", Enumerable.Range(1, 400).Select(i => $"Line {i}: {Words[i % 16]} and {Words[i * 7 % 16].ToLowerInvariant()}, as it was written down that day.")));
        Video(Path.Combine(looks, "3 Video.avi"));
        Paper(Path.Combine(looks, "4 Paper.pdf"));
        File.WriteAllBytes(Path.Combine(looks, "5 High picture.jpg"), jpegs[3]);
        File.WriteAllText(Path.Combine(looks, "6 Page.html"), "<h1>A page</h1><p>With some words.</p>");
        File.WriteAllBytes(Path.Combine(looks, "7 Unknown.xyz"), new byte[5000]);

        string many = Folder("Many");
        var bytes = new byte[300_000];
        for (int i = 0; i < 2000; i++)
        {
            random.NextBytes(bytes);
            File.WriteAllBytes(Path.Combine(many, $"Part {i:0000}.bin"), bytes);
        }

        Folder("Target");
        string busy = Folder("Busy");
        for (int i = 0; i < 25; i++)
            File.WriteAllText(Path.Combine(busy, $"File {i:00}.txt"), "Something");
        string undo = Folder("Undo");
        for (int i = 0; i < 40; i++)
            File.WriteAllText(Path.Combine(undo, $"Keep {i:00}.txt"), "Something");
        Folder("Empty");
    }

    private static byte[] Picture(int seed, int width, int height)
    {
        var random = new Random(seed);
        using var surface = SKSurface.Create(new SKImageInfo(width, height));
        var canvas = surface.Canvas;
        float hue = random.Next(360);
        using var sky = new SKPaint { Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, height), [SKColor.FromHsv(hue, 55, 95), SKColor.FromHsv((hue + 40) % 360, 70, 55)], SKShaderTileMode.Clamp) };
        canvas.DrawRect(0, 0, width, height, sky);
        for (int i = 0; i < 60; i++)
        {
            using var paint = new SKPaint { Color = SKColor.FromHsv(random.Next(360), 60, 80).WithAlpha(150), IsAntialias = true };
            canvas.DrawCircle(random.Next(width), random.Next(height), random.Next(20, 220), paint);
        }

        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 85);
        return data.ToArray();
    }

    private static void Paper(string path)
    {
        using var file = SKFileWStream.OpenStream(path);
        using var paper = SKDocument.CreatePdf(file);
        using var font = new SKFont(SKTypeface.Default, 14);
        using var title = new SKFont(SKTypeface.Default, 30);
        using var ink = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        for (int page = 1; page <= 5; page++)
        {
            var canvas = paper.BeginPage(595, 842);
            canvas.DrawText($"Paper, page {page}", 60, 90, title, ink);
            for (int line = 0; line < 38; line++)
                canvas.DrawText($"{line + 1}. {string.Join(" ", Enumerable.Range(0, 9).Select(i => Words[(line * 5 + i * 3 + page) % 16].ToLowerInvariant()))}", 60, 130 + line * 18, font, ink);
            paper.EndPage();
        }

        paper.Close();
    }

    /// <summary>Six seconds of JPEG pictures in an AVI, which can be written without a program for videos.</summary>
    private static void Video(string path)
    {
        const int width = 640, height = 360, rate = 15, count = 90;
        var frames = new List<byte[]>();
        for (int i = 0; i < count; i++)
        {
            using var surface = SKSurface.Create(new SKImageInfo(width, height));
            surface.Canvas.Clear(SKColor.FromHsv(i * 4, 60, 70));
            using var white = new SKPaint { Color = SKColors.White, IsAntialias = true };
            surface.Canvas.DrawCircle(40 + i * 6, 180 + (float)Math.Sin(i / 6.0) * 90, 36, white);
            using var image = surface.Snapshot();
            using var data = image.Encode(SKEncodedImageFormat.Jpeg, 85);
            byte[] jpeg = data.ToArray();
            frames.Add(jpeg.Length % 2 == 0 ? jpeg : [.. jpeg, 0]);
        }

        int largest = frames.Max(frame => frame.Length), movie = 4 + frames.Sum(frame => frame.Length + 8);
        using var w = new BinaryWriter(File.Create(path));
        void Tag(string four) => w.Write(System.Text.Encoding.ASCII.GetBytes(four));
        void Numbers(params int[] numbers) { foreach (int number in numbers) w.Write(number); }
        const int head = 4 + 8 + 56 + 12 + 8 + 56 + 8 + 40;
        Tag("RIFF"); w.Write(4 + 8 + head + 8 + movie + 8 + count * 16); Tag("AVI ");
        Tag("LIST"); w.Write(head); Tag("hdrl");
        Tag("avih"); Numbers(56, 1_000_000 / rate, largest * rate, 0, 0x10, count, 0, 1, largest, width, height, 0, 0, 0, 0);
        Tag("LIST"); w.Write(4 + 8 + 56 + 8 + 40); Tag("strl");
        Tag("strh"); w.Write(56); Tag("vids"); Tag("MJPG"); Numbers(0, 0, 0, 1, rate, 0, count, largest, -1, 0, 0, height << 16 | width);
        Tag("strf"); Numbers(40, 40, width, height, 1 | 24 << 16); Tag("MJPG"); Numbers(width * height * 3, 0, 0, 0, 0);
        Tag("LIST"); w.Write(movie); Tag("movi");
        foreach (byte[] frame in frames)
        {
            Tag("00dc");
            w.Write(frame.Length);
            w.Write(frame);
        }

        Tag("idx1"); w.Write(count * 16);
        int at = 4;
        foreach (byte[] frame in frames)
        {
            Tag("00dc");
            Numbers(0x10, at, frame.Length);
            at += frame.Length + 8;
        }
    }
}
