using System.Reflection;
using System.Security;

namespace OddExplorer.Services;

internal static partial class Installation
{
    private const string Id = "com.jasperdevs.oddexplorer";

    internal static string Program => OddSnap.Services.UninstallService.Program;

    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private static string From(string name, string usual) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } folder ? folder : Path.Combine(Home, usual);
    private static string MenuEntry => Path.Combine(From("XDG_DATA_HOME", ".local/share"), "applications", Id + ".desktop");
    private static string MenuIcon => Path.Combine(From("XDG_DATA_HOME", ".local/share"), "icons", "hicolor", "512x512", "apps", Id + ".png");
    private static string StartupEntry => OperatingSystem.IsMacOS()
        ? Path.Combine(Home, "Library", "LaunchAgents", Id + ".plist")
        : Path.Combine(From("XDG_CONFIG_HOME", ".config"), "autostart", Id + ".desktop");

    public static void SetStartsWithSystem(bool starts)
    {
        if (IsDevelopmentCopy)
            return;
        if (starts)
            WriteIfChanged(StartupEntry, OperatingSystem.IsMacOS() ? LaunchAgent(Program) : DesktopEntry(Program, startup: true));
        else
            File.Delete(StartupEntry);
    }

    /// <summary>Everything of ours that points at this program.</summary>
    public static void Forget()
    {
        File.Delete(StartupEntry);
        if (HasCommand)
            SetCommand(false);
        if (!OperatingSystem.IsLinux())
            return;
        Shell.DefaultForFolders.TurnOff();
        File.Delete(MenuEntry);
        File.Delete(MenuIcon);
    }

    /// <summary>There is no uninstaller on these systems: the app itself goes to the Trash.</summary>
    /// <returns>Where it still is, when it could not be moved.</returns>
    public static async Task<string?> PutProgramAway(Func<string, Task> delete)
    {
        string whole = Program;
        if (OperatingSystem.IsMacOS() && whole.IndexOf(".app/", StringComparison.Ordinal) is > 0 and var end)
            whole = whole[..(end + 4)];
        else if (Environment.GetEnvironmentVariable("APPIMAGE") is not { Length: > 0 })
            return whole;
        await delete(whole);
        return File.Exists(whole) || Directory.Exists(whole) ? whole : null;
    }

    public static void Uninstall()
    {
        if (IsDevelopmentCopy)
            return;
        Forget();
        AppStoragePaths.RemoveAll();
    }

    private const string CommandMark = "# Made by OddExplorer";
    private static string Command => Path.Combine(Home, ".local", "bin", "oddex");
    public static bool CanHaveCommand => File.Exists(Path.Combine(AppContext.BaseDirectory, "oddex"));

    /// <summary>Another program with this name is not ours to replace or remove.</summary>
    public static bool HasCommand
    {
        get
        {
            try
            {
                return File.Exists(Command) && new FileInfo(Command).Length < 4096 && File.ReadAllText(Command).Contains(CommandMark);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    /// <summary>A small script where terminals look: an AppImage is a single file, so it has to be asked for its oddex.</summary>
    public static void SetCommand(bool available)
    {
        if (IsDevelopmentCopy || HasCommand == available)
            return;
        if (!available)
        {
            File.Delete(Command);
            return;
        }

        if (File.Exists(Command))
            throw new IOException(Words.T("Another program is already called {0}.", Command));
        Directory.CreateDirectory(Path.GetDirectoryName(Command)!);
        File.WriteAllText(Command, $"#!/bin/sh\n{CommandMark}\nexec '{Program.Replace("'", "'\\''")}' cli \"$@\"\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(Command, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
    }

    /// <summary>An AppImage is one file that no menu knows about. A Mac shows everything in Applications by itself.</summary>
    public static void AddToMenu()
    {
        if (!OperatingSystem.IsLinux() || IsDevelopmentCopy)
            return;
        Directory.CreateDirectory(Path.GetDirectoryName(MenuIcon)!);
        using (var picture = Assembly.GetExecutingAssembly().GetManifestResourceStream("Assets/oddexplorer.png"))
        using (var file = File.Create(MenuIcon))
            picture?.CopyTo(file);
        WriteIfChanged(MenuEntry, DesktopEntry(Program, startup: false));
    }

    internal static string DesktopEntry(string program, bool startup)
    {
        // As the desktop entry specification wants it: in quotes, and those characters escaped for the text and once more.
        string quoted = "\"" + program.Replace("\\", "\\\\\\\\").Replace("\"", "\\\\\"").Replace("`", "\\\\`").Replace("$", "\\\\$").Replace("%", "%%") + "\"";
        return $"""
            [Desktop Entry]
            Type=Application
            Name=OddExplorer
            Comment=A file explorer with a search that answers while you type
            Exec={quoted}{(startup ? " --background" : " %U")}
            Icon={Id}
            Terminal=false
            Categories=System;FileTools;FileManager;
            StartupWMClass=OddExplorer
            {(startup ? "X-GNOME-Autostart-enabled=true" : "Keywords=files;folders;explorer;manager;search;find;duplicates;")}

            """.ReplaceLineEndings("\n");
    }

    internal static string LaunchAgent(string program) => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
        <plist version="1.0">
        <dict>
            <key>Label</key>
            <string>{Id}</string>
            <key>ProgramArguments</key>
            <array>
                <string>{SecurityElement.Escape(program)}</string>
                <string>--background</string>
            </array>
            <key>RunAtLoad</key>
            <true/>
            <key>ProcessType</key>
            <string>Interactive</string>
        </dict>
        </plist>

        """.ReplaceLineEndings("\n");

    private static void WriteIfChanged(string path, string text)
    {
        if (File.Exists(path) && File.ReadAllText(path) == text)
            return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }
}
