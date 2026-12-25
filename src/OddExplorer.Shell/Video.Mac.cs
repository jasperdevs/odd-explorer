using System.Runtime.InteropServices;

namespace OddExplorer.Shell;

/// <summary>
/// AVPlayer, which plays what QuickTime Player plays. It has no call for "here is a picture", so its output is asked all the time.
/// AVFoundation reports to the main thread that a file is ready: nothing opens while that thread is blocked.
/// https://developer.apple.com/documentation/avfoundation/avplayeritemvideooutput
/// </summary>
internal sealed unsafe class MacVideo : VideoEngine
{
    private const string Kit = "AVFoundation", Video = "/System/Library/Frameworks/CoreVideo.framework/CoreVideo";
    private const int Bgra = 0x42475241, LargestSide = 1920;

    [DllImport(Video)] private static extern int CVPixelBufferLockBaseAddress(nint picture, ulong readOnly);
    [DllImport(Video)] private static extern int CVPixelBufferUnlockBaseAddress(nint picture, ulong readOnly);
    [DllImport(Video)] private static extern byte* CVPixelBufferGetBaseAddress(nint picture);
    [DllImport(Video)] private static extern nint CVPixelBufferGetBytesPerRow(nint picture);
    [DllImport(Video)] private static extern nint CVPixelBufferGetWidth(nint picture);
    [DllImport(Video)] private static extern nint CVPixelBufferGetHeight(nint picture);

    internal static bool IsHere => Apple.Class("AVPlayer", Kit) != 0 && Apple.Class("AVPlayerItemVideoOutput", Kit) != 0;

    private readonly AutoResetEvent _wake = new(false);
    private nint _player, _item, _output;
    private int _turn;
    private bool _isPlaying;
    private long _lookUntil, _stoppedSince;

    internal static MacVideo? Open(string path, CancellationToken ct)
    {
        var video = new MacVideo();
        if (Quiet.Try(() => Apple.Pool(() => video.Prepare(path, ct)), false)) return video;
        video.Free();
        return null;
    }

    private bool Prepare(string path, CancellationToken ct)
    {
        nint asset = Apple.Send(Apple.Class("AVURLAsset", Kit), "URLAssetWithURL:options:", Apple.Url(path), 0);
        if (asset == 0 || !Apple.Is(asset, "isPlayable", 0)) return false;
        nint track = Apple.Items(Apple.Send(asset, "tracksWithMediaType:", Apple.Constant("AVMediaTypeVideo", Kit))).FirstOrDefault();

        _item = Apple.Send(Apple.Send(Apple.Class("AVPlayerItem", Kit), "alloc"), "initWithAsset:", asset);
        if (_item == 0) return false;
        if (track != 0) AddOutput(track);
        _player = Apple.Send(Apple.Send(Apple.Class("AVPlayer", Kit), "alloc"), "initWithPlayerItem:", _item);
        if (_player == 0) return false;

        long until = Environment.TickCount64 + 10_000;
        while (Apple.Send(_item, "status") is not 1 and var status)
        {
            if (status == 2 || Environment.TickCount64 > until || ct.WaitHandle.WaitOne(5)) return false;
        }
        ReadLength();
        if (track == 0) return true;

        // The first picture comes a moment later. Now and then only a jump brings it out.
        long start = Environment.TickCount64;
        for (bool jumped = false; !Look();)
        {
            long waited = Environment.TickCount64 - start;
            if (waited > 5000 || ct.WaitHandle.WaitOne(5)) return false;
            if (waited > 1000 && !jumped)
            {
                jumped = true;
                Apple.Seek(_player, Apple.Time.At(TimeSpan.Zero));
            }
        }
        (Width, Height) = Frames.Size;
        return true;
    }

    private void AddOutput(nint track)
    {
        // As it should be shown: pixels that are not square are already counted in, the turn of a phone is not.
        var size = Apple.GetExtent(track, "naturalSize");
        double scale = Math.Min(1, LargestSide / Math.Max(1, Math.Max(size.Width, size.Height)));
        int width = (int)Math.Round(size.Width * scale), height = (int)Math.Round(size.Height * scale);
        var turn = Apple.GetTransform(track, "preferredTransform");
        _turn = Math.Abs(turn.B) > Math.Abs(turn.A) ? turn.B > 0 ? 1 : 3 : turn.A < 0 && turn.D < 0 ? 2 : 0;

        List<(nint, nint)> wishes = [(Apple.Constant("kCVPixelBufferPixelFormatTypeKey", "CoreVideo"), Apple.Number(Bgra))];
        if (width > 0 && height > 0)
        {
            wishes.Add((Apple.Constant("kCVPixelBufferWidthKey", "CoreVideo"), Apple.Number(width)));
            wishes.Add((Apple.Constant("kCVPixelBufferHeightKey", "CoreVideo"), Apple.Number(height)));
        }
        _output = Apple.Send(Apple.Send(Apple.Class("AVPlayerItemVideoOutput", Kit), "alloc"), "initWithPixelBufferAttributes:", Apple.Map([.. wishes]));
        Apple.Send(_item, "addOutput:", _output);
    }

    /// <summary>Takes the picture that belongs to this moment, if it is another one than last time.</summary>
    private bool Look()
    {
        if (_output == 0) return false;
        var now = Apple.GetTime(_player, "currentTime");
        if (!Apple.HasPicture(_output, now)) return false;
        nint picture = Apple.CopyPicture(_output, now);
        if (picture == 0) return false;
        try
        {
            if (CVPixelBufferLockBaseAddress(picture, 1) != 0) return false;
            try
            {
                byte* data = CVPixelBufferGetBaseAddress(picture);
                if (data == null) return false;
                Raise(() => Frames.Put(data, (int)CVPixelBufferGetWidth(picture), (int)CVPixelBufferGetHeight(picture), (int)CVPixelBufferGetBytesPerRow(picture), _turn));
            }
            finally { CVPixelBufferUnlockBaseAddress(picture, 1); }
        }
        finally { Apple.Release(picture); }
        return true;
    }

    private void ReadLength()
    {
        if (Apple.GetTime(_item, "duration").Span is { } length && length > TimeSpan.Zero) Length = length;
    }

    protected override TimeSpan ReadPosition() => Apple.Pool(() => Apple.GetTime(_player, "currentTime").Span ?? TimeSpan.Zero);

    protected override void ApplyVolume(double volume) => Apple.SendFloat(_player, "setVolume:", (float)volume);

    protected override bool StartSeek(TimeSpan time)
    {
        Apple.Pool(() =>
        {
            Apple.WithBlock((_, _) =>
            {
                // While it is paused the picture is ready a little after the jump.
                Volatile.Write(ref _lookUntil, Environment.TickCount64 + 1000);
                SeekIsDone();
            }, block => Apple.Seek(_player, Apple.Time.At(time), block));
            return true;
        });
        return true;
    }

    protected override void SetPlaying(bool playing)
    {
        _isPlaying = playing;
        _stoppedSince = 0;
        Apple.Pool(() => Apple.Send(_player, playing ? "play" : "pause"));
    }

    protected override void Wake() => _wake.Set();

    protected override void Work(bool isBusy)
    {
        long now = Environment.TickCount64;
        bool isLooking = _output != 0 && (_isPlaying || now < Volatile.Read(ref _lookUntil));
        // Twice as often as a screen has pictures, so that none comes noticeably late.
        _wake.WaitOne(isLooking ? 8 : isBusy ? 40 : 1000);
        Apple.Pool(() =>
        {
            if (isLooking && Look() && !_isPlaying && !IsSeeking) Volatile.Write(ref _lookUntil, 0);
            if (Apple.Send(_item, "status") == 2) HasFailed();
            else if (_isPlaying && !IsSeeking) LookForEnd(now);
            return true;
        });
    }

    /// <summary>It stops by itself at the end. Elsewhere the system stopped it, for example because the headphones are gone.</summary>
    private void LookForEnd(long now)
    {
        if (Apple.GetFloat(_player, "rate") != 0) { _stoppedSince = 0; return; }
        var position = Apple.GetTime(_player, "currentTime").Span ?? TimeSpan.Zero;
        if (Length == TimeSpan.Zero || position >= Length - TimeSpan.FromMilliseconds(100)) HasEnded();
        else if (_stoppedSince == 0) _stoppedSince = now;
        else if (now - _stoppedSince > 500) SetWanted(false);
    }

    protected override void Free() => Apple.Pool(() =>
    {
        if (_player != 0)
        {
            Apple.Send(_player, "pause");
            // Lets go of the file now, and not when the last of its own threads is done with the player.
            Apple.Send(_player, "replaceCurrentItemWithPlayerItem:", 0);
        }
        if (_output != 0) Apple.Send(_item, "removeOutput:", _output);
        Apple.Release(_output);
        Apple.Release(_item);
        Apple.Release(_player);
        _output = _item = _player = 0;
        return true;
    });
}
