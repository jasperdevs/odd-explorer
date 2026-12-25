namespace OddExplorer.Shell;

/// <summary>Icons and thumbnails, as the system itself shows them.</summary>
public static class FilePictures
{
    /// <summary>Two paths with the same key have the same icon. Quick: at most the attributes of a local folder are looked at.</summary>
    public static string IconKey(string path, bool isFolder) =>
        Quiet.Try(() => OperatingSystem.IsWindows() ? WindowsPictures.IconKey(path, isFolder)
                      : OperatingSystem.IsMacOS() ? MacPictures.IconKey(path, isFolder)
                      : LinuxPictures.IconKey(path, isFolder), isFolder ? "folder" : "file");

    /// <summary>The icon, size x size pixels. Any thread, but not the window's: an icon on a sleeping network drive takes its time.</summary>
    public static Pixels? Icon(string path, bool isFolder, int size) =>
        size is < 1 or > 1024 || string.IsNullOrEmpty(path) ? null :
        Quiet.Try(() => OperatingSystem.IsWindows() ? WindowsPictures.Icon(path, isFolder, size)
                      : OperatingSystem.IsMacOS() ? MacPictures.Icon(path, isFolder, size)
                      : LinuxPictures.Icon(path, isFolder, size), null);

    /// <summary>
    /// A small version of the content that fits into size x size, upright. null when there is none or when canceled.
    /// With onlyCached, and always for files that are only online, nothing is read from the file.
    /// </summary>
    public static Pixels? Thumbnail(string path, int size, bool onlyCached, CancellationToken ct) =>
        size is < 1 or > 4096 || string.IsNullOrEmpty(path) || ct.IsCancellationRequested ? null :
        Quiet.Try(() => OperatingSystem.IsWindows() ? WindowsPictures.Thumbnail(path, size, onlyCached, ct)
                      : OperatingSystem.IsMacOS() ? MacPictures.Thumbnail(path, size, onlyCached, ct)
                      : LinuxPictures.Thumbnail(path, size, onlyCached, ct), null);
}
