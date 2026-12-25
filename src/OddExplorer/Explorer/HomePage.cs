using OddExplorer.Files;
using OddExplorer.Services;

namespace OddExplorer.Explorer;

/// <summary>The first page: the folders of this person, the drives with their free space, and what is connected.</summary>
internal static class HomePage
{
    public static readonly ViewSettings View = new() { View = ViewKind.Grid, GridSize = 64, Group = GroupKey.Kind };

    public static Arranged Build(Finder? finder = null)
    {
        var items = new List<Item>();
        var groups = new List<Group>();
        Add(Words.T("Folders"), KnownPlaces.Current.Standard().Where(place => place.Kind != PlaceKind.Trash).Select(place => Of(place.Path, NameOf(place), null, Sidebar.SymbolOf(place.Kind), isPlace: true)));
        Add(Words.T("Drives"), KnownPlaces.Current.Drives().Where(drive => drive.Kind != DriveKind.Network).Select(OfDrive));
        Add(Words.T("Cloud"), KnownPlaces.Current.Cloud().Select(place => Of(place.Path, place.Name, null, "\uE753")));
        Add(Words.T("Network"), KnownPlaces.Current.Network().Select(place => Of(place.Path, place.Name, null, "\uE968")));
        // What a file is called is asked of the list of files, not of the disk: it can be on a drive that sleeps.
        if (finder is not null)
            Add(Words.T("Recent files"), finder.Engine.RecentlyOpened(12).Where(row => !row.IsGone && !row.IsFolder).Select(Item.Of));
        return new Arranged([.. items], groups);

        void Add(string title, IEnumerable<Item> found)
        {
            int first = items.Count;
            items.AddRange(found);
            if (items.Count > first)
                groups.Add(new Group(title, first, items.Count - first));
        }
    }

    public static string NameOf(Place place) => place.Kind switch
    {
        PlaceKind.Home => place.Name,
        PlaceKind.Desktop => Words.T("Desktop"),
        PlaceKind.Documents => Words.T("Documents"),
        PlaceKind.Downloads => Words.T("Downloads"),
        PlaceKind.Pictures => Words.T("Pictures"),
        PlaceKind.Music => Words.T("Music"),
        PlaceKind.Videos => Words.T(OperatingSystem.IsMacOS() ? "Movies" : "Videos"),
        PlaceKind.Trash => Location.TrashName,
        _ => place.Name
    };

    private static Item OfDrive(Drive drive) => Of(drive.Path, drive.Name, drive.IsReady && drive.Total > 0 ? Words.T("{0} free", Words.Size(drive.Free)) : Words.T("Not ready"), Sidebar.SymbolOf(drive));

    private static Item Of(string path, string label, string? note, string symbol, bool isPlace = false)
    {
        string bare = System.IO.Path.TrimEndingDirectorySeparator(path);
        string name = System.IO.Path.GetFileName(bare);
        // A drive has no folder that it is in, so its whole path is its name.
        var entry = new Entry(name.Length > 0 ? name : path, -1, 0, 0, EntryFlags.Folder);
        return new Item(name.Length > 0 ? System.IO.Path.GetDirectoryName(bare) ?? "" : "", entry) { Label = label, Note = note, Symbol = symbol, KeepsSymbol = !isPlace && OperatingSystem.IsLinux() };
    }
}
