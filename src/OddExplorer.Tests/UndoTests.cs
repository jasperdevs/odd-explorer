using OddExplorer.Explorer;
using OddExplorer.Files;
using OddExplorer.Services;
using Xunit;

namespace OddExplorer.Tests;

/// <summary>Undo takes back what somebody means, says what it was, and nothing says "done" that was not done.</summary>
public class UndoTests
{
    private static void With(string folder, Action<ExplorerWindow, MadeUpFiles> test) => AppThread.Run(() =>
    {
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        using var files = new MadeUpFiles();
        var window = new ExplorerWindow(files.Space, [Location.Folder(files.PathOf(folder))]);
        window.Show();
        try
        {
            AppThread.Until(() => window.Active.Items.Count > 0 && !window.Active.IsLate, "The folder did not come.");
            AppThread.Settle();
            test(window, files);
        }
        finally
        {
            window.Close();
            AppThread.Settle();
        }
    });

    private static void Finished(MadeUpFiles files, int jobs)
    {
        AppThread.Until(() => files.Space.Jobs.All.Count >= jobs && files.Space.Jobs.All.All(job => job.IsFinished), "The job did not end.");
        AppThread.Wait(100);
    }

    private static void Says(ExplorerWindow window, string words)
    {
        for (int i = 0; i < 400 && window.Said != words; i++)
            AppThread.Wait(25);
        Assert.Equal(words, window.Said);
    }

    private static void GoTo(ExplorerWindow window, Location place)
    {
        window.Active.Go(place);
        AppThread.Until(() => !window.Active.IsLate, "It did not open.");
        AppThread.Settle();
    }

    /// <summary>Copies two invoices into the letters, which are open then.</summary>
    private static string[] CopyTwo(ExplorerWindow window, MadeUpFiles files)
    {
        window.Active.Items.Select(window.Active.Items.Items.Where(item => item.Name.StartsWith("Invoice 2026", StringComparison.Ordinal)));
        window.Commands.Copy(cut: false);
        GoTo(window, Location.Folder(files.PathOf("Documents/Letters")));
        window.Commands.Paste();
        Finished(files, 1);
        string[] copies = [files.PathOf("Documents/Letters/Invoice 2026-02 Lindner.txt"), files.PathOf("Documents/Letters/Invoice 2026-03 Lindner.txt")];
        Assert.All(copies, copy => Assert.True(File.Exists(copy)));
        return copies;
    }

    [Fact]
    public void WhenAllWasSkippedNothingWasCopied() => With("Documents/Taxes", (window, files) =>
    {
        string[] copies = CopyTwo(window, files);
        AppThread.Until(() => window.OffersUndo, "Undo is not offered.");
        window.AnswerForTests = question => question.Answer(Choice.Skip);
        window.Commands.Paste();
        Finished(files, 2);
        Says(window, "Nothing was changed");
        Assert.False(window.OffersUndo);
        Assert.All(copies, copy => Assert.True(File.Exists(copy)));
    });

    [Fact]
    public void CancelStopsTheRestToo() => With("Documents/Taxes", (window, files) =>
    {
        CopyTwo(window, files);
        int asked = 0;
        window.AnswerForTests = question =>
        {
            asked++;
            var dialog = new QuestionDialog(question, files.PathOf("Documents/Letters"));
            dialog.Show();
            AppThread.Settle();
            dialog.Close();
        };
        window.Commands.Paste();
        Finished(files, 2);
        Assert.Equal(1, asked);
        Assert.Equal(JobState.Canceled, files.Space.Jobs.All[1].State);
        Says(window, "Stopped");
    });

    [Fact]
    public void WhatHappenedInAnotherFolderIsAskedAbout() => With("Documents/Taxes", (window, files) =>
    {
        string[] copies = CopyTwo(window, files);
        GoTo(window, Location.Folder(files.PathOf("Pictures")));
        window.SaysYes = false;
        window.Commands.Undo();
        AppThread.Wait(200);
        Assert.Single(files.Space.Jobs.All);
        Assert.All(copies, copy => Assert.True(File.Exists(copy)));

        window.SaysYes = true;
        window.Commands.Undo();
        Finished(files, 2);
        Assert.All(copies, copy => Assert.False(File.Exists(copy)));
        Says(window, "Undone: copying 2 files to Letters");
        // It was a slip after all.
        AppThread.Until(() => window.OffersUndo, "Undo is not offered.");
        window.TakeBack();
        Finished(files, 3);
        Assert.All(copies, copy => Assert.True(File.Exists(copy)));
        Says(window, "Done again: copying 2 files to Letters");
    });

    [Theory]
    [InlineData("2 folders", "Documents/Letters", "Pictures")]
    [InlineData("2 items", "Documents/Letters", "Documents/Taxes/*")]
    public void TheSameNumberIsSaidForDoingItAndForUndo(string things, string first, string second) => With("Downloads", (window, files) =>
    {
        string other = second.EndsWith('*') ? Directory.GetFiles(files.PathOf(second[..^2]))[0] : files.PathOf(second);
        window.Follow(files.Space.Jobs.Copy([files.PathOf(first), other], files.PathOf("Music")));
        Finished(files, 1);
        Says(window, $"Copied {things} to Music");
        window.TakeBack();
        Finished(files, 2);
        Says(window, $"Undone: copying {things} to Music");
        window.TakeBack();
        Finished(files, 3);
        Says(window, $"Done again: copying {things} to Music");
    });

    [Fact]
    public void InTheFolderItselfNobodyIsAsked() => With("Documents/Taxes", (window, files) =>
    {
        string[] copies = CopyTwo(window, files);
        window.SaysYes = false; // would be a No
        window.Commands.Undo();
        Finished(files, 2);
        Assert.All(copies, copy => Assert.False(File.Exists(copy)));
        // Also where the files came from.
        GoTo(window, Location.Folder(files.PathOf("Documents/Taxes")));
        window.Commands.Redo();
        Finished(files, 3);
        Assert.All(copies, copy => Assert.True(File.Exists(copy)));
    });

    [Fact]
    public void TheTrashShowsAtOnceWhatCameBack() => With("Documents/Taxes", (window, files) =>
    {
        var one = window.Active.Items.Items.First(item => !item.IsFolder);
        window.Active.Items.Select([one]);
        window.Commands.Delete();
        Finished(files, 1);
        GoTo(window, Location.Trash);
        AppThread.Until(() => window.Active.Items.Count == 1, "The trash is not shown.");
        Assert.Equal(System.Windows.Visibility.Visible, window.Active.TrashButtons.Visibility);
        Assert.False(window.Active.TrashButtons.PutBack.IsEnabled);
        window.Active.Items.Select([window.Active.Items.Items[0]]);
        Assert.True(window.Active.TrashButtons.PutBack.IsEnabled);
        window.SaysYes = false;
        window.Commands.Undo();
        AppThread.Until(() => window.Active.Items.Count == 0, "It still stands in the trash.");
        Assert.True(File.Exists(one.Path));
        Assert.Equal(System.Windows.Visibility.Collapsed, window.Active.TrashButtons.Visibility);
    });

    [Fact]
    public void AnAddressThatIsNotThereCanBeMadeRight() => With("Documents/Taxes", (window, files) =>
    {
        string typed = files.PathOf("Documents/Taxs");
        window.Address.StartTyping(typed);
        window.Address.Enter(typed);
        AppThread.Until(() => window.Said.Length > 0, "Nothing is said.");
        Says(window, $"There is no {typed}");
        Assert.True(window.Address.IsTyping);
        Assert.True(Finder.Same(files.PathOf("Documents/Taxes"), window.Active.Folder!));
        Assert.True(window.Active.Items.Count > 0);
    });

    /// <summary>Nobody has to close the window for that: the computer can stop before.</summary>
    [Fact]
    public void OpenTabsAreRememberedAtOnce() => With("Documents/Taxes", (window, files) =>
    {
        GoTo(window, Location.Folder(files.PathOf("Pictures")));
        window.AddTab(Location.Folder(files.PathOf("Music")));
        AppThread.Settle();
        Assert.Equal([Location.Folder(files.PathOf("Pictures")).Saved, Location.Folder(files.PathOf("Music")).Saved], files.Space.Explorer.Tabs.Select(tab => tab.Left));
        Assert.Equal(1, files.Space.Explorer.CurrentTab);
    });

    [Fact]
    public void ANarrowSearchBoxHasNoCutWords() => With("Documents/Taxes", (window, files) =>
    {
        window.Width = 1400;
        AppThread.Settle();
        Assert.Equal("Search in Taxes", window.SearchHint);
        window.Width = window.MinWidth;
        AppThread.Settle();
        Assert.Equal("Search", window.SearchHint);
    });

    [Fact]
    public void OfferedFoldersStandInTheMiddleOfTheirLine() => With("Documents/Taxes", (window, files) =>
    {
        window.Address.StartTyping("");
        foreach (string typed in (string[])["Documents/", "Documents/T"])
        {
            window.Address.TypeForTests(files.PathOf(typed));
            AppThread.Wait(400);
        }

        var line = Assert.Single(window.Address.Offered);
        var name = (System.Windows.FrameworkElement)line.Child;
        var at = name.TranslatePoint(new System.Windows.Point(0, 0), line);
        Assert.Equal((10.0, 6.0), (Math.Round(at.X), Math.Round(at.Y)));
    });

    [Fact]
    public void AfterARefusedNameTheOldOneStandsThere() => With("Documents/Taxes", (window, files) =>
    {
        var items = window.Active.Items;
        var (first, second) = (items.Items.First(item => item.Name.Contains("2026-02", StringComparison.Ordinal)), items.Items.First(item => item.Name.Contains("2026-03", StringComparison.Ordinal)));
        items.StartRename(first);
        items.RenameBox!.Text = second.Name;
        items.EndRename(true);
        AppThread.Until(() => items.IsRenaming, "It cannot be made right.");
        items.EndRename(false);
        AppThread.Settle();
        Assert.Equal(first.Name, items.ShownName(first));
    });

    [Fact]
    public void AFolderMadeForFilesIsTakenBackInOneStep() => With("Documents/Taxes", (window, files) =>
    {
        string made = files.PathOf("Documents/Taxes/New folder");
        string[] names = [.. window.Active.Items.Items.Where(item => item.Name.StartsWith("Invoice 2026", StringComparison.Ordinal)).Select(item => item.Name)];
        window.Active.Items.Select(window.Active.Items.Items.Where(item => names.Contains(item.Name)));
        window.Commands.NewFolder(withChosen: true);
        AppThread.Until(() => names.All(name => File.Exists(Path.Combine(made, name))), "They are not in the new folder.");
        Finished(files, 2);
        window.Active.Items.EndRename(false);
        window.Commands.Undo(isSure: true);
        AppThread.Until(() => !Directory.Exists(made) && names.All(name => File.Exists(files.PathOf("Documents/Taxes/" + name))), "One Undo does not take it back.");
        Finished(files, 4);
        window.Commands.Redo(isSure: true);
        AppThread.Until(() => names.All(name => File.Exists(Path.Combine(made, name))), "One Redo does not do it again.");
        Finished(files, 6);

        // Something else got into it since: that stays, and the folder with it.
        File.WriteAllText(Path.Combine(made, "Mine.txt"), "mine");
        window.Commands.Undo(isSure: true);
        AppThread.Until(() => names.All(name => File.Exists(files.PathOf("Documents/Taxes/" + name))), "They did not come back.");
        Finished(files, 8);
        Assert.Equal("mine", File.ReadAllText(Path.Combine(made, "Mine.txt")));
    });
}
