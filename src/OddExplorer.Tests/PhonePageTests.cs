using System.Windows;
using System.Windows.Controls;
using OddExplorer.Explorer;
using OddExplorer.Files;
using OddExplorer.Shell;
using Xunit;

namespace OddExplorer.Tests;

/// <summary>A phone in the window. It is a made-up one: no test asks a real one.</summary>
public class PhonePageTests
{
    private const string Camera = "Internal storage/DCIM/Camera";
    private static readonly byte[] Small = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFAAH/e+m+7wAAAABJRU5ErkJggg==");

    private static void With(string? start, Action<ExplorerWindow, MadeUpFiles, MadeUpPhone> test, Action<MadeUpPhone>? before = null, TimeSpan? patience = null, bool dark = true) => AppThread.Run(() =>
    {
        AppThread.UseLook(AppThread.Looks[0], dark);
        using var files = new MadeUpFiles();
        var phone = new MadeUpPhone();
        before?.Invoke(phone);
        var real = Phones.Current;
        Phones.Current = new Phones(phone, patience);
        KnownPlaces.Current = new MadeUpComputer(files) { Phone = phone };
        Location.Phones = [];
        var window = new ExplorerWindow(files.Space, [start is null ? Location.Home : Location.Phone(MadeUpPhone.Id, start)]);
        window.Show();
        try
        {
            AppThread.Until(() => Location.Phones.Count == 1, "The phone did not come.");
            test(window, files, phone);
        }
        finally
        {
            phone.GoOn();
            window.Close();
            Phones.Current = real;
            AppThread.Settle();
        }
    });

    private static string[] NamesIn(ExplorerWindow window) => [.. window.Active.Items.Items.Select(item => item.Name)];
    private static void Until(ExplorerWindow window, params string[] names) => AppThread.Until(() => !window.Active.IsLate && NamesIn(window).SequenceEqual(names), "Not there: " + string.Join(", ", names));
    private static IEnumerable<DependencyObject> All(DependencyObject from)
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(from); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(from, i);
            yield return child;
            foreach (var inside in All(child))
                yield return inside;
        }
    }

    private static bool Says(ExplorerWindow window, string text) => All(window).OfType<TextBlock>().Any(block => block.IsVisible && block.Text == text);
    private static bool IsOnTheLeft(ExplorerWindow window) => All(window).OfType<Sidebar>().Single().Shown.Contains(MadeUpPhone.Name);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HowItLooks(bool dark) => With("", (window, _, phone) =>
    {
        string look = dark ? "-dark" : "-light";
        AppThread.Until(() => Says(window, "Unlock the phone and allow access"), "Nobody said it.");
        AppThread.Save(window, "phone-locked" + look);
        phone.IsLocked = false;
        window.Active.Go(Location.Phone(MadeUpPhone.Id, Camera));
        Until(window, "IMG_1.jpg", "IMG_2.jpg", "IMG_3.jpg");
        AppThread.Save(window, "phone" + look);
        window.Active.Go(Location.Home);
        AppThread.Until(() => window.Active.Items.Items.Any(item => item.ShownName == MadeUpPhone.Name), "It is not on the first page.");
        AppThread.Save(window, "phone-home" + look);
    }, phone => phone.IsLocked = true, dark: dark);

    [Fact]
    public void ItStandsAmongTheDrivesAndOpensLikeAFolder() => With(null, (window, _, _) =>
    {
        var pane = window.Active;
        AppThread.Until(() => pane.Items.Items.Any(item => item.ShownName == MadeUpPhone.Name), "It is not on the first page.");
        Assert.True(IsOnTheLeft(window));
        pane.Items.Select([pane.Items.Items.Single(item => item.ShownName == MadeUpPhone.Name)]);
        Assert.False(window.Commands.CanChange);
        window.Commands.Copy(cut: false); // a whole phone is not copied by accident
        Assert.Null(FileClipboard.Current.Get());
        pane.Items.OpenChosen(elsewhere: false);
        Until(window, "Internal storage");
        Assert.Equal((MadeUpPhone.Name, PageKind.Phone), (pane.Place.Title, pane.Place.Kind));
        foreach (var (name, then) in new[] { ("Internal storage", new[] { "DCIM", "Music", "notes.txt" }), ("DCIM", ["Camera"]), ("Camera", ["IMG_1.jpg", "IMG_2.jpg", "IMG_3.jpg"]) })
        {
            Assert.True(pane.Items.SelectNames([name]));
            pane.Items.OpenChosen(elsewhere: false);
            Until(window, then);
        }

        Assert.Equal((100_000L, MadeUpPhone.Taken), (pane.Items.Items[0].Size, pane.Items.Items[0].Modified));
        Assert.Equal([MadeUpPhone.Name, "Internal storage", "DCIM", "Camera"], AddressBar.PartsOf(pane.Place).Select(part => part.Name));
        Assert.Equal(pane.Place, Location.FromSaved(pane.Place.Saved));
        Assert.Equal(pane.Place, Location.OnPhone(Path.Combine(MadeUpPhone.Name, "Internal storage", "DCIM", "Camera")));
        Assert.Null(Location.OnPhone(MadeUpPhone.Name + "a"));
        pane.Up();
        AppThread.Until(() => pane.Chosen is [{ Name: "Camera" }], "Up did not choose where it came from.");
        pane.Up();
        pane.Up();
        Until(window, "Internal storage");
        pane.Up();
        AppThread.Until(() => pane.Place == Location.Home, "Up did not lead to the first page.");
    });

    [Fact]
    public void CopiedAndPastedItIsAJobLikeAnyOther() => With(Camera, (window, files, _) =>
    {
        Until(window, "IMG_1.jpg", "IMG_2.jpg", "IMG_3.jpg");
        window.Active.Items.Select([.. window.Active.Items.Items.Take(2)]);
        window.Commands.Copy(cut: true); // nothing is taken away from the phone
        string letters = files.PathOf("Documents/Letters");
        window.Active.Go(Location.Folder(letters));
        AppThread.Until(() => !window.Active.IsLate, "The folder did not come.");
        window.Commands.Paste();
        AppThread.Until(() => files.Space.Jobs.All is [{ IsFinished: true }] && files.Space.Arrivals.All.Count == 0, "It was not copied.");
        var second = new FileInfo(Path.Combine(letters, "IMG_2.jpg"));
        Assert.Equal((200_000, MadeUpPhone.Taken), (second.Length, second.LastWriteTimeUtc));
        Assert.DoesNotContain(Directory.GetFileSystemEntries(letters), path => path.EndsWith(LooseFolder.End, StringComparison.Ordinal));
        AppThread.Until(() => window.Active.Chosen.Count == 2, "What came is not chosen.");
        window.Commands.Undo();
        AppThread.Until(() => !File.Exists(second.FullName) && !File.Exists(Path.Combine(letters, "IMG_1.jpg")), "Undo did not take them away.");
    });

    [Fact]
    public void DroppedItCanBeStoppedAndNothingStays() => With("Internal storage", (window, files, phone) =>
    {
        Until(window, "DCIM", "Music", "notes.txt");
        string letters = files.PathOf("Documents/Letters");
        string[] before = Directory.GetFileSystemEntries(letters);
        var held = OnPhone.Of([.. window.Active.Items.Items]);
        Assert.Equal(DropWish.Copy, Commands.WishFor(letters, held, DropWish.Move));
        phone.Slow = TimeSpan.FromMilliseconds(400);
        window.Commands.Drop(window.Active, letters, held, DropWish.Copy);
        AppThread.Until(() => files.Space.Arrivals.All is [{ Folder.BytesDone: > 0 }], "It did not begin.");
        var arrival = files.Space.Arrivals.All[0];
        Assert.Equal((4, 600_004L), (arrival.Folder.Items, arrival.Folder.Bytes));
        AppThread.Until(() => Says(window, "Copying from " + MadeUpPhone.Name), "Nothing says how far it is.");
        arrival.Cancel();
        AppThread.Until(() => files.Space.Arrivals.All.Count == 0, "It did not stop.");
        Assert.Equal(before, Directory.GetFileSystemEntries(letters));
        Assert.Empty(files.Space.Jobs.All);
    });

    [Fact]
    public void PulledOutWhileCopyingKeepsWhatIsWholeAndSaysTheRest() => With(Camera, (window, files, phone) =>
    {
        Until(window, "IMG_1.jpg", "IMG_2.jpg", "IMG_3.jpg");
        phone.EndsAfter = 150_000;
        string letters = files.PathOf("Documents/Letters");
        window.Commands.Drop(window.Active, letters, OnPhone.Of([.. window.Active.Items.Items]), DropWish.Copy);
        AppThread.Until(() => File.Exists(Path.Combine(letters, "IMG_1.jpg")) && files.Space.Arrivals.All is [{ IsFinished: true, Folder.Problems.Count: 2 }], "It did not end.");
        Assert.False(File.Exists(Path.Combine(letters, "IMG_2.jpg")));
        AppThread.Until(() => Says(window, JobsPanel.Why(LooseTrouble.Away)), "Nobody said why.");
        AppThread.Until(() => Says(window, PhonePage.Why(PhoneTrouble.Gone)), "The page still shows it.");
        AppThread.Until(() => !IsOnTheLeft(window), "It is still on the left.");
    });

    [Fact]
    public void ALockedOneIsReadAsSoonAsItIsUnlocked() => With("", (window, _, phone) =>
    {
        AppThread.Until(() => Says(window, "Unlock the phone and allow access"), "Nobody said it.");
        phone.IsLocked = false;
        Until(window, "Internal storage");
        Assert.False(Says(window, "Unlock the phone and allow access"));
    }, phone => phone.IsLocked = true);

    [Fact]
    public void OneThatDoesNotAnswerNeverStopsTheWindow() => With("", (window, files, phone) =>
    {
        Until(window, "Internal storage");
        phone.Hang();
        window.Active.Go(Location.Phone(MadeUpPhone.Id, "Internal storage"));
        AppThread.Until(() => Says(window, "Asking " + MadeUpPhone.Name), "Nothing says that it is asked.");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        window.Active.Go(Location.Folder(files.PathOf("Documents/Taxes")));
        AppThread.Until(() => !window.Active.IsLate && window.Active.Items.Count == 3, "The other folder waited for the phone.");
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(8), clock.Elapsed.ToString());
        window.Active.Back();
        AppThread.Until(() => Says(window, PhonePage.Why(PhoneTrouble.NoAnswer)), "It was not given up.");
        phone.GoOn();
        window.Active.Refresh();
        Until(window, "DCIM", "Music", "notes.txt");
    }, patience: TimeSpan.FromSeconds(10));

    [Fact]
    public void NothingIsChangedOnIt() => With("Internal storage", (window, files, phone) =>
    {
        Until(window, "DCIM", "Music", "notes.txt");
        window.Active.Items.Select([.. window.Active.Items.Items]);
        Assert.Equal((false, false, false, false, false), (window.Commands.CanChange, window.Commands.CanPutHere, window.Commands.CanRotate, window.Commands.CanShare, window.Commands.CanExtract));
        window.Commands.Delete();
        window.Commands.Rename();
        window.Commands.NewFolder();
        files.Clipboard.Put([files.PathOf("Music/Ada Moreau - Slow Tide.mp3")], cut: false);
        window.Commands.Paste();
        AppThread.Settle();
        Assert.Empty(files.Space.Jobs.All);
        window.Commands.CopyPath();
        Assert.Equal(string.Join(Environment.NewLine, new[] { "DCIM", "Music", "notes.txt" }.Select(name => Path.Combine(MadeUpPhone.Name, "Internal storage", name))), files.Clipboard.Text);
    });

    [Fact]
    public void OnlyPicturesThatAreSeenAreAskedForAndAFileIsShown() => With("Internal storage/Many", (window, _, phone) =>
    {
        AppThread.Until(() => !window.Active.IsLate && window.Active.Items.Count == 2000, "The folder did not come.");
        window.Active.Use(window.Active.View with { View = ViewKind.Grid, GridSize = 96 });
        AppThread.Until(() => phone.Pictures > 0, "Nobody asked for a picture.");
        AppThread.Wait(1500);
        Assert.InRange(phone.Pictures, 1, 300);
        string file = OnPhone.One(window.Active.Items.Items[0].OnPhone!);
        Assert.Equal(Small, File.ReadAllBytes(file));
        Assert.Equal(file, OnPhone.One(window.Active.Items.Items[0].OnPhone!));
    }, phone =>
    {
        string many = phone.Folder(phone.Find("Internal storage"), "Many");
        for (int i = 0; i < 2000; i++)
            phone.File(many, $"IMG_{i:0000}.png", Small, Small);
    });
}
