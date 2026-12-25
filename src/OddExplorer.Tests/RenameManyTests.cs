using System.Windows.Controls;
using OddExplorer.Explorer;
using OddExplorer.Files;
using OddExplorer.Services;
using Xunit;

namespace OddExplorer.Tests;

/// <summary>Another name for many files: type it, Enter, done.</summary>
public sealed class RenameManyTests
{
    private sealed class Asked(MadeUpFiles files, RenameManyWindow window, List<(string Path, string NewName)> renamed)
    {
        public MadeUpFiles Files => files;
        public RenameManyWindow Window => window;
        public List<(string Path, string NewName)> Renamed => renamed;
        public int Times { get; set; }
        public void Settle() => AppThread.Until(() => window.Updated.IsCompleted, "The names were not made.");
        public string[] Names => [.. window.Preview.Select(one => one.NewName)];
    }

    private static void With(int count, Action<Asked> test) => AppThread.Run(() =>
    {
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        using var files = new MadeUpFiles();
        string folder = files.PathOf("Holiday");
        Directory.CreateDirectory(folder);
        var items = new List<Item>();
        for (int i = 1; i <= count; i++)
        {
            string path = Path.Combine(folder, $"IMG_{i:000}.jpg");
            File.WriteAllText(path, "x");
            items.Add(new Item(folder, Folder.Get(path)!.Value));
        }

        var renamed = new List<(string, string)>();
        Asked? asked = null;
        var window = new RenameManyWindow(items, names => { renamed.AddRange(names); asked!.Times++; });
        asked = new Asked(files, window, renamed);
        window.Show();
        AppThread.Settle();
        asked.Settle();
        try
        {
            test(asked);
        }
        finally
        {
            window.Close();
            AppThread.Settle();
        }
    });

    [Fact]
    public void TypingANameAndEnterIsAll() => With(12, asked =>
    {
        // Straight into the window, as somebody does after F2: the box for it has the keyboard.
        AppThread.Type(asked.Window, "Holiday");
        AppThread.Until(() => asked.Window.NameBox.Text == "Holiday", "What was typed went somewhere else.");
        AppThread.Press(asked.Window, "Enter");
        AppThread.Until(() => asked.Times > 0, "Enter did nothing.");
        AppThread.Wait(100);
        Assert.Equal(1, asked.Times);
        Assert.Equal(Enumerable.Range(1, 12).Select(i => ($"IMG_{i:000}.jpg", $"Holiday {i:00}.jpg")), asked.Renamed.Select(one => (Path.GetFileName(one.Path), one.NewName)));
        Assert.False(asked.Window.IsVisible);
    });

    [Fact]
    public void ANameCanBeTypedWithItsEnding() => With(2, asked =>
    {
        foreach (string typed in (string[])["Holiday", " Holiday ", "Holiday.jpg", "Holiday.JPG"])
        {
            asked.Window.NameBox.Text = typed;
            asked.Settle();
            Assert.Equal(["Holiday 1.jpg", "Holiday 2.jpg"], asked.Names);
        }

        asked.Window.NameBox.Text = "Dr. Holiday 2.5";
        asked.Settle();
        Assert.Equal("Dr. Holiday 2.5 1.jpg", asked.Names[0]);
        Assert.Equal(CopyAsCommand.RenameMany(["a"], new RenameRules { Before = "Dr. Holiday 2.5", Number = true, DropOldName = true }), CopyAsCommand.RenameMany(["a"], asked.Window.Rules));
    });

    [Fact]
    public void EnterWorksFromEveryBox() => With(3, asked =>
    {
        asked.Window.Set("IMG", "Lake", number: false);
        AppThread.Until(() => asked.Window.FindBox.IsKeyboardFocusWithin, "The first of the other ways does not have the keyboard.");
        asked.Window.NumberBox.IsChecked = true;
        Assert.True(asked.Window.NumberBox.Focus());
        AppThread.Press(asked.Window, "Enter");
        AppThread.Until(() => asked.Times == 1, "Enter on a box did nothing.");
        Assert.Equal("Lake_001.jpg", asked.Renamed[0].NewName[..8] + ".jpg");
    });

    [Fact]
    public void EnterWaitsForNamesThatWork() => With(2, asked =>
    {
        AppThread.Press(asked.Window, "Enter"); // nothing is typed yet
        File.WriteAllText(asked.Files.PathOf("Holiday/Lake 2.jpg"), "another one");
        asked.Window.NameBox.Text = "Lake";
        asked.Settle();
        Assert.False(asked.Window.CanRename);
        AppThread.Press(asked.Window, "Enter");
        AppThread.Wait(50);
        Assert.Equal((0, true), (asked.Times, asked.Window.IsVisible));
        AppThread.Press(asked.Window, "Escape");
        Assert.Equal((0, false), (asked.Times, asked.Window.IsVisible));
    });

    [Fact]
    public void WithoutANewNameTheOldChoicesAreBack() => With(2, asked =>
    {
        asked.Window.Set("IMG", "Lake", number: false);
        asked.Window.NameBox.Text = "Holiday";
        asked.Settle();
        Assert.Equal("Holiday 1.jpg", asked.Names[0]);
        Assert.Equal((true, false), (asked.Window.NumberBox.IsChecked, asked.Window.NumberBox.IsEnabled));
        asked.Window.NameBox.Text = "";
        asked.Settle();
        Assert.Equal("Lake_001.jpg", asked.Names[0]);
        Assert.Equal((false, true), (asked.Window.NumberBox.IsChecked, asked.Window.NumberBox.IsEnabled));
    });
}
