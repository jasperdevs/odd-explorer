using OddExplorer.Shell;

namespace OddExplorer.Explorer;

/// <summary>A folder and a page for systems that have no picture of them, such as a small Linux without a full icon theme.</summary>
internal static class PlainIcons
{
    public static Pixels Draw(bool isFolder, int size)
    {
        const int Fine = 4; // steps for each pixel and direction, so that edges are smooth
        byte[] bgra = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                double blue = 0, green = 0, red = 0, alpha = 0;
                for (int i = 0; i < Fine * Fine; i++)
                {
                    double u = (x + (i % Fine + 0.5) / Fine) / size, v = (y + (i / Fine + 0.5) / Fine) / size;
                    if ((isFolder ? Folder(u, v) : Page(u, v)) is not { } color)
                        continue;
                    red += color >> 16;
                    green += color >> 8 & 255;
                    blue += color & 255;
                    alpha += 255;
                }

                int at = (y * size + x) * 4;
                (bgra[at], bgra[at + 1], bgra[at + 2], bgra[at + 3]) = (Part(blue), Part(green), Part(red), Part(alpha));
            }
        }

        return new Pixels(size, size, bgra);
        static byte Part(double sum) => (byte)Math.Round(sum / (Fine * Fine));
    }

    private static int? Folder(double x, double y) =>
        IsIn(x, y, 0.06, 0.32, 0.94, 0.84, 0.06) ? 0x6B9BE8 : IsIn(x, y, 0.06, 0.18, 0.46, 0.5, 0.06) || IsIn(x, y, 0.06, 0.25, 0.94, 0.5, 0.06) ? 0x4A7BD0 : null;

    private static int? Page(double x, double y)
    {
        // A page with its corner turned over.
        double corner = x - 0.62 + (0.3 - y);
        if (!IsIn(x, y, 0.18, 0.06, 0.82, 0.94, 0.05) || corner > 0.2)
            return null;
        if (x > 0.62 && y < 0.26)
            return 0xB9BEC6;
        bool isLine = x is > 0.3 and < 0.7 && y is > 0.4 and < 0.8 && (y - 0.4) % 0.13 < 0.04;
        return isLine ? 0xB9BEC6 : IsIn(x, y, 0.2, 0.08, 0.8, 0.92, 0.04) ? 0xF4F5F7 : 0xB9BEC6;
    }

    private static bool IsIn(double x, double y, double left, double top, double right, double bottom, double round)
    {
        if (x < left || x > right || y < top || y > bottom)
            return false;
        double dx = Math.Max(0, Math.Max(left + round - x, x - right + round)), dy = Math.Max(0, Math.Max(top + round - y, y - bottom + round));
        return dx * dx + dy * dy <= round * round;
    }
}
