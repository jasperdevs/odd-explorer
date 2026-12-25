using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OddSnap.UI;

/// <summary>The OddSearch logo. The shared windows ask for it under this name.</summary>
internal static class AppLogo
{
    /// <summary>For title bars and the taskbar. Windows picks the size it needs.</summary>
    public static BitmapFrame Icon { get; } = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/oddsearch.ico"), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);

    /// <summary>Without the tile around it, for inside a window: light on dark, and dark on light.</summary>
    public static ImageSource Picture => Theme.IsDark ? OnDark.Value : OnLight.Value;

    private static readonly Lazy<ImageSource> OnDark = new(() => Load("oddsearch_on_dark.png")), OnLight = new(() => Load("oddsearch_on_light.png"));

    private static ImageSource Load(string name) => BitmapFrame.Create(new Uri("pack://application:,,,/Assets/" + name), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
}
