namespace OddExplorer.Files;

/// <param name="Path">Where the content is now, inside the trash.</param>
/// <param name="From">Where it was. null: the system does not tell (Trash on a Mac).</param>
public sealed record TrashedItem(string Path, string? From, DateTime DeletedUtc, Entry Entry);

/// <summary>The Recycle Bin or Trash. Nothing here ever deletes for good, except Remove and Empty.</summary>
public interface ITrash
{
    /// <summary>null: it cannot go to the trash, and is still where it was. Throws when something is wrong with the file itself (in use, no access).</summary>
    TrashedItem? Put(string path);
    /// <summary>Puts it back under the given path. Throws when something is there by now.</summary>
    void Restore(TrashedItem item, string to);
    IReadOnlyList<TrashedItem> List();
    /// <summary>One thing out of the trash, for good.</summary>
    void Remove(TrashedItem item);
    /// <summary>Everything, for good.</summary>
    void Empty();
    /// <summary>false: this drive has no trash, or it is switched off, or this is too large for it.</summary>
    bool Works(string path);
}

public static class Trash
{
    /// <summary>The one of the system.</summary>
    public static ITrash System { get; } = OperatingSystem.IsWindows() ? new RecycleBin() : OperatingSystem.IsMacOS() ? new MacTrash() : new FreedesktopTrash();
}

/// <summary>Makes a shortcut in the style of the system. The default makes .lnk files on Windows and symbolic links elsewhere.</summary>
public interface IShortcuts
{
    /// <summary>What a shortcut's name ends with: ".lnk", or nothing.</summary>
    string Extension { get; }
    /// <summary>The path is free. Throws IOException.</summary>
    void Make(string target, string path);
}
