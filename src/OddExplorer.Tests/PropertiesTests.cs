using System.Windows.Controls;
using OddExplorer.Explorer;
using OddExplorer.Shell;
using Xunit;
using ComboBox = System.Windows.Controls.ComboBox;

namespace OddExplorer.Tests;

/// <summary>Permissions that are only in memory, for files that are there: this runs on Windows too, which has none like them.</summary>
internal sealed class MadeUpPermissions : IUnixFiles, IDisposable
{
    public const uint Me = 1000, Root = 0, SomebodyElse = 1001;
    private readonly IUnixFiles? _before = Permissions.Files;
    private readonly bool _wasUsed = PropertiesWindow.IsUsed;
    private readonly Lock _gate = new();
    public Dictionary<string, UnixFileMode> Modes { get; } = [];
    public Dictionary<string, uint> Owners { get; } = [];
    public HashSet<string> Links { get; } = [];
    public PermissionProblem? Fails { get; set; }

    /// <summary>Those that were set, in this order.</summary>
    public List<string> Set { get; } = [];

    public MadeUpPermissions() => (Permissions.Files, PropertiesWindow.IsUsed) = (this, true);
    public void Dispose()
    {
        (Permissions.Files, PropertiesWindow.IsUsed) = (_before, _wasUsed);
        // Windows can't take away a folder with such a link in it.
        foreach (string link in Links.Where(Directory.Exists))
            Directory.Delete(link);
    }

    public static UnixFileMode Mode(string octal) => (UnixFileMode)Convert.ToInt32(octal, 8);
    public string this[string path] { get => Convert.ToString((int)Read(path)!.Mode, 8); set { lock (_gate) Modes[path] = Mode(value); } }

    public UnixFile? Read(string path)
    {
        bool isFolder = Directory.Exists(path);
        if (!isFolder && !File.Exists(path))
            return null;
        long size = isFolder ? 0 : new FileInfo(path).Length;
        lock (_gate)
            return new UnixFile(Modes.GetValueOrDefault(path, Mode(isFolder ? "755" : "644")), isFolder && !Links.Contains(path), Links.Contains(path), size)
            {
                Owner = Owners.GetValueOrDefault(path, Me), Group = Me, OnDisk = (size + 4095) / 4096 * 4096,
                CreatedUtc = new DateTime(2026, 2, 3, 9, 41, 0, DateTimeKind.Utc), OpenedUtc = new DateTime(2026, 4, 5, 18, 2, 0, DateTimeKind.Utc),
            };
    }

    public string OwnerName(uint id) => id switch { Root => "root", Me => "ada", _ => "benjamin" };
    public string GroupName(uint id) => id == Me ? "ada" : "users";
    public PermissionProblem? WhyNot(UnixFile file) => file.Owner == Me ? null : PermissionProblem.NotOwner;

    PermissionProblem? IUnixFiles.Set(string path, UnixFileMode mode)
    {
        if (Fails is { } problem)
            return problem;
        lock (_gate)
        {
            Modes[path] = mode;
            Set.Add(path);
        }

        return null;
    }

    /// <summary>A link to a folder, as anybody may make one on Windows too.</summary>
    public string LinkTo(string folder, string link)
    {
        if (OperatingSystem.IsWindows())
        {
            using var made = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{folder}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
            made.StandardOutput.ReadToEnd();
            made.WaitForExit();
        }
        else
        {
            Directory.CreateSymbolicLink(link, folder);
        }

        Links.Add(link);
        return link;
    }

    /// <summary>For the pictures of all windows.</summary>
    public static PropertiesWindow Open(string name, MadeUpFiles files)
    {
        var made = new MadeUpPermissions();
        string taxes = files.PathOf("Documents/Taxes"), invoice = files.PathOf("Documents/Taxes/Invoice 2026-03 Lindner.txt"), script = files.PathOf("Projects/weather-station/src/main.py");
        string longName = files.PathOf("Documents/Taxes/A letter with a name that goes on for much longer than anybody would ever want it to, second version.txt");
        if (name == "PropertiesOthers")
            File.WriteAllBytes(longName, new byte[48_213]);
        made.Owners[longName] = SomebodyElse;
        made[script] = "755";
        var window = new PropertiesWindow(name switch
        {
            "PropertiesFolder" => [taxes],
            "PropertiesMany" => [invoice, script, taxes],
            "PropertiesLink" => [made.LinkTo(taxes, files.PathOf("Desktop/Taxes of this year"))],
            "PropertiesOthers" => [longName],
            _ => [files.PathOf("Pictures/2026 Lake trip/Lake in the morning.png")]
        });
        window.Closed += (_, _) => made.Dispose();
        AppThread.Until(() => window.Known.IsCompleted, "What it is was not read.");
        window.Show();
        AppThread.Until(() => window.Counted.IsCompleted, "The folder was not counted.");
        AppThread.Settle();
        return window;
    }
}

/// <summary>The window with everything about a file, and who may do what with it.</summary>
public sealed class PropertiesTests
{
    private static void With(Func<MadeUpFiles, MadeUpPermissions, string[]> paths, Action<MadeUpFiles, MadeUpPermissions, PropertiesWindow> test) => AppThread.Run(() =>
    {
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        using var files = new MadeUpFiles();
        using var made = new MadeUpPermissions();
        var window = new PropertiesWindow(paths(files, made));
        window.Show();
        AppThread.Until(() => window.Known.IsCompleted && window.Counted.IsCompleted, "What it is was not read.");
        AppThread.Settle();
        try
        {
            test(files, made, window);
        }
        finally
        {
            window.Close();
            AppThread.Settle();
        }
    });

    private static string Shown(ComboBox choice) => (string)((ComboBoxItem)choice.SelectedItem!).Content!;
    private static string[] All(ComboBox choice) => [.. choice.Items.Cast<ComboBoxItem>().Select(item => (string)item.Content!)];

    private static void Choose(PropertiesWindow window, Who who, string name)
    {
        var choice = window.ChoiceOf(who);
        choice.SelectedIndex = Array.IndexOf(All(choice), name);
        AppThread.Until(() => window.Changed.IsCompleted, "It was not changed.");
        AppThread.Settle();
    }

    private static void Click(System.Windows.Controls.Primitives.ButtonBase button) => button.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

    private const string Script = "Projects/weather-station/src/main.py", Letter = "Documents/Letters/Letter to the landlord.txt";

    [Fact]
    public void AFileSaysWhatItIs() => With((files, _) => [files.PathOf(Letter)], (files, _, window) =>
    {
        Assert.Contains("Where: " + files.PathOf("Documents/Letters"), window.Facts);
        Assert.Contains("Changed: ", window.Facts);
        Assert.Contains("Created: ", window.Facts);
        Assert.Contains("Last opened: ", window.Facts);
        Assert.Contains("on the disk", window.SizeText);
        Assert.Equal(["ada", "ada", ""], [window.NameOf(Who.Owner), window.NameOf(Who.Group), window.NameOf(Who.Others)]);
        Assert.Equal(["Read and write", "Read only", "Read only"], [Shown(window.ChoiceOf(Who.Owner)), Shown(window.ChoiceOf(Who.Group)), Shown(window.ChoiceOf(Who.Others))]);
        Assert.Equal(["Nothing", "Read only", "Read and write"], All(window.ChoiceOf(Who.Owner)));
        Assert.False(window.RunsBox.IsChecked);
        Assert.False(window.InsideButton.IsVisible);
        Assert.Equal("", window.Said);
    });

    [Fact]
    public void AChoiceIsDoneAtOnceAndLeavesTheRest() => With((files, made) => { made[files.PathOf(Script)] = "6755"; return [files.PathOf(Script)]; }, (files, made, window) =>
    {
        Assert.True(window.RunsBox.IsChecked);
        Choose(window, Who.Others, "Nothing");
        Assert.Equal("6750", made[files.PathOf(Script)]);
        Choose(window, Who.Group, "Read and write");
        Assert.Equal("6770", made[files.PathOf(Script)]);
        Click(window.RunsBox);
        AppThread.Until(() => window.Changed.IsCompleted, "It was not changed.");
        Assert.Equal("6660", made[files.PathOf(Script)]);
        Assert.False(window.RunsBox.IsChecked);
        Assert.Equal("", window.Said);
    });

    [Fact]
    public void WhatDidNotWorkIsSaidAndNotShown() => With((files, _) => [files.PathOf(Letter)], (files, made, window) =>
    {
        made.Fails = PermissionProblem.ReadOnlyDrive;
        Choose(window, Who.Others, "Read and write");
        Assert.Equal("644", made[files.PathOf(Letter)]);
        Assert.Equal("Read only", Shown(window.ChoiceOf(Who.Others)));
        Assert.Contains("can only be read", window.Said);
        made.Fails = null;
        Choose(window, Who.Others, "Read and write");
        Assert.Equal("646", made[files.PathOf(Letter)]);
        Assert.Equal("", window.Said);
    });

    [Fact]
    public void WhatBelongsToSomebodyElseIsOnlyShown() => With((files, made) => { made.Owners[files.PathOf(Letter)] = MadeUpPermissions.SomebodyElse; return [files.PathOf(Letter)]; }, (_, _, window) =>
    {
        Assert.All(Enum.GetValues<Who>(), who => Assert.False(window.ChoiceOf(who).IsEnabled));
        Assert.False(window.RunsBox.IsEnabled);
        Assert.Equal("This belongs to benjamin, so only they can change it.", window.Said);
    });

    [Fact]
    public void ALinkIsNeverChangedThrough() => With((files, made) => [made.LinkTo(files.PathOf("Documents"), files.PathOf("Desktop/Papers"))], (files, made, window) =>
    {
        Assert.Contains("Leads to: " + files.PathOf("Documents"), window.Facts);
        Assert.True(window.OriginalButton!.IsVisible);
        Assert.False(window.InsideButton.IsVisible);
        Assert.True(window.HasRights);
        Assert.False(window.ChoiceOf(Who.Owner).IsVisible);
        Assert.StartsWith("This is a link.", window.Said);
        Assert.Empty(made.Set);
    });

    [Fact]
    public void SeveralShowWhatTheyShare() => With((files, made) => { made[files.PathOf(Script)] = "750"; return [files.PathOf(Script), files.PathOf(Letter)]; }, (files, made, window) =>
    {
        Assert.Contains("Where: " + files.Root, window.Facts);
        Assert.Equal(["Read and write", "Read only", "Different"], [Shown(window.ChoiceOf(Who.Owner)), Shown(window.ChoiceOf(Who.Group)), Shown(window.ChoiceOf(Who.Others))]);
        Assert.EndsWith("(some of them)", (string)window.RunsBox.Content!);
        // Only what is chosen: the group of the script can still run it, and the letter is no program.
        Choose(window, Who.Others, "Read only");
        Assert.Equal(["755", "644"], [made[files.PathOf(Script)], made[files.PathOf(Letter)]]);
        Assert.Equal(["Nothing", "Read only", "Read and write"], All(window.ChoiceOf(Who.Others)));
        Click(window.RunsBox);
        AppThread.Until(() => window.Changed.IsCompleted, "It was not changed.");
        Assert.Equal(["755", "755"], [made[files.PathOf(Script)], made[files.PathOf(Letter)]]);
    });

    [Fact]
    public void AFolderCountsAndGivesItsPermissionsOn() => With((files, made) => { made[files.PathOf(Script)] = "4755"; made[files.PathOf("Projects/weather-station")] = "2750"; return [files.PathOf("Projects/weather-station")]; }, (files, made, window) =>
    {
        Assert.Contains("in 3 files and one folder", window.SizeText);
        Assert.Equal(["Nothing", "Look inside", "Look inside and change"], All(window.ChoiceOf(Who.Owner)));
        Assert.False(window.RunsBox.IsVisible);
        Assert.Equal("Look inside", Shown(window.ChoiceOf(Who.Group)));
        Click(window.InsideButton);
        AppThread.Until(() => window.Changed.IsCompleted, "Nothing inside was changed.");
        Assert.Equal(["2750", "750", "4750", "640"], [made[files.PathOf("Projects/weather-station")], made[files.PathOf("Projects/weather-station/src")], made[files.PathOf(Script)], made[files.PathOf("Projects/weather-station/readme.md")]]);
        Assert.Equal("Everything inside has these permissions now.", window.Said);
        Assert.Equal("644", made[files.PathOf(Letter)]);
    });

    [Fact]
    public void NoAnswerIsNoYes() => With((files, _) => [files.PathOf("Projects")], (_, made, window) =>
    {
        ExplorerWindow.EverybodySaysYes = false;
        Click(window.InsideButton);
        AppThread.Settle();
        Assert.Empty(made.Set);
    });

    [Fact]
    public void WhatIsGoneIsSaid() => With((files, _) => [files.PathOf("Documents/not there.txt")], (_, _, window) => Assert.False(window.HasRights));

    [Fact]
    public void AltEnterOpensItOnceAndEscapeClosesIt() => AppThread.Run(() =>
    {
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        using var files = new MadeUpFiles();
        using var made = new MadeUpPermissions();
        var explorer = Rooms.Open("Explorer", files);
        PropertiesWindow[] Shown() => [.. System.Windows.Application.Current!.Windows.OfType<PropertiesWindow>().Where(window => window.IsVisible)];
        string path = files.PathOf(Letter);
        PropertiesWindow.Open(explorer, [path]);
        PropertiesWindow.Open(explorer, [path]);
        AppThread.Until(() => Shown().Length > 0, "It did not open.");
        AppThread.Wait(600);
        var window = Assert.Single(Shown());
        Assert.Same(explorer, window.Owner);
        PropertiesWindow.Open(explorer, [files.PathOf(Script)]);
        AppThread.Until(() => Shown().Length == 2, "The second did not open.");
        AppThread.Press(window, "Escape");
        Assert.Single(Shown());
        explorer.Close();
        AppThread.Settle();
        Assert.Empty(Shown());
    });
}
