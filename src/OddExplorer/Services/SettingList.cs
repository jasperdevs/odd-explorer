using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using OddExplorer.Explorer;
using OddSnap.Models;
using SortKey = OddExplorer.Explorer.SortKey;

namespace OddExplorer.Services;

/// <summary>One setting by the name that people type.</summary>
/// <param name="Values">What it can be, for the help and for whoever typed something else.</param>
/// <param name="Set">False: it can't be that, and nothing was changed.</param>
internal sealed record Setting(string Name, string About, string Values, Func<AppSettings, string> Get, Func<AppSettings, string, bool> Set);

/// <summary>
/// The settings of the window as words, for the command line. The app and the command both use this list, so that one never
/// knows a setting that the other doesn't.
/// </summary>
internal static class SettingList
{
    private const string OnOff = "on or off";

    public static IReadOnlyList<Setting> All { get; } =
    [
        Switch("start-with-computer", "Starts OddExplorer quietly when you sign in.", s => s.StartWithSystem, (s, on) => s.StartWithSystem = on),
        new("language", "The language of the window.", "auto, or a code such as en", s => s.InterfaceLanguage, (s, value) => value.Length is > 1 and < 20 && value.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') && Do(() => s.InterfaceLanguage = value)),
        new("size", "How large the windows are, in percent.", "80 to 140", s => Math.Round(s.UiScale * 100).ToString(CultureInfo.InvariantCulture),
            (s, value) => int.TryParse(value.TrimEnd('%'), NumberStyles.None, CultureInfo.InvariantCulture, out int percent) && percent is >= 80 and <= 140 && Do(() => s.UiScale = percent / 100.0)),
        Switch("animations", "Windows and lists move and fade.", s => !s.DisableAnimations, (s, on) => s.DisableAnimations = !on),

        new("shortcut", "Opens and closes the search from everywhere.", "off, or keys such as Win+Shift+F", s => Shortcut.Write(s.HotkeyModifiers, s.HotkeyKey),
            (s, value) => Shortcut.Read(value) is { } keys && Do(() => (s.HotkeyModifiers, s.HotkeyKey) = keys)),
        OneOf("enter", "What Enter does with a file in the search.", ["open", "show"], s => (int)s.EnterAction, (s, which) => s.EnterAction = (ResultAction)which),
        Switch("preview", "Shows what is in the selected file, in the search.", s => s.ShowPreview, (s, on) => s.ShowPreview = on),
        Switch("keep-last-search", "The last search is there again next time.", s => s.KeepQuery, (s, on) => s.KeepQuery = on),
        Switch("stay-open", "Keeps the search on the screen when you click somewhere else.", s => s.StayOpen, (s, on) => s.StayOpen = on),
        Switch("learn", "Files you open often or lately come first.", s => s.LearnFromOpened, (s, on) => s.LearnFromOpened = on),

        Switch("hidden-files", "Shows files that are kept out of sight.", s => s.Explorer.ShowHidden, (s, on) => s.Explorer.ShowHidden = on),
        Switch("extensions", "Shows .jpg, .pdf, and so on.", s => s.Explorer.ShowExtensions, (s, on) => s.Explorer.ShowExtensions = on),
        Switch("folders-first", "Folders stand above the files.", s => s.Explorer.FoldersFirst, (s, on) => s.Explorer.FoldersFirst = on),
        Switch("folder-sizes", "Shows how much is in each folder.", s => s.Explorer.ShowFolderSizes, (s, on) => s.Explorer.ShowFolderSizes = on),
        Switch("small-rows", "More files fit on the screen.", s => s.Explorer.SmallRows, (s, on) => s.Explorer.SmallRows = on),
        Switch("check-boxes", "Shows a small box on each file, to choose several without a key.", s => s.Explorer.ShowCheckBoxes, (s, on) => s.Explorer.ShowCheckBoxes = on),
        Switch("one-click", "Opens files and folders with one click.", s => s.Explorer.OpenWithOneClick, (s, on) => s.Explorer.OpenWithOneClick = on),
        Switch("up-with-double-click", "A double click beside the files goes to the folder above.", s => s.Explorer.UpWithDoubleClick, (s, on) => s.Explorer.UpWithDoubleClick = on),
        Switch("sidebar", "Shows favorites and drives at the side.", s => s.Explorer.ShowSidebar, (s, on) => s.Explorer.ShowSidebar = on),
        Switch("tree-follows", "Shows the open folder among the folders at the side.", s => s.Explorer.TreeFollows, (s, on) => s.Explorer.TreeFollows = on),
        Switch("preview-pane", "Shows what is in the selected file, beside a folder.", s => s.Explorer.ShowPreview, (s, on) => s.Explorer.ShowPreview = on),
        OneOf("view", "How folders are shown that nobody changed.", Names<ViewKind>(), s => (int)s.Explorer.Standard.View, (s, which) => s.Explorer.Standard = s.Explorer.Standard with { View = (ViewKind)which }),
        OneOf("sort", "In which order.", ["name", "modified", "size", "kind", "created", "folder", "taken", "length", "pixels", "artist", "title"], s => (int)s.Explorer.Standard.Sort, (s, which) => s.Explorer.Standard = s.Explorer.Standard with { Sort = (SortKey)which }),
        Switch("descending", "Largest, newest, or Z first.", s => s.Explorer.Standard.Descending, (s, on) => s.Explorer.Standard = s.Explorer.Standard with { Descending = on }),
        OneOf("group", "Puts files that belong together under one title.", Names<GroupKey>(), s => (int)s.Explorer.Standard.Group, (s, which) => s.Explorer.Standard = s.Explorer.Standard with { Group = (GroupKey)which }),
        OneOf("picture-size", "How large pictures are in the grid.", [.. ViewSettings.GridSizes.Select(size => size.ToString(CultureInfo.InvariantCulture))],
            s => Math.Max(0, Array.IndexOf(ViewSettings.GridSizes, s.Explorer.Standard.GridSize)), (s, which) => s.Explorer.Standard = s.Explorer.Standard with { GridSize = ViewSettings.GridSizes[which] }),
        new("columns", "What stands behind the name.", "modified,kind,size, and also created, folder, taken, length, pixels, artist and title", s => string.Join(',', s.Explorer.Standard.Columns.Select(column => column.ToString().ToLowerInvariant())), SetColumns),
        Switch("open-last-tabs", "Opens the tabs of last time.", s => s.Explorer.KeepTabs, (s, on) => s.Explorer.KeepTabs = on),
        Switch("check-copies", "Reads copies on another drive back and compares them.", s => s.Explorer.CheckCopies, (s, on) => s.Explorer.CheckCopies = on),
        Switch("ask-before-deleting", "Asks also when it can be undone.", s => s.Explorer.AskBeforeDelete, (s, on) => s.Explorer.AskBeforeDelete = on),

        Switch("words-in-pictures", "Also reads pictures in the folders of inside-files.", s => s.ReadPictures, (s, on) => s.ReadPictures = on),
        Switch("look-for-updates", "Asks GitHub once a day for a newer version.", s => s.AutoCheckForUpdates, (s, on) => s.AutoCheckForUpdates = on),
        Switch("tell-whats-new", "Shows once after an update what changed.", s => s.ShowNewsAfterUpdate, (s, on) => s.ShowNewsAfterUpdate = on),
        Switch("log", "Notes problems in a file, for a bug report.", s => s.WriteDiagnosticLogs, (s, on) => s.WriteDiagnosticLogs = on),
    ];

    /// <summary>These have commands of their own. Their value is a list, written as JSON.</summary>
    public static IReadOnlyList<Setting> Lists { get; } =
    [
        List("folders", s => s.Folders, (s, folders) => s.Folders = folders),
        List("left-out", s => s.LeftOut, (s, folders) => s.LeftOut = folders),
        List("inside-files", s => s.ContentFolders, (s, folders) => s.ContentFolders = folders),
        List("favorites", s => s.Explorer.Favorites, (s, folders) => s.Explorer.Favorites = folders),
    ];

    public static Setting? Find(string name) => All.Concat(Lists).FirstOrDefault(setting => setting.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static bool Do(Action set)
    {
        set();
        return true;
    }

    private static string[] Names<T>() where T : struct, Enum => [.. Enum.GetNames<T>().Select(name => name.ToLowerInvariant())];

    private static Setting Switch(string name, string about, Func<AppSettings, bool> get, Action<AppSettings, bool> set) => new(name, about, OnOff, s => get(s) ? "on" : "off", (s, value) =>
    {
        bool? on = value.ToLowerInvariant() switch { "on" or "yes" or "true" => true, "off" or "no" or "false" => false, _ => null };
        return on is { } wanted && Do(() => set(s, wanted));
    });

    private static Setting OneOf(string name, string about, string[] names, Func<AppSettings, int> get, Action<AppSettings, int> set) =>
        new(name, about, string.Join(", ", names[..^1]) + " or " + names[^1], s => names.ElementAtOrDefault(get(s)) ?? names[0], (s, value) =>
            Array.FindIndex(names, one => one.Equals(value, StringComparison.OrdinalIgnoreCase)) is >= 0 and var which && Do(() => set(s, which)));

    private static Setting List(string name, Func<AppSettings, List<string>?> get, Action<AppSettings, List<string>> set) =>
        new(name, "", "", s => get(s) is { } folders ? JsonSerializer.Serialize(folders, FolderList.Default.ListString) : "", (s, value) =>
        {
            try
            {
                return JsonSerializer.Deserialize(value, FolderList.Default.ListString) is { } folders && folders.All(Path.IsPathFullyQualified) && Do(() => set(s, folders));
            }
            catch (JsonException)
            {
                return false;
            }
        });

    private static bool SetColumns(AppSettings settings, string value)
    {
        var columns = new List<SortKey>();
        foreach (string name in value.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries))
        {
            if (!Enum.TryParse<SortKey>(name, ignoreCase: true, out var column) || column == SortKey.Name || !Enum.IsDefined(column) || int.TryParse(name, out _))
                return false;
            if (!columns.Contains(column))
                columns.Add(column);
        }

        settings.Explorer.Standard = settings.Explorer.Standard with { Columns = columns };
        return true;
    }

    /// <summary>"Win+Shift+F" and back, with the numbers that Windows has for keys, which the settings use on all systems.</summary>
    internal static class Shortcut
    {
        private static readonly (uint Flag, string[] Names)[] Held =
            [(8, [OperatingSystem.IsMacOS() ? "Control" : OperatingSystem.IsLinux() ? "Super" : "Win", "Win", "Super", "Meta"]), (2, [OperatingSystem.IsMacOS() ? "Cmd" : "Ctrl", "Ctrl", "Cmd", "Command"]), (1, ["Alt", "Option"]), (4, ["Shift"])];
        private static readonly (uint Key, string Name)[] Special =
            [(0x20, "Space"), (0xBD, "-"), (0xBB, "="), (0xC0, "`"), (0xDB, "["), (0xDD, "]"), (0xBE, "."), (0xBC, ","), (0xDC, "\\"), (0xBA, ";"), (0xDE, "'"), (0xBF, "/"),
             (0x0D, "Enter"), (0x09, "Tab"), (0x2D, "Insert"), (0x2E, "Delete"), (0x24, "Home"), (0x23, "End"), (0x21, "PageUp"), (0x22, "PageDown"), (0x25, "Left"), (0x26, "Up"), (0x27, "Right"), (0x28, "Down")];

        public static string Write(uint held, uint key)
        {
            if (key == 0)
                return "off";
            string name = key is >= 'A' and <= 'Z' or >= '0' and <= '9' ? ((char)key).ToString() : key is >= 0x70 and <= 0x87 ? "F" + (key - 0x6F)
                : Special.FirstOrDefault(one => one.Key == key).Name ?? "0x" + key.ToString("X2", CultureInfo.InvariantCulture);
            return string.Join('+', Held.Where(one => (held & one.Flag) != 0).Select(one => one.Names[0]).Append(name));
        }

        public static (uint Held, uint Key)? Read(string text)
        {
            if (text.Equals("off", StringComparison.OrdinalIgnoreCase))
                return (0, 0);
            string[] parts = text.Split('+', StringSplitOptions.TrimEntries);
            uint held = 0;
            foreach (string part in parts[..^1])
            {
                uint flag = Held.FirstOrDefault(one => one.Names.Contains(part, StringComparer.OrdinalIgnoreCase)).Flag;
                if (flag == 0)
                    return null;
                held |= flag;
            }

            string last = parts[^1].ToUpperInvariant();
            uint key = last is [>= 'A' and <= 'Z' or >= '0' and <= '9'] ? last[0]
                : last.StartsWith('F') && uint.TryParse(last[1..], NumberStyles.None, CultureInfo.InvariantCulture, out uint number) && number is >= 1 and <= 24 ? 0x6F + number
                : last.StartsWith("0X", StringComparison.Ordinal) && uint.TryParse(last[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint other) && other is > 0 and < 256 ? other
                : Special.FirstOrDefault(one => one.Name.Equals(last, StringComparison.OrdinalIgnoreCase)).Key;
            // One letter alone would never reach another program again.
            return key == 0 || (held & ~4u) == 0 && key is < 0x70 or > 0x87 ? null : (held, key);
        }
    }
}

[JsonSerializable(typeof(List<string>))]
internal sealed partial class FolderList : JsonSerializerContext;
