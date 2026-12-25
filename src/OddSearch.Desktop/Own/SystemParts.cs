using System.Diagnostics;
using System.IO;
using System.Windows;

namespace OddSnap.Services
{
    /// <summary>Finds programs, also when OddSearch was started from the desktop, which knows fewer folders than a terminal.</summary>
    internal static class Programs
    {
        private static readonly string[] MoreFolders = ["/opt/homebrew/bin", "/usr/local/bin", "/usr/bin", "/bin", "/snap/bin", "/opt/local/bin"];

        public static IEnumerable<string> Folders => (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Concat(MoreFolders).Distinct();

        public static string? Find(string name) => Folders.Select(folder => Path.Combine(folder, name)).FirstOrDefault(File.Exists);
    }

    /// <summary>What the shared code of the systems asks about how this copy was installed.</summary>
    internal static class UninstallService
    {
        /// <summary>What starts OddSearch. An AppImage unpacks itself somewhere else every time, so that is the image itself.</summary>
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

        /// <summary>Only for pictures of the screen, which OddSearch does not take.</summary>
        public static void LetKdeGivePictures(string type) { }
    }

    /// <summary>The parts of a text in a picture, as the text reader of macOS gives them.</summary>
    internal sealed record ReadWord(string Text, RectangleD Area);
    internal sealed record ReadLine(string Text, IReadOnlyList<ReadWord> Words);
    internal sealed record ReadText(string Text, IReadOnlyList<ReadLine> Lines);
    internal readonly record struct RectangleD(double X, double Y, double Width, double Height);

    internal interface ITextReader
    {
        string LanguageTag { get; }
        bool IsRightToLeft { get; }
        int MaxImageDimension { get; }
        Task<ReadText> ReadAsync(Bitmap picture, ref byte[] staging);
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
    /// <summary>The title bar OddSnap draws on Windows for some small windows. OddSearch has none, but the shared code looks for it.</summary>
    internal sealed class OddSnapTitleBar : System.Windows.Controls.UserControl;
}
