using System.Reflection;
using Odd.Commands;
using OddExplorer.Files;

namespace OddExplorer.Commands;

/// <summary>The command "oddexplorer": everything that the window does, for scripts and for people who like to type.</summary>
public static class ExplorerCommands
{
    public static CommandLine Program => For(Home.Usual());

    internal static CommandLine For(Home home)
    {
        var files = new FileCommands(home);
        var pictures = new PictureCommands(home);
        var clouds = new CloudCommands(home);
        var zips = new ZipCommands(home);
        var phones = new PhoneCommands(home);
        var find = new FindCommands(home, files);
        var settings = new SettingCommands(home, find);
        var app = new AppCommands(home);
        return new CommandLine("oddexplorer", "finds, copies, renames, and deletes files, and looks after them.",
            find.Search, find.List, find.Recent,
            files.Copy, files.Move, files.Duplicate, files.Rename, files.RenameMany, files.NewFolder, files.NewFile, files.Link, files.Delete, zips.Pack, zips.Extract, pictures.Rotate, pictures.Print, pictures.Background, clouds.KeepHere, clouds.FreeUp,
            files.Trash, files.PutBack, files.EmptyTrash, files.Undo, files.Redo, files.Unfinished,
            find.Sizes, find.Largest, find.Duplicates, find.Compare, find.Facts, find.Text, find.Places, find.Eject, phones.Phone,
            app.Open, app.Quit, settings.Index, settings.Folders, settings.LeftOut, settings.InsideFiles, settings.FavoriteFolders, settings.Settings, app.Update, app.News, app.About)
        {
            Version = typeof(ExplorerCommands).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0],
            Explain = Explain,
        };
    }

    private static string? Explain(Exception problem) => problem switch
    {
        NothingFound => problem.Message,
        FolderException folder => $"{folder.Path}: {Say.Why(folder).Message}",
        _ => null,
    };
}
