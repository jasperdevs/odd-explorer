using System.Diagnostics;

namespace Film;

/// <summary>What is new in one picture: the box in which something changed, and the pixels in it.</summary>
internal sealed record Shot(long At, Box Box, byte[] Pixels);

internal sealed record Step(string Name, long At, Box Window, double Scale);

/// <summary>Takes pictures of the screen one after another, on a thread of its own, and keeps those in which something changed.</summary>
internal sealed unsafe class Recorder(IScreen screen)
{
    private const long MostMemory = 3L << 30;
    private readonly byte[] _last = GC.AllocateUninitializedArray<byte>(screen.Width * screen.Height * 4, pinned: true);
    private Thread? _thread;
    private volatile bool _stops;
    private long _lastChange, _memory;

    public int Width => screen.Width;
    public int Height => screen.Height;
    public byte[] First { get; private set; } = [];
    public List<Shot> Shots { get; private set; } = [];
    public List<Step> Steps { get; private set; } = [];
    public long Start { get; private set; }
    public long End { get; private set; }
    public int Taken { get; private set; }

    /// <summary>The longest time between two pictures. What was quicker than that can have been missed.</summary>
    public double LongestGap { get; private set; }
    public bool IsRunning => _thread is { IsAlive: true };
    public bool IsFull => _memory > MostMemory;

    public static double Milliseconds(long from, long to) => (to - from) * 1000.0 / Stopwatch.Frequency;
    public double SinceChange => Milliseconds(Interlocked.Read(ref _lastChange), Stopwatch.GetTimestamp());

    public void Begin()
    {
        (Shots, Steps, Taken, LongestGap, _memory, _stops) = ([], [], 0, 0, 0, false);
        new Span<byte>(screen.Take(), _last.Length).CopyTo(_last);
        First = [.. _last];
        Start = _lastChange = Stopwatch.GetTimestamp();
        _thread = new Thread(Run) { Priority = ThreadPriority.AboveNormal, IsBackground = true };
        _thread.Start();
    }

    public void Mark(string name, Box window, double scale)
    {
        Steps.Add(new Step(name, Stopwatch.GetTimestamp(), window, scale));
        Interlocked.Exchange(ref _lastChange, Stopwatch.GetTimestamp());
    }

    public void Finish()
    {
        _stops = true;
        _thread?.Join();
        End = Stopwatch.GetTimestamp();
    }

    private void Run()
    {
        long before = Stopwatch.GetTimestamp();
        int line = Width * 4;
        while (!_stops)
        {
            byte* now = screen.Take();
            long at = Stopwatch.GetTimestamp();
            Taken++;
            LongestGap = Math.Max(LongestGap, Milliseconds(before, at));
            before = at;
            int top = -1, bottom = -1, left = line, right = 0;
            for (int y = 0; y < Height; y++)
            {
                var a = new ReadOnlySpan<byte>(now + (long)y * line, line);
                var b = _last.AsSpan(y * line, line);
                if (a.SequenceEqual(b))
                    continue;
                if (top < 0)
                    top = y;
                bottom = y;
                left = Math.Min(left, a.CommonPrefixLength(b));
                int end = line;
                while (end - 256 >= right && a.Slice(end - 256, 256).SequenceEqual(b.Slice(end - 256, 256)))
                    end -= 256;
                right = Math.Max(right, end);
            }

            if (top < 0)
            {
                Thread.Sleep(1);
                continue;
            }

            var box = new Box(left / 4, top, (right + 3) / 4 - left / 4, bottom - top + 1);
            // Up to here the right side is up to 64 pixels too far away. A letter has to be told from the line that blinks.
            while (box.Width is > 1 and <= 68 && box.Height <= 40 && IsSame(now, box.Right - 1, box))
                box = box with { Width = box.Width - 1 };
            if (!IsFull)
            {
                byte[] pixels = GC.AllocateUninitializedArray<byte>(box.Width * box.Height * 4);
                for (int y = 0; y < box.Height; y++)
                {
                    var row = new ReadOnlySpan<byte>(now + (long)(top + y) * line + box.X * 4, box.Width * 4);
                    row.CopyTo(pixels.AsSpan(y * box.Width * 4));
                    row.CopyTo(_last.AsSpan((top + y) * line + box.X * 4));
                }

                _memory += pixels.Length;
                Shots.Add(new Shot(at, box, pixels));
            }

            if (!IsTiny(box))
                Interlocked.Exchange(ref _lastChange, at);
        }
    }

    private bool IsSame(byte* now, int x, Box box)
    {
        for (int y = box.Y; y < box.Bottom; y++)
            if (*(int*)(now + ((long)y * Width + x) * 4) != BitConverter.ToInt32(_last, (y * Width + x) * 4))
                return false;
        return true;
    }

    /// <summary>The line that blinks where someone types is no news.</summary>
    public static bool IsTiny(Box box) => box.Width <= 4 && box.Height <= 40;
}
