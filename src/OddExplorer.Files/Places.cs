namespace OddExplorer.Files;

public enum PlaceKind { Home, Desktop, Documents, Downloads, Pictures, Music, Videos, Trash, Cloud, Network }

/// <summary>A folder that people know by name. Name is what the system or the service calls it; the window translates the standard ones by Kind.
/// Path is empty for the Recycle Bin of Windows, which is no folder: ask ITrash.List.</summary>
public sealed record Place(PlaceKind Kind, string Name, string Path);

public enum DriveKind { Fixed, Removable, Network, Optical, Image }

/// <summary>A drive or a mounted volume. Total and Free are -1 when it did not tell in time.</summary>
public sealed record Drive(string Name, string Path, DriveKind Kind, long Total, long Free, bool IsReady, bool CanEject, string Format)
{
    /// <summary>What the system needs to eject it: the device on Linux.</summary>
    internal string? Device { get; init; }
}

/// <summary>The folders and drives for the side bar. Everything comes from the system, nothing is guessed. May take up to two seconds when a
/// network drive does not answer, so not for the window's own thread.</summary>
public static partial class Places
{
    public static IReadOnlyList<Place> Standard() => OperatingSystem.IsWindows() ? WindowsStandard() : OperatingSystem.IsMacOS() ? MacStandard() : LinuxStandard();
    public static IReadOnlyList<Drive> Drives() => OperatingSystem.IsWindows() ? WindowsDrives() : OperatingSystem.IsMacOS() ? MacDrives() : LinuxDrives();
    /// <summary>OneDrive, iCloud Drive, Dropbox, Google Drive, Nextcloud…: only what is really there.</summary>
    public static IReadOnlyList<Place> Cloud()
    {
        var list = new List<Place>();
        foreach (var place in OperatingSystem.IsWindows() ? WindowsCloud() : OperatingSystem.IsMacOS() ? MacCloud() : HomeCloud())
        {
            string path;
            try { path = Paths.Full(place.Path); } catch (ArgumentException) { continue; }
            if (!list.Any(p => Paths.Fold(p.Path) == Paths.Fold(path)) && Folder.Get(path) is { IsFolder: true }) list.Add(place with { Path = path });
        }
        return list;
    }
    /// <summary>Connected shares and mounts.</summary>
    public static IReadOnlyList<Place> Network() => OperatingSystem.IsWindows() ? WindowsNetwork() : OperatingSystem.IsMacOS() ? MacNetwork() : LinuxNetwork();

    /// <summary>What this person can still put into this folder. null: the drive does not tell.</summary>
    public static long? FreeAt(string folder)
    {
        try { return Disk.Real.Facts(folder).Free is >= 0 and < long.MaxValue and var free ? free : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    /// <summary>Makes it safe to take the drive out. false: <paramref name="problem"/> says why, when the system does.</summary>
    public static bool Eject(Drive drive, out string? problem)
    {
        problem = null;
        if (!drive.CanEject) return false;
        string? why = null;
        bool done = FolderWatcher.LetGoFor(drive.Path, () => OperatingSystem.IsWindows() ? WindowsEject(drive, out why) : OperatingSystem.IsMacOS() ? MacEject(drive, out why) : LinuxEject(drive, out why));
        problem = why;
        if (done) Tell();
        return done;
    }

    // ---- A stick was plugged in ----

    private static readonly object Gate = new();
    private static Action? _changed;
    private static IDisposable? _watch;

    /// <summary>A drive came or went. On any thread. Costs next to nothing, and nothing at all while nobody listens.</summary>
    public static event Action? Changed
    {
        add { lock (Gate) { _changed += value; _watch ??= OperatingSystem.IsWindows() ? new DriveLetters() : OperatingSystem.IsMacOS() ? new Volumes() : new MountWait(); } }
        remove { lock (Gate) { _changed -= value; if (_changed == null) { _watch?.Dispose(); _watch = null; } } }
    }

    private static void Tell() => _changed?.Invoke();

    /// <summary>Runs something that can hang on a dead server. After the time it goes on without the answer.</summary>
    private static T Within<T>(int milliseconds, T otherwise, Func<T> work)
    {
        var task = Task.Factory.StartNew(() => { try { return work(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return otherwise; } },
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        return task.Wait(milliseconds) ? task.Result : otherwise;
    }

    private static bool Run(string program, out string? problem, params string[] arguments)
    {
        problem = null;
        try
        {
            var start = new System.Diagnostics.ProcessStartInfo(program) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (string argument in arguments) start.ArgumentList.Add(argument);
            using var process = System.Diagnostics.Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync(); var errors = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(30_000)) { process.Kill(); return false; }
            if (process.ExitCode == 0) return true;
            problem = errors.Result.Trim() is { Length: > 0 } text ? text : output.Result.Trim();
            return false;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { problem = e.Message; return false; }
    }

    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    // ---- Cloud folders that say in their settings where they are, the same on all systems ----

    private static IEnumerable<Place> Dropbox(params string[] files)
    {
        // {"personal": {"path": "/home/ann/Dropbox", …}, "business": {…}}
        foreach (string file in files)
        {
            var found = new List<Place>();
            try
            {
                using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(file));
                foreach (var account in json.RootElement.EnumerateObject())
                    if (account.Value.ValueKind == System.Text.Json.JsonValueKind.Object && account.Value.TryGetProperty("path", out var path) && path.GetString() is { Length: > 0 } text)
                        found.Add(new Place(PlaceKind.Cloud, "Dropbox", text));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException) { }
            foreach (var place in found) yield return place;
        }
    }

    private static IEnumerable<Place> Nextcloud(string file)
    {
        // 0\Folders\1\localPath=C:/Users/Ann/Nextcloud/
        string[] lines = [];
        try { lines = File.ReadAllLines(file); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        foreach (string line in lines)
            if (line.IndexOf("localPath=", StringComparison.Ordinal) is >= 0 and var at) yield return new Place(PlaceKind.Cloud, "Nextcloud", line[(at + 10)..].Trim());
    }
}
