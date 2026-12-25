using System.Diagnostics;
using OddExplorer.Explorer;
using OddExplorer.Files;
using OddExplorer.Services;
using Xunit;

namespace OddExplorer.Tests;

/// <summary>Files that are let go over a program are opened with it. No program is started here.</summary>
public class ProgramTests
{
    [Fact]
    public void OnlyProgramsTakeFiles()
    {
        string name = OperatingSystem.IsWindows() ? "Paint.exe" : OperatingSystem.IsMacOS() ? "Paint.app" : "Paint.AppImage";
        Assert.True(Receivers.Is(name, OperatingSystem.IsMacOS()));
        Assert.False(Receivers.Is(name, !OperatingSystem.IsMacOS()));
        Assert.False(Receivers.Is("Paint.txt", false));
        Assert.False(Receivers.Is("Paint", OperatingSystem.IsMacOS()));
    }

    [Fact]
    public void TheFilesArriveAsTheyAreCalled()
    {
        var before = Receivers.Starts;
        ProcessStartInfo? started = null;
        Receivers.Starts = info => started = info;
        try
        {
            string[] files = OperatingSystem.IsWindows() ? [@"C:\My files\a & b.txt", @"D:\"] : ["/home/ada/My files/a & b.txt", "/mnt"];
            Receivers.Open(OperatingSystem.IsWindows() ? @"C:\Apps\Paint.exe" : "/Apps/Paint.app", files);
            if (OperatingSystem.IsWindows())
                Assert.Equal((@"C:\Apps\Paint.exe", """ "C:\My files\a & b.txt" "D:\\" """.Trim(), true, @"C:\Apps"), (started!.FileName, started.Arguments, started.UseShellExecute, started.WorkingDirectory));
            else
                Assert.Equal(files, started!.ArgumentList.TakeLast(2));
        }
        finally
        {
            Receivers.Starts = before;
        }
    }

    [Fact]
    public void AShortcutToAFolderTakesThemIn() => AppThread.Run(() =>
    {
        if (!OperatingSystem.IsWindows())
            return;
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        using var files = new MadeUpFiles();
        var window = new ExplorerWindow(files.Space, [Location.Folder(files.PathOf("Documents"))]);
        window.Show();
        try
        {
            AppThread.Until(() => window.Active.Items.Count > 0, "The folder stayed empty.");
            var job = files.Space.Jobs.Link([files.PathOf("Documents/Letters")], files.PathOf("Documents"));
            AppThread.Until(() => job.IsFinished && job.Results.Count == 1, "There is no shortcut.");
            string file = files.PathOf("Documents/Taxes/Invoice 2026-02 Lindner.txt");
            window.Commands.OpenWith(window.Active, job.Results[0], [file]);
            AppThread.Until(() => File.Exists(files.PathOf("Documents/Letters/Invoice 2026-02 Lindner.txt")) && !File.Exists(file), "It did not go into the folder.");
        }
        finally
        {
            window.Close();
            AppThread.Settle();
        }
    });
}
