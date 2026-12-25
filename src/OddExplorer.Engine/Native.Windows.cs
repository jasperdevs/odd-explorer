using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace OddExplorer.Engine;

/// <summary>The few Windows calls .NET has no API for. Only called behind OperatingSystem.IsWindows().</summary>
[SupportedOSPlatform("windows")]
internal static partial class WindowsNative
{
    internal const uint ListDirectory = 1;
    internal const int FileBasicInfo = 0, FileFullDirectoryInfo = 14, FileFullDirectoryRestartInfo = 15;
    internal const int NoMoreFiles = 18, FileNotFound = 2;

    // Packed: the three times are pairs of 4 bytes there, so nothing is left free in front of them.
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public long CreationTime, LastAccessTime, LastWriteTime;
        public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetFileInformationByHandle(SafeFileHandle file, out ByHandleFileInformation information);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern unsafe bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, byte* buffer, uint size);

    /// <summary>Volume and file number: the same for every name (hard link) of one file.</summary>
    internal static bool TryGetIdentity(SafeFileHandle handle, out (ulong Volume, ulong File) identity)
    {
        identity = default;
        if (!GetFileInformationByHandle(handle, out ByHandleFileInformation info)) return false;
        identity = (info.VolumeSerialNumber, ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow);
        return true;
    }
}
