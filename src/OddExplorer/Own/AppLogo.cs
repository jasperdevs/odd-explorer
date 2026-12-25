using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OddSnap.UI;

/// <summary>The OddExplorer logo. The shared windows ask for it under this name.</summary>
internal static class AppLogo
{
    /// <summary>For title bars and the taskbar. Windows picks the size it needs.</summary>
    public static BitmapFrame Icon { get; } = BitmapFrame.Create(new Uri("pack://application:,,,/OddExplorer;component/Assets/oddexplorer.ico"), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);

    /// <summary>On its tile, where the app says hello.</summary>
    public static ImageSource Tile => OnTile.Value;

    /// <summary>Without the tile around it, for inside a window: light on dark, and dark on light.</summary>
    public static ImageSource Picture => Theme.IsDark ? OnDark.Value : OnLight.Value;

    private static readonly Lazy<ImageSource> OnTile = new(() => Load("oddexplorer.png")), OnDark = new(() => Load("oddexplorer_on_dark.png")), OnLight = new(() => Load("oddexplorer_on_light.png"));

    private static ImageSource Load(string name) => BitmapFrame.Create(new Uri("pack://application:,,,/OddExplorer;component/Assets/" + name), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
}
