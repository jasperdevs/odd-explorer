using System.Windows;
using Size = System.Windows.Size;
using System.Windows.Controls;

namespace OddExplorer.Explorer;

internal sealed partial class MediaView
{
    public static bool CanPlay => true;
    private static IPlayer Make(string path, bool isSound) => new WindowsPlayer(path);

    /// <summary>With what Windows itself can play.</summary>
    private sealed class WindowsPlayer : IPlayer
    {
        private readonly MediaElement _media = new() { LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close, ScrubbingEnabled = true };

        public WindowsPlayer(string path)
        {
            _media.MediaOpened += (_, _) => Opened?.Invoke(new Size(_media.NaturalVideoWidth, _media.NaturalVideoHeight));
            _media.MediaFailed += (_, _) => Failed?.Invoke();
            _media.MediaEnded += (_, _) => Ended?.Invoke();
            _media.Source = new Uri(path);
        }

        public UIElement View => _media;
        public TimeSpan Length => _media.NaturalDuration is { HasTimeSpan: true } length ? length.TimeSpan : TimeSpan.Zero;
        public TimeSpan Position { get => _media.Position; set => _media.Position = value; }
        public double Volume { set => _media.Volume = value; }
        public void Play() => _media.Play();
        public void Pause() => _media.Pause();
        public void Close() => _media.Close();
        public event Action<Size>? Opened;
        public event Action? Ended;
        public event Action? Failed;
    }
}
