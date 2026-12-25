using System.Text;
using OddExplorer.Engine;
using OddExplorer.Explorer;
using OddExplorer.Services;
using OddExplorer.Shell;
using Xunit;
#pragma warning disable CA1416 // the one of Linux only passes on what it is given, on every system

namespace OddExplorer.Tests;

/// <summary>Pasting what is no file: pictures, text and addresses. The clipboard is one of the test.</summary>
public class LoosePasteTests
{
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFAAH/e+m+7wAAAABJRU5ErkJggg==");

    internal static void With(string folder, Action<ExplorerWindow, MadeUpFiles> test) => AppThread.Run(() =>
    {
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        using var files = new MadeUpFiles();
        var window = new ExplorerWindow(files.Space, [Location.Folder(files.PathOf(folder))]);
        window.Show();
        try
        {
            AppThread.Until(() => window.Active.Items.Count > 0, "The folder stayed empty.");
            test(window, files);
        }
        finally
        {
            window.Close();
            AppThread.Settle();
        }
    });

    private static void Paste(ExplorerWindow window, MadeUpFiles files, params (string Format, byte[] Data)[] all)
    {
        var data = all.ToDictionary(one => one.Format, one => one.Data);
        files.Clipboard.Loose = () => new LinuxLoose(data.ContainsKey, data.GetValueOrDefault);
        window.Commands.Paste();
    }

    private static string[] New(MadeUpFiles files, string[] before) => [.. Directory.GetFileSystemEntries(files.PathOf("Documents/Letters")).Except(before).Select(path => Path.GetFileName(path)!).Order()];
    private static void Until(MadeUpFiles files, string[] before, params string[] names) => AppThread.Until(() => New(files, before).SequenceEqual(names) && files.Space.Jobs.All.All(job => job.IsFinished), "Not there: " + string.Join(", ", names));

    [Fact]
    public void APictureGetsAFreeNameAndCanBeUndone() => With("Documents/Letters", (window, files) =>
    {
        string[] before = Directory.GetFileSystemEntries(files.PathOf("Documents/Letters"));
        Paste(window, files, ("image/png", Png));
        Until(files, before, "Picture.png");
        Assert.Equal(Png, File.ReadAllBytes(files.PathOf("Documents/Letters/Picture.png")));
        Paste(window, files, ("image/png", Png));
        AppThread.Until(() => New(files, before).Length == 2, "The second one is not there.");
        AppThread.Wait(200);
        window.Commands.Undo();
        Until(files, before, "Picture.png");
    });

    [Fact]
    public void TextBecomesATextFile() => With("Documents/Letters", (window, files) =>
    {
        string[] before = Directory.GetFileSystemEntries(files.PathOf("Documents/Letters"));
        Paste(window, files, ("text/plain", Encoding.UTF8.GetBytes("Grüße\n日本")));
        Until(files, before, "Text.txt");
        Assert.Equal("Grüße\n日本", File.ReadAllText(files.PathOf("Documents/Letters/Text.txt")));
    });

    [Fact]
    public void ATableIsTextAndNotThePictureOfIt() => With("Documents/Letters", (window, files) =>
    {
        string[] before = Directory.GetFileSystemEntries(files.PathOf("Documents/Letters"));
        Paste(window, files, ("image/png", Png), ("text/plain", "a\tb"u8.ToArray()));
        Until(files, before, "Text.txt");
    });

    [Fact]
    public void AnAddressBecomesALink() => With("Documents/Letters", (window, files) =>
    {
        string[] before = Directory.GetFileSystemEntries(files.PathOf("Documents/Letters"));
        Paste(window, files, ("text/x-moz-url", Encoding.Unicode.GetBytes("https://example.com/bread\nBread")));
        Until(files, before, "Bread" + (OperatingSystem.IsWindows() ? ".url" : OperatingSystem.IsMacOS() ? ".webloc" : ".desktop"));
    });

    [Fact]
    public void PathsAndNothingMakeNoFile() => With("Documents/Letters", (window, files) =>
    {
        string[] before = Directory.GetFileSystemEntries(files.PathOf("Documents/Letters"));
        Paste(window, files, ("text/plain", Encoding.UTF8.GetBytes(before[0])));
        Paste(window, files, ("text/plain", " \n"u8.ToArray()));
        Paste(window, files);
        AppThread.Wait(300);
        Assert.Empty(New(files, before));
        Assert.Empty(files.Space.Jobs.All);
    });

    [Fact]
    public void WhatACrashLeftIsCleanedUp() => With("Documents/Letters", (window, files) =>
    {
        string notes = Path.Combine(files.Home, "arrivals"), target = files.PathOf("Documents/Letters");
        var folder = new LooseFolder(target);
        folder.Make();
        File.WriteAllText(Path.Combine(folder.Path, "half.bin"), "half");
        Directory.CreateDirectory(notes);
        File.WriteAllText(Path.Combine(notes, "a.txt"), folder.Path);
        File.WriteAllText(Path.Combine(notes, "b.txt"), target); // a note that somebody changed
        files.Space.Arrivals.CleanUp();
        Assert.False(Directory.Exists(folder.Path));
        Assert.True(Directory.Exists(target));
        Assert.NotEmpty(Directory.GetFiles(target));
        Assert.Empty(Directory.GetFiles(notes));
    });
}
