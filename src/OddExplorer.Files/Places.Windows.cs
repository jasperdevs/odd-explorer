using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32;
using static OddExplorer.Files.Win;

namespace OddExplorer.Files;

public static unsafe partial class Places
{
    private static string? KnownFolder(string id)
    {
        int result = SHGetKnownFolderPath(new Guid(id), 0x4000, 0, out nint text);   // do not check that it exists: that could wait for a server
        try { return result == 0 ? Marshal.PtrToStringUni(text) : null; }
        finally { Marshal.FreeCoTaskMem(text); }
    }

    private static List<Place> WindowsStandard()
    {
        var list = new List<Place>();
        void Add(PlaceKind kind, string id)
        {
            if (KnownFolder(id) is { Length: > 0 } path && (Paths.Root(path).StartsWith(@"\\") || Folder.Get(path) != null)) list.Add(new Place(kind, Paths.Name(path), path));
        }
        Add(PlaceKind.Home, "5E6C858F-0E22-4760-9AFE-EA3317B67173");
        Add(PlaceKind.Desktop, "B4BFCC3A-DB2C-424C-B029-7FE99A87C641");
        Add(PlaceKind.Documents, "FDD39AD0-238F-46AF-ADB4-6C85480369C7");
        Add(PlaceKind.Downloads, "374DE290-123F-4565-9164-39C4925E467B");
        Add(PlaceKind.Pictures, "33E28130-4E1E-4676-835A-98395C3BC3BB");
        Add(PlaceKind.Music, "4BD8D571-6D19-48D3-BE97-422220080E43");
        Add(PlaceKind.Videos, "18989B1D-99B5-455B-841C-AB7C74E4DDFC");
        list.Add(new Place(PlaceKind.Trash, "Recycle Bin", ""));
        return list;
    }

    private static List<Drive> WindowsDrives()
    {
        uint letters = GetLogicalDrives();
        var work = new List<Task<Drive>>();
        for (int i = 0; i < 26; i++)
        {
            if ((letters & 1u << i) == 0) continue;
            string root = (char)('A' + i) + @":\";
            uint type = GetDriveType(root);
            if (type is 0 or 1) continue;
            var kind = type switch { 2 => DriveKind.Removable, 4 => DriveKind.Network, 5 => DriveKind.Optical, _ => DriveKind.Fixed };
            var silent = new Drive(kind == DriveKind.Network ? Remote(root) ?? "" : "", root, kind, -1, -1, false, kind is DriveKind.Removable or DriveKind.Optical, "");
            // Each on its own, so that a dead one does not take the time of the others.
            work.Add(Task.Factory.StartNew(() => Within(kind == DriveKind.Network ? 1500 : 5000, silent, () => Describe(silent)), TaskCreationOptions.LongRunning));
        }
        Task.WaitAll([.. work]);
        return [.. work.Select(w => w.Result)];
    }

    private static Drive Describe(Drive drive)
    {
        char* label = stackalloc char[300]; char* format = stackalloc char[64];
        label[0] = format[0] = '\0';
        if (!GetVolumeInformation(drive.Path, label, 300, out _, out _, out _, format, 64)) return drive;
        string name = new(label);
        if (!GetDiskFreeSpaceEx(drive.Path, out long free, out long total, out _)) free = total = -1;
        var kind = drive.Kind;
        bool eject = drive.CanEject;
        if (kind is DriveKind.Fixed or DriveKind.Optical)
        {
            var (bus, hotplug) = Bus(drive.Path);
            if (bus == 15) (kind, eject) = (DriveKind.Image, true);                              // a mounted ISO or VHD
            else if (kind == DriveKind.Fixed && (bus is 7 or 4 || hotplug)) (kind, eject) = (DriveKind.Removable, true);   // a disk on USB or FireWire
        }
        return drive with { Name = name.Length > 0 ? name : drive.Name, Total = total, Free = free, IsReady = true, Format = new string(format), Kind = kind, CanEject = eject };
    }

    private static Microsoft.Win32.SafeHandles.SafeFileHandle OpenVolume(string root, uint access) =>
        CreateFile(@"\\.\" + root.TrimEnd('\\'), access, ShareRead | ShareWrite, 0, OpenExisting, 0, 0);

    /// <summary>How the disk is connected (STORAGE_BUS_TYPE). Asks the driver only, needs no rights.</summary>
    private static (int Bus, bool Hotplug) Bus(string root)
    {
        using var volume = OpenVolume(root, 0);
        if (volume.IsInvalid) return (0, false);
        uint* query = stackalloc uint[3] { 0, 0, 0 };   // StorageDeviceProperty, standard query
        byte* answer = stackalloc byte[1024];
        int bus = DeviceIoControl(volume, 0x2D1400, query, 12, answer, 1024, out uint size, 0) && size >= 32 ? *(int*)(answer + 28) : 0;
        byte* hot = stackalloc byte[8];
        bool plug = DeviceIoControl(volume, 0x2D0C14, null, 0, hot, 8, out size, 0) && size >= 8 && hot[6] != 0;   // STORAGE_HOTPLUG_INFO.DeviceHotplug
        return (bus, plug);
    }

    /// <summary>"\\server\share" behind a drive letter.</summary>
    private static string? Remote(string root)
    {
        char* name = stackalloc char[1024]; uint length = 1024;
        return WNetGetConnection(root[..2], name, ref length) == 0 ? new string(name) : null;
    }

    private static List<Place> WindowsNetwork()
    {
        var list = new List<Place>();
        uint letters = GetLogicalDrives();
        for (int i = 0; i < 26; i++)
        {
            string root = (char)('A' + i) + @":\";
            if ((letters & 1u << i) != 0 && GetDriveType(root) == 4) list.Add(new Place(PlaceKind.Network, Remote(root) ?? root, root));
        }
        // Shares that are open without a letter.
        foreach (string share in Within(1500, [], Shares))
            if (!list.Any(p => p.Name.Equals(share, StringComparison.OrdinalIgnoreCase))) list.Add(new Place(PlaceKind.Network, share, share));
        return list;
    }

    private static List<string> Shares()
    {
        var list = new List<string>();
        if (WNetOpenEnum(1, 1, 0, null, out nint handle) != 0) return list;   // connected, disks
        byte[] data = new byte[32768];
        fixed (byte* p = data)
            while (true)
            {
                uint count = uint.MaxValue, size = (uint)data.Length;
                if (WNetEnumResource(handle, ref count, p, ref size) != 0) break;
                for (int i = 0; i < count; i++)
                    if (Marshal.PtrToStringUni(((NetResource*)p)[i].RemoteName) is { } name && name.StartsWith(@"\\") && !name.EndsWith(@"\IPC$", StringComparison.OrdinalIgnoreCase)) list.Add(name);
            }
        WNetCloseEnum(handle);
        return list;
    }

    [SupportedOSPlatform("windows")]
    private static List<Place> WindowsCloud()
    {
        var list = new List<Place>();
        foreach (string name in new[] { "OneDriveConsumer", "OneDriveCommercial", "OneDrive" })
            if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } path) list.Add(new Place(PlaceKind.Cloud, Paths.Name(path), path));
        try
        {
            // Every service that uses the cloud files of Windows is written down here: OneDrive, iCloud Drive, Nextcloud, Dropbox…
            string user = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value ?? "";
            using var roots = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\SyncRootManager");
            foreach (string id in roots?.GetSubKeyNames() ?? [])
            {
                if (!id.Contains(user)) continue;
                using var paths = roots!.OpenSubKey(id + @"\UserSyncRoots");
                if (paths?.GetValue(user) is string { Length: > 0 } path) list.Add(new Place(PlaceKind.Cloud, id.StartsWith("iCloud") ? "iCloud Drive" : Paths.Name(path), path));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        list.AddRange(Dropbox(Path.Combine(local, "Dropbox", "info.json"), Path.Combine(roaming, "Dropbox", "info.json")));
        list.AddRange(Nextcloud(Path.Combine(roaming, "Nextcloud", "nextcloud.cfg")));
        // Google Drive makes a drive of its own, with this name.
        foreach (var drive in WindowsDrives()) if (drive.Name == "Google Drive") list.Add(new Place(PlaceKind.Cloud, "Google Drive", drive.Path));
        return list;
    }

    // ---- Eject ----

    [LibraryImport("cfgmgr32")] private static partial int CM_Get_Parent(out uint parent, uint device, uint flags);
    [LibraryImport("cfgmgr32", StringMarshalling = StringMarshalling.Utf16)] private static partial int CM_Request_Device_EjectW(uint device, out int veto, char* name, uint length, uint flags);
    [LibraryImport("cfgmgr32", StringMarshalling = StringMarshalling.Utf16)] private static partial int CM_Locate_DevNodeW(out uint device, string id, uint flags);
    [LibraryImport("cfgmgr32", StringMarshalling = StringMarshalling.Utf16)] private static partial int CM_Get_Device_Interface_List_SizeW(out uint length, in Guid kind, string? device, uint flags);
    [LibraryImport("cfgmgr32", StringMarshalling = StringMarshalling.Utf16)] private static partial int CM_Get_Device_Interface_ListW(in Guid kind, string? device, char* list, uint length, uint flags);

    private static bool WindowsEject(Drive drive, out string? problem)
    {
        problem = null;
        if (drive.Kind is DriveKind.Optical or DriveKind.Image)
        {
            // Opens the tray, or takes a mounted image away.
            using var disc = OpenVolume(drive.Path, GenericRead);
            if (!disc.IsInvalid && DeviceIoControl(disc, 0x2D4808, null, 0, null, 0, out _, 0)) return true;
            problem = new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError()).Message;
            return false;
        }
        // "Safely remove": Windows asks every program first, writes everything out, and then lets the device go.
        uint number = Number(OpenVolume(drive.Path, 0));
        if (number == uint.MaxValue || Device(number) is not { } device) { problem = "The device was not found."; return false; }
        if (CM_Get_Parent(out uint parent, device, 0) != 0) parent = device;
        char* name = stackalloc char[260];
        int veto = 0;
        for (int i = 0; i < 3; i++)
        {
            name[0] = '\0';
            int result = CM_Request_Device_EjectW(parent, out veto, name, 260, 0);
            if (result == 0 && veto == 0) return true;
            Thread.Sleep(300);   // a virus scanner that looks at the stick lets go in a moment
        }
        problem = name[0] == '\0' ? "It is still in use." : "It is still in use: " + new string(name);
        return false;
    }

    /// <summary>The number of the disk that a volume is on. uint.MaxValue: not known.</summary>
    private static uint Number(Microsoft.Win32.SafeHandles.SafeFileHandle handle)
    {
        using (handle)
        {
            uint* answer = stackalloc uint[3];   // STORAGE_DEVICE_NUMBER: type, number, partition
            return !handle.IsInvalid && DeviceIoControl(handle, 0x2D1080, null, 0, answer, 12, out _, 0) ? answer[1] : uint.MaxValue;
        }
    }

    private static uint? Device(uint number)
    {
        var disks = new Guid("53F56307-B6BF-11D0-94F2-00A0C91EFB8B");
        if (CM_Get_Device_Interface_List_SizeW(out uint length, disks, null, 0) != 0 || length < 2) return null;
        char[] list = new char[length];
        fixed (char* p = list) if (CM_Get_Device_Interface_ListW(disks, null, p, length, 0) != 0) return null;
        foreach (string path in new string(list).Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            if (Number(CreateFile(path, 0, ShareRead | ShareWrite, 0, OpenExisting, 0, 0)) != number) continue;
            // \\?\usbstor#disk&ven_x#123&0#{53f56307-…} belongs to the device USBSTOR\DISK&VEN_X\123&0
            string id = path[4..path.LastIndexOf('#')].Replace('#', '\\');
            if (CM_Locate_DevNodeW(out uint device, id, 0) == 0) return device;
        }
        return null;
    }

    /// <summary>One cheap question every two seconds: which letters are there. It touches no disk.</summary>
    private sealed class DriveLetters : IDisposable
    {
        private readonly Timer _timer;
        private uint _letters = GetLogicalDrives();
        public DriveLetters() => _timer = new Timer(_ =>
        {
            uint now = GetLogicalDrives();
            if (now == _letters) return;
            _letters = now;
            Tell();
        }, null, 2000, 2000);
        public void Dispose() => _timer.Dispose();
    }
}
