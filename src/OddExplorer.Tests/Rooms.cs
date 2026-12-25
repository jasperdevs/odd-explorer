using System.Windows;
using OddExplorer.Engine;
using OddExplorer.Explorer;
using OddExplorer.Files;
using OddExplorer.Services;
using OddExplorer.UI;
using OddSnap.UI;

namespace OddExplorer.Tests;

/// <summary>Every window of the app, open and filled with made-up files, for the pictures of all of them.</summary>
internal static class Rooms
{
    public static readonly string[] All = ["Search", "SearchEmpty", "SearchNothing", "SearchPicture", "SearchFilter", "SearchLarge", "SearchNarrow", "Settings", "SettingsExplorer", "SettingsFolders", "SettingsInside", "SettingsAbout", "SettingsLinks", "Setup", "SetupTry", "SetupTried", "Space", "SpaceFolders", "SpaceDuplicates", "Rename", "Question",
        "Explorer", "ExplorerHome", "ExplorerGrid", "ExplorerList", "ExplorerColumns", "ExplorerSplit", "ExplorerSearch", "ExplorerPreview", "ExplorerPreviewNothing", "ExplorerGroups", "ExplorerTree", "ExplorerNarrow", "ExplorerLarge", "ExplorerEmpty", "ExplorerFilter", "ExplorerBoxes", "ExplorerJobs", "ExplorerFull", "ExplorerPictures", "ExplorerZip", "ExplorerTrash", "QuickPicture", "QuickText", "QuickNothing", "RenameMany", "RenameManyMore", "Exists",
        "Properties", "PropertiesFolder", "PropertiesMany", "PropertiesLink", "PropertiesOthers"];

    private static string MadeZip(MadeUpFiles files)
    {
        string zip = files.PathOf("Documents/Taxes and trip.zip");
        System.IO.Compression.ZipFile.CreateFromDirectory(files.PathOf("Documents/Taxes"), zip);
        using var archive = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Update);
        foreach (string picture in Directory.GetFiles(files.PathOf("Pictures/2026 Lake trip")))
            System.IO.Compression.ZipFileExtensions.CreateEntryFromFile(archive, picture, "Lake trip/" + Path.GetFileName(picture));
        return zip;
    }

    public static Window Open(string name, MadeUpFiles files)
    {
        OddSnap.UI.UiScale.Set(name is "SearchLarge" or "ExplorerLarge" ? 1.4 : Tight ? 2 : 1);
        var finder = files.Start(contents: name.StartsWith("Settings", StringComparison.Ordinal));
        switch (name)
        {
            case "Search" or "SearchEmpty" or "SearchNothing" or "SearchPicture" or "SearchFilter" or "SearchLarge" or "SearchNarrow":
                files.Settings.StayOpen = true;
                var search = new SearchWindow(files.Settings, finder);
                search.Open(name switch { "Search" or "SearchLarge" or "SearchNarrow" => "invoice", "SearchNothing" => "qqxyzzy", "SearchPicture" => "lake", _ => "" });
                if (name == "SearchNarrow")
                    search.Width = search.MinWidth;
                if (name == "SearchFilter")
                    search.Use(new Filters { Kind = FileKind.Picture, Changed = WhenChanged.Month });
                return search;
            case "Settings" or "SettingsExplorer" or "SettingsFolders" or "SettingsInside" or "SettingsAbout" or "SettingsLinks":
                files.Settings.LeftOut = [files.PathOf("Downloads")];
                var settings = new SettingsWindow(files.Service, finder);
                settings.Show();
                AppThread.Settle();
                settings.OpenPage(name == "SettingsLinks" ? "About" : name["Settings".Length..]);
                if (name == "SettingsLinks")
                    settings.ScrollToEnd();
                return settings;
            case "Setup" or "SetupTry" or "SetupTried":
                var setup = new SetupWizard(files.Service, finder);
                setup.Show();
                AppThread.Settle();
                setup.GoTo(name == "Setup" ? 0 : 1);
                if (name == "SetupTried")
                    setup.Tried();
                return setup;
            case "Space" or "SpaceFolders" or "SpaceDuplicates":
                var space = new SpaceWindow(finder, name switch { "SpaceFolders" => SpacePage.Folders, "SpaceDuplicates" => SpacePage.Duplicates, _ => SpacePage.Files });
                space.Show();
                AppThread.Settle();
                if (name == "SpaceDuplicates")
                    _ = space.FindDuplicatesAsync();
                return space;
            case var _ when name.StartsWith("Explorer", StringComparison.Ordinal) || name.StartsWith("Quick", StringComparison.Ordinal):
                return OpenExplorer(name, files);
            case "RenameMany" or "RenameManyMore":
                string folder = files.PathOf("Pictures/2026 Lake trip");
                var many = new RenameManyWindow([.. Directory.GetFiles(folder).Select(path => new Item(folder, Folder.Get(path)!.Value))], _ => { });
                many.Show();
                if (name == "RenameMany")
                    many.NameBox.Text = "Holiday";
                else
                    many.Set("from the", "at the", number: true);
                AppThread.Until(() => many.Updated.IsCompleted, "The names were not made.");
                return many;
            case var _ when name.StartsWith("Properties", StringComparison.Ordinal):
                return MadeUpPermissions.Open(name, files);
            case "Exists":
                Entry there = Folder.Get(files.PathOf("Documents/Taxes/Invoice 2026-02 Lindner.txt"))!.Value;
                var question = new QuestionDialog(new Files.Question(QuestionKind.Exists, there with { Size = 212_400, ModifiedTicksUtc = there.ModifiedTicksUtc + TimeSpan.TicksPerDay * 3 }, files.PathOf("Downloads/x"), there with { Size = 198_100 }, files.PathOf("Documents/Taxes/x"), false, 4), files.PathOf("Documents/Taxes"));
                question.Show();
                AppThread.Settle();
                return question;
            case "Rename":
                var rename = new RenameDialog(files.PathOf("Documents/Taxes/Invoice 2026-03 Lindner.txt"));
                rename.Show();
                AppThread.Settle();
                return rename;
            default:
                var confirm = ThemedConfirmDialog.Create("Delete this?", "Invoice photo.png\n\n" + (Words.OnWindows ? "You can get it back from the Recycle Bin." : "You can get it back from the Trash."), "Delete", "Cancel");
                confirm.Show();
                AppThread.Settle();
                return confirm;
        }
    }

    /// <summary>The hardest case: everything twice as large, in windows as small as they go.</summary>
    public static bool Tight => Environment.GetEnvironmentVariable("ODDEXPLORER_TEST_TIGHT") == "1";

    /// <summary>Pictures for the website have more files in them than a test needs.</summary>
    private static bool IsForSite => Environment.GetEnvironmentVariable("ODDEXPLORER_TEST_GLASS") == "1";

    private static Window OpenExplorer(string name, MadeUpFiles files)
    {
        var space = files.Space;
        space.Explorer.ShowPreview = name is "ExplorerPreview" or "ExplorerPreviewNothing";
        if (name is "ExplorerFull" or "ExplorerPictures" || IsForSite)
        {
            files.AddMore();
            space.Memory.Keep(files.PathOf("Pictures/2026 Lake trip"), new ViewSettings { View = ViewKind.Grid, GridSize = 144 });
        }

        if (name == "ExplorerPictures")
        {
            File.Delete(files.PathOf("Pictures/Invoice photo.png"));
            foreach (string picture in Directory.GetFiles(files.PathOf("Pictures/2026 Lake trip")))
                File.Copy(picture, files.PathOf("Pictures/" + Path.GetFileName(picture)));
            space.Memory.Keep(files.PathOf("Pictures"), new ViewSettings { View = ViewKind.Grid, GridSize = 144 });
        }

        var start = name switch
        {
            "ExplorerHome" => Location.Home,
            "ExplorerGrid" or "ExplorerPreview" or "QuickPicture" => Location.Folder(files.PathOf("Pictures/2026 Lake trip")),
            "ExplorerTree" => Location.Folder(files.PathOf("Projects/weather-station/pictures")),
            "ExplorerList" => Location.Folder(files.Root),
            "ExplorerZip" => Location.Zip(MadeZip(files)),
            "ExplorerTrash" => Location.Trash,
            "ExplorerFull" => Location.Folder(files.PathOf("Documents")),
            "ExplorerPictures" => Location.Folder(files.PathOf("Pictures")),
            "ExplorerGroups" or "ExplorerBoxes" => Location.Folder(files.PathOf("Downloads")),
            "ExplorerEmpty" => Location.Folder(files.PathOf("Desktop")),
            "ExplorerColumns" when IsForSite => Location.Folder(files.PathOf("Documents")),
            _ => Location.Folder(files.PathOf("Documents/Taxes"))
        };
        if (name == "ExplorerList")
            space.Memory.Keep(start.Path, new ViewSettings { View = ViewKind.List });
        if (name == "ExplorerTree")
        {
            Directory.CreateDirectory(start.Path);
            foreach (string picture in Directory.GetFiles(files.PathOf("Pictures/2026 Lake trip")))
                File.Copy(picture, Path.Combine(start.Path, Path.GetFileName(picture)));
            space.Explorer.TreeFollows = true;
            space.Memory.Keep(start.Path, new ViewSettings { Columns = [SortKey.Modified, SortKey.Pixels, SortKey.Kind, SortKey.Size], Sort = SortKey.Pixels, Descending = true });
        }

        if (name == "ExplorerTrash")
            space.Jobs.Delete([files.PathOf("Documents/Taxes/Invoices overview.csv"), files.PathOf("Pictures/Invoice photo.png"), files.PathOf("Documents/Garden")]).Completion.Wait();
        if (name == "ExplorerGrid")
            space.Memory.Keep(start.Path, new ViewSettings { View = ViewKind.Grid, GridSize = 144 });
        if (name == "ExplorerColumns")
            space.Memory.Keep(start.Path, new ViewSettings { View = ViewKind.Columns });
        if (name == "ExplorerBoxes")
            (space.Explorer.ShowCheckBoxes, space.Explorer.SmallRows) = (true, true);
        if (name is "ExplorerGroups" or "ExplorerBoxes")
            space.Memory.Keep(start.Path, new ViewSettings { Group = GroupKey.Kind });
        var window = new ExplorerWindow(space, [start, Location.Folder(files.PathOf(name == "ExplorerPictures" ? "Documents" : "Pictures")), Location.Folder(files.PathOf("Projects/weather-station"))]);
        window.Show();
        if (name == "ExplorerNarrow")
            window.Width = window.MinWidth;
        if (name == "ExplorerSplit")
            window.OpenBeside(Location.Folder(files.PathOf("Downloads")));
        if (name == "ExplorerFull")
            window.OpenBeside(Location.Folder(files.PathOf("Pictures/2026 Lake trip")));
        if (name == "ExplorerSearch")
            window.SearchBox.Text = "invoice";
        if (name != "ExplorerEmpty")
            AppThread.Until(() => window.Active.Items.Count > 0, "The folder stayed empty.");
        AppThread.Settle();
        if (name == "ExplorerFilter")
        {
            window.Active.Narrow();
            window.Active.NarrowBar.Box.Text = "invoice";
            AppThread.Settle();
        }

        if (name == "ExplorerBoxes")
        {
            window.Active.Items.Select(window.Active.Items.Items.TakeLast(2));
            window.Active.Items.Fold(0);
            AppThread.Settle();
        }

        if (name == "ExplorerTree")
            AppThread.Until(() => window.Sidebar.MarkedPath == start.Path && window.Active.Items.Items.All(item => item.Facts is not null), "The open folder is not shown in the tree.");
        if (name is "Explorer" or "ExplorerTrash" or "ExplorerPreview" or "QuickPicture" or "QuickText" or "ExplorerColumns")
            window.Active.Items.Select([window.Active.Items.Items[0]]);
        if (name is "QuickNothing" or "ExplorerPreviewNothing")
        {
            File.WriteAllBytes(Path.Combine(start.Path, "Garden plan.skp"), new byte[2_400_000]);
            AppThread.Until(() => window.Active.Items.Items.Any(item => item.Extension == "skp"), "The new file is not listed.");
            window.Active.Items.Select([window.Active.Items.Items.First(item => item.Extension == "skp")]);
            if (name == "ExplorerPreviewNothing")
                AppThread.Wait(1000); // the system is asked for a picture first
        }

        if (IsForSite && name is ("ExplorerGrid" or "ExplorerColumns"))
            window.Active.Items.Select([window.Active.Items.Items.First(item => name == "ExplorerGrid" ? item.Name.StartsWith("Fog", StringComparison.Ordinal) : item.Name == "Taxes")]);
        if (name == "ExplorerJobs")
        {
            // One that waits half way, and one that did not work.
            using (var large = File.Create(files.PathOf("Videos/Harbour at night.mp4")))
                large.SetLength(48_000_000);
            files.Space.Jobs.Copy([files.PathOf("Documents/Taxes/Not there.pdf")], files.PathOf("Music"));
            // A Mac copies within a drive in no time, and can be done before it is told to wait.
            foreach (string folder in new[] { "Downloads", "Documents", "Pictures", "Music", "Documents/Taxes", "Documents/Letters" })
            {
                var job = files.Space.Jobs.Copy([files.PathOf("Videos/Harbour at night.mp4")], files.PathOf(folder));
                job.Pause();
                AppThread.Until(() => job.State is OddExplorer.Files.JobState.Paused || job.IsFinished, "The copy neither waits nor ends.");
                if (!job.IsFinished)
                    break;
            }

            AppThread.Until(() => window.Jobs.IsVisible && files.Space.Jobs.All[0].IsFinished && window.Jobs.ActualHeight > 170, "The jobs are not shown.");
        }

        if (!name.StartsWith("Quick", StringComparison.Ordinal))
            return window;
        window.ShowQuickPreview();
        AppThread.Until(() => window.Quick!.View.HasContent || window.Quick.View.About.Length > 0, "Nothing was shown.");
        return window.Quick!;
    }
}
