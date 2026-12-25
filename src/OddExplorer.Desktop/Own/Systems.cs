using OddSnap.Toolkit;

namespace OddSnap.Platform;

/// <summary>The only place that asks which system this is.</summary>
internal static class Systems
{
    public static IDesktop Open() => OperatingSystem.IsMacOS() ? new Mac.MacDesktop() : OperatingSystem.IsLinux() ? new Linux.LinuxDesktop()
        : throw new PlatformNotSupportedException("This is OddExplorer for Linux and macOS. The one for Windows is in src/OddExplorer.");
}
