using OddExplorer.Files;

namespace OddExplorer.Explorer;

/// <summary>The drives and folders of this computer. Tests and pictures have a made-up computer instead, so nobody's own is seen.</summary>
internal class KnownPlaces
{
    public static KnownPlaces Current { get; set; } = new();
    public virtual IReadOnlyList<Place> Standard() => Places.Standard();
    public virtual IReadOnlyList<Drive> Drives() => Places.Drives();
    public virtual IReadOnlyList<Place> Cloud() => Places.Cloud();
    public virtual IReadOnlyList<Place> Network() => Places.Network();
}
