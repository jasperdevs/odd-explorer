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
        Add(Words.T("Drives"), KnownPlaces.Current.Drives().Where(drive => drive.Kind != DriveKind.Network).Select(OfDrive).Concat(KnownPlaces.Current.Phones().Select(OfPhone)));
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

    /// <summary>The same page made again. What did not change stays the same item, and so it stays chosen.</summary>
    public static Arranged Renew(Arranged before, Arranged now)
    {
        var known = new Dictionary<string, Item>();
        foreach (var item in before.Items)
            known.TryAdd(item.Path, item);
        return now with { Items = [.. now.Items.Select(item => known.GetValueOrDefault(item.Path) is { } old && IsSame(old, item) ? old : item)] };

        static bool IsSame(Item one, Item other) => one.Entry == other.Entry && (one.Label, one.Note, one.Symbol) == (other.Label, other.Note, other.Symbol);
    }

    public static bool IsSame(Arranged one, Arranged other) => one.Items.SequenceEqual(other.Items) && one.Groups.SequenceEqual(other.Groups);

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

    /// <summary>A phone has no icon that a path leads to.</summary>
    private static Item OfPhone(Shell.Phone phone) => phone.Folder is { } folder ? Of(folder, Location.NameOf(phone), null, PhonePage.SymbolOf(phone))
        : new Item("phone:", new Entry(phone.Id, -1, 0, 0, EntryFlags.Folder)) { Label = Location.NameOf(phone), Symbol = PhonePage.SymbolOf(phone), KeepsSymbol = true, OnPhone = new PhonePlace(phone.Id, "", null) };

    private static Item Of(string path, string label, string? note, string symbol, bool isPlace = false)
    {
        string bare = System.IO.Path.TrimEndingDirectorySeparator(path);
        string name = System.IO.Path.GetFileName(bare);
        // A drive has no folder that it is in, so its whole path is its name.
        var entry = new Entry(name.Length > 0 ? name : path, -1, 0, 0, EntryFlags.Folder);
        return new Item(name.Length > 0 ? System.IO.Path.GetDirectoryName(bare) ?? "" : "", entry) { Label = label, Note = note, Symbol = symbol, KeepsSymbol = !isPlace && OperatingSystem.IsLinux() };
    }
}
