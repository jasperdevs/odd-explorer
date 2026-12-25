using System.IO;
using System.Windows.Input;
using OddExplorer.Explorer;
using OddExplorer.Services;
using OddExplorer.UI;
using OddSnap.Services;
using Xunit;

namespace OddExplorer.Tests;

/// <summary>What is slow, gone or given up must not keep the window waiting, or leave somebody where they did not want to go.</summary>
public sealed class WaitingTests
{
    private static void With(string folder, Action<ExplorerWindow, MadeUpFiles> test) => AppThread.Run(() =>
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

    /// <summary>Another program has the clipboard open and does not let go of it.</summary>
    private sealed class HeldClipboard : FileClipboard
    {
        public TaskCompletionSource Free { get; } = new();
        public override Task Put(IReadOnlyList<string> paths, bool cut) => Free.Task;
        public override (IReadOnlyList<string> Paths, bool Cut)? Get()
        {
            IsBusy = true;
            return null;
        }

        public override void PutText(string text) { }
        public override void Moved() { }
    }

    [Theory, InlineData(true), InlineData(false)]
    public void AHeldClipboardKeepsNobodyWaitingAndNothingIsSaidToBeCopiedBefore(bool works) => With("Documents/Taxes", (window, files) =>
    {
        var held = new HeldClipboard();
        FileClipboard.Current = held;
        window.Active.Items.Select([window.Active.Items.Items.First(item => !item.IsFolder)]);
        long began = Environment.TickCount64;
        window.Commands.Copy(cut: false);
        Assert.InRange(Environment.TickCount64 - began, 0, 500);
        Assert.Equal("", window.Said);
        window.Commands.Paste();
        Assert.Contains("busy", window.Said, StringComparison.Ordinal);
        if (works)
            held.Free.SetResult();
        else
            held.Free.SetException(new IOException("It is held for good."));
        AppThread.Until(() => window.Said.Contains(works ? "is copied when you paste it" : "held for good", StringComparison.Ordinal), "Nobody said how it ended.");
    });

    [Fact]
    public void ADragThatIsGivenUpGoesBackToWhereItBegan() => With("Documents", (window, files) =>
    {
        var pane = window.Active;
        var from = pane.Place;
        pane.DragBeganHere();
        pane.Go(Location.Folder(files.PathOf("Pictures"))); // held over it, so it opened
        pane.Go(Location.Folder(files.PathOf("Pictures/2026 Lake trip")));
        window.AddTab(Location.Folder(files.PathOf("Music")));
        pane.GoBackAfterDrag();
        AppThread.Until(() => window.Active == pane && pane.Place == from && !pane.IsLate, "It stays where nobody wanted to go.");
        // Without a drag nothing happens.
        pane.Go(Location.Folder(files.PathOf("Pictures")));
        pane.GoBackAfterDrag();
        Assert.Equal(files.PathOf("Pictures"), pane.Folder);
    });

    [Fact]
    public void ColumnsSayHowManyThereAreAndKeepWhatIsChosen() => With("Documents/Taxes", (window, files) =>
    {
        var pane = window.Active;
        string name = pane.Items.Items.First(item => !item.IsFolder).Name;
        pane.Items.Select([pane.Items.Items.First(item => item.Name == name)]);
        pane.Use(pane.View with { View = ViewKind.Columns });
        AppThread.Until(() => pane.Items.Chosen.Count == 1 && pane.Items.Chosen.First().Name == name, "What was chosen is not chosen in columns.");
        pane.Go(Location.Folder(files.PathOf("Documents/Letters")));
        AppThread.Until(() => window.Status.StartsWith("One item", StringComparison.Ordinal), "The number of files is wrong: " + window.Status);
    });

    [Theory, InlineData("downloads", "Downloads"), InlineData("Pictures", "Pictures"), InlineData("Archive", "Drives/Archive"), InlineData("recycle bin", null), InlineData("Trash", null)]
    public void PlacesCanBeTypedByTheirNames(string typed, string? folder) => With("Music", (window, files) =>
    {
        AppThread.Until(() => Location.Drives.Count > 0, "The drives are not known.");
        window.Address.Enter(typed);
        AppThread.Until(() => folder is null ? window.Active.Place == Location.Trash : window.Active.Folder == files.PathOf(folder), "It went to " + window.Active.Place);
    });

    /// <summary>The small pictures of the size before were made last, and stayed.</summary>
    [Fact]
    public void AfterZoomingAllPicturesHaveTheNewSize() => With("Pictures/2026 Lake trip", (window, files) =>
    {
        string one = Directory.GetFiles(files.PathOf("Pictures/2026 Lake trip"), "*.png")[0];
        string folder = files.PathOf("Many");
        Directory.CreateDirectory(folder);
        for (int i = 0; i < 30; i++)
            File.Copy(one, Path.Combine(folder, $"Photo {i:00}.png"));
        var pane = window.Active;
        pane.Go(Location.Folder(folder));
        AppThread.Until(() => pane.Items.Count == 30, "The pictures are not there.");
        foreach (int size in (int[])[96, 144, 208])
        {
            pane.Use(pane.View with { View = ViewKind.Grid, GridSize = size });
            AppThread.Settle();
        }

        AppThread.Until(() => ItemPictures.Shared.IsIdle, "The pictures do not come.");
        AppThread.Settle();
        var widths = pane.Items.Cells.Select(cell => cell.WidthOfPicture).Distinct().ToList();
        Assert.True(widths.Count == 1 && widths[0] >= 200, "They are of different sizes: " + string.Join(", ", widths));
    });

    [Fact]
    public void SavingTheSettingsDoesNotWaitForTheDisk()
    {
        string folder = Directory.CreateTempSubdirectory("oddexplorer-settings-").FullName;
        try
        {
            using var service = new SettingsService(Path.Combine(folder, "settings.json"));
            service.Load();
            service.Save();
            service.Flush();
            // Somebody has the turn, so writing waits. The window goes on saving meanwhile.
            using (var turn = new FileStream(Path.Combine(folder, "settings.json.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                service.Settings.StayOpen = !service.Settings.StayOpen;
                service.Save();
                var writing = Task.Run(service.Flush);
                Thread.Sleep(100);
                long began = Environment.TickCount64;
                service.Save();
                Assert.InRange(Environment.TickCount64 - began, 0, 300);
                turn.Dispose();
                Assert.True(writing.Wait(TimeSpan.FromSeconds(20)));
            }

            service.Flush();
            using var again = new SettingsService(Path.Combine(folder, "settings.json"));
            again.Load();
            Assert.Equal(service.Settings.StayOpen, again.Settings.StayOpen);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
