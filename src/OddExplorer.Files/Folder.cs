using System.Diagnostics;

namespace OddExplorer.Files;

/// <summary>Reads folders. Never opens a file, so nothing is downloaded from a cloud.</summary>
public static class Folder
{
    /// <summary>All entries, in no order: a first small portion quickly, then larger ones. Throws FolderException with a reason.</summary>
    public static void Read(string path, Action<List<Entry>> portion, CancellationToken ct = default)
    {
        path = Paths.Full(path);
        var list = new List<Entry>(256);
        int limit = 200;
        long began = Stopwatch.GetTimestamp();
        try
        {
            Disk.Real.List(path, entry =>
            {
                if (Parts.IsLive(entry.Name)) return;   // our own half copies: they get their real name in a moment
                list.Add(entry);
                if (list.Count < limit && Stopwatch.GetElapsedTime(began).TotalMilliseconds < 50) return;
                if (list.Count < 20) return;
                portion(list);
                limit = 4000;
                list = new List<Entry>(1000);
                began = Stopwatch.GetTimestamp();
            }, ct);
        }
        catch (DiskException e)
        {
            throw new FolderException(Reason(e, path), path, e);
        }
        if (list.Count > 0) portion(list);
    }

    /// <summary>One file or folder, links not followed. null: not there (or it cannot be seen).</summary>
    public static Entry? Get(string path)
    {
        try { return Disk.Real.Get(Paths.Full(path)); }
        catch (DiskException) { return null; }
    }

    /// <summary>null: it exists and may be read. Otherwise why not.</summary>
    public static FolderProblem? Check(string path)
    {
        try { path = Paths.Full(path); }
        catch (ArgumentException) { return FolderProblem.Other; }
        try
        {
            Disk.Real.CheckFolder(path);
            return null;
        }
        catch (DiskException e) { return Reason(e, path); }
    }

    internal static FolderProblem Reason(DiskException e, string path) => e.Kind switch
    {
        ProblemKind.Gone when Disk.Real.IsNetwork(path) && e.Offline => FolderProblem.Offline,
        ProblemKind.Gone => FolderProblem.Gone,
        ProblemKind.NoAccess or ProblemKind.NeedsRights => FolderProblem.NoAccess,
        ProblemKind.DriveGone => e.Offline || Disk.Real.IsNetwork(path) ? FolderProblem.Offline : FolderProblem.NotReady,
        ProblemKind.TooLong => FolderProblem.TooLong,
        ProblemKind.KindDiffers => FolderProblem.NotAFolder,
        _ => FolderProblem.Other,
    };
}
