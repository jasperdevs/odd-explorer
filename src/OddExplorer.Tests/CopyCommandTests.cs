using System.Windows;
using OddExplorer.Explorer;
using OddExplorer.Files;
using OddExplorer.Services;
using Xunit;

namespace OddExplorer.Tests;

/// <summary>"Copy as command". What the lines do is tested with the commands themselves, in OddExplorer.Commands.Tests.</summary>
public sealed class CopyCommandTests
{
    [Fact]
    public void AFinishedCopyCanBeCopiedAsACommand() => AppThread.Run(() =>
    {
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        using var files = new MadeUpFiles();
        var window = new ExplorerWindow(files.Space, [Location.Folder(files.PathOf("Documents/Taxes"))]);
        window.Show();
        string from = files.PathOf("Documents/Taxes/Invoice 2026-02 Lindner.txt"), to = files.PathOf("Downloads");
        try
        {
            // A copy from a build folder has no command beside it, so nothing is offered.
            var copy = files.Space.Jobs.Copy([from], to);
            window.Follow(copy);
            AppThread.Until(() => copy.IsFinished && window.OffersUndo, "It was not copied.");
            AppThread.Wait(200);
            Assert.Null(window.CopyCommand);

            window.Say("Done", command: CopyAsCommand.Copy([from], to));
            Assert.Null(window.CopyCommand);
            string command = Path.Combine(Path.GetDirectoryName(Installation.Program)!, "command");
            string program = Path.Combine(command, OperatingSystem.IsWindows() ? "oddexplorer.exe" : "oddexplorer");
            Directory.CreateDirectory(command);
            File.WriteAllText(program, "");
            try
            {
                var job = files.Space.Jobs.Move([from], files.PathOf("Documents/Letters"));
                window.Follow(job);
                AppThread.Until(() => window.CopyCommand is not null, "The command is not offered.");
                window.CopyCommand!.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.Equal(CopyAsCommand.Move([from], files.PathOf("Documents/Letters")), files.Clipboard.Text);
                Assert.Null(window.CopyCommand);
            }
            finally
            {
                Directory.Delete(command, recursive: true);
            }
        }
        finally
        {
            window.Close();
            AppThread.Settle();
        }
    });

    [Fact]
    public void TheRulesForManyNamesCanBeCopiedAsACommand() => AppThread.Run(() =>
    {
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        using var files = new MadeUpFiles();
        string folder = files.PathOf("Pictures/2026 Lake trip");
        var items = Directory.GetFiles(folder).Select(path => new Item(folder, Folder.Get(path)!.Value)).ToList();
        var window = new RenameManyWindow(items, _ => Assert.Fail("Copying the command renamed the files."));
        window.Show();
        window.Set("from the", "at the", number: true);
        AppThread.Until(() => window.Updated.IsCompleted, "The names were not made.");
        window.CopyCommand();
        Assert.Equal(CopyAsCommand.RenameMany(items.Select(item => item.Path), window.Rules), files.Clipboard.Text);
        Assert.Contains("--number", files.Clipboard.Text);
        window.Close();
        AppThread.Settle();
    });
}
