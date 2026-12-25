using System.Diagnostics;

namespace OddExplorer.Shell.Tests;

/// <summary>
/// The files in Videos were made with ffmpeg, see docs-internal/SHELL-NOTES.md. Each has a white quarter at the top left.
/// colors.mp4: 160 x 120, one second each of red, green and blue, 10 pictures a second, no sound.
/// turned.mp4: 160 x 120, one second of red and of silence, marked "turn it to the right". large.mp4: 2560 x 1440, half a second of blue.
/// Nothing is heard: the volume is 0, and there is only silence in them.
/// </summary>
public class VideoTests
{
    internal const string NoPlayer = "This system has no player for us";
    private static readonly (int, int, int) Red = (0, 0, 255), Green = (0, 255, 0), Blue = (255, 0, 0), White = (255, 255, 255);

    internal static string Copy(TestFiles files, string name) => files.Write(name, File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Videos", name)));

    internal static VideoPlayer Open(string path)
    {
        var video = VideoPlayer.Open(path);
        Assert.NotNull(video);
        video.Volume = 0;
        return video;
    }

    private static Pixels? Take(VideoPlayer video)
    {
        byte[]? pixels = null;
        if (!video.Take(ref pixels, out int width, out int height, out int stride)) return null;
        Assert.Equal(width * 4, stride);
        Assert.Equal((video.Width, video.Height), (width, height));
        return new Pixels(width, height, pixels!);
    }

    private static bool Is(Pixels? picture, (int B, int G, int R) color, double x = 0.75, double y = 0.75)
    {
        if (picture is null) return false;
        var (b, g, r, a) = TestFiles.At(picture, x, y);
        // Every system turns the colors of a video into those of a screen a little differently.
        return a == 255 && Math.Abs(b - color.B) < 70 && Math.Abs(g - color.G) < 70 && Math.Abs(r - color.R) < 70;
    }

    private static bool Until(Func<bool> isSo, int seconds = 10)
    {
        for (var clock = Stopwatch.StartNew(); clock.Elapsed.TotalSeconds < seconds; Thread.Sleep(5))
            if (isSo()) return true;
        return isSo();
    }

    [Fact]
    public void WithoutAPlayerNothingOpens()
    {
        Assert.SkipWhen(VideoPlayer.CanPlay, "This system has a player");
        using var files = new TestFiles();
        Assert.Null(VideoPlayer.Open(Copy(files, "colors.mp4")));
    }

    [Fact]
    public void TheMacAndTheTestMachinesHaveAPlayer()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS() || OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true", "Not here");
        Assert.True(VideoPlayer.CanPlay);
    }

    [Fact]
    public void ItIsPausedOnItsFirstPicture()
    {
        Assert.SkipUnless(VideoPlayer.CanPlay, NoPlayer);
        using var files = new TestFiles();
        using var video = Open(Copy(files, "colors.mp4"));
        Assert.Equal((160, 120), (video.Width, video.Height));
        Assert.InRange(video.Length.TotalSeconds, 2.9, 3.1);
        Assert.False(video.IsPlaying);
        var picture = Take(video);
        TestFiles.Keep("video-first", picture);
        Assert.True(Is(picture, Red));
        Assert.True(Is(picture, White, 0.25, 0.25));
        Assert.Null(Take(video));
        Thread.Sleep(300);
        Assert.Equal(TimeSpan.Zero, video.Position);
    }

    [Fact]
    public void APhoneVideoIsUpright()
    {
        Assert.SkipUnless(VideoPlayer.CanPlay, NoPlayer);
        using var files = new TestFiles();
        using var video = Open(Copy(files, "turned.mp4"));
        Assert.Equal((120, 160), (video.Width, video.Height));
        var picture = Take(video);
        TestFiles.Keep("video-turned", picture);
        Assert.True(Is(picture, White, 0.75, 0.25));
        Assert.True(Is(picture, Red, 0.25, 0.25));
        Assert.True(Is(picture, Red));
    }

    [Fact]
    public void ALargeVideoIsMadeSmaller()
    {
        Assert.SkipUnless(VideoPlayer.CanPlay, NoPlayer);
        using var files = new TestFiles();
        using var video = Open(Copy(files, "large.mp4"));
        Assert.Equal((1920, 1080), (video.Width, video.Height));
        var picture = Take(video);
        Assert.True(Is(picture, Blue));
        Assert.True(Is(picture, White, 0.25, 0.25));
    }

    [Fact]
    public void ItPlaysToTheEndAndAgain()
    {
        Assert.SkipUnless(VideoPlayer.CanPlay, NoPlayer);
        using var files = new TestFiles();
        using var video = Open(Copy(files, "colors.mp4"));
        int frames = 0, ends = 0, failures = 0;
        video.FrameReady += () => Interlocked.Increment(ref frames);
        video.Ended += () => Interlocked.Increment(ref ends);
        video.Failed += () => Interlocked.Increment(ref failures);
        bool green = false, blue = false;
        var clock = Stopwatch.StartNew();
        video.Play();
        Assert.True(video.IsPlaying);
        Assert.True(Until(() =>
        {
            var picture = Take(video);
            green |= Is(picture, Green);
            blue |= Is(picture, Blue);
            return Volatile.Read(ref ends) > 0;
        }, 20));
        Assert.True(clock.Elapsed.TotalSeconds > 2, $"3 seconds took {clock.Elapsed}");
        Assert.True(green && blue);
        Assert.InRange(frames, 10, 31);
        Assert.False(video.IsPlaying);
        Assert.Equal(video.Length, video.Position);

        video.Play();
        Assert.True(Until(() => Is(Take(video), Red)));
        Assert.True(Until(() => video.Position > TimeSpan.FromMilliseconds(300)));
        video.Pause();
        Assert.False(video.IsPlaying);
        Thread.Sleep(300);
        var stopped = video.Position;
        Assert.InRange(stopped.TotalSeconds, 0.3, 2.5);
        Thread.Sleep(300);
        Assert.Equal(stopped, video.Position);
        Assert.Equal((1, 0), (ends, failures));
    }

    [Fact]
    public void AJumpGoesToExactlyThere()
    {
        Assert.SkipUnless(VideoPlayer.CanPlay, NoPlayer);
        using var files = new TestFiles();
        using var video = Open(Copy(files, "colors.mp4"));
        foreach (var (second, color) in ((double, (int, int, int))[])[(2.5, Blue), (0.55, Red), (1.05, Green), (0.95, Red), (3, Blue)])
        {
            video.Position = TimeSpan.FromSeconds(second);
            Assert.Equal(second, video.Position.TotalSeconds, 2);
            Assert.True(Until(() => Is(Take(video), color)), $"No picture of second {second}");
        }

        // A slider: every place in between may be left out, but not the last one.
        var clock = Stopwatch.StartNew();
        for (int i = 0; i <= 150; i++) video.Position = TimeSpan.FromSeconds(3 - i * 0.01);
        Assert.True(clock.ElapsedMilliseconds < 500, $"Took {clock.Elapsed}");
        Assert.True(Until(() => Is(Take(video), Green)));
        Thread.Sleep(500);
        Assert.Equal(1.5, video.Position.TotalSeconds, 1);
        Assert.False(video.IsPlaying);
    }

    [Fact]
    public void ASoundHasNoPicture()
    {
        Assert.SkipUnless(VideoPlayer.CanPlay, NoPlayer);
        using var files = new TestFiles();
        // One second of silence.
        using var data = new MemoryStream();
        using (var wav = new BinaryWriter(data))
        {
            wav.Write("RIFF"u8); wav.Write(36 + 16000); wav.Write("WAVEfmt "u8); wav.Write(16);
            wav.Write((short)1); wav.Write((short)1); wav.Write(8000); wav.Write(16000); wav.Write((short)2); wav.Write((short)16);
            wav.Write("data"u8); wav.Write(16000); wav.Write(new byte[16000]);
        }
        using var sound = Open(files.Write("silence.wav", data.ToArray()));
        Assert.Equal((0, 0), (sound.Width, sound.Height));
        Assert.Equal(1, sound.Length.TotalSeconds, 1);
        Assert.Null(Take(sound));
        int ends = 0;
        sound.Ended += () => Interlocked.Increment(ref ends);
        sound.Play();
        Assert.True(Until(() => Volatile.Read(ref ends) > 0));
    }

    [Fact]
    public void ABrokenFileDoesNoHarm()
    {
        Assert.SkipUnless(VideoPlayer.CanPlay, NoPlayer);
        using var files = new TestFiles();
        byte[] whole = File.ReadAllBytes(Copy(files, "colors.mp4")), noise = new byte[50_000];
        new Random(1).NextBytes(noise);
        Assert.Null(VideoPlayer.Open(Path.Combine(files.Folder, "missing.mp4")));
        Assert.Null(VideoPlayer.Open(files.Write("empty.mp4", [])));
        Assert.Null(VideoPlayer.Open(files.Write("noise.mp4", noise)));
        Assert.Null(VideoPlayer.Open(files.Text("text.mp4")));
        Assert.Null(VideoPlayer.Open(Copy(files, "colors.mp4"), new CancellationToken(true)));
        // Its start is fine. Whatever comes of it, the process goes on and it can be closed.
        using var cut = VideoPlayer.Open(files.Write("cut.mp4", whole[..(whole.Length - 300)]));
        if (cut is null) return;
        cut.Volume = 0;
        cut.Play();
        Until(() => !cut.IsPlaying, 5);
    }

    [Fact]
    public void ItCanBeClosedInTheMiddle()
    {
        Assert.SkipUnless(VideoPlayer.CanPlay, NoPlayer);
        using var files = new TestFiles();
        string path = Copy(files, "colors.mp4");
        var video = Open(path);
        // From one of its own events: that must not wait for itself.
        using var closed = new ManualResetEventSlim();
        video.FrameReady += () => { video.Dispose(); closed.Set(); };
        video.Play();
        Assert.True(closed.Wait(10_000));

        using var other = Open(path);
        int late = 0;
        bool isClosed = false;
        other.FrameReady += () => { if (Volatile.Read(ref isClosed)) Interlocked.Increment(ref late); };
        other.Play();
        other.Position = TimeSpan.FromSeconds(1);
        Thread.Sleep(200);
        var clock = Stopwatch.StartNew();
        other.Dispose();
        Volatile.Write(ref isClosed, true);
        Assert.True(clock.ElapsedMilliseconds < 900, $"Took {clock.Elapsed}");
        Thread.Sleep(200);
        Assert.Equal(0, late);
        // Nothing of this may reach what is no longer there.
        other.Play();
        other.Position = TimeSpan.Zero;
        other.Volume = 0;
        Assert.Null(Take(other));
    }

    [Theory]
    [InlineData(0, new[] { 1, 2, 3, 4, 5, 6 }, 3)]
    [InlineData(1, new[] { 4, 1, 5, 2, 6, 3 }, 2)]
    [InlineData(2, new[] { 6, 5, 4, 3, 2, 1 }, 3)]
    [InlineData(3, new[] { 3, 6, 2, 5, 1, 4 }, 2)]
    public unsafe void PicturesAreTurnedToTheRight(int turn, int[] expected, int expectedWidth)
    {
        // 3 x 2 pixels, with a gap after each line.
        int[] picture = [1, 2, 3, -1, 4, 5, 6, -1];
        var store = new FrameStore();
        byte[]? pixels = null;
        Assert.False(store.Take(ref pixels, out _, out _, out _));
        fixed (int* data = picture) store.Put((byte*)data, 3, 2, 16, turn);
        Assert.True(store.Take(ref pixels, out int width, out int height, out int stride));
        Assert.Equal((expectedWidth, 6 / expectedWidth, expectedWidth * 4), (width, height, stride));
        Assert.Equal(expected, System.Runtime.InteropServices.MemoryMarshal.Cast<byte, int>(pixels).ToArray());
        Assert.False(store.Take(ref pixels, out _, out _, out _));
    }

    /// <summary>What both systems have in common, tried without one of them.</summary>
    private sealed class PretendedVideo : VideoEngine
    {
        private readonly AutoResetEvent _wake = new(false);
        internal readonly List<string> Calls = [];
        internal PretendedVideo() { Length = TimeSpan.FromSeconds(10); Width = Height = 1; }
        private void Note(string call) { lock (Calls) Calls.Add(call); }
        internal string Said { get { lock (Calls) return string.Join(" ", Calls); } }
        internal void Arrive() => SeekIsDone();
        internal void End() => HasEnded();
        protected override void Wake() => _wake.Set();
        protected override void Work(bool isBusy) => _wake.WaitOne(20);
        protected override bool StartSeek(TimeSpan time) { Note($"seek:{time.TotalMilliseconds}"); return true; }
        protected override void SetPlaying(bool playing) => Note(playing ? "play" : "pause");
        protected override void ApplyVolume(double volume) => Note($"volume:{(int)(volume * 100)}");
        protected override TimeSpan ReadPosition() => TimeSpan.FromSeconds(1);
        protected override void Free() => Note("free");
    }

    [Fact]
    public void OnlyTheLastOfManyWishesCounts()
    {
        var video = new PretendedVideo { Volume = 0.5 };
        int ends = 0;
        video.Ended = () => ends++;
        video.Start();
        video.Position = TimeSpan.FromSeconds(2);
        Assert.True(Until(() => video.Said == "volume:50 seek:2000"), video.Said);
        for (int i = 0; i < 100; i++) video.Position = TimeSpan.FromMilliseconds(3000 + i);
        video.Position = TimeSpan.FromSeconds(99);
        Assert.Equal(10, video.Position.TotalSeconds);
        // The end belongs to the place it was at before the jump.
        video.End();
        Assert.Equal(0, ends);
        video.Arrive();
        Assert.True(Until(() => video.Said == "volume:50 seek:2000 seek:9995"), video.Said);
        video.Arrive();
        Assert.True(Until(() => video.Position == TimeSpan.FromSeconds(1)));

        video.SetWanted(true);
        Assert.True(Until(() => video.Said.EndsWith("play")));
        video.End();
        Assert.Equal((1, false, 10), (ends, video.IsPlaying, video.Position.TotalSeconds));
        Assert.True(Until(() => video.Said.EndsWith("pause")));
        video.SetWanted(true);
        Assert.True(Until(() => video.Said.EndsWith("pause seek:0 play")), video.Said);
        video.Dispose();
        Assert.EndsWith("free", video.Said);
        video.Dispose();
    }
}

/// <summary>Counts what the whole process has, so nothing may run beside it.</summary>
[Collection("Alone")]
public class VideoMemoryTests
{
    [Fact]
    public void FiftyTimesOpenAndClose()
    {
        Assert.SkipUnless(VideoPlayer.CanPlay, VideoTests.NoPlayer);
        using var files = new TestFiles();
        string path = VideoTests.Copy(files, "turned.mp4");
        // The first ones load the decoders, which stay.
        Turn(5);
        var before = Count();
        var clock = Stopwatch.StartNew();
        Turn(50);
        clock.Stop();
        // The threads of the system end a moment later.
        for (int i = 0; i < 50 && Count().Files > before.Files + 5; i++) Thread.Sleep(100);
        var after = Count();
        string about = $"{before} -> {after}, {clock.ElapsedMilliseconds / 50} ms each";
        TestContext.Current.TestOutputHelper?.WriteLine(about);
        Assert.True(after.Files <= before.Files + 5, about);
        Assert.True(after.Threads <= before.Threads + 15, about);
        Assert.True(after.Megabytes <= before.Megabytes + 80, about);

        void Turn(int times)
        {
            for (int i = 0; i < times; i++)
            {
                using (var video = VideoTests.Open(path))
                {
                    if (i % 2 == 0) video.Play();
                    if (i % 3 == 0) video.Position = TimeSpan.FromSeconds(0.5);
                    if (i % 5 == 0) Thread.Sleep(50);
                }
                if (OperatingSystem.IsLinux())
                    Assert.DoesNotContain(path, new DirectoryInfo("/proc/self/fd").GetFileSystemInfos().Select(file => file.LinkTarget));
            }
        }
    }

    private static (int Files, int Threads, long Megabytes) Count()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        using var process = Process.GetCurrentProcess();
        return (Directory.GetFileSystemEntries(OperatingSystem.IsLinux() ? "/proc/self/fd" : "/dev/fd").Length, process.Threads.Count, process.WorkingSet64 >> 20);
    }
}
