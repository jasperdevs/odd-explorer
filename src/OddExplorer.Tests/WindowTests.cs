using System.Windows;
using OddExplorer.UI;
using Xunit;

namespace OddExplorer.Tests;

/// <summary>The search does what the keys say.</summary>
public class WindowTests
{
    private static void WithSearch(Action<SearchWindow, MadeUpFiles> test) => AppThread.Run(() =>
    {
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        using var files = new MadeUpFiles();
        files.Settings.StayOpen = true;
        var window = new SearchWindow(files.Settings, files.Start());
        window.Open();
        try
        {
            test(window, files);
        }
        finally
        {
            window.Close();
            AppThread.Settle();
        }
    });

    [Fact]
    public void FindsWhileTyping() => WithSearch((window, files) =>
    {
        AppThread.Type(window, "sunset");
        AppThread.Until(() => window.List.Current is not null, "Nothing was found.");
        Assert.Equal("Sunset from the boat.png", window.List.Current!.Name);
        window.Box.Text = "invoce"; // a letter is missing
        AppThread.Until(() => window.List.Current?.Name.Contains("nvoice") == true, "A typing mistake finds nothing.");
        window.Box.Text = "请求"; // nothing has these letters
        AppThread.Until(() => window.List.Count == 0, "Something else was found.");
        window.Box.Text = "請求書";
        AppThread.Until(() => window.List.Count == 1, "Japanese was not found.");
    });

    [Fact]
    public void ArrowsMoveAndStopAtTheEnds() => WithSearch((window, files) =>
    {
        window.Box.Text = "invoice";
        AppThread.Until(() => window.List.Count > 3, "Too little was found.");
        AppThread.Press(window, "Up");
        Assert.Equal(0, window.List.CurrentIndex);
        AppThread.Press(window, "Down");
        AppThread.Press(window, "Down");
        Assert.Equal(2, window.List.CurrentIndex);
        for (int i = 0; i < window.List.Count + 3; i++)
            AppThread.Press(window, "Down");
        Assert.Equal(window.List.Count - 1, window.List.CurrentIndex);
    });

    [Fact]
    public void ANewFileAppearsByItself() => WithSearch((window, files) =>
    {
        window.Box.Text = "brandnew";
        AppThread.Until(() => window.List.Count == 0, "It is there too early.");
        File.WriteAllText(files.PathOf("Documents/A brandnew note.txt"), "hello");
        AppThread.Until(() => window.List.Count == 1, "A new file did not appear.");
        File.Delete(files.PathOf("Documents/A brandnew note.txt"));
        AppThread.Until(() => window.List.Count == 0, "A deleted file is still there.");
    });

    [Fact]
    public void EscapeHidesAndTheWordsStay() => WithSearch((window, files) =>
    {
        window.Box.Text = "lake";
        AppThread.Press(window, "Escape");
        Assert.False(window.IsVisible);
        window.Open();
        Assert.True(window.IsVisible);
        Assert.Equal(("lake", 4), (window.Box.Text, window.Box.SelectionLength));
    });

    [Fact]
    public void ThePageHasItsOwnTitle() => AppThread.Run(() =>
    {
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        using var files = new MadeUpFiles();
        var window = (SettingsWindow)Rooms.Open("Settings", files);
        window.OpenPage("Inside");
        AppThread.Settle();
        Assert.Equal("Inside files", window.PageTitleText.Text);
        window.Close();
    });

    [Fact]
    public void SetupEndsWithGetStarted() => AppThread.Run(() =>
    {
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        using var files = new MadeUpFiles();
        var window = (SetupWizard)Rooms.Open("SetupDone", files);
        AppThread.Settle();
        Assert.Equal("Get started", window.NextBtn.Content);
        window.Close();
    });
}
