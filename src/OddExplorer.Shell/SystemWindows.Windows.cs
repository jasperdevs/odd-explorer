using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace OddExplorer.Shell;

[SupportedOSPlatform("windows")]
internal static unsafe class WindowsWindows
{
    [DllImport("shell32", CharSet = CharSet.Unicode)] private static extern bool SHObjectProperties(nint owner, uint kind, string name, string? page);
    [DllImport("shell32")] private static extern int SHMultiFileProperties(nint data, uint flags);
    [DllImport("mpr")] private static extern uint WNetConnectionDialog(nint owner, uint kind);

    [DllImport("shell32", CharSet = CharSet.Unicode)] private static extern bool SHGetPathFromIDListEx(nint idList, char* path, uint length, uint flags);

    internal static string? FolderNamed(string name)
    {
        if (!name.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) || name.Length < 7) return null;
        nint id = 0;
        uint got;
        if (Win.SHParseDisplayName(name, 0, &id, 0, &got) < 0 || id == 0) return null;
        try
        {
            char* path = stackalloc char[4096];
            return SHGetPathFromIDListEx(id, path, 4096, 0) && path[0] != 0 ? new string(path) : null;
        }
        finally { Marshal.FreeCoTaskMem(id); }
    }

    internal static bool ShowProperties(nint ownerWindow, IReadOnlyList<string> paths)
    {
        if (!paths.All(Path.Exists)) return false;
        // The window lives on the thread that asked for it, so that has to be one that stays and handles messages.
        var thread = MenuThread.Free();
        thread.PostAndReturn(() =>
        {
            if (paths.Count == 1) { SHObjectProperties(ownerWindow, 2, paths[0].Replace('/', '\\'), null); return; }
            using var data = Selection.Data(paths);
            if (!data.IsNull) _ = SHMultiFileProperties(data.Pointer, 0);
        });
        return true;
    }

    internal static bool OpenTerminal(string folder)
    {
        // Started in the folder instead of being given its name: Windows Terminal takes a ";" in a name for the end of a command.
        string terminal = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\wt.exe");
        if (File.Exists(terminal) && Programs.Start(terminal, ["-d", "."], folder)) return true;
        // Here a console window is what the user asked for.
        foreach (string shell in (string[])[Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"), Path.Combine(Environment.SystemDirectory, "cmd.exe")])
            if (File.Exists(shell) && Run(new ProcessStartInfo(shell) { UseShellExecute = true, WorkingDirectory = folder })) return true;
        return false;
    }

    internal static bool RunAsAdministrator(string path) =>
        File.Exists(path) && Run(new ProcessStartInfo(path) { UseShellExecute = true, Verb = "runas", WorkingDirectory = Path.GetDirectoryName(path) ?? "" });

    /// <summary>1 is "a disk". 0 comes back when a drive was added, -1 when it was closed.</summary>
    internal static bool MapNetworkDrive(nint ownerWindow) => WNetConnectionDialog(ownerWindow, 1) == 0;

    private static bool Run(ProcessStartInfo start)
    {
        try
        {
            using var process = Process.Start(start);
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { return false; }
    }
}
