using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace OddExplorer.Tests;

/// <summary>
/// For this program HKEY_CURRENT_USER is a file in the temp folder. So the tests choose light or dark, and nothing they do
/// reaches the settings of whoever runs them.
/// </summary>
internal static class PrivateRegistry
{
    private const uint AllAccess = 0xF003F;
    private static readonly IntPtr CurrentUser = unchecked((int)0x80000001);

    [DllImport("advapi32", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegLoadAppKeyW(string file, out SafeRegistryHandle key, uint access, uint options, uint reserved);

    [DllImport("advapi32", ExactSpelling = true)]
    private static extern int RegOverridePredefKey(IntPtr key, SafeRegistryHandle replacement);

    private static RegistryKey? _root;

    public static void UseDark(bool dark)
    {
        if (_root is null)
        {
            // What a test left that was stopped, or that the system still held at its end.
            foreach (string old in Directory.GetFiles(Path.GetTempPath(), "oddexplorer-test-*.hiv*"))
                try { if (File.GetLastWriteTimeUtc(old) < DateTime.UtcNow.AddHours(-1)) File.Delete(old); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            string file = Path.Combine(Path.GetTempPath(), $"oddexplorer-test-{Environment.ProcessId}-{Guid.NewGuid():N}.hiv");
            if (RegLoadAppKeyW(file, out var handle, AllAccess, 0, 0) is var error and not 0 || (error = RegOverridePredefKey(CurrentUser, handle)) != 0)
                throw new Win32Exception(error);
            _root = RegistryKey.FromHandle(handle);
            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            {
                _root.Dispose();
                foreach (string left in Directory.GetFiles(Path.GetDirectoryName(file)!, Path.GetFileName(file) + "*"))
                    try { File.Delete(left); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            };
        }

        using var theme = _root.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        theme.SetValue("AppsUseLightTheme", dark ? 0 : 1, RegistryValueKind.DWord);
    }
}
