namespace OddExplorer.Shell;

/// <summary>A picture: 32 bits, blue green red alpha, premultiplied, top line first, no gaps between lines.</summary>
public sealed record Pixels(int Width, int Height, byte[] Bgra);
