using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace OddExplorer.Files;

internal static unsafe partial class Win
{
    public const uint GenericRead = 0x80000000, GenericWrite = 0x40000000, DeleteRight = 0x10000, ReadAttributes = 0x80, WriteAttributes = 0x100, ListFolder = 1;
    public const uint ShareRead = 1, ShareWrite = 2, ShareDelete = 4, ShareAll = 7;
    public const uint CreateNew = 1, OpenExisting = 3;
    public const uint BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000, Sequential = 0x08000000, NoBuffering = 0x20000000,
        Async = 0x40000000;

    public const uint ReadOnly = 1, Hidden = 2, System = 4, Directory = 0x10, Archive = 0x20, Normal = 0x80, Temporary = 0x100, Sparse = 0x200,
        ReparsePoint = 0x400, Compressed = 0x800, Offline = 0x1000, NotIndexed = 0x2000, Encrypted = 0x4000, RecallOnOpen = 0x40000, Pinned = 0x80000, Unpinned = 0x100000, RecallOnData = 0x400000;

    public const uint TagMountPoint = 0xA0000003, TagSymlink = 0xA000000C;

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct FindData
    {
        public uint Attributes; public long Created, Accessed, Written; public uint SizeHigh, SizeLow, Tag, Reserved;
        public fixed char Name[260]; public fixed char ShortName[14];
    }
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct HandleInfo { public uint Attributes; public long Created, Accessed, Written; public uint Volume, SizeHigh, SizeLow, Links, IdHigh, IdLow; }
    [StructLayout(LayoutKind.Sequential)]
    public struct BasicInfo { public long Created, Accessed, Written, Changed; public uint Attributes; }
    [StructLayout(LayoutKind.Sequential, Pack = 8)] public struct IdInfo { public ulong Volume; public ulong Low, High; }
    [StructLayout(LayoutKind.Sequential)] public struct TagInfo { public uint Attributes, Tag; }
    [StructLayout(LayoutKind.Sequential)] public struct IoStatus { public nint Status; public nuint Information; }
    [StructLayout(LayoutKind.Sequential)] public struct Range { public long Offset, Length; }

    // GetFileInformationByHandleEx / SetFileInformationByHandle
    public const int BasicInfoClass = 0, RenameInfoClass = 3, DispositionInfoClass = 4, AllocationInfoClass = 5, EndOfFileInfoClass = 6, StreamInfoClass = 7,
        TagInfoClass = 9, IdInfoClass = 18, DispositionInfoExClass = 21, CaseInfoClass = 23;

    private const string K = "kernel32", N = "ntdll";

    [LibraryImport(K, SetLastError = true, StringMarshalling = StringMarshalling.Utf16, EntryPoint = "FindFirstFileExW")]
    public static partial nint FindFirstFileEx(string name, int level, FindData* data, int search, void* filter, uint flags);
    [LibraryImport(K, SetLastError = true, EntryPoint = "FindNextFileW")]
    [return: MarshalAs(UnmanagedType.Bool)] public static partial bool FindNextFile(nint handle, FindData* data);
    [LibraryImport(K)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool FindClose(nint handle);
    [LibraryImport(K, SetLastError = true, StringMarshalling = StringMarshalling.Utf16, EntryPoint = "CreateFileW")]
    public static partial SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint mode, uint flags, nint template);
    [LibraryImport(K, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetFileInformationByHandle(SafeFileHandle file, HandleInfo* info);
    [LibraryImport(K, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, void* info, uint size);
    [LibraryImport(K, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] public static partial bool SetFileInformationByHandle(SafeFileHandle file, int kind, void* info, uint size);
    [LibraryImport(K, SetLastError = true, StringMarshalling = StringMarshalling.Utf16, EntryPoint = "MoveFileExW")]
    [return: MarshalAs(UnmanagedType.Bool)] public static partial bool MoveFileEx(string from, string to, uint flags);
    [LibraryImport(K, SetLastError = true, StringMarshalling = StringMarshalling.Utf16, EntryPoint = "CreateDirectoryW")]
    [return: MarshalAs(UnmanagedType.Bool)] public static partial bool CreateDirectory(string path, nint security);
    [LibraryImport(K, SetLastError = true, StringMarshalling = StringMarshalling.Utf16, EntryPoint = "CreateSymbolicLinkW")]
    public static partial byte CreateSymbolicLink(string path, string target, uint flags);
    [LibraryImport(K, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] public static partial bool ReadFile(SafeFileHandle file, byte* buffer, uint size, out uint done, NativeOverlapped* at);
    [LibraryImport(K, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] public static partial bool WriteFile(SafeFileHandle file, byte* buffer, uint size, out uint done, NativeOverlapped* at);
    [LibraryImport(K, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] public static partial bool FlushFileBuffers(SafeFileHandle file);
    [LibraryImport(K, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] public static partial bool DeviceIoControl(SafeFileHandle file, uint code, void* input, uint inputSize, void* output, uint outputSize, out uint done, nint overlapped);
    [LibraryImport(K, SetLastError = true, StringMarshalling = StringMarshalling.Utf16, EntryPoint = "GetVolumePathNameW")]
    [return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetVolumePathName(string path, char* root, uint size);
    [LibraryImport(K, SetLastError = true, StringMarshalling = StringMarshalling.Utf16, EntryPoint = "GetVolumeNameForVolumeMountPointW")]
    [return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetVolumeName(string root, char* name, uint size);
    [LibraryImport(K, SetLastError = true, StringMarshalling = StringMarshalling.Utf16, EntryPoint = "GetVolumeInformationW")]
    [return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetVolumeInformation(string root, char* label, uint labelSize, out uint serial, out uint longest, out uint flags, char* format, uint formatSize);
    [LibraryImport(K, SetLastError = true, StringMarshalling = StringMarshalling.Utf16, EntryPoint = "GetDiskFreeSpaceExW")]
    [return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetDiskFreeSpaceEx(string folder, out long free, out long total, out long allFree);
    [LibraryImport(K, StringMarshalling = StringMarshalling.Utf16, EntryPoint = "GetDriveTypeW")] public static partial uint GetDriveType(string root);
    [LibraryImport(K)] public static partial uint GetLogicalDrives();
    [LibraryImport(K, SetLastError = true, StringMarshalling = StringMarshalling.Utf16, EntryPoint = "CopyFileExW")]
    [return: MarshalAs(UnmanagedType.Bool)] public static partial bool CopyFileEx(string from, string to, delegate* unmanaged<long, long, long, long, uint, uint, nint, nint, nint, uint> progress, nint data, int* cancel, uint flags);

    [LibraryImport(K, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetOverlappedResult(SafeFileHandle file, NativeOverlapped* at, out uint done, [MarshalAs(UnmanagedType.Bool)] bool wait);

    [LibraryImport(K, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] public static partial bool CancelIoEx(SafeFileHandle file, NativeOverlapped* at);

    [StructLayout(LayoutKind.Sequential)] public struct NtString { public ushort Length, Room; public char* Text; }
    [StructLayout(LayoutKind.Sequential)] public struct NtObject { public int Length; public nint Root; public NtString* Name; public uint Attributes; public nint Security, Quality; }
    [LibraryImport(N)] public static partial int NtOpenFile(out nint file, uint access, NtObject* what, IoStatus* status, uint share, uint options);
    [LibraryImport(N)] public static partial int RtlNtStatusToDosError(int status);
    [LibraryImport(N)] public static partial int NtFlushBuffersFileEx(SafeFileHandle file, uint flags, void* parameters, uint size, IoStatus* status);
    [LibraryImport(N)] public static partial int NtQueryEaFile(SafeFileHandle file, IoStatus* status, void* buffer, uint size, byte single, void* list, uint listSize, uint* index, byte restart);
    [LibraryImport(N)] public static partial int NtSetEaFile(SafeFileHandle file, IoStatus* status, void* buffer, uint size);

    [LibraryImport("rstrtmgr", StringMarshalling = StringMarshalling.Utf16)] public static partial int RmStartSession(out uint session, uint flags, char* key);
    [LibraryImport("rstrtmgr")] public static partial int RmEndSession(uint session);
    [LibraryImport("rstrtmgr")] public static partial int RmRegisterResources(uint session, uint files, char** names, uint programs, void* list, uint services, void* serviceNames);
    [LibraryImport("rstrtmgr")] public static partial int RmGetList(uint session, out uint needed, ref uint count, LockingProgram* list, out uint reasons);
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct LockingProgram
    {
        public uint Id; public long Started; public fixed char Name[256]; public fixed char Service[64]; public int Type; public uint Status, Session; public int CanRestart;
    }

    [LibraryImport("shell32")] public static partial int SHGetKnownFolderPath(in Guid id, uint flags, nint token, out nint path);
    [LibraryImport("mpr", StringMarshalling = StringMarshalling.Utf16, EntryPoint = "WNetGetConnectionW")] public static partial int WNetGetConnection(string local, char* remote, ref uint length);
    [LibraryImport("mpr", StringMarshalling = StringMarshalling.Utf16, EntryPoint = "WNetOpenEnumW")] public static partial int WNetOpenEnum(uint scope, uint type, uint usage, void* resource, out nint handle);
    [LibraryImport("mpr", EntryPoint = "WNetEnumResourceW")] public static partial int WNetEnumResource(nint handle, ref uint count, void* buffer, ref uint size);
    [LibraryImport("mpr")] public static partial int WNetCloseEnum(nint handle);
    [StructLayout(LayoutKind.Sequential)] public struct NetResource { public uint Scope, Type, DisplayType, Usage; public nint LocalName, RemoteName, Comment, Provider; }
}
