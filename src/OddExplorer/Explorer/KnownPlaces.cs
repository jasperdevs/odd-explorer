using OddExplorer.Files;

namespace OddExplorer.Explorer;

/// <summary>The drives and folders of this computer. Tests and pictures have a made-up computer instead, so nobody's own is seen.</summary>
internal class KnownPlaces
{
    public static KnownPlaces Current { get; set; } = new();
    public virtual IReadOnlyList<Place> Standard() => Places.Standard();
    /// <summary>The drive that Linux itself is on has no name there.</summary>
    public virtual IReadOnlyList<Drive> Drives() => [.. Places.Drives().Select(drive => drive.Name.Length > 0 ? drive : drive with { Name = Named(drive.Path) })];
    internal static string Named(string path) => path == "/" ? OddExplorer.Services.Words.T("Computer") : path;
    public virtual IReadOnlyList<Place> Cloud() => Places.Cloud();
    public virtual IReadOnlyList<Place> Network() => Places.Network();
}
