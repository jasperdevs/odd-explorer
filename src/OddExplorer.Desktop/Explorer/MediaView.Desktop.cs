using System.Windows.Controls;

namespace OddExplorer.Explorer;

/// <summary>
/// Nothing in .NET plays videos on Linux and macOS, and a player to bring along is larger than the whole app. The preview shows a
/// picture of the video there, and a Mac has its own Quick Look for the rest: see <see cref="QuickPreview"/>.
/// </summary>
internal sealed class MediaView : Grid
{
    public static bool CanPlay => false;
    public static bool StartsByItself { get; set; }
#pragma warning disable CS0067 // Windows tells with it that a file can't be played
    public event Action? Failed;
#pragma warning restore CS0067
    public MediaView(string path, bool isSound) { }
    public void PlayOrPause() { }
    public void Close() { }
}
