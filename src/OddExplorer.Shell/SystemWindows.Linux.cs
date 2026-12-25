using Tmds.DBus.Protocol;

namespace OddExplorer.Shell;

internal static class LinuxWindows
{
    /// <summary>
    /// The file manager of the desktop shows it, started by the bus if it has to be.
    /// https://www.freedesktop.org/wiki/Specifications/file-manager-interface/
    /// </summary>
    internal static bool ShowProperties(IReadOnlyList<string> paths)
    {
        if (DBusAddress.Session is not { Length: > 0 } address) return false;
        var call = Task.Run(async () =>
        {
            using var bus = new DBusConnection(address);
            await bus.ConnectAsync().ConfigureAwait(false);
            await bus.CallMethodAsync(Message(bus)).ConfigureAwait(false);
            return true;
        });
        // Nobody answers: an exception. It takes too long: false, and the call is left alone.
        return call.Wait(TimeSpan.FromSeconds(5)) && call.Result;

        MessageBuffer Message(DBusConnection bus)
        {
            var writer = bus.GetMessageWriter();
            try
            {
                writer.WriteMethodCallHeader("org.freedesktop.FileManager1", "/org/freedesktop/FileManager1", "org.freedesktop.FileManager1", "ShowItemProperties", "ass");
                writer.WriteArray(paths.Select(FileClipboardFormats.ToUri).ToArray());
                writer.WriteString("");
                return writer.CreateMessage();
            }
            finally { writer.Dispose(); }
        }
    }

    /// <summary>One of those that xdg-open and GIO look for.</summary>
    internal static bool HasTerminal => (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries)
        .Any(folder => ((string[])["xdg-terminal-exec", "x-terminal-emulator", "kgx", "ptyxis", "gnome-terminal", "konsole", "xfce4-terminal", "mate-terminal", "tilix", "kitty", "alacritty", "foot", "wezterm", "lxterminal", "xterm"]).Any(name => File.Exists(Path.Combine(folder, name))));

    /// <summary>There is no agreed way yet; xdg-terminal-exec is becoming one. Before that the desktop's own, then any.</summary>
    internal static bool OpenTerminal(string folder)
    {
        (string, string[]) konsole = ("konsole", ["--workdir", folder]), xfce = ("xfce4-terminal", ["--working-directory=" + folder]);
        (string Program, string[] Arguments)[] known =
        [
            ("xdg-terminal-exec", []),
            .. Xdg.Desktops.Contains("kde") ? [konsole] : Array.Empty<(string, string[])>(),
            .. Xdg.Desktops.Contains("xfce") ? [xfce] : Array.Empty<(string, string[])>(),
            ("ptyxis", ["--new-window", "--working-directory=" + folder]), ("kgx", ["--working-directory=" + folder]),
            ("gnome-terminal", ["--working-directory=" + folder]), konsole, xfce, ("mate-terminal", ["--working-directory=" + folder]),
            // The rest start in the folder they are started in.
            ("x-terminal-emulator", []), ("tilix", []), ("kitty", []), ("alacritty", []), ("foot", []), ("wezterm", []), ("lxterminal", []), ("xterm", []),
        ];
        return known.Any(terminal => Programs.Start(terminal.Program, terminal.Arguments, folder));
    }
}
