using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace OddExplorer.Shell;

/// <summary>
/// The default verb of folders and drives. user is HKEY_CURRENT_USER, or in the tests a registry that is only a file in the temp folder.
/// Nothing else is written: no Explorer policies, nothing for the whole computer.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsFolders(RegistryKey user, Action changed)
{
    private const string Verb = "OddExplorer", Classes = @"Software\Classes\", Record = @"Software\OddExplorer\FoldersBefore";
    private static readonly string[] Kinds = ["Directory", "Folder", "Drive"];

    /// <summary>What Windows starts for Win+E. Its own value stays in the part of the registry for the whole computer, and is back once ours is gone.</summary>
    private const string NewWindow = Classes + @"CLSID\{52205fd8-5dfb-447d-801a-d0b52f2e83e1}", NewWindowCommand = NewWindow + @"\shell\opennewwindow\command";

    [DllImport("shell32")] private static extern void SHChangeNotify(int what, uint flags, nint a, nint b);

    internal static WindowsFolders ForThisUser() => new(Registry.CurrentUser, () => SHChangeNotify(0x08000000 /* associations */, 0, 0, 0));

    /// <summary>Something of it starts this program, also when another app took over a part of it since then.</summary>
    internal bool LeadsTo(string program) => Same(Program(), program) || Same(NewWindowProgram(), program);

    private static bool Same(string? one, string other) => string.Equals(one, other, StringComparison.OrdinalIgnoreCase);

    private string? NewWindowProgram()
    {
        using var command = user.OpenSubKey(NewWindowCommand);
        return (command?.GetValue(null) as string)?.Split('"') is ["", var program, ..] ? program : null;
    }

    /// <summary>The value that we wrote for Win+E is known also when the rest of ours is gone.</summary>
    private bool IsOurNewWindow(string? older)
    {
        using var record = user.OpenSubKey(Record);
        return NewWindowProgram() is { } program && (Same(older, program) || Same(record?.GetValue("NewWindow") as string, program));
    }

    internal bool IsOn => Kinds.All(IsOurs) && Program() is { } program && File.Exists(program);

    private static string Shell(string kind) => Classes + kind + @"\shell";

    private bool IsOurs(string kind)
    {
        using var shell = user.OpenSubKey(Shell(kind));
        return shell?.GetValue(null) as string == Verb;
    }

    private string? Program()
    {
        using var command = user.OpenSubKey($@"{Shell(Kinds[0])}\{Verb}\command");
        return (command?.GetValue(null) as string)?.Split('"') is ["", var program, ..] ? program : null;
    }

    internal void TurnOn(string program)
    {
        if (!Path.IsPathFullyQualified(program) || !File.Exists(program)) return;
        string? older = Program();
        Remember();
        foreach (string kind in Kinds)
        {
            using var shell = user.CreateSubKey(Shell(kind));
            using (var verb = shell.CreateSubKey(Verb))
            {
                verb.SetValue(null, "Open in OddExplorer");
                verb.SetValue("Icon", $"\"{program}\"");
                using var command = verb.CreateSubKey("command");
                command.SetValue(null, $"\"{program}\" \"%1\"");
            }
            // Last, so the default never points to something that is not there yet.
            shell.SetValue(null, Verb);
        }

        // Another app that is there already keeps the key.
        bool isFree;
        using (var other = user.OpenSubKey(NewWindowCommand))
            isFree = other is null || IsOurNewWindow(older);
        if (isFree)
        {
            using (var record = user.CreateSubKey(Record))
                record.SetValue("NewWindow", program);
            using var command = user.CreateSubKey(NewWindowCommand);
            command.SetValue(null, $"\"{program}\"");
            command.SetValue("DelegateExecute", "");
        }
        changed();
    }

    private void GiveBackNewWindow(string? program)
    {
        if (!IsOurNewWindow(program)) return;
        using (var command = user.OpenSubKey(NewWindowCommand, true))
        {
            command!.DeleteValue("", false);
            command.DeleteValue("DelegateExecute", false);
            if (command is not { SubKeyCount: 0, ValueCount: 0 }) return;
        }
        // Only the way to it that is empty by now.
        user.DeleteSubKey(NewWindowCommand, false);
        foreach (string key in (string[])[NewWindow + @"\shell\opennewwindow", NewWindow + @"\shell", NewWindow, Classes + "CLSID"])
        {
            using (var left = user.OpenSubKey(key))
                if (left is not { SubKeyCount: 0, ValueCount: 0 }) return;
            user.DeleteSubKey(key, false);
        }
    }

    /// <summary>Complete before the first change. When it is there already, it is older than our own changes and stays.</summary>
    private void Remember()
    {
        using (var before = user.OpenSubKey(Record))
            if (before?.GetValue("Complete") is not null) return;
        user.DeleteSubKeyTree(Record, false);
        using var record = user.CreateSubKey(Record);
        foreach (string kind in Kinds)
        {
            using var part = record.CreateSubKey(kind);
            using var kindKey = user.OpenSubKey(Classes + kind);
            using var shell = user.OpenSubKey(Shell(kind));
            part.SetValue("HadKind", kindKey is null ? 0 : 1);
            part.SetValue("HadShell", shell is null ? 0 : 1);
            if (shell?.GetValue(null, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is { } value && value as string != Verb)
                part.SetValue("Default", value, shell.GetValueKind(null));
        }
        record.SetValue("Complete", 1);
    }

    internal void TurnOff()
    {
        GiveBackNewWindow(Program());
        using (var record = user.OpenSubKey(Record))
            foreach (string kind in Kinds)
            {
                using var part = record?.OpenSubKey(kind);
                bool shellIsEmpty;
                using (var shell = user.OpenSubKey(Shell(kind), true))
                {
                    if (shell is null) continue;
                    // Another app that made itself the default after us keeps it.
                    if (shell.GetValue(null) as string == Verb)
                    {
                        if (part?.GetValue("Default", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is { } value) shell.SetValue(null, value, part.GetValueKind("Default"));
                        else shell.DeleteValue("", false);
                    }
                    shell.DeleteSubKeyTree(Verb, false);
                    shellIsEmpty = shell.SubKeyCount == 0 && shell.ValueCount == 0;
                }
                if (part?.GetValue("HadShell") is 0 && shellIsEmpty) user.DeleteSubKey(Shell(kind), false);
                if (part?.GetValue("HadKind") is not 0) continue;
                using var kindKey = user.OpenSubKey(Classes + kind);
                if (kindKey is { SubKeyCount: 0, ValueCount: 0 }) user.DeleteSubKey(Classes + kind, false);
            }
        user.DeleteSubKeyTree(Record, false);
        // Our own key goes too, if there is nothing else in it.
        using (var own = user.OpenSubKey(@"Software\OddExplorer"))
            if (own is not { SubKeyCount: 0, ValueCount: 0 }) { changed(); return; }
        user.DeleteSubKey(@"Software\OddExplorer", false);
        changed();
    }
}
