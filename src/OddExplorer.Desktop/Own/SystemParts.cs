using System.Diagnostics;
using System.IO;
using System.Windows;

namespace OddSnap.Services
{
    /// <summary>Only Windows shows its own error window when a helper program fails to start.</summary>
    internal readonly struct WindowsErrorModeScope : IDisposable
    {
        public static WindowsErrorModeScope SuppressSystemDialogs() => default;
        public void Dispose() { }
    }

    /// <summary>Finds programs, also when OddExplorer was started from the desktop, which knows fewer folders than a terminal.</summary>
    internal static class Programs
    {
        private static readonly string[] MoreFolders = ["/opt/homebrew/bin", "/usr/local/bin", "/usr/bin", "/bin", "/snap/bin", "/opt/local/bin"];

        public static IEnumerable<string> Folders => (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Concat(MoreFolders).Distinct();

        public static string? Find(string name) => Folders.Select(folder => Path.Combine(folder, name)).FirstOrDefault(File.Exists);
    }

    /// <summary>Skia opens WebP like any other picture here.</summary>
    internal static class WebpCodec
    {
        public static bool IsWebp(string path) => false;
        public static Bitmap Read(Stream stream) => new(stream);
    }

    /// <summary>What the shared code of the systems asks about how this copy was installed.</summary>
    internal static class UninstallService
    {
        /// <summary>What starts OddExplorer. An AppImage unpacks itself somewhere else every time, so that is the image itself.</summary>
        internal static string Program => Environment.GetEnvironmentVariable("APPIMAGE") is { Length: > 0 } image ? image : Environment.ProcessPath ?? "";

        /// <summary>A copy from a build folder must not take over what belongs to the installed one.</summary>
        internal static bool IsDevelopmentCopy
        {
            get
            {
                string folder = Program.Replace('\\', '/');
                return folder.Contains("/bin/Debug/") || folder.Contains("/bin/Release/") || folder.Contains("/obj/");
            }
        }

        /// <summary>Only for pictures of the screen, which OddExplorer does not take.</summary>
        public static void LetKdeGivePictures(string type) { }
    }
}

namespace OddSnap.Helpers
{
    /// <summary>The bar of tools in OddSnap. The shared code of Linux only wants to know how round it is.</summary>
    internal static class WindowsDockRenderer
    {
        public static int SurfaceRadius => Look.SurfaceRadius;
    }
}

namespace OddSnap.UI.Controls
{
    /// <summary>The title bar OddSnap draws on Windows for some small windows. OddExplorer has none, but the shared code looks for it.</summary>
    internal sealed class OddSnapTitleBar : System.Windows.Controls.UserControl;
}
