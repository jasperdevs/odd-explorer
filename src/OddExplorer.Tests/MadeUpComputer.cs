using OddExplorer.Explorer;
using OddExplorer.Files;

namespace OddExplorer.Tests;

/// <summary>Drives and places of a computer that does not exist, all inside the made-up folder.</summary>
internal sealed class MadeUpComputer(MadeUpFiles files) : KnownPlaces
{
    public override IReadOnlyList<Place> Standard() =>
    [
        new(PlaceKind.Home, "Ada", files.Root),
        .. new[] { PlaceKind.Desktop, PlaceKind.Documents, PlaceKind.Downloads, PlaceKind.Pictures, PlaceKind.Music, PlaceKind.Videos }.Select(kind => new Place(kind, kind.ToString(), files.PathOf(kind.ToString())))
    ];

    public override IReadOnlyList<Drive> Drives() =>
    [
        new(OddExplorer.Services.Words.OnWindows ? "System (C:)" : OddExplorer.Services.Words.OnMac ? "Macintosh HD" : "System", files.PathOf("Drives/System"), DriveKind.Fixed, 512_000_000_000, 208_000_000_000, true, false, "NTFS"),
        new("Archive", files.PathOf("Drives/Archive"), DriveKind.Fixed, 2_000_000_000_000, 96_000_000_000, true, false, "NTFS"),
        new("Camera card", files.PathOf("Drives/Camera"), DriveKind.Removable, 64_000_000_000, 41_000_000_000, true, true, "exFAT")
    ];

    public override IReadOnlyList<Place> Cloud() => [new(PlaceKind.Cloud, "Nextcloud", files.PathOf("Nextcloud"))];
    public override IReadOnlyList<Place> Network() => [];

    /// <summary>None, unless a test makes one up.</summary>
    public MadeUpPhone? Phone { get; init; }
    public override IReadOnlyList<OddExplorer.Shell.Phone> Phones() => Phone?.Connected() ?? [];
}

/// <summary>A trash in the made-up folder. The one of this computer is only used where a test is told that it may.</summary>
internal sealed class FolderTrash(string folder) : ITrash
{
    private readonly List<TrashedItem> _items = [];

    public TrashedItem? Put(string path)
    {
        if (Folder.Get(path) is not { } entry)
            throw new FileNotFoundException(null, path);
        Directory.CreateDirectory(folder);
        string to = Path.Combine(folder, Guid.NewGuid().ToString("N"));
        Move(path, to);
        var item = new TrashedItem(to, path, DateTime.UtcNow, entry);
        lock (_items)
            _items.Add(item);
        return item;
    }

    public void Restore(TrashedItem item, string to)
    {
        Move(item.Path, to);
        lock (_items)
            _items.RemoveAll(one => one.Path == item.Path);
    }

    private static void Move(string from, string to)
    {
        if (File.Exists(from))
            File.Move(from, to);
        else
            Directory.Move(from, to);
    }

    public IReadOnlyList<TrashedItem> List() { lock (_items) return [.. _items]; }
    public void Remove(TrashedItem item) { lock (_items) _items.RemoveAll(one => one.Path == item.Path); File.Delete(item.Path); }
    public void Empty() { foreach (var item in List()) Remove(item); }
    public bool Works(string path) => true;
}
