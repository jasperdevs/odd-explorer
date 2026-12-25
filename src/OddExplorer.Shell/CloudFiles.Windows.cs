using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace OddExplorer.Shell;

/// <summary>https://learn.microsoft.com/windows/win32/cfapi/build-a-cloud-file-sync-engine</summary>
[SupportedOSPlatform("windows")]
internal static unsafe class WindowsClouds
{
    internal const uint Pinned = 0x80000, Unpinned = 0x100000;
    private const uint InSync = 8, NotKnown = uint.MaxValue;

    [DllImport("cldapi", CharSet = CharSet.Unicode)] private static extern int CfGetSyncRootInfoByPath(string path, int what, void* info, uint length, uint* written);
    [DllImport("cldapi")] private static extern uint CfGetPlaceholderStateFromAttributeTag(uint attributes, uint tag);
    [DllImport("ntdll")] private static extern sbyte RtlSetThreadPlaceholderCompatibilityMode(sbyte mode);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern nint FindFirstFileW(string path, PretendFile.FindData* found);
    [DllImport("kernel32")] private static extern bool FindClose(nint search);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern bool SetFileAttributesW(string path, uint attributes);

    internal static bool IsSynced(string folder)
    {
        // A computer in the network could take long to say no.
        if (folder.StartsWith(@"\\", StringComparison.Ordinal) || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17134) || new DriveInfo(folder).DriveType == DriveType.Network)
            return false;
        long id = 0;
        return CfGetSyncRootInfoByPath(folder, 0, &id, sizeof(long), null) >= 0;
    }

    internal static CloudFacts Look(string path, bool isFolder)
    {
        // Windows hides from old programs that a file is only a place for one. It can be asked for each thread not to.
        sbyte before = RtlSetThreadPlaceholderCompatibilityMode(2);
        try
        {
            PretendFile.FindData found;
            nint search = FindFirstFileW(path, &found);
            if (search == -1)
                return default;
            FindClose(search);
            var state = StateOf(found.Attributes, CfGetPlaceholderStateFromAttributeTag(found.Attributes, found.Reserved0), isFolder);
            return new CloudFacts(state, CanKeep: state != CloudState.None, CanFree: state is CloudState.Here or CloudState.Kept);
        }
        finally
        {
            if (before >= 0)
                RtlSetThreadPlaceholderCompatibilityMode(before);
        }
    }

    internal static CloudState StateOf(uint attributes, uint place, bool isFolder)
    {
        bool isOnline = Online.IsOnlyOnline((FileAttributes)attributes);
        if (isOnline)
            return (attributes & Pinned) != 0 && !isFolder ? CloudState.Syncing : CloudState.Online; // wanted here, and not here yet
        // Of a folder it is only said that its own name has arrived.
        if (!isFolder && place != NotKnown && (place & InSync) == 0)
            return (attributes & 6) != 0 ? CloudState.None : CloudState.Syncing; // hidden ones and those of the system often stay here for ever
        return (attributes & Pinned) != 0 ? CloudState.Kept : CloudState.Here;
    }

    /// <summary>As "attrib +P" and "+U" do it. The program of the cloud sees it and acts. A folder says it for all that is in it.</summary>
    internal static bool Pin(string path, uint mark)
    {
        bool isDone = Mark(path, mark);
        // Folders of a cloud are "reparse points" as links are, but lead nowhere else.
        if (isDone && Directory.Exists(path) && new DirectoryInfo(path).LinkTarget is null)
            foreach (string inside in Directory.EnumerateFileSystemEntries(path, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
                isDone &= Mark(inside, mark);
        return isDone;
    }

    private static bool Mark(string path, uint mark)
    {
        uint now = (uint)File.GetAttributes(path), next = now & ~(Pinned | Unpinned) | mark;
        // 0 would mean "leave them as they are".
        return next == now || SetFileAttributesW(path, (next & 0x1831A7) == 0 ? 0x80 : next & 0x1831A7);
    }
}
