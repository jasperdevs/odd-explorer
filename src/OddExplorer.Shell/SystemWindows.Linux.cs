namespace OddExplorer.Shell;

internal static class LinuxWindows
{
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
