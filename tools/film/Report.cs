using System.Runtime.InteropServices;
using System.Text;
using SkiaSharp;

namespace Film;

/// <summary>Looks at what was filmed: how long it took, what flashed or was empty, and the pictures of it on sheets.</summary>
internal sealed class Report(Recorder film, IReadOnlyList<(long At, int X, int Y)> mouse, string folder)
{
    private const int Tile = 16;
    private readonly int _across = (film.Width + Tile - 1) / Tile, _down = (film.Height + Tile - 1) / Tile;

    private sealed class Facts
    {
        public required byte[] Colors; // three for each tile, the middle of it
        public double Moved;           // the part of the window that looks different from the picture before
        public double Plain;           // the part of the window that has one color
        public double Files;           // the same of the place where the files are
        public string? Fault;
    }

    public string Write(string scene, string? wrong)
    {
        double Since(long at) => Recorder.Milliseconds(film.Start, at);
        var text = new StringBuilder();
        text.AppendLine($"## {scene}").AppendLine();
        double seconds = Recorder.Milliseconds(film.Start, film.End) / 1000;
        text.AppendLine($"{film.Taken / seconds:0} pictures a second, at most {film.LongestGap:0} ms between two, {film.Shots.Count} with something new{(film.IsFull ? ", THE MEMORY WAS FULL" : "")}{(wrong is null ? "" : $", **{wrong}**")}").AppendLine();
        var steps = film.Steps;
        if (steps.Count == 0)
            return text.ToString();
        Directory.CreateDirectory(Path.Combine(folder, "whole"));

        var facts = Look();
        int StepOf(long at)
        {
            int step = -1;
            while (step + 1 < steps.Count && steps[step + 1].At <= at)
                step++;
            return step;
        }

        var byStep = Enumerable.Range(0, steps.Count).Select(_ => new List<int>()).ToArray();
        for (int i = 0; i < film.Shots.Count; i++)
            if (StepOf(film.Shots[i].At) is >= 0 and var step)
                byStep[step].Add(i);
        FindFaults(facts, byStep);

        text.AppendLine("| Step | At ms | First change ms | First large change ms | Last change ms | Pictures | Longest still ms | Seen |").AppendLine("|---|---|---|---|---|---|---|---|");
        var wanted = new SortedDictionary<int, bool>(); // the number of the picture, and whether to keep it whole
        int most = Math.Clamp(48 / steps.Count, 3, 12);
        for (int s = 0; s < steps.Count; s++)
        {
            var step = steps[s];
            var real = byStep[s].Where(i => !Recorder.IsTiny(film.Shots[i].Box)).ToList();
            string After(int i) => $"{Recorder.Milliseconds(step.At, film.Shots[i].At):0}";
            int large = real.FindIndex(i => facts[i].Moved > 0.03);
            double still = real.Zip(real.Skip(1), (a, b) => Recorder.Milliseconds(film.Shots[a].At, film.Shots[b].At)).DefaultIfEmpty().Max();
            var faults = real.Where(i => facts[i].Fault is not null).ToList();
            string seen = string.Join("; ", faults.Take(6).Select(i => $"+{After(i)}: {facts[i].Fault}")) + (faults.Count > 6 ? $"; and {faults.Count - 6} more" : "");
            text.AppendLine($"| {step.Name} | {Since(step.At):0} | {(real.Count > 0 ? After(real[0]) : "NOTHING")} | {(large >= 0 ? After(real[large]) : "")} | {(real.Count > 0 ? After(real[^1]) : "")} | {real.Count} | {still:0} | {seen} |");
            if (real.Count == 0)
                continue;
            // The first, the last, and between them those that changed the most since the one shown before.
            wanted[real[0]] = wanted.GetValueOrDefault(real[0]);
            wanted[real[^1]] = true;
            double all = real.Sum(i => facts[i].Moved), sum = 0;
            int taken = 1;
            foreach (int i in real)
            {
                sum += facts[i].Moved;
                if (sum < all * taken / most)
                    continue;
                wanted[i] = wanted.GetValueOrDefault(i);
                taken = (int)(sum / Math.Max(1e-9, all) * most) + 1;
            }

            foreach (int i in faults.Take(4))
            {
                wanted[i] = true;
                if (i > 0)
                    wanted[i - 1] = wanted.GetValueOrDefault(i - 1);
                if (i + 1 < facts.Count)
                    wanted[i + 1] = wanted.GetValueOrDefault(i + 1);
            }
        }

        Draw(scene, wanted, StepOf, facts);
        return text.AppendLine().ToString();
    }

    /// <summary>Goes through all pictures once. Only what changed is measured again.</summary>
    private List<Facts> Look()
    {
        var result = new List<Facts>(film.Shots.Count);
        byte[] now = [.. film.First];
        byte[] colors = new byte[_across * _down * 3];
        Measure(now, colors, new Box(0, 0, film.Width, film.Height));
        int step = 0;
        foreach (var shot in film.Shots)
        {
            while (step + 1 < film.Steps.Count && film.Steps[step + 1].At <= shot.At)
                step++;
            Put(now, shot);
            byte[] next = [.. colors];
            Measure(now, next, shot.Box);
            // The window as it was when the next thing was done: a new one is not there yet at the time of its own step.
            var here = film.Steps[Math.Min(step + 1, film.Steps.Count - 1)];
            var window = Inside(here.Window.Width > 0 ? here.Window : film.Steps[step].Window);
            int moved = 0, all = 0;
            for (int y = window.Y / Tile; y < window.Bottom / Tile; y++)
                for (int x = window.X / Tile; x < window.Right / Tile; x++, all++)
                    if (Far(colors, next, (y * _across + x) * 3, 6))
                        moved++;
            double scale = here.Scale;
            var files = window.Width > 700 * scale ? Inside(new Box(window.X + (int)(240 * scale), window.Y + (int)(130 * scale), window.Width - (int)(270 * scale), window.Height - (int)(170 * scale))) : window;
            result.Add(new Facts { Colors = next, Moved = all == 0 ? 0 : moved / (double)all, Plain = PlainPart(now, window), Files = PlainPart(now, files) });
            colors = next;
        }

        return result;
    }

    private void FindFaults(List<Facts> facts, List<int>[] byStep)
    {
        foreach (var step in byStep)
        {
            for (int n = 0; n < step.Count; n++)
            {
                int i = step[n];
                var shot = film.Shots[i];
                long until = i + 1 < film.Shots.Count ? film.Shots[i + 1].At : film.End;
                double stood = Recorder.Milliseconds(shot.At, until);
                // A flash: places that change, and within a quarter of a second look as they did before.
                if (i > 0)
                {
                    double flashed = 0;
                    double stayed = 0;
                    for (int j = i + 1; j < film.Shots.Count && Recorder.Milliseconds(shot.At, film.Shots[j].At) <= 250; j++)
                    {
                        int back = 0;
                        for (int t = 0; t < facts[i].Colors.Length; t += 3)
                            if (Far(facts[i - 1].Colors, facts[i].Colors, t, 14) && !Far(facts[i - 1].Colors, facts[j].Colors, t, 3))
                                back++;
                        double part = back / (double)(_across * _down);
                        if (part > flashed)
                            (flashed, stayed) = (part, Recorder.Milliseconds(shot.At, film.Shots[j].At));
                    }

                    if (flashed > 0.012)
                        facts[i].Fault = $"flash of {flashed:P1} of the screen for {stayed:0} ms";
                }

                double later = step.Skip(n + 1).Select(k => facts[k].Files).DefaultIfEmpty(1).Min(), laterPlain = step.Skip(n + 1).Select(k => facts[k].Plain).DefaultIfEmpty(1).Min();
                bool isNew = n == 0 || facts[step[n - 1]].Files <= 0.985;
                if (facts[i].Plain > 0.97 && laterPlain < 0.95)
                    facts[i].Fault = Join(facts[i].Fault, $"window with nothing in it for {stood:0} ms");
                else if (isNew && facts[i].Files > 0.985 && later < 0.965)
                    facts[i].Fault = Join(facts[i].Fault, $"nothing where the files are, {EmptyFor(step, n):0} ms");
            }
        }

        double EmptyFor(List<int> step, int n)
        {
            int end = n;
            while (end + 1 < step.Count && facts[step[end]].Files > 0.985)
                end++;
            return Recorder.Milliseconds(film.Shots[step[n]].At, film.Shots[step[end]].At);
        }

        static string Join(string? before, string more) => before is null ? more : before + ", " + more;
    }

    private void Draw(string scene, SortedDictionary<int, bool> wanted, Func<long, int> stepOf, List<Facts> facts)
    {
        // Everything that ever changed or was a window, so that nothing beside it is missing.
        var crop = film.Steps.Select(step => step.Window).Where(box => box.Width > 0).Concat(film.Shots.Select(shot => shot.Box)).Aggregate(Around);
        crop = Inside(new Box(crop.X - 8, crop.Y - 8, crop.Width + 16, crop.Height + 16));
        const int columns = 3, rows = 4, wide = 640, line = 20;
        int high = Math.Max(80, (int)((double)wide * crop.Height / crop.Width));
        int perSheet = columns * Math.Max(2, Math.Min(rows, 1700 / (high + line)));
        using var font = new SKFont(SKTypeface.Default, 13);
        using var ink = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        using var red = new SKPaint { Color = SKColors.Red, Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f };
        using var pointer = new SKPaint { Color = SKColors.Magenta, Style = SKPaintStyle.Stroke, StrokeWidth = 2 };
        byte[] now = [.. film.First];
        for (int i = 3; i < now.Length; i += 4)
            now[i] = 255; // X leaves this empty where nothing has drawn, and that would be white paper in the sheet
        int next = 0, sheets = 0, on = 0;
        SKSurface? sheet = null;
        var pin = GCHandle.Alloc(now, GCHandleType.Pinned);
        using var whole = new SKBitmap();
        whole.InstallPixels(new SKImageInfo(film.Width, film.Height, SKColorType.Bgra8888, SKAlphaType.Opaque), pin.AddrOfPinnedObject());
        // What it looked like before anything was done.
        Add(-1, "before", null, false);
        foreach (var (i, isWhole) in wanted)
        {
            while (next <= i)
                Put(now, film.Shots[next++]);
            whole.NotifyPixelsChanged();
            var shot = film.Shots[i];
            int s = stepOf(shot.At);
            string when = s < 0 ? "" : $"{film.Steps[s].Name}  +{Recorder.Milliseconds(film.Steps[s].At, shot.At):0} ms";
            Add(i, when + (facts[i].Fault is { } fault ? "  ! " + fault : ""), shot.Box, isWhole);
        }

        Save();
        pin.Free();

        void Add(int i, string caption, Box? changed, bool isWhole)
        {
            if (sheet is null)
            {
                sheet = SKSurface.Create(new SKImageInfo(columns * (wide + 4), perSheet / columns * (high + line + 4)));
                sheet.Canvas.Clear(SKColors.White);
            }

            float x = on % columns * (wide + 4), y = on / columns * (high + line + 4), scale = (float)wide / crop.Width;
            using var picture = SKImage.FromPixelCopy(whole.Info, whole.GetPixels(), whole.RowBytes);
            sheet.Canvas.DrawText(caption, x + 3, y + 15, font, ink);
            sheet.Canvas.Save();
            sheet.Canvas.ClipRect(new SKRect(x, y + line, x + wide, y + line + high));
            sheet.Canvas.DrawImage(picture, new SKRect(crop.X, crop.Y, crop.Right, crop.Bottom), new SKRect(x, y + line, x + wide, y + line + high), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            if (changed is { } box)
                sheet.Canvas.DrawRect(x + (box.X - crop.X) * scale, y + line + (box.Y - crop.Y) * scale, box.Width * scale, box.Height * scale, red);
            if (i >= 0 && mouse.LastOrDefault(one => one.At <= film.Shots[i].At) is { At: > 0 } spot)
                sheet.Canvas.DrawCircle(x + (spot.X - crop.X) * scale, y + line + (spot.Y - crop.Y) * scale, 5, pointer);
            sheet.Canvas.Restore();
            if (isWhole)
            {
                using var part = picture.Subset(new SKRectI(crop.X, crop.Y, crop.Right, crop.Bottom));
                Write(part, Path.Combine(folder, "whole", $"{scene}-{Recorder.Milliseconds(film.Start, film.Shots[i].At):00000}.png"));
            }

            if (++on == perSheet)
                Save();
        }

        void Save()
        {
            if (sheet is null)
                return;
            using (var image = sheet.Snapshot())
                Write(image, Path.Combine(folder, $"{scene}-{++sheets}.png"));
            sheet.Dispose();
            (sheet, on) = (null, 0);
        }

        static void Write(SKImage image, string path)
        {
            using var data = image.Encode(SKEncodedImageFormat.Png, 90);
            using var file = File.Create(path);
            data.SaveTo(file);
        }
    }

    private Box Inside(Box box)
    {
        int x = Math.Clamp(box.X, 0, film.Width), y = Math.Clamp(box.Y, 0, film.Height);
        return new Box(x, y, Math.Clamp(box.Right, x, film.Width) - x, Math.Clamp(box.Bottom, y, film.Height) - y);
    }

    private static Box Around(Box a, Box b)
    {
        int x = Math.Min(a.X, b.X), y = Math.Min(a.Y, b.Y);
        return new Box(x, y, Math.Max(a.Right, b.Right) - x, Math.Max(a.Bottom, b.Bottom) - y);
    }

    private void Put(byte[] now, Shot shot)
    {
        for (int y = 0; y < shot.Box.Height; y++)
        {
            var line = now.AsSpan(((shot.Box.Y + y) * film.Width + shot.Box.X) * 4, shot.Box.Width * 4);
            shot.Pixels.AsSpan(y * shot.Box.Width * 4, shot.Box.Width * 4).CopyTo(line);
            for (int i = 3; i < line.Length; i += 4)
                line[i] = 255;
        }
    }

    private void Measure(byte[] now, byte[] colors, Box box)
    {
        for (int ty = box.Y / Tile; ty <= Math.Min(_down - 1, (box.Bottom - 1) / Tile); ty++)
        {
            for (int tx = box.X / Tile; tx <= Math.Min(_across - 1, (box.Right - 1) / Tile); tx++)
            {
                int b = 0, g = 0, r = 0, count = 0;
                for (int y = ty * Tile; y < Math.Min(film.Height, (ty + 1) * Tile); y++)
                {
                    for (int x = tx * Tile, at = (y * film.Width + x) * 4; x < Math.Min(film.Width, (tx + 1) * Tile); x++, at += 4, count++)
                    {
                        b += now[at];
                        g += now[at + 1];
                        r += now[at + 2];
                    }
                }

                int to = (ty * _across + tx) * 3;
                (colors[to], colors[to + 1], colors[to + 2]) = ((byte)(b / count), (byte)(g / count), (byte)(r / count));
            }
        }
    }

    private static bool Far(byte[] a, byte[] b, int at, int by) => Math.Abs(a[at] - b[at]) > by || Math.Abs(a[at + 1] - b[at + 1]) > by || Math.Abs(a[at + 2] - b[at + 2]) > by;

    private double PlainPart(byte[] now, Box box)
    {
        if (box.Width < 20 || box.Height < 20)
            return 0;
        var counts = new int[1 << 15];
        int all = 0, best = 0;
        for (int y = box.Y; y < box.Bottom; y += 2)
        {
            for (int x = box.X, at = (y * film.Width + x) * 4; x < box.Right; x += 2, at += 8, all++)
                best = Math.Max(best, ++counts[now[at] >> 3 << 10 | now[at + 1] >> 3 << 5 | now[at + 2] >> 3]);
        }

        return best / (double)all;
    }
}
