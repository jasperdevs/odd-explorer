using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Image = System.Windows.Controls.Image;

namespace OddExplorer.Explorer;

/// <summary>Shows a GIF as it moves. How its pictures are read is a matter of each system.</summary>
internal sealed partial class MovingPicture
{
    /// <summary>All pictures together, so that a long one does not take all the memory. Longer ones stand still.</summary>
    private const long MostPixels = 160_000_000;
    private readonly DispatcherTimer _timer = new();
    private readonly IReadOnlyList<(BitmapSource Picture, TimeSpan Time)> _pictures;
    private int _at;

    public MovingPicture(IReadOnlyList<(BitmapSource Picture, TimeSpan Time)> pictures, Image image)
    {
        _pictures = pictures;
        _timer.Interval = pictures[0].Time;
        _timer.Tick += (_, _) =>
        {
            _at = (_at + 1) % _pictures.Count;
            image.Source = _pictures[_at].Picture;
            _timer.Interval = _pictures[_at].Time;
        };
        _timer.Start();
    }

    public int Count => _pictures.Count;
    public void Stop() => _timer.Stop();

    /// <summary>As browsers do it: what claims to need no time at all gets a tenth of a second.</summary>
    private static TimeSpan TimeOf(int milliseconds) => TimeSpan.FromMilliseconds(milliseconds < 20 ? 100 : milliseconds);
}
