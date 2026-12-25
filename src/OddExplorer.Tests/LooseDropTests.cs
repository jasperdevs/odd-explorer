using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OddExplorer.Explorer;
using OddExplorer.Services;
using OddExplorer.Shell;
using OddExplorer.Shell.Tests;
using OddExplorer.UI;
using Xunit;
using ComData = System.Runtime.InteropServices.ComTypes.IDataObject;
using DataObject = System.Windows.DataObject;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;
using Point = System.Windows.Point;

namespace OddExplorer.Tests;

/// <summary>Mails, attachments and pictures of web pages that are let go. The events are made here: no mouse is moved.</summary>
public class LooseDropTests
{
    private const string Folder = "Documents/Letters";
    private static void With(Action<ExplorerWindow, MadeUpFiles> test) => LoosePasteTests.With(Folder, test);

    private static DragDropEffects Hold(UIElement over, System.Windows.IDataObject data, DragDropEffects allowed, bool letGo = false)
    {
        var made = (DragEventArgs)Activator.CreateInstance(typeof(DragEventArgs), BindingFlags.Instance | BindingFlags.NonPublic, null, [data, DragDropKeyStates.None, allowed, over, new Point(5, 5)], null)!;
        foreach (var kind in letGo ? (RoutedEvent[])[DragDrop.DragEnterEvent, DragDrop.DragOverEvent, DragDrop.DropEvent] : [DragDrop.DragEnterEvent, DragDrop.DragOverEvent, DragDrop.DragLeaveEvent])
        {
            var effects = made.Effects;
            made.RoutedEvent = kind;
            made.Handled = false;
            over.RaiseEvent(made);
            if (kind == DragDrop.DragLeaveEvent)
                made.Effects = effects;
        }

        return made.Effects;
    }

    private static DataObject Mail(params MadeUpData.File[] files) => new((object)new MadeUpData().Files(files));
    private static string[] Hidden(MadeUpFiles files) => Directory.GetDirectories(files.PathOf(Folder), "*" + LooseFolder.End);
    private static void Quiet(MadeUpFiles files) => AppThread.Until(() => files.Space.Arrivals.All.Count == 0 && files.Space.Jobs.All.All(job => job.IsFinished) && Hidden(files).Length == 0, "Something is left.");

    [Fact]
    public void AMailIsPutIntoTheFolderAndCanBeUndone() => With((window, files) =>
    {
        var effects = Hold(window.Active.Items, Mail(new("Lunch.txt", "Lunch"u8.ToArray()), new(@"Trip\a.txt", [1])), DragDropEffects.Copy | DragDropEffects.Move, letGo: true);
        Assert.Equal(DragDropEffects.Copy, effects); // never "moved"
        string path = files.PathOf(Folder + "/Lunch.txt");
        Quiet(files);
        Assert.Equal("Lunch", File.ReadAllText(path));
        Assert.True(File.Exists(files.PathOf(Folder + "/Trip/a.txt")));
        AppThread.Wait(200);
        window.Commands.Undo();
        AppThread.Until(() => !File.Exists(path), "Undo did not work.");
        Assert.False(Directory.Exists(files.PathOf(Folder + "/Trip")));
    });

    [Fact]
    public void WhatComesFromABrowserIsStillMarkedAtItsPlace() => With((window, files) =>
    {
        var data = new DataObject((object)new MadeUpData().With("ZoneIdentifier", [3, 0, 0, 0]).Files(new MadeUpData.File("setup.exe", [1])));
        Hold(window.Active.Items, data, DragDropEffects.Copy, letGo: true);
        Quiet(files);
        Assert.Contains("ZoneId=3", File.ReadAllText(files.PathOf(Folder + "/setup.exe") + ":Zone.Identifier"));
    });

    [Fact]
    public void AFileWithTheSameNameIsAskedAbout() => With((window, files) =>
    {
        string path = files.PathOf(Folder + "/Letter to the landlord.txt"), old = File.ReadAllText(path);
        int asked = 0;
        window.AnswerForTests = question => { asked++; Assert.Equal(old, File.ReadAllText(path)); question.Answer(OddExplorer.Files.Choice.KeepBoth); };
        Hold(window.Active.Items, Mail(new MadeUpData.File("Letter to the landlord.txt", "New"u8.ToArray())), DragDropEffects.Copy, letGo: true);
        AppThread.Until(() => asked == 1, "Nobody was asked.");
        Quiet(files);
        Assert.Equal(old, File.ReadAllText(path));
        Assert.Contains(Directory.GetFiles(files.PathOf(Folder)), file => File.ReadAllText(file) == "New");
    });

    [Fact]
    public void WhoQuitsBeforeTheAnswerLosesNothing() => With((window, files) =>
    {
        string path = files.PathOf(Folder + "/Letter to the landlord.txt"), old = File.ReadAllText(path);
        int asked = 0;
        window.AnswerForTests = _ => asked++;
        Hold(window.Active.Items, Mail(new MadeUpData.File("Letter to the landlord.txt", "New"u8.ToArray())), DragDropEffects.Copy, letGo: true);
        AppThread.Until(() => asked > 0, "Nobody was asked.");
        files.Space.Dispose();
        AppThread.Wait(300);
        Assert.Equal(old, File.ReadAllText(path));
        Assert.Equal("New", File.ReadAllText(Assert.Single(Directory.GetFiles(Assert.Single(Hidden(files)), "*", SearchOption.AllDirectories))));

        // The next start offers to go on, and cleans up only after that.
        var next = new OddExplorer.Files.FileJobs(new OddExplorer.Files.FileJobsOptions { JournalFolder = Path.Combine(files.Home, "journal"), Trash = files.Trash });
        try
        {
            AppThread.Until(() => next.Interrupted.Count == 1, "Nothing is offered.");
            using var arrivals = new Arrivals(next, Path.Combine(files.Home, "arrivals"));
            arrivals.CleanUp();
            Assert.Single(Hidden(files));
            var job = next.Interrupted[0].Continue();
            AppThread.Until(() => { job.Question?.Answer(OddExplorer.Files.Choice.KeepBoth); return job.IsFinished; }, "It did not go on.");
            Assert.Contains(Directory.GetFiles(files.PathOf(Folder)), file => File.ReadAllText(file) == "New");
            arrivals.CleanUp();
            Assert.Empty(Hidden(files));
        }
        finally
        {
            next.DisposeAsync().AsTask().Wait(5000);
        }
    });

    [Fact]
    public void WhatBreaksOffIsSaidAndLeavesNothing() => With((window, files) =>
    {
        int before = Directory.GetFileSystemEntries(files.PathOf(Folder)).Length;
        Hold(window.Active.Items, Mail(new MadeUpData.File("Half.bin", Give: () => new MadeUpStream(900_000, failsAt: 400_000))), DragDropEffects.Copy, letGo: true);
        AppThread.Until(() => Hidden(files).Length == 0 && files.Space.Arrivals.All is [{ IsFinished: true }], "It did not end.");
        AppThread.Wait(200);
        Assert.Equal(before, Directory.GetFileSystemEntries(files.PathOf(Folder)).Length);
        Assert.Contains(Texts(window), text => text == "Half.bin");
        Assert.Contains(Texts(window), text => text == JobsPanel.Why(LooseTrouble.BrokeOff));
    });

    [Fact]
    public void CancelEndsOneThatGoesOnBeside() => With((window, files) =>
    {
        // Never ends by itself. The window has to live meanwhile.
        var data = new MadeUpWaitingData();
        data.Files(new MadeUpData.File("Long.bin", Give: () => new MadeUpStream(long.MaxValue, 0, read: _ => Thread.Sleep(5))));
        nint pointer = data.Pointer();
        window.Commands.Drop(window.Active, files.PathOf(Folder), new Loose(() => WindowsLoose.From(pointer)), DropWish.Copy);
        Marshal.Release(pointer);
        AppThread.Until(() => Texts(window).Any(text => text.StartsWith("Getting", StringComparison.Ordinal)), "It is not shown.");
        files.Space.Arrivals.All.Single().Cancel();
        AppThread.Until(() => data.Ended is not null, "The other program was not told.");
        Quiet(files);
        Assert.Empty(files.Space.Jobs.All);
        Assert.False(File.Exists(files.PathOf(Folder + "/Long.bin")));
    });

    [Fact]
    public void ItIsAllowedWhereFilesAre() => With((window, files) =>
    {
        window.AddTab(Location.Folder(files.PathOf("Pictures")), inBack: true);
        AppThread.Settle();
        var mail = Mail(new MadeUpData.File("a.txt", [1]));
        var page = new DataObject((object)new MadeUpData().With("UniformResourceLocatorW", "https://example.com/"));
        var text = new DataObject((object)new MadeUpData().With("UnicodeText", "Hello"));
        var parts = All(window).OfType<UIElement>().Where(part => part.AllowDrop && part.IsVisible).ToList();
        var tabs = parts.OfType<Spoken>().Where(part => part.ToolTip is "Pictures").ToList();
        var way = All(All(window).OfType<AddressBar>().Single()).OfType<UIElement>().Where(part => part.AllowDrop && part.IsVisible).ToList();
        var places = All(All(window).OfType<Sidebar>().Single()).OfType<UIElement>().Where(part => part.AllowDrop && part.IsVisible).ToList();
        Assert.Single(tabs);
        Assert.NotEmpty(way);
        foreach (var part in (UIElement[])[window.Active.Items, tabs[0], way[^1]])
        {
            Assert.Equal(DragDropEffects.Copy, Hold(part, mail, DragDropEffects.Copy));
            Assert.Equal(DragDropEffects.Link, Hold(part, page, DragDropEffects.Link));
            Assert.Equal(DragDropEffects.None, Hold(part, text, DragDropEffects.Copy));
        }

        Assert.Contains(places, part => Hold(part, mail, DragDropEffects.Copy) == DragDropEffects.Copy);
        // And into the tab behind this one.
        Hold(tabs[0], mail, DragDropEffects.Copy, letGo: true);
        AppThread.Until(() => File.Exists(files.PathOf("Pictures/a.txt")), "It is not in the folder of the tab.");
        Quiet(files);
    });

    [Fact]
    public void APictureOfTheClipboardIsPackedAsPng() => With((window, files) =>
    {
        byte[] picture = new byte[40 + 2 * 2 * 4];
        (picture[0], picture[4], picture[8], picture[12], picture[14], picture[40]) = (40, 2, 2, 1, 32, 200);
        nint pointer = new MadeUpData().With("Dib", picture).Pointer();
        files.Clipboard.Loose = () => WindowsLoose.From(pointer)!;
        window.Commands.Paste();
        string path = files.PathOf(Folder + "/Picture.png");
        AppThread.Until(() => File.Exists(path) && files.Space.Jobs.All.All(job => job.IsFinished), "The picture is not there.");
        Marshal.Release(pointer);
        using var read = new System.Drawing.Bitmap(path);
        Assert.Equal((2, 2), (read.Width, read.Height));
        Assert.Equal(System.Drawing.Color.FromArgb(255, 0, 0, 200), read.GetPixel(0, 1));
    });

    [DllImport("shell32", PreserveSig = false)] private static extern void SHCreateDataObject(nint folder, uint count, nint items, nint inner, in Guid id, [MarshalAs(UnmanagedType.Interface)] out ComData data);

    [Fact]
    public void TheObjectBehindTheOneOfWpfIsFound() => AppThread.Run(() =>
    {
        SHCreateDataObject(0, 0, 0, 0, typeof(ComData).GUID, out var real);
        Assert.True(Marshal.IsComObject(real));
        Assert.Same(real, LooseData.Behind(new DataObject((object)real)));
        Assert.Null(LooseData.Behind(new DataObject("text")));
    });

    private static IEnumerable<string> Texts(ExplorerWindow window) => All(window).OfType<TextBlock>().Where(text => text.IsVisible).Select(text => text.Text);

    private static IEnumerable<DependencyObject> All(DependencyObject from)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(from); i++)
        {
            var child = VisualTreeHelper.GetChild(from, i);
            yield return child;
            foreach (var inner in All(child))
                yield return inner;
        }
    }
}
