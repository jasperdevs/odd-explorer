using OddExplorer.Files;
using OddSnap.Services;

namespace OddExplorer.Commands;

/// <summary>Where OddExplorer keeps its things, and what it works with. Tests make one of their own, so nothing of anybody is read.</summary>
internal sealed record Home(string Data, string Index)
{
    public const string Variable = "ODDEXPLORER_DATA";

    /// <summary>Null: the one of the system.</summary>
    public ITrash? Trash { get; init; }

    /// <summary>Another place than the usual one, which the app has to be told when it is started.</summary>
    public bool IsOther { get; init; }

    /// <summary>The program with the windows. Null: beside this one.</summary>
    public string? App { get; init; }

    /// <summary>For tests, which open no window and ask nobody in the internet.</summary>
    public Action<string, IReadOnlyList<string>>? Starts { get; init; }
    public Action<string>? Opens { get; init; }
    public Func<IReadOnlyList<string>, bool>? Prints { get; init; }
    public Func<string, bool>? SetsBackground { get; init; }

    /// <summary>A made-up cloud, for tests.</summary>
    public (Func<string, Shell.CloudFacts?> Look, Func<string, bool?, bool> Act)? Cloud { get; init; }

    /// <summary>A made-up phone, for tests.</summary>
    public Shell.Phones? Phones { get; init; }
    public HttpMessageHandler? Web { get; init; }

    /// <summary>When the list of the files was saved. Null: there is none.</summary>
    public DateTime? Saved => File.GetLastWriteTimeUtc(Path.Combine(Index, "index.odx")) is { Year: > 1971 } time ? time : null;

    public string Settings => Path.Combine(Data, "settings.json");
    public string Journal => Path.Combine(Data, "journal");
    public string Logs => Path.Combine(Data, "logs");
    public string Views => Path.Combine(Data, "folders.json");

    public static Home In(string folder) => new(Path.GetFullPath(folder), Path.Combine(Path.GetFullPath(folder), "index")) { IsOther = true };

    /// <summary>The same rule as AppStoragePaths in the app.</summary>
    public static Home Usual()
    {
        if (Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } folder)
            return In(folder);
        // A portable copy runs from <folder>\current, and this program from <folder>\current\command.
        if (OperatingSystem.IsWindows() && Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..")) is var root
            && (File.Exists(Path.Combine(root, ".portable")) || Directory.Exists(Path.Combine(root, "OddExplorer Data"))))
            return new(Path.Combine(root, "OddExplorer Data"), Path.Combine(root, "OddExplorer Data", "index"));
        return new(Path.Combine(Folder(Environment.SpecialFolder.ApplicationData), "OddExplorer"), Path.Combine(Folder(Environment.SpecialFolder.LocalApplicationData), "OddExplorer", "index"));
    }

    private static string Folder(Environment.SpecialFolder which) => Environment.GetFolderPath(which, Environment.SpecialFolderOption.DoNotVerify);

    public FileJobs Jobs() => new(new FileJobsOptions { JournalFolder = Journal, Trash = Trash ?? Files.Trash.System });

    /// <summary>The settings as they are saved.</summary>
    /// <param name="toChange">Others who want to change them wait until this one is disposed of.</param>
    public SettingsService ReadSettings(bool toChange = false)
    {
        var service = new SettingsService(Settings);
        if (toChange)
            service.TakeTurn();
        service.Load();
        return service;
    }
}
