using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace OddExplorer.Shell.Tests;

/// <summary>A folder in the temp folder with files made for one test, gone afterwards.</summary>
internal sealed class TestFiles : IDisposable
{
    /// <summary>For what shows a window, uses the real clipboard or starts other apps: only on GitHub Actions.</summary>
    internal static bool OnDesktop => Environment.GetEnvironmentVariable("ODDEXPLORER_TEST_DESKTOP") == "1";
    internal const string DesktopOnly = "Only with ODDEXPLORER_TEST_DESKTOP=1";

    /// <summary>64 x 32, red left and blue right, but marked "turn it to the right": shown it is 32 x 64, red on top. Taken 2024-05-06 07:08:09 with "Odd Camera 1".</summary>
    private const string Photo = "/9j/4AAQSkZJRgABAQAAAQABAAD/4QB6RXhpZgAATU0AKgAAAAgABAEPAAIAAAAET2RkAAEQAAIAAAANAAAAPgESAAMAAAABAAYAAIdpAAQAAAABAAAATAAAAABPZGQgQ2FtZXJhIDEAAAABkAMAAgAAABQAAABeAAAAADIwMjQ6MDU6MDYgMDc6MDg6MDkA/9sAQwAFAwQEBAMFBAQEBQUFBgcMCAcHBwcPCwsJDBEPEhIRDxERExYcFxMUGhURERghGBodHR8fHxMXIiQiHiQcHh8e/9sAQwEFBQUHBgcOCAgOHhQRFB4eHh4eHh4eHh4eHh4eHh4eHh4eHh4eHh4eHh4eHh4eHh4eHh4eHh4eHh4eHh4eHh4e/8AAEQgAIABAAwEiAAIRAQMRAf/EABYAAQEBAAAAAAAAAAAAAAAAAAAFB//EABQQAQAAAAAAAAAAAAAAAAAAAAD/xAAWAQEBAQAAAAAAAAAAAAAAAAAACAb/xAAUEQEAAAAAAAAAAAAAAAAAAAAA/9oADAMBAAIRAxEAPwDPQGMUwAAhgK7R0AAuAJEWKAAhgK7R0AA//9k=";

    internal string Folder { get; } = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"oddexplorer-shell-{Guid.NewGuid():N}")).FullName;

    public void Dispose()
    {
        // Another program (search, a virus scanner) can hold a file for a moment. That we do not is tested on its own.
        for (int i = 0; i < 20 && Directory.Exists(Folder); i++)
            try { Directory.Delete(Folder, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Thread.Sleep(100); }
    }

    internal string Write(string name, byte[] data)
    {
        string path = Path.Combine(Folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, data);
        return path;
    }

    internal string Text(string name, string text = "Hello") => Write(name, Encoding.UTF8.GetBytes(text));
    internal string Jpeg(string name) => Write(name, Convert.FromBase64String(Photo));

    /// <summary>Green, with the left half see-through and a yellow top line of a quarter of the height.</summary>
    internal string PngPicture(string name, int width, int height)
    {
        byte[] bgra = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                (y < height / 4 ? (ReadOnlySpan<byte>)[0, 220, 240, 255] : x < width / 2 ? [0, 0, 0, 0] : [40, 180, 20, 255]).CopyTo(bgra.AsSpan((y * width + x) * 4));
        return Write(name, Png(new Pixels(width, height, bgra)));
    }

    /// <summary>Two pages. The first is 200 x 100 points: red left, blue right, a green stripe at the top. The second is 100 x 200 but turned to the right.</summary>
    internal string Pdf(string name)
    {
        string first = "1 0 0 rg 0 0 100 100 re f 0 0 1 rg 100 0 100 100 re f 0 1 0 rg 0 80 200 20 re f";
        string second = "1 0 0 rg 0 0 100 100 re f";
        string[] objects =
        [
            "<</Type/Catalog/Pages 2 0 R>>", "<</Type/Pages/Kids[3 0 R 4 0 R]/Count 2>>",
            "<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 100]/Resources<<>>/Contents 5 0 R>>",
            "<</Type/Page/Parent 2 0 R/MediaBox[0 0 100 200]/Rotate 90/Resources<<>>/Contents 6 0 R>>",
            $"<</Length {first.Length}>>stream\n{first}\nendstream", $"<</Length {second.Length}>>stream\n{second}\nendstream",
        ];
        var text = new StringBuilder("%PDF-1.4\n");
        var places = new List<int>();
        for (int i = 0; i < objects.Length; i++)
        {
            places.Add(text.Length);
            text.Append($"{i + 1} 0 obj{objects[i]}endobj\n");
        }
        int table = text.Length;
        text.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n").Append(string.Concat(places.Select(place => $"{place:D10} 00000 n \n")));
        text.Append($"trailer<</Size {objects.Length + 1}/Root 1 0 R>>\nstartxref\n{table}\n%%EOF\n");
        return Write(name, Encoding.ASCII.GetBytes(text.ToString()));
    }

    internal static (int B, int G, int R, int A) At(Pixels picture, double x, double y)
    {
        int i = ((int)(y * picture.Height) * picture.Width + (int)(x * picture.Width)) * 4;
        return (picture.Bgra[i], picture.Bgra[i + 1], picture.Bgra[i + 2], picture.Bgra[i + 3]);
    }

    /// <summary>Keeps a picture to look at, if a folder for that was named.</summary>
    internal static void Keep(string name, Pixels? picture)
    {
        if (picture is not null && Environment.GetEnvironmentVariable("ODDEXPLORER_TEST_PICTURES") is { Length: > 0 } folder)
            File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(folder).FullName, "shell-" + name + ".png"), Png(picture));
    }

    /// <summary>Several pictures in a row, on a grey that shows what is see-through.</summary>
    internal static void Keep(string name, IEnumerable<Pixels?> pictures)
    {
        Pixels[] all = [.. pictures.OfType<Pixels>()];
        if (all.Length == 0) return;
        int width = all.Sum(p => p.Width + 8) + 8, height = all.Max(p => p.Height) + 16, left = 8;
        byte[] sheet = new byte[width * height * 4];
        for (int i = 0; i < sheet.Length; i++) sheet[i] = i % 4 == 3 ? (byte)255 : (byte)170;
        foreach (var p in all)
        {
            for (int y = 0; y < p.Height; y++)
                for (int x = 0; x < p.Width; x++)
                    for (int c = 0; c < 3; c++)
                    {
                        int from = (y * p.Width + x) * 4, to = ((y + 8) * width + left + x) * 4 + c;
                        sheet[to] = (byte)Math.Min(255, p.Bgra[from + c] + sheet[to] * (255 - p.Bgra[from + 3]) / 255);
                    }
            left += p.Width + 8;
        }
        Keep(name, new Pixels(width, height, sheet));
    }

    internal static byte[] Png(Pixels picture)
    {
        byte[] lines = new byte[(picture.Width * 4 + 1) * picture.Height];
        for (int y = 0, to = 0; y < picture.Height; y++)
        {
            to++;
            for (int x = 0; x < picture.Width; x++, to += 4)
            {
                int i = (y * picture.Width + x) * 4, a = picture.Bgra[i + 3];
                for (int c = 0; c < 3; c++) lines[to + c] = a == 0 ? (byte)0 : (byte)Math.Min(255, picture.Bgra[i + 2 - c] * 255 / a);
                lines[to + 3] = (byte)a;
            }
        }
        using var packed = new MemoryStream();
        using (var zip = new ZLibStream(packed, CompressionLevel.Fastest, true)) zip.Write(lines);
        using var file = new MemoryStream();
        file.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10]);
        byte[] header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, picture.Width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), picture.Height);
        (header[8], header[9]) = (8, 6);
        Chunk("IHDR", header);
        Chunk("IDAT", packed.ToArray());
        Chunk("IEND", []);
        return file.ToArray();

        void Chunk(string kind, byte[] data)
        {
            byte[] number = new byte[4], body = [.. Encoding.ASCII.GetBytes(kind), .. data];
            BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
            file.Write(number);
            file.Write(body);
            BinaryPrimitives.WriteUInt32BigEndian(number, Crc(body));
            file.Write(number);
        }
    }

    private static uint Crc(byte[] data)
    {
        uint crc = uint.MaxValue;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++) crc = (crc & 1) != 0 ? crc >> 1 ^ 0xEDB88320 : crc >> 1;
        }
        return ~crc;
    }
}
