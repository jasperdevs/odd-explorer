using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace OddExplorer.Engine;

/// <summary>The few Windows calls .NET has no API for. Only called behind OperatingSystem.IsWindows().</summary>
[SupportedOSPlatform("windows")]
internal static partial class WindowsNative
{
    internal const uint FileShareAll = 7, OpenExisting = 3;
    internal const uint BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;
    internal const uint ListDirectory = 1;
    internal const int FileBasicInfo = 0, FileFullDirectoryInfo = 14, FileFullDirectoryRestartInfo = 15;
    internal const int NoMoreFiles = 18, FileNotFound = 2;

    [StructLayout(LayoutKind.Sequential)]
    internal struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public long CreationTime, LastAccessTime, LastWriteTime;
        public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
    internal static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetFileInformationByHandle(SafeFileHandle file, out ByHandleFileInformation information);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern unsafe bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, byte* buffer, uint size);

    internal static string Long(string path) =>
        path.Length >= 248 && !path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\" + path : path;

    /// <summary>Volume and file number: the same for every name (hard link) of one file. Opens the file for nothing, so no data is read or fetched.</summary>
    internal static bool TryGetIdentity(string path, out (ulong Volume, ulong File) identity, out uint links)
    {
        identity = default;
        links = 1;
        using SafeFileHandle handle = CreateFile(Long(path), 0, FileShareAll, IntPtr.Zero, OpenExisting, BackupSemantics | OpenReparsePoint, IntPtr.Zero);
        if (handle.IsInvalid || !GetFileInformationByHandle(handle, out ByHandleFileInformation info)) return false;
        identity = (info.VolumeSerialNumber, ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow);
        links = info.NumberOfLinks;
        return true;
    }
}
