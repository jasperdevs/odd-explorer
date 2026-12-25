using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace OddExplorer.Shell.Tests;

/// <summary>Never the real registry or the real list of apps: a registry that is a file, and folders in the temp folder.</summary>
public class FoldersTests
{
    [DllImport("advapi32", CharSet = CharSet.Unicode)]
    private static extern int RegLoadAppKeyW(string file, out SafeRegistryHandle key, uint access, uint options, uint reserved);

    private static RegistryKey Pretend(TestFiles files)
    {
        Assert.Equal(0, RegLoadAppKeyW(Path.Combine(files.Folder, "user.hiv"), out var handle, 0xF003F, 0, 0));
        return RegistryKey.FromHandle(handle);
    }

    /// <summary>The value without a name. Every key is closed again, or the file could not be deleted.</summary>
    private static object? Default(RegistryKey user, string path)
    {
        using var key = user.OpenSubKey(path);
        return key?.GetValue(null);
    }

    private static bool Has(RegistryKey user, string path)
    {
        using var key = user.OpenSubKey(path);
        return key is not null;
    }

    private static void Set(RegistryKey user, string path, string? name, object value, RegistryValueKind kind = RegistryValueKind.Unknown)
    {
        using var key = user.CreateSubKey(path);
        key.SetValue(name, value, kind);
    }

    /// <summary>Everything in it, to compare.</summary>
    private static string Dump(RegistryKey key, string indent = "")
    {
        var lines = key.GetValueNames().Order().Select(name => $"{indent}{name} = {key.GetValueKind(name)} {key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames)}").ToList();
        foreach (string name in key.GetSubKeyNames().Order())
        {
            using var sub = key.OpenSubKey(name)!;
            lines.Add($"{indent}[{name}]");
            lines.Add(Dump(sub, indent + "  "));
        }
        return string.Join('\n', lines);
    }

    [Theory, InlineData("empty"), InlineData("another app"), InlineData("half")]
    public void WindowsIsAsBeforeAfterTurningItOff(string start)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows");
        using var files = new TestFiles();
        using var user = Pretend(files);
        string program = files.Text("Odd Explorer.exe");
        if (start != "empty")
        {
            Set(user, @"Software\Classes\Directory\shell", null, "%Other%", RegistryValueKind.ExpandString);
            Set(user, @"Software\Classes\Directory\shell\Other\command", null, "other.exe");
        }
        if (start == "half") Set(user, @"Software\Classes\Drive", "Something", 5);
        // The parents of what we make stay, everybody has them.
        user.CreateSubKey(@"Software\Classes").Dispose();
        string before = Dump(user);

        int told = 0;
        var folders = new WindowsFolders(user, () => told++);
        Assert.False(folders.IsOn);
        folders.TurnOn(program);
        Assert.True(folders.IsOn);
        Assert.Equal(1, told);
        foreach (string kind in (string[])["Directory", "Folder", "Drive"])
        {
            Assert.Equal("OddExplorer", Default(user, $@"Software\Classes\{kind}\shell"));
            Assert.Equal($"\"{program}\" \"%1\"", Default(user, $@"Software\Classes\{kind}\shell\OddExplorer\command"));
        }
        // Once more, from a new place after an update: the first record is the true one.
        string moved = files.Text("new place.exe");
        folders.TurnOn(moved);
        Assert.True(folders.IsOn);
        folders.TurnOff();
        Assert.False(folders.IsOn);
        Assert.Equal(before, Dump(user));
        folders.TurnOff();
        Assert.Equal(before, Dump(user));
    }

    [Fact]
    public void WindowsLeavesTheChoiceOfAnotherAppAlone()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows");
        using var files = new TestFiles();
        using var user = Pretend(files);
        var folders = new WindowsFolders(user, () => { });
        folders.TurnOn(files.Text("a.exe"));
        Set(user, @"Software\Classes\Directory\shell", null, "Later");
        Assert.False(folders.IsOn);
        folders.TurnOff();
        Assert.Equal("Later", Default(user, @"Software\Classes\Directory\shell"));
        Assert.False(Has(user, @"Software\Classes\Directory\shell\OddExplorer"));
        Assert.False(Has(user, @"Software\Classes\Drive"));
        folders.TurnOn(Path.Combine(files.Folder, "gone.exe"));
        Assert.False(folders.IsOn);
    }

    [Fact]
    public void WindowsAndEOpensItUnlessAnotherAppHasThatKey()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows");
        const string key = @"Software\Classes\CLSID\{52205fd8-5dfb-447d-801a-d0b52f2e83e1}\shell\opennewwindow\command";
        using var files = new TestFiles();
        using var user = Pretend(files);
        var folders = new WindowsFolders(user, () => { });
        string first = files.Text("a.exe"), moved = files.Text("b.exe");
        folders.TurnOn(first);
        Assert.Equal($"\"{first}\"", Default(user, key));
        folders.TurnOn(moved);
        Assert.Equal($"\"{moved}\"", Default(user, key));
        folders.TurnOff();
        Assert.False(Has(user, @"Software\Classes\CLSID"));
        Set(user, key, null, "other.exe");
        folders.TurnOn(first);
        folders.TurnOff();
        Assert.Equal("other.exe", Default(user, key));
    }

    [Fact]
    public void WindowsAndEComesBackAlsoWhenOthersChangedTheRest()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows");
        const string key = @"Software\Classes\CLSID\{52205fd8-5dfb-447d-801a-d0b52f2e83e1}\shell\opennewwindow\command";
        using var files = new TestFiles();
        using var user = Pretend(files);
        var folders = new WindowsFolders(user, () => { });
        string program = files.Text("a.exe");
        // Another app is the default for one kind now.
        folders.TurnOn(program);
        Set(user, @"Software\Classes\Drive\shell", null, "Other");
        Assert.False(folders.IsOn);
        Assert.True(folders.LeadsTo(program));
        folders.TurnOff();
        Assert.False(folders.LeadsTo(program));
        Assert.False(Has(user, @"Software\Classes\CLSID"));
        // A program that cleans up took a part of ours.
        folders.TurnOn(program);
        user.DeleteSubKeyTree(@"Software\Classes\Directory");
        Assert.True(folders.LeadsTo(program));
        folders.TurnOff();
        Assert.False(Has(user, @"Software\Classes\CLSID"));
        // Somebody put something under it.
        folders.TurnOn(program);
        Set(user, key + @"\more", null, "x");
        folders.TurnOff();
        Assert.False(folders.LeadsTo(program));
        Assert.Null(Default(user, key));
        Assert.Equal("x", Default(user, key + @"\more"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("[Added Associations]\ntext/plain=a.desktop;\n")]
    [InlineData("[Default Applications]\ntext/plain=a.desktop\n\n[Added Associations]\nx=y\n")]
    [InlineData("[Default Applications]\ntext/plain=a.desktop\ninode/directory=org.gnome.Nautilus.desktop;\n[Added Associations]\ninode/directory=x.desktop;\n")]
    public void LinuxIsAsBeforeAfterTurningItOff(string? before)
    {
        using var files = new TestFiles();
        string list = Path.Combine(files.Folder, "config", "mimeapps.list");
        if (before is not null) files.Text(Path.Combine("config", "mimeapps.list"), before);
        var folders = new LinuxFolders(Path.Combine(files.Folder, "config"), Path.Combine(files.Folder, "data"));
        Assert.False(folders.IsOn);
        folders.TurnOn(files.Text("Odd Explorer"));
        Assert.True(folders.IsOn);
        string text = File.ReadAllText(list);
        Assert.Single(text.Split('\n'), line => line == "inode/directory=oddexplorer-folders.desktop");
        if (before?.Contains("text/plain") == true) Assert.Contains("text/plain=a.desktop", text);
        folders.TurnOn(files.Text("Odd Explorer"));
        folders.TurnOff();
        Assert.False(folders.IsOn);
        Assert.Equal(before, File.Exists(list) ? File.ReadAllText(list) : null);
        Assert.Empty(Directory.GetFiles(Path.Combine(files.Folder, "data"), "*", SearchOption.AllDirectories));
        Assert.False(Directory.Exists(Path.Combine(files.Folder, "config", "OddExplorer")));
    }

    [Fact]
    public void ArgumentsOfTheSystemBecomeFolders()
    {
        Assert.Equal("/x", DefaultForFolders.FolderFrom("/x"));
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(@"D:\", DefaultForFolders.FolderFrom("D:\""));
            Assert.Equal(@"C:\a b", DefaultForFolders.FolderFrom(@"C:\a b"));
        }
        else Assert.Equal("/a b", DefaultForFolders.FolderFrom("file:///a%20b"));
        Assert.Equal("\"/a b/\\\\$x%%\"", LinuxFolders.Quote("/a b/$x%"));
    }
}
