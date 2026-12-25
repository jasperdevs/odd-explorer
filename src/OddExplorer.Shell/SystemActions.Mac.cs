namespace OddExplorer.Shell;

internal static class MacActions
{
    private static readonly HashSet<string> Printed = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".txt", ".rtf", ".md", ".csv", ".html", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".pages", ".numbers", ".key", ".jpg", ".jpeg", ".png", ".gif", ".tif", ".tiff", ".heic", ".bmp"
    };

    private static nint Workspace => Apple.Send(Apple.Class("NSWorkspace", "AppKit"), "sharedWorkspace");
    private static nint AppFor(string file) => Apple.Send(Workspace, "URLForApplicationToOpenURL:", Apple.Url(file));

    internal static bool CanPrint(string file) => Printed.Contains(Path.GetExtension(file)) && Apple.Pool(() => AppFor(file) != 0);

    /// <summary>The usual app of each file opens it to print it, as Finder does. https://developer.apple.com/documentation/appkit/nsworkspace/openconfiguration</summary>
    internal static bool Print(IReadOnlyList<string> files) => Apple.Pool(() =>
    {
        foreach (var group in files.GroupBy(file => Apple.Text(Apple.Send(AppFor(file), "path"))))
        {
            if (group.Key is not { } app)
                return false;
            nint how = Apple.Send(Apple.Class("NSWorkspaceOpenConfiguration", "AppKit"), "configuration");
            Apple.Send(how, "setForPrinting:", 1);
            // A command ends right after this, so it waits until the app has them. A window goes on.
            var given = new ManualResetEventSlim(); // not closed: the answer can come later
            bool waits = Apple.Send(Apple.Class("NSThread", "Foundation"), "isMainThread") is var isMain && (isMain & 0xFF) == 0;
            nint told = waits ? Apple.KeptBlock((_, _) => given.Set()) : 0;
            Apple.Send(Workspace, "openURLs:withApplicationAtURL:configuration:completionHandler:", Apple.List([.. group.Select(Apple.Url)]), Apple.Url(app), how, told);
            if (waits)
                given.Wait(TimeSpan.FromSeconds(10));
        }

        return true;
    });

    internal static bool SetBackground(string file) => Apple.Pool(() =>
    {
        bool isSet = false;
        foreach (nint screen in Apple.Items(Apple.Send(Apple.Class("NSScreen", "AppKit"), "screens")))
            isSet |= (Apple.Send(Workspace, "setDesktopImageURL:forScreen:options:error:", Apple.Url(file), screen, Apple.Map(), 0) & 0xFF) != 0;
        return isSet;
    });

    private static nint s_picker;

    /// <summary>The menu with the ways to share, where the mouse is.</summary>
    internal static bool Share(nint window, IReadOnlyList<string> files) => Apple.Pool(() =>
    {
        nint view = Apple.Send(window, "contentView");
        if (view == 0)
            return false;
        // It has to live until something is chosen, and nobody says when that is.
        if (s_picker != 0)
            Apple.Send(s_picker, "release");
        s_picker = Apple.Send(Apple.Send(Apple.Class("NSSharingServicePicker", "AppKit"), "alloc"), "initWithItems:", Apple.List([.. files.Select(Apple.Url)]));
        var at = Apple.PlaceIn(view, Apple.GetExtent(window, "mouseLocationOutsideOfEventStream"));
        Apple.Show(s_picker, "showRelativeToRect:ofView:preferredEdge:", new Apple.Area(at.Width, at.Height, 1, 1), view, 1);
        return true;
    });
}
