using System.Runtime.InteropServices;
using System.Text;

namespace OddExplorer.Shell.Tests;

/// <summary>What opens windows or changes settings runs only on GitHub Actions, where nobody is disturbed.</summary>
[Collection("Menu")]
public class DesktopTests
{
    private delegate bool Each(nint window, nint parameter);
    [DllImport("user32")] private static extern bool EnumWindows(Each each, nint parameter);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint window, out int process);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(nint window, StringBuilder text, int length);
    [DllImport("user32")] private static extern bool PostMessageW(nint window, uint message, nint w, nint l);
    [DllImport("shlwapi", CharSet = CharSet.Unicode)] private static extern int AssocQueryStringW(uint flags, int what, string kind, string? verb, StringBuilder result, ref uint length);

    [Fact]
    public void NothingOpensForWhatIsNotThere()
    {
        using var files = new TestFiles();
        string gone = Path.Combine(files.Folder, "gone");
        Assert.False(SystemWindows.OpenTerminal(gone));
        Assert.False(SystemWindows.RunAsAdministrator(gone));
        Assert.False(SystemWindows.ShowProperties(0, []));
        if (OperatingSystem.IsWindows()) Assert.False(SystemWindows.ShowProperties(0, [gone]));
    }

    [Fact]
    public void FilesThatAreOnlyOnlineAreNotRead()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows");
        using var files = new TestFiles();
        string path = files.PngPicture("cloud.png", 300, 200);
        File.SetAttributes(path, FileAttributes.Offline);
        Assert.Empty(FileFacts.Read(path, default));
        Assert.Null(FilePictures.Thumbnail(path, 96, onlyCached: false, default));
        Assert.NotNull(FilePictures.Icon(path, false, 32));
        File.SetAttributes(path, FileAttributes.Normal);
        Assert.NotNull(FilePictures.Thumbnail(path, 96, onlyCached: false, default));
    }

    [Fact]
    public async Task PropertiesOpen()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows() && TestFiles.OnDesktop, TestFiles.DesktopOnly);
        using var files = new TestFiles();
        string one = files.Text("first odd file.txt"), two = files.Text("second odd file.txt");
        foreach (string[] paths in (string[][])[[one], [one, two]])
        {
            Assert.True(SystemWindows.ShowProperties(0, paths));
            nint window = 0;
            for (int i = 0; i < 100 && window == 0; i++)
            {
                await Task.Delay(100);
                EnumWindows((handle, _) =>
                {
                    var title = new StringBuilder(300);
                    GetWindowTextW(handle, title, 300);
                    GetWindowThreadProcessId(handle, out int process);
                    if (process == Environment.ProcessId && title.ToString().Contains("first odd file")) window = handle;
                    return true;
                }, 0);
            }
            Assert.True(window != 0, "no window for " + paths.Length);
            PostMessageW(window, 0x10, 0, 0);
            await Task.Delay(1000);
        }
    }

    [Fact]
    public void FoldersOpenWithUsAndThenAsBefore()
    {
        Assert.SkipUnless(DefaultForFolders.IsPossible && TestFiles.OnDesktop, TestFiles.DesktopOnly);
        string before = Now(), program = Environment.ProcessPath!;
        Assert.False(DefaultForFolders.IsOn);
        DefaultForFolders.TurnOn(program);
        try
        {
            Assert.True(DefaultForFolders.IsOn);
            Assert.Contains(OperatingSystem.IsWindows() ? program : "oddexplorer-folders.desktop", Now());
        }
        finally { DefaultForFolders.TurnOff(); }
        Assert.False(DefaultForFolders.IsOn);
        Assert.Equal(before, Now());

        static string Now()
        {
            if (!OperatingSystem.IsWindows()) return Programs.Run("xdg-mime", ["query", "default", "inode/directory"], TimeSpan.FromSeconds(10)) ?? "";
            var command = new StringBuilder(2000);
            uint length = 2000;
            AssocQueryStringW(0, 1, "Directory", null, command, ref length);
            return command.ToString();
        }
    }
}
