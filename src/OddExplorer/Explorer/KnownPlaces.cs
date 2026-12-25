using OddExplorer.Files;

namespace OddExplorer.Explorer;

/// <summary>The drives and folders of this computer. Tests and pictures have a made-up computer instead, so nobody's own is seen.</summary>
internal class KnownPlaces
{
    public static KnownPlaces Current { get; set; } = new();
    public virtual IReadOnlyList<Place> Standard() => Places.Standard();
    /// <summary>The drive that Linux itself is on has no name there.</summary>
    public virtual IReadOnlyList<Drive> Drives() => [.. Places.Drives().Select(drive => drive with { Name = drive.Name.Length > 0 ? WithLetter(drive.Name, drive.Path) : Named(drive.Path) })];
    /// <summary>People in Windows know their drives by the letter.</summary>
    internal static string WithLetter(string name, string path) => path is [var letter, ':', '\\'] && !name.Contains(letter + ":", StringComparison.OrdinalIgnoreCase) ? $"{name} ({letter}:)" : name;
    internal static string Named(string path) => path == "/" ? OddExplorer.Services.Words.T("Computer") : path;
    public virtual IReadOnlyList<Place> Cloud() => Places.Cloud();
    /// <summary>Linux has phones among the shares.</summary>
    public virtual IReadOnlyList<Place> Network() => [.. Places.Network().Where(place => Shell.Phones.AtFolder(place.Path) is null)];

    /// <summary>Phones and cameras that are no drive.</summary>
    public virtual IReadOnlyList<Shell.Phone> Phones() => Shell.Phones.Current.Connected();

    /// <summary>The folders in a folder, in no order. Takes as long as the drive or the server does. Throws <see cref="FolderException"/>.</summary>
    public virtual List<Entry> Folders(string path)
    {
        if (Folder.Check(path) is { } problem)
            throw new FolderException(problem, path);
        var found = new List<Entry>();
        Folder.Read(path, portion => found.AddRange(portion.Where(entry => entry.IsFolder && (entry.Flags & EntryFlags.Package) == 0)));
        return found;
    }

    /// <summary>False with what the system says, or with null when files are open there.</summary>
    public virtual (bool Works, string? Problem) Disconnect(Place place) => (Places.Disconnect(place, out string? problem), problem);
}
