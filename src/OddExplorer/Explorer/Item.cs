using OddExplorer.Engine;
using OddExplorer.Files;
using EntryFlags = OddExplorer.Files.EntryFlags;

namespace OddExplorer.Explorer;

/// <summary>A file or folder as a view shows it. The same object stays when its file changes, so what is selected stays selected.</summary>
internal sealed class Item(string folder, Entry entry)
{
    private string? _path;

    public Entry Entry { get; private set; } = entry;
    public string Folder { get; private set; } = folder;
    public string Path => _path ??= System.IO.Path.Combine(Folder, Entry.Name);
    public string Name => Entry.Name;

    /// <summary>What stands under the icon when it is not the name of the file: "Local Disk (C:)".</summary>
    public string? Label { get; init; }
    public string ShownName => Label ?? Entry.Name;

    /// <summary>A second line where there is room for one: the free space of a drive.</summary>
    public string? Note { get; init; }
    public double? Full { get; init; }

    /// <summary>Until the icon of the system is there, when it is something else than a folder: a drive.</summary>
    public string? Symbol { get; init; }

    /// <summary>The symbol stays: for Linux a drive is a folder like any other, and has its icon.</summary>
    public bool KeepsSymbol { get; init; }

    public bool IsFolder => (Entry.Flags & EntryFlags.Folder) != 0;

    /// <summary>Opens as a folder. A Mac app is one on the disk, but nobody wants to look inside by accident.</summary>
    public bool Opens => IsFolder && (Entry.Flags & EntryFlags.Package) == 0;
    public bool IsHidden => (Entry.Flags & (EntryFlags.Hidden | EntryFlags.System)) != 0;
    public bool IsLink => (Entry.Flags & EntryFlags.Link) != 0;
    public bool IsOnlineOnly => (Entry.Flags & EntryFlags.OnlineOnly) != 0;
    public DateTime Modified => new(Entry.ModifiedTicksUtc, DateTimeKind.Utc);
    public DateTime Created => new(Entry.CreatedTicksUtc, DateTimeKind.Utc);

    /// <summary>What everything in a folder takes, when the search knows it. Asked for once it can be seen.</summary>
    public long? FolderSize { get; set; }

    /// <summary>What <see cref="ItemFacts"/> found inside. null: nobody asked yet.</summary>
    public Shell.ColumnFacts? Facts { get; set; }

    /// <summary>What <see cref="ItemClouds"/> knows. null: nobody asked yet, or no cloud has it.</summary>
    public Shell.CloudFacts? Cloud { get; set; }
    public long Size => IsFolder ? FolderSize ?? -1 : Entry.Size;

    /// <summary>The letters that the search found.</summary>
    public IReadOnlyList<MatchRange>? Matches { get; init; }

    /// <summary>Lies in the Recycle Bin or the Trash.</summary>
    public TrashedItem? Trashed { get; init; }

    /// <summary>Is in a ZIP file, under this name. Its path leads to nothing on the disk.</summary>
    public (string Zip, string Inside)? InZip { get; init; }

    /// <summary>Is on a phone, or is one. Its path leads to nothing on the disk.</summary>
    public PhonePlace? OnPhone { get; init; }

    /// <summary>Is not where its path says, or nowhere on the disk.</summary>
    public bool IsElsewhere => Trashed is not null || InZip is not null || OnPhone is not null;

    /// <summary>Files that are let go over it are opened with it.</summary>
    public bool IsProgram => !IsElsewhere && Services.Receivers.Is(Entry.Name, IsFolder);

    /// <summary>A ZIP file on the disk: what is let go over it is added to it.</summary>
    public bool TakesFiles => IsZip && InZip is null && OnPhone is null && !IsOnlineOnly;

    /// <summary>A ZIP file to look into.</summary>
    public bool IsZip => !IsFolder && Trashed is null && ZipFolder.IsZip(Name);

    /// <summary>Where its content is now. Something else can be at the old place of what is in the trash.</summary>
    public string ContentPath => Trashed?.Path ?? Path;

    /// <summary>A found file, for what shows files of a folder.</summary>
    public static Item Of(SearchRow row) => new(row.Folder, EntryOf(row)) { Matches = row.NameMatches };

    public static Entry EntryOf(SearchRow row) => new(row.Name, row.IsFolder ? -1 : row.Size, row.ModifiedUtc.Ticks, 0,
        (row.IsFolder ? EntryFlags.Folder : 0) | (row.IsCloudPlaceholder ? EntryFlags.OnlineOnly : 0));

    public string Extension
    {
        get
        {
            int dot = IsFolder ? -1 : Name.LastIndexOf('.');
            return dot > 0 && dot < Name.Length - 1 ? Name[(dot + 1)..] : "";
        }
    }

    public FileKind Kind => IsFolder ? FileKind.Folder : FileKinds.OfName(Name);

    public void Update(Entry entry)
    {
        if ((entry.ModifiedTicksUtc, entry.Size) != (Entry.ModifiedTicksUtc, Entry.Size))
            Facts = null;
        if (entry != Entry)
            Cloud = null;
        Entry = entry;
        _path = null;
    }
}

/// <param name="All">How many there are. With the group closed none of them is shown.</param>
internal sealed record Group(string Title, int First, int Count, int All = 0)
{
    public bool IsClosed => Count == 0 && All > 0;
}

/// <summary>What a view shows, in the order it shows it.</summary>
internal sealed record Arranged(Item[] Items, IReadOnlyList<Group> Groups)
{
    public static readonly Arranged Nothing = new([], []);
}
