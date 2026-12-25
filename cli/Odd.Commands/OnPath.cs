using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Odd.Commands;

/// <summary>
/// Makes the command work in every new terminal, without admin rights, and takes it out again. Call it when the app is
/// installed, updated, and removed, never in a copy somebody only tries out.
/// </summary>
public static partial class OnPath
{
    /// <param name="name">The command, such as oddzip.</param>
    /// <param name="program">The whole path of the program. On Windows its folder goes on the path, so nothing else may be in it.</param>
    /// <returns>False when the shell doesn't look in ~/.local/bin yet. Then the app says how to change that.</returns>
    public static bool Add(string name, string program)
    {
        if (OperatingSystem.IsWindows())
        {
            Change(path => With(path, Path.GetDirectoryName(program)!));
            return true;
        }
        var link = LinkOf(name);
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        if (new FileInfo(link) is { LinkTarget: null, Exists: true })
            throw new IOException($"{link} is something else already.");
        File.Delete(link);
        File.CreateSymbolicLink(link, program);
        return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':').Contains(Path.GetDirectoryName(link));
    }

    public static void Remove(string name, string program)
    {
        if (OperatingSystem.IsWindows())
            Change(path => Without(path, Path.GetDirectoryName(program)!));
        else if (new FileInfo(LinkOf(name)).LinkTarget == program)
            File.Delete(LinkOf(name));
    }

    private static string LinkOf(string name) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", name);

    internal static string With(string path, string folder) =>
        path.Split(';').Any(p => Same(p, folder)) ? path : path.Length == 0 || path.EndsWith(';') ? path + folder : $"{path};{folder}";

    internal static string Without(string path, string folder) => string.Join(';', path.Split(';').Where(p => !Same(p, folder)));

    private static bool Same(string a, string b) => a.Trim('"').TrimEnd('\\').Equals(b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    [SupportedOSPlatform("windows")]
    private static void Change(Func<string, string> change)
    {
        using var key = Registry.CurrentUser.CreateSubKey("Environment");
        // As it stands there, with its %variables%. Otherwise they would be gone after writing it back.
        var before = key.GetValue("Path", "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
        var after = change(before);
        if (after == before)
            return;
        key.SetValue("Path", after, before.Length > 0 ? key.GetValueKind("Path") : RegistryValueKind.ExpandString);
        // Tells Explorer, so that the next terminal it opens knows. Waits a second at most for programs that hang.
        SendMessageTimeout(0xffff, 0x1a, 0, "Environment", 2, 1000, out _);
    }

    [LibraryImport("user32", EntryPoint = "SendMessageTimeoutW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint SendMessageTimeout(nint window, uint message, nint w, string l, uint flags, uint wait, out nint result);
}
