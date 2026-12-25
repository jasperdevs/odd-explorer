namespace OddExplorer.Shell;

/// <summary>
/// Plays a video or a sound with what the system has, and gives its pictures as pixels. No call here waits for the system: what is
/// asked for is done on the player's own thread.
/// </summary>
public sealed class VideoPlayer : IDisposable
{
    private readonly VideoEngine _engine;

    private VideoPlayer(VideoEngine engine)
    {
        _engine = engine;
        engine.Frames.Ready = () => FrameReady?.Invoke();
        engine.Ended = () => Ended?.Invoke();
        engine.Failed = () => Failed?.Invoke();
    }

    /// <summary>macOS, and Linux with GStreamer. That a certain file can be played is only known after Open.</summary>
    public static bool CanPlay { get; } = Quiet.Try(() => OperatingSystem.IsMacOS() ? MacVideo.IsHere : OperatingSystem.IsLinux() && LinuxVideo.IsHere, false);

    /// <summary>Paused on its first picture. null: this system can't play it. Never on the window's thread: it reads the file, and macOS needs that thread meanwhile.</summary>
    public static VideoPlayer? Open(string path, CancellationToken ct = default)
    {
        if (!CanPlay || ct.IsCancellationRequested) return null;
        return Quiet.Try(() =>
        {
            var file = new FileInfo(path);
            if (!file.Exists || file.Length == 0 || Online.IsOnlyOnline(file.Attributes)) return null;
            VideoEngine? engine = OperatingSystem.IsMacOS() ? MacVideo.Open(path, ct) : LinuxVideo.Open(path, ct);
            if (engine is null) return null;
            engine.Start();
            return new VideoPlayer(engine);
        }, null);
    }

    /// <summary>Of the pictures Take gives, turned upright. Large videos are made smaller, to at most 1920. 0 for a sound.</summary>
    public int Width => _engine.Width;
    public int Height => _engine.Height;
    /// <summary>Zero when the file does not say.</summary>
    public TimeSpan Length => _engine.Length;

    /// <summary>Setting goes to exactly there. While one jump is still under way only the last of the next ones counts, so a slider can set it all the time.</summary>
    public TimeSpan Position { get => _engine.Position; set => _engine.Position = value; }

    /// <summary>0 to 1.</summary>
    public double Volume { get => _engine.Volume; set => _engine.Volume = value; }
    public bool IsPlaying => _engine.IsPlaying;
    /// <summary>At the end it starts from the beginning.</summary>
    public void Play() => _engine.SetWanted(true);
    public void Pause() => _engine.SetWanted(false);

    /// <summary>All three come on a thread of the player: do not wait for the window in them. FrameReady is not raised for the first picture, Take has it already.</summary>
    public event Action? FrameReady;
    public event Action? Ended;
    public event Action? Failed;

    /// <summary>
    /// The newest picture, false when there is no newer one than last time. The array is exchanged, not copied: the one given in is
    /// used again for a later picture, so do not keep it. Blue, green, red, alpha; the alpha is always 255.
    /// </summary>
    public bool Take(ref byte[]? bgra, out int width, out int height, out int stride) => _engine.Frames.Take(ref bgra, out width, out height, out stride);

    /// <summary>Lets go of the file. No event comes after it.</summary>
    public void Dispose()
    {
        FrameReady = Ended = Failed = null;
        _engine.Dispose();
    }
}

/// <summary>The newest picture of a video, handed from the thread that makes it to the one that shows it.</summary>
internal sealed unsafe class FrameStore
{
    private readonly Lock _gate = new(), _writing = new();
    private byte[]? _newest, _spare;
    private int _width, _height;
    private bool _isNew, _isClosed;

    internal Action? Ready;
    internal (int Width, int Height) Size { get { lock (_gate) return (_width, _height); } }

    /// <summary>turn: how many quarters to the right.</summary>
    internal void Put(byte* data, int width, int height, int stride, int turn = 0)
    {
        lock (_writing)
        {
            var (w, h) = turn % 2 == 0 ? (width, height) : (height, width);
            byte[]? buffer;
            lock (_gate)
            {
                if (_isClosed) return;
                (buffer, _spare) = (_spare, null);
            }
            if (buffer?.Length != w * h * 4) buffer = GC.AllocateUninitializedArray<byte>(checked(w * h * 4));
            fixed (byte* to = buffer) Copy(data, width, height, stride, turn, (uint*)to);
            lock (_gate)
            {
                if (_isClosed) return;
                (_spare, _newest) = (_newest, buffer);
                (_width, _height, _isNew) = (w, h, true);
            }
        }
        if (Ready is { } ready) Quiet.Try(ready);
    }

    internal void Close()
    {
        Ready = null;
        lock (_gate) (_newest, _spare, _isNew, _isClosed) = (null, null, false, true);
    }

    private static void Copy(byte* data, int width, int height, int stride, int turn, uint* to)
    {
        if (turn == 0)
        {
            for (int y = 0; y < height; y++) Buffer.MemoryCopy(data + (long)y * stride, to + (long)y * width, width * 4L, width * 4L);
            return;
        }
        // In small squares: going down a whole column at a time would miss the processor's cache for every pixel.
        const int tile = 32;
        for (int top = 0; top < height; top += tile)
            for (int left = 0; left < width; left += tile)
                for (int y = top; y < Math.Min(height, top + tile); y++)
                {
                    uint* from = (uint*)(data + (long)y * stride);
                    for (int x = left; x < Math.Min(width, left + tile); x++)
                        to[turn switch { 1 => (long)x * height + height - 1 - y, 2 => (long)(height - 1 - y) * width + width - 1 - x, _ => (long)(width - 1 - x) * height + y }] = from[x];
                }
    }

    internal bool Take(ref byte[]? bgra, out int width, out int height, out int stride)
    {
        lock (_gate)
        {
            (width, height, stride) = (_width, _height, _width * 4);
            if (!_isNew) return false;
            _isNew = false;
            (bgra, _newest) = (_newest, null);
            return true;
        }
    }
}

/// <summary>
/// What both systems have in common: the wishes of the window are noted at once, and a thread of the player carries them out. A new
/// jump waits for the one before it.
/// </summary>
internal abstract class VideoEngine : IDisposable
{
    // Set on threads that call the window's events: such a thread must not wait for itself in Dispose.
    [ThreadStatic] private static bool _isCallback;

    private readonly Lock _gate = new();
    private readonly ManualResetEventSlim _closed = new();
    private Thread? _thread;
    private bool _wanted, _applied, _hasEnded, _hasFailed;
    private TimeSpan? _seekTo, _seekingTo;
    private long _seekSince, _positionAt;
    private TimeSpan _position;
    private double _volume = 1, _appliedVolume = 1;
    private volatile bool _isClosing;

    internal FrameStore Frames { get; } = new();
    internal Action? Ended, Failed;
    internal int Width { get; private protected set; }
    internal int Height { get; private protected set; }

    private long _length;
    internal TimeSpan Length { get => new(Volatile.Read(ref _length)); private protected set => Volatile.Write(ref _length, value.Ticks); }

    internal bool IsPlaying { get { lock (_gate) return _wanted && !_hasEnded && !_hasFailed; } }

    internal double Volume
    {
        get { lock (_gate) return _volume; }
        set { lock (_gate) _volume = double.IsNaN(value) ? 0 : Math.Clamp(value, 0, 1); Wake(); }
    }

    internal TimeSpan Position
    {
        get
        {
            lock (_gate)
            {
                if ((_seekTo ?? _seekingTo) is { } target) return target;
                // The thread looks a few times a second; in between it goes on evenly.
                var since = _applied && !_hasEnded && !_hasFailed ? TimeSpan.FromMilliseconds(Math.Min(200, Environment.TickCount64 - _positionAt)) : TimeSpan.Zero;
                return Limit(_position + since);
            }
        }
        set
        {
            lock (_gate) { _seekTo = Limit(value); _hasEnded = false; }
            Wake();
        }
    }

    private TimeSpan Limit(TimeSpan time) => time < TimeSpan.Zero ? TimeSpan.Zero : Length > TimeSpan.Zero && time > Length ? Length : time;

    internal void SetWanted(bool playing)
    {
        lock (_gate)
        {
            if (playing && _hasEnded) { _seekTo = TimeSpan.Zero; _hasEnded = false; }
            _wanted = playing;
        }
        Wake();
    }

    internal void Start()
    {
        _positionAt = Environment.TickCount64;
        _thread = new Thread(Loop) { IsBackground = true, Name = "Video" };
        _thread.Start();
    }

    // For the systems. All but Wake are called on the player's thread.

    /// <summary>Ends the wait in Work.</summary>
    protected abstract void Wake();
    /// <summary>Waits a moment and handles what the system said meanwhile.</summary>
    protected abstract void Work(bool isBusy);
    /// <summary>false when it could not even start. Otherwise SeekIsDone is called later, from any thread.</summary>
    protected abstract bool StartSeek(TimeSpan time);
    protected abstract void SetPlaying(bool playing);
    protected abstract void ApplyVolume(double volume);
    protected abstract TimeSpan ReadPosition();
    /// <summary>Frees everything. Also called instead of Start when opening did not work out.</summary>
    protected abstract void Free();

    protected bool IsSeeking { get { lock (_gate) return _seekTo is not null || _seekingTo is not null; } }

    protected void SeekIsDone()
    {
        lock (_gate)
        {
            if (_seekingTo is { } there) (_position, _positionAt) = (there, Environment.TickCount64);
            _seekingTo = null;
        }
        Wake();
    }

    protected void HasEnded()
    {
        lock (_gate)
        {
            // Someone jumped away from the end already.
            if (_hasEnded || _hasFailed || _seekTo is not null || _seekingTo is not null) return;
            _hasEnded = true;
            _wanted = false;
            _position = Length;
        }
        Raise(() => Ended?.Invoke());
    }

    protected void HasFailed()
    {
        lock (_gate)
        {
            if (_hasFailed) return;
            _hasFailed = true;
            _wanted = false;
            _seekTo = _seekingTo = null;
        }
        Raise(() => Failed?.Invoke());
    }

    /// <summary>For everything that ends in an event of the window.</summary>
    protected void Raise(Action work)
    {
        if (_isClosing) return;
        _isCallback = true;
        try { Quiet.Try(work); }
        finally { _isCallback = false; }
    }

    private void Loop()
    {
        while (!_isClosing)
        {
            Quiet.Try(() => Apply());
            Quiet.Try(() => Work(_applied || IsSeeking));
        }
        Quiet.Try(Free);
        _closed.Set();
    }

    private void Apply()
    {
        TimeSpan? seek = null;
        bool playing, changePlaying, changeVolume;
        double volume;
        lock (_gate)
        {
            if (_hasFailed) return;
            // An answer that never comes must not hold up everything after it.
            if (_seekingTo is not null && Environment.TickCount64 - _seekSince > 3000) _seekingTo = null;
            if (_seekingTo is null && _seekTo is not null)
            {
                (seek, _seekingTo, _seekTo) = (_seekTo, _seekTo, null);
                _seekSince = Environment.TickCount64;
            }
            playing = _wanted;
            changePlaying = playing != _applied;
            volume = _volume;
            changeVolume = volume != _appliedVolume;
            _appliedVolume = volume;
        }
        if (changeVolume) ApplyVolume(volume);
        // Before it plays on: otherwise a bit of the old place would be heard.
        if (seek is { } time)
        {
            // The very end has no picture any more, the last one is just before it.
            var last = Length - TimeSpan.FromMilliseconds(5);
            if (!StartSeek(Width > 0 && last > TimeSpan.Zero && time > last ? last : time)) SeekIsDone();
        }
        if (changePlaying)
        {
            SetPlaying(playing);
            lock (_gate) (_applied, _positionAt) = (playing, Environment.TickCount64);
        }
        if (IsSeeking) return;
        var position = ReadPosition();
        lock (_gate)
            if (!_hasEnded && _seekTo is null && _seekingTo is null) (_position, _positionAt) = (position, Environment.TickCount64);
    }

    public void Dispose()
    {
        if (_isClosing) return;
        _isClosing = true;
        Frames.Close();
        Ended = Failed = null;
        Wake();
        // Nearly always a few milliseconds. The limit is for a driver that hangs: then the thread finishes it alone.
        if (!_isCallback) _closed.Wait(1000);
    }
}
