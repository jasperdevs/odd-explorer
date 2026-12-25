namespace OddExplorer.Shell;

/// <summary>
/// What users add to their file manager themselves: scripts of Files, Nemo and Caja, and on KDE the service menus of Dolphin.
/// Extensions of those programs only run inside them.
/// </summary>
internal static class LinuxMenu
{
    internal static MenuSession? Open(IReadOnlyList<string> paths, string? background)
    {
        string folder = background ?? Path.GetDirectoryName(paths[0]) ?? "/";
        var entries = new List<MenuEntry>();
        foreach (var (place, prefix) in new[] { (Path.Combine(Xdg.Data, "nautilus", "scripts"), "NAUTILUS"), (Path.Combine(Xdg.Data, "nemo", "scripts"), "NEMO"), (Path.Combine(Xdg.Config, "caja", "scripts"), "CAJA") })
            entries.AddRange(Quiet.Try(() => Scripts(place, prefix, paths, folder), []));
        if (paths.Count > 0 && Xdg.Desktops.Contains("kde")) entries.AddRange(Quiet.Try(() => ServiceMenus(paths, folder), []));
        return entries.Count > 0 ? new MenuSession(entries) : null;
    }

    internal static IReadOnlyList<MenuEntry> Scripts(string place, string prefix, IReadOnlyList<string> paths, string folder)
    {
        if (!Directory.Exists(place)) return [];
        var entries = new List<MenuEntry>();
        foreach (string item in Directory.EnumerateFileSystemEntries(place).Where(item => !Path.GetFileName(item).StartsWith('.')).Order(StringComparer.CurrentCultureIgnoreCase))
        {
            string text = Path.GetFileName(item);
            if (Directory.Exists(item)) entries.Add(new MenuEntry(text, children: () => Scripts(item, prefix, paths, folder)));
            else if (OperatingSystem.IsWindows() || (File.GetUnixFileMode(item) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0)
                entries.Add(new MenuEntry(text, invoke: (_, _, _) => Programs.Start(item, paths.Select(path => Path.GetFileName(path)), folder,
                [
                    (prefix + "_SCRIPT_SELECTED_FILE_PATHS", string.Concat(paths.Select(path => path + "\n"))),
                    (prefix + "_SCRIPT_SELECTED_URIS", string.Concat(paths.Select(path => FileClipboardFormats.ToUri(path) + "\n"))),
                    (prefix + "_SCRIPT_CURRENT_URI", FileClipboardFormats.ToUri(folder)),
                ])));
        }
        return entries;
    }

    private static List<MenuEntry> ServiceMenus(IReadOnlyList<string> paths, string folder)
    {
        string[] kinds = [.. paths.Select(path => Glib.KindOf(path, true)).Distinct()];
        var entries = new List<MenuEntry>();
        foreach (string root in Xdg.DataFolders)
        {
            string place = Path.Combine(root, "kio", "servicemenus");
            if (!Directory.Exists(place)) continue;
            foreach (string file in Directory.EnumerateFiles(place, "*.desktop").Order())
            {
                // Dolphin does not trust a file in the user's folder that is not marked as a program either.
                if (root == Xdg.Data && !OperatingSystem.IsWindows() && (File.GetUnixFileMode(file) & UnixFileMode.UserExecute) == 0) continue;
                var sections = KeyFile.Read(file);
                if (!sections.TryGetValue("Desktop Entry", out var head)) continue;
                string[] accepted = Split(head, "MimeType");
                if (!kinds.All(kind => accepted.Any(wanted => Accepts(wanted, kind)))) continue;
                foreach (string action in Split(head, "Actions"))
                {
                    if (!sections.TryGetValue("Desktop Action " + action, out var section) || section.GetValueOrDefault("Exec") is not { Length: > 0 } exec || KeyFile.Translated(section, "Name") is not { Length: > 0 } name) continue;
                    // One that takes a single file is of no use for several.
                    if (paths.Count > 1 && !exec.Contains("%F") && !exec.Contains("%U")) continue;
                    var icon = section.GetValueOrDefault("Icon") is { Length: > 0 } picture ? Quiet.Try(() => LinuxPictures.FromNames([picture], 16), null) : null;
                    entries.Add(new MenuEntry(name, null, icon, (_, _, _) =>
                    {
                        var command = KeyFile.Command(exec, paths);
                        if (command.Count > 0) Programs.Start(command[0], command.Skip(1), folder);
                    }));
                }
            }
        }
        return entries;

        static string[] Split(Dictionary<string, string> section, string key) => section.GetValueOrDefault(key, "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        static bool Accepts(string wanted, string kind) => wanted switch
        {
            "all/all" => true,
            "all/allfiles" or "application/octet-stream" => kind != "inode/directory",
            _ when wanted.EndsWith("/*", StringComparison.Ordinal) => kind.StartsWith(wanted[..^1], StringComparison.Ordinal),
            _ => Glib.IsKind(kind, wanted),
        };
    }
}
