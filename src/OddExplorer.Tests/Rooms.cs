using System.Windows;
using OddExplorer.Engine;
using OddExplorer.UI;
using OddSnap.UI;

namespace OddExplorer.Tests;

/// <summary>Every window of the app, open and filled with made-up files, for the pictures of all of them.</summary>
internal static class Rooms
{
    public static readonly string[] All = ["Search", "SearchEmpty", "SearchNothing", "SearchPicture", "SearchFilter", "SearchLarge", "SearchNarrow", "Settings", "SettingsFolders", "SettingsInside", "SettingsAbout", "Setup", "SetupFiles", "SetupDone", "Space", "SpaceFolders", "SpaceDuplicates", "Rename", "Question"];

    public static Window Open(string name, MadeUpFiles files)
    {
        OddSnap.UI.UiScale.Set(name == "SearchLarge" ? 1.4 : 1);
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
            case "Settings" or "SettingsFolders" or "SettingsInside" or "SettingsAbout":
                files.Settings.LeftOut = [files.PathOf("Downloads")];
                var settings = new SettingsWindow(files.Service, finder);
                settings.Show();
                AppThread.Settle();
                settings.OpenPage(name["Settings".Length..]);
                return settings;
            case "Setup" or "SetupFiles" or "SetupDone":
                var setup = new SetupWizard(files.Service);
                setup.Show();
                AppThread.Settle();
                setup.GoTo(name switch { "SetupFiles" => 1, "SetupDone" => 2, _ => 0 });
                return setup;
            case "Space" or "SpaceFolders" or "SpaceDuplicates":
                var space = new SpaceWindow(finder, name switch { "SpaceFolders" => SpacePage.Folders, "SpaceDuplicates" => SpacePage.Duplicates, _ => SpacePage.Files });
                space.Show();
                AppThread.Settle();
                if (name == "SpaceDuplicates")
                    _ = space.FindDuplicatesAsync();
                return space;
            case "Rename":
                var rename = new RenameDialog(files.PathOf("Documents/Taxes/Invoice 2026-03 Lindner.txt"));
                rename.Show();
                AppThread.Settle();
                return rename;
            default:
                var question = ThemedConfirmDialog.Create("Delete this?", "Invoice photo.png\n\nYou can get it back from the Recycle Bin.", "Delete", "Cancel");
                question.Show();
                AppThread.Settle();
                return question;
        }
    }
}
