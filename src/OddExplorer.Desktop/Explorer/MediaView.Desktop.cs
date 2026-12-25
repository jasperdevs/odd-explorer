using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OddExplorer.Shell;
using Image = System.Windows.Controls.Image;
using Size = System.Windows.Size;

namespace OddExplorer.Explorer;

internal sealed partial class MediaView
{
    public static bool CanPlay => VideoPlayer.CanPlay;
    private static IPlayer Make(string path, bool isSound) => new SystemPlayer(path);

    /// <summary>
    /// With what macOS or GStreamer can play. The library opens the file beside the window and tells from a thread of its own
    /// when there is another picture.
    /// </summary>
    private sealed class SystemPlayer : IPlayer
    {
        private readonly Image _image = new() { Stretch = Stretch.Uniform };
        private readonly Dispatcher _window = Dispatcher.CurrentDispatcher;
        private readonly CancellationTokenSource _closing = new();
        private VideoPlayer? _player;
        private WriteableBitmap? _picture;
        private byte[]? _pixels;
        private double _volume;
        private bool _plays;
        private int _waits;

        public SystemPlayer(string path) => Open(path);

        private async void Open(string path)
        {
            VideoPlayer? player = null;
            try
            {
                player = await Task.Run(() => VideoPlayer.Open(path, _closing.Token));
            }
            catch (OperationCanceledException)
            {
                // Closed before it was open.
            }

            if (_closing.IsCancellationRequested)
            {
                if (player is not null)
                    _ = Task.Run(player.Dispose);
                return;
            }

            if (player is null)
            {
                Failed?.Invoke();
                return;
            }

            _player = player;
            player.Volume = _volume;
            player.FrameReady += () =>
            {
                // When the window has much to do, pictures are left out instead of queued.
                if (Interlocked.Exchange(ref _waits, 1) == 0)
                    _window.BeginInvoke(DispatcherPriority.Render, ShowPicture);
            };
            player.Ended += () => _window.BeginInvoke(() => { if (_player == player) Ended?.Invoke(); });
            player.Failed += () => _window.BeginInvoke(() => { if (_player == player) Failed?.Invoke(); });
            ShowPicture();
            Opened?.Invoke(new Size(player.Width, player.Height));
            if (_plays)
                player.Play();
        }

        private void ShowPicture()
        {
            Volatile.Write(ref _waits, 0);
            if (_player is null || !_player.Take(ref _pixels, out int width, out int height, out int stride))
                return;
            if (_picture is null || _picture.PixelWidth != width || _picture.PixelHeight != height)
                _image.Source = _picture = new WriteableBitmap(width, height, 96, 96, PixelFormats.Pbgra32, null);
            _picture.WritePixels(new Int32Rect(0, 0, width, height), _pixels!, stride, 0);
        }

        public UIElement View => _image;
        public TimeSpan Length => _player?.Length ?? TimeSpan.Zero;
        public TimeSpan Position
        {
            get => _player?.Position ?? TimeSpan.Zero;
            set
            {
                if (_player is not null)
                    _player.Position = value;
            }
        }

        public double Volume
        {
            set
            {
                _volume = value;
                if (_player is not null)
                    _player.Volume = value;
            }
        }

        public void Play()
        {
            _plays = true;
            _player?.Play();
        }

        public void Pause()
        {
            _plays = false;
            _player?.Pause();
        }

        public void Close()
        {
            _closing.Cancel();
            var player = _player;
            _player = null;
            if (player is not null)
                Task.Run(player.Dispose);
        }

        public event Action<Size>? Opened;
        public event Action? Ended;
        public event Action? Failed;
    }
}
