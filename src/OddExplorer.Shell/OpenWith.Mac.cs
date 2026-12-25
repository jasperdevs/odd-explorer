namespace OddExplorer.Shell;

/// <summary>https://developer.apple.com/documentation/appkit/nsworkspace (macOS 12 and later, which .NET 9 needs too)</summary>
internal static class MacOpenWith
{
    internal static IReadOnlyList<AppChoice> For(string path) => Apple.Pool<IReadOnlyList<AppChoice>>(() =>
    {
        nint workspace = Apple.Send(Apple.Class("NSWorkspace", "AppKit"), "sharedWorkspace"), url = Apple.Url(path);
        string? first = PathOf(Apple.Send(workspace, "URLForApplicationToOpenURL:", url));
        var paths = new List<string>();
        if (first is not null) paths.Add(first);
        paths.AddRange(Apple.Items(Apple.Send(workspace, "URLsForApplicationsToOpenURL:", url)).Select(PathOf).OfType<string>());
        nint files = Apple.Send(Apple.Class("NSFileManager", "Foundation"), "defaultManager");
        var apps = new List<AppChoice>();
        foreach (string app in paths.Distinct())
        {
            string name = Apple.Text(Apple.Send(files, "displayNameAtPath:", Apple.Text(app))) ?? Path.GetFileName(app);
            if (name.EndsWith(".app", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
            // The same app in two places, as Xcode's simulators have it.
            if (apps.Any(other => other.Name == name)) continue;
            apps.Add(new AppChoice(name, MacPictures.FromImage(Apple.Send(workspace, "iconForFile:", Apple.Text(app)), 32), app == first, chosen => Quiet.Try(() => Open(app, chosen))));
        }
        return apps;
    });

    private static string? PathOf(nint url) => url == 0 ? null : Apple.Text(Apple.Send(url, "path"));

    private static void Open(string app, IReadOnlyList<string> paths) => Apple.Pool(() =>
    {
        nint workspace = Apple.Send(Apple.Class("NSWorkspace", "AppKit"), "sharedWorkspace");
        nint how = Apple.Send(Apple.Class("NSWorkspaceOpenConfiguration", "AppKit"), "configuration");
        return Apple.Send(workspace, "openURLs:withApplicationAtURL:configuration:completionHandler:", Apple.List([.. paths.Select(Apple.Url)]), Apple.Url(app), how, 0);
    });
}
