using OddExplorer.Tests;

namespace OddExplorer.Shell.Tests;

/// <summary>All with a made-up phone. The calls to a real one are only tested as far as that goes without one.</summary>
public class PhoneTests
{
    private const string Camera = "Internal storage/DCIM/Camera";
    private static string[] Names(IEnumerable<PhoneItem> items) => [.. items.Select(item => item.Name)];
    private static PhoneTrouble Trouble(Action work) => Assert.Throws<PhoneException>(work).Why;

    [Fact]
    public void FoldersAreReadByTheirNames()
    {
        var link = new MadeUpPhone();
        var phones = new Phones(link);
        Assert.Equal(MadeUpPhone.Name, Assert.Single(phones.Connected()).Name);
        Assert.Equal(["Internal storage"], Names(phones.Read(MadeUpPhone.Id, "")));
        Assert.Equal(["DCIM", "Music", "notes.txt"], Names(phones.Read(MadeUpPhone.Id, "Internal storage")));
        int before = link.Reads;
        var found = phones.Read(MadeUpPhone.Id, Camera);
        Assert.Equal((100_000, MadeUpPhone.Taken), (found[0].Size, found[0].Modified));
        Assert.Equal(before + 2, link.Reads); // DCIM and Camera, and nothing again
        phones.Read(MadeUpPhone.Id, Camera);
        Assert.Equal(before + 3, link.Reads);
        Assert.Equal(PhoneTrouble.Missing, Trouble(() => phones.Read(MadeUpPhone.Id, "Internal storage/Nothing")));
        Assert.Equal(PhoneTrouble.Gone, Trouble(() => phones.Read("another", "")));
    }

    [Fact]
    public void TwoWithTheSameNameStayTwo()
    {
        var link = new MadeUpPhone();
        string music = link.Find("Music");
        link.File(music, "a.mp3", [1]);
        link.File(music, "a.mp3", [2, 2]);
        link.File(music, "AC/DC.mp3", [3]);
        var phones = new Phones(link);
        var found = phones.Read(MadeUpPhone.Id, "Internal storage/Music");
        Assert.Equal(["a.mp3", "a (2).mp3", "AC_DC.mp3"], Names(found));
        using var files = new TestFiles();
        var folder = Copy(phones, files.Folder, "Internal storage/Music", found);
        Assert.Empty(folder.Problems);
        Assert.Equal([1, 2, 1], found.Select(file => (int)new FileInfo(Path.Combine(folder.Path, file.Name)).Length));
    }

    [Fact]
    public void ALockedOneSaysSo()
    {
        var phones = new Phones(new MadeUpPhone { IsLocked = true });
        Assert.Equal(PhoneTrouble.Locked, Trouble(() => phones.Read(MadeUpPhone.Id, "")));
        Assert.Equal(PhoneTrouble.Locked, Trouble(() => phones.Read(MadeUpPhone.Id, Camera)));
    }

    [Fact]
    public void OneThatDoesNotAnswerIsGivenUp()
    {
        var link = new MadeUpPhone();
        var phones = new Phones(link, TimeSpan.FromMilliseconds(200));
        var photo = phones.Read(MadeUpPhone.Id, Camera)[0];
        link.Hang();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(PhoneTrouble.NoAnswer, Trouble(() => phones.Read(MadeUpPhone.Id, Camera)));
        Assert.Equal(PhoneTrouble.NoAnswer, Trouble(() => phones.Picture(MadeUpPhone.Id, photo)));
        using var files = new TestFiles();
        Assert.Equal(LooseTrouble.NoAnswer, Assert.Single(Copy(phones, files.Folder, Camera, [photo]).Problems).Why);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30));
        // Three threads wait for it by now. There will be no fourth, and no waiting.
        int reads = link.Reads;
        Assert.Equal(PhoneTrouble.NoAnswer, Trouble(() => phones.Read(MadeUpPhone.Id, Camera)));
        Assert.Equal(reads, link.Reads);
        Assert.Single(phones.Connected());
        link.GoOn();
        Assert.True(SpinWait.SpinUntil(() => { try { return phones.Read(MadeUpPhone.Id, Camera).Count == 3; } catch (PhoneException) { return false; } }, 20_000));
    }

    [Fact]
    public void SomebodyWhoLeavesDoesNotWait()
    {
        var link = new MadeUpPhone();
        var phones = new Phones(link);
        link.Hang();
        using var cancel = new CancellationTokenSource(100);
        Assert.ThrowsAny<OperationCanceledException>(() => phones.Read(MadeUpPhone.Id, "", cancel.Token));
        link.GoOn();
    }

    private static LooseFolder Copy(Phones phones, string to, string inside, IReadOnlyList<PhoneItem> items, CancellationToken cancel = default, Action? changed = null)
    {
        var folder = new LooseFolder(to, cancel, changed);
        using var source = new PhoneSource(MadeUpPhone.Id, inside, items, phones);
        Assert.True(source.Begin(folder));
        source.Receive(folder);
        return folder;
    }

    [Fact]
    public void AFolderComesWithEverythingInIt()
    {
        using var files = new TestFiles();
        var link = new MadeUpPhone();
        var phones = new Phones(link);
        var folder = Copy(phones, files.Folder, "Internal storage", phones.Read(MadeUpPhone.Id, "Internal storage"));
        Assert.Empty(folder.Problems);
        Assert.Equal(["DCIM", "Music", "notes.txt"], folder.Results.Select(Path.GetFileName).Order());
        Assert.Equal((4, 600_004L, 4, 600_004L), (folder.Items, folder.Bytes, folder.ItemsDone, folder.BytesDone));
        var photo = new FileInfo(Path.Combine(folder.Path, "DCIM", "Camera", "IMG_2.jpg"));
        Assert.Equal((200_000, MadeUpPhone.Taken), (photo.Length, photo.LastWriteTimeUtc));
        Assert.All(File.ReadAllBytes(photo.FullName), one => Assert.Equal(2, one));
    }

    [Fact]
    public void AfterItWasAwayTheRightFileIsCopied()
    {
        using var files = new TestFiles();
        var link = new MadeUpPhone();
        var phones = new Phones(link);
        var chosen = phones.Read(MadeUpPhone.Id, Camera)[2];
        link.ConnectAgain();
        Assert.NotEqual(chosen.Id, link.Find(chosen.Name));
        var folder = Copy(phones, files.Folder, Camera, [chosen]);
        Assert.Empty(folder.Problems);
        Assert.All(File.ReadAllBytes(Assert.Single(folder.Results)), one => Assert.Equal(3, one));
        link.Remove(link.Find(chosen.Name));
        Assert.Equal(LooseTrouble.BrokeOff, Assert.Single(Copy(phones, files.Folder, Camera, [chosen]).Problems).Why);
    }

    [Fact]
    public void PulledOutInTheMiddleLeavesNoHalfFile()
    {
        using var files = new TestFiles();
        var link = new MadeUpPhone { EndsAfter = 150_000 };
        var phones = new Phones(link);
        var folder = Copy(phones, files.Folder, Camera, phones.Read(MadeUpPhone.Id, Camera));
        Assert.Equal(["IMG_1.jpg"], folder.Results.Select(Path.GetFileName));
        Assert.Equal([new("IMG_2.jpg", LooseTrouble.Away), new("IMG_3.jpg", LooseTrouble.Away)], folder.Problems);
        Assert.Single(Directory.GetFiles(folder.Path));
        Assert.Empty(phones.Connected());
    }

    [Fact]
    public void CopyingStopsWhenSomebodyWantsThat()
    {
        using var files = new TestFiles();
        var link = new MadeUpPhone { Slow = TimeSpan.FromMilliseconds(30) };
        var phones = new Phones(link);
        using var cancel = new CancellationTokenSource();
        LooseFolder? made = null;
        var items = phones.Read(MadeUpPhone.Id, Camera);
        Assert.ThrowsAny<OperationCanceledException>(() => made = Copy(phones, files.Folder, Camera, items, cancel.Token, cancel.Cancel));
        Assert.Null(made);
    }

    [Fact]
    public void LinuxNamesAreMadeReadable()
    {
        Assert.Equal(new Phone("/g/mtp:host=Google_Pixel_7_1A2B3C4D", "Google Pixel 7", PhoneKind.Phone, "/g/mtp:host=Google_Pixel_7_1A2B3C4D"), LinuxPhones.Of("/g/mtp:host=Google_Pixel_7_1A2B3C4D"));
        Assert.Equal(("Canon Inc. Canon Digital Camera", PhoneKind.Camera), Of("gphoto2:host=Canon_Inc._Canon_Digital_Camera"));
        Assert.Equal(("Apple Inc. iPhone", PhoneKind.Phone), Of("gphoto2:host=Apple_Inc._iPhone_00008110001A2B3C"));
        Assert.Equal(("", PhoneKind.Phone), Of("mtp:host=%5Busb%3A001%2C012%5D"));
        Assert.Equal(("iPhone", PhoneKind.Phone), Of("afc:host=00008110001A2B3C,port=3"));
        Assert.Null(LinuxPhones.Of("/g/smb-share:server=nas,share=photos"));
        Assert.Empty(new LinuxPhones("/nowhere/gvfs").Connected());
        if (OperatingSystem.IsWindows())
            return; // no such names there
        using var files = new TestFiles();
        Directory.CreateDirectory(Path.Combine(files.Folder, "mtp:host=Google_Pixel_7_1A2B3C4D"));
        Directory.CreateDirectory(Path.Combine(files.Folder, "smb-share:server=nas,share=photos"));
        Assert.Equal("Google Pixel 7", Assert.Single(new LinuxPhones(files.Folder).Connected()).Name);

        static (string, PhoneKind)? Of(string name) => LinuxPhones.Of("/g/" + name) is { } phone ? (phone.Name, phone.Kind) : null;
    }

    [Fact]
    public void WindowsIsUnderstoodWithoutAPhone()
    {
        if (!OperatingSystem.IsWindows())
            return;
        // A stick is in the list of phones too, and is a drive already.
        Assert.Equal([@"\\?\usb#vid_18d1&pid_4ee1#1a2b"], PortableDevices.Chosen("\\\\?\\usb#vid_18d1&pid_4ee1#1a2b\0\\\\?\\SWD#WPDBUSENUM#_??_USBSTOR#1\0\0"));
        using (var values = PortableDevices.MakeValues("IMG_1.jpg", false, 5_000_000_000, MadeUpPhone.Taken))
            Assert.Equal(new PhoneItem("o1", "IMG_1.jpg", false, 5_000_000_000, MadeUpPhone.Taken), PortableDevices.Read("o1", values));
        using (var values = PortableDevices.MakeValues("DCIM", true, 0, null))
            Assert.Equal(new PhoneItem("o2", "DCIM", true), PortableDevices.Read("o2", values));
        Assert.Equal(PhoneTrouble.Locked, PortableDevices.Problem(unchecked((int)0x80070005)).Why);
        Assert.Equal(PhoneTrouble.Gone, PortableDevices.Problem(unchecked((int)0x8007048F)).Why);
        // There is no phone with this name, and the system says that.
        var phones = new Phones(new WindowsPhones());
        var problem = Assert.Throws<PhoneException>(() => phones.Read(@"\\?\usb#vid_0000&pid_0000#made-up#{6ac27878-a6fa-4155-ba85-f98f491d4f33}", ""));
        Assert.True(problem.Why == PhoneTrouble.Gone, $"{problem.HResult:X8} {problem.InnerException}");
        Assert.True(PortableDevices.IsWatching);
    }
}
