namespace OddExplorer.Engine;

/// <summary>Files in the data folder hold the names of all of someone's files: user-only, and never half written.</summary>
internal static class SafeFile
{
    public static void CreateUserOnlyFolder(string folder)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(folder); // under the user's profile: its rights come from there
            return;
        }
        const UnixFileMode OnlyMe = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        if (!Directory.Exists(folder))
        {
            Directory.CreateDirectory(folder, OnlyMe);
            return;
        }
        // Made earlier by someone else (the app, an older version) and open to others: close it, if it is ours
        // to close. Only when it clearly is the data folder: empty, or with our files in it.
        try
        {
            UnixFileMode mode = File.GetUnixFileMode(folder);
            if ((mode & ~OnlyMe) == 0) return;
            bool ours = File.Exists(Path.Combine(folder, "engine.json")) || File.Exists(Path.Combine(folder, "index.odx")) ||
                        !Directory.EnumerateFileSystemEntries(folder).Any();
            if (ours) File.SetUnixFileMode(folder, OnlyMe);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static FileStream CreateUserOnly(string path)
    {
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None, BufferSize = 0 };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(path, options);
    }

    /// <summary>Writes beside the target, flushes to the disk, then moves into place: a crash leaves the old file or the new one.</summary>
    public static void WriteAtomic(string path, Action<Stream> write)
    {
        string temp = path + ".tmp";
        using (FileStream stream = Patiently(() => CreateUserOnly(temp)))
        {
            write(stream);
            stream.Flush(true);
        }
        Patiently(() =>
        {
            File.Move(temp, path, true);
            return true;
        });
    }

    public static byte[] Read(string path) => Patiently(() => File.ReadAllBytes(path));

    /// <summary>
    /// On Windows a virus scanner opens a file that was just written, and for that moment nobody can replace it. One
    /// of 12,000 settings written right after each other was lost that way. So this tries again for up to 0.6 s.
    /// </summary>
    private static T Patiently<T>(Func<T> work)
    {
        for (int wait = 10; ; wait *= 2)
        {
            try { return work(); }
            catch (Exception e) when (OperatingSystem.IsWindows() && wait < 700 && e is IOException or UnauthorizedAccessException && e is not (FileNotFoundException or DirectoryNotFoundException))
            {
                Thread.Sleep(wait);
            }
        }
    }

    public static void WriteAtomic(string path, byte[] bytes) => WriteAtomic(path, s => s.Write(bytes));
}
