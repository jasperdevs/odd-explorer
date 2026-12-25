using System.Text.RegularExpressions;
using OddExplorer.Files;

namespace OddExplorer.Commands;

/// <summary>What happens to one that comes when its name is taken there.</summary>
internal enum Meets
{
    Nothing,
    /// <summary>What is there goes to the trash.</summary>
    Replaces,
    /// <summary>Two folders are put together.</summary>
    Joins,
    /// <summary>What is there stays, and the new one doesn't come.</summary>
    Leaves,
    /// <summary>Both stay, and the new one gets a number.</summary>
    Both,
    /// <summary>The name was given to another one of the same command. Both stay.</summary>
    BothNew,
    /// <summary>A file, a folder, and a link to a folder don't replace each other.</summary>
    Differs,
}

/// <param name="Output">Where it is then. Null: it doesn't come.</param>
/// <param name="IsNamed">It was named itself. The others are in a folder that was named.</param>
internal sealed record Meeting(string From, string To, Meets What, string? Output, bool IsNamed);

/// <summary>Looks before anything is copied or moved. The job itself decides the same way: <see cref="Working.FollowAsync"/>.</summary>
internal static partial class Meetings
{
    /// <summary>All that were named, and in folders that are put together those whose name is taken.</summary>
    public static List<Meeting> Look(IReadOnlyList<string> files, string folder, Choice choice, bool moves, CancellationToken stop)
    {
        var all = new List<Meeting>();
        var brought = new HashSet<string>(OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        // Into the folder where it is already: moving does nothing, and copying makes another one beside it.
        foreach (string file in files.Where(file => IsIn(file, folder)))
        {
            string? output = moves ? null : Free(file, Working.Look(file)?.IsFolder == true);
            all.Add(new(file, file, moves ? Meets.Leaves : Meets.Nothing, output, true));
            if (output is not null)
                brought.Add(output);
        }

        foreach (string file in files.Where(file => !IsIn(file, folder)))
            Compare(file, Path.Combine(folder, Path.GetFileName(file)), isNamed: true);
        return all;

        void Compare(string from, string to, bool isNamed)
        {
            stop.ThrowIfCancellationRequested();
            if (Working.Look(from) is not { } one)
                return;
            bool isNew = brought.Contains(to);
            var found = Working.Look(to);
            if (!isNew && found is null)
            {
                brought.Add(to);
                if (isNamed)
                    Add(Meets.Nothing, to);
                return;
            }

            bool folders = IsReal(one) && (found is not { } other ? isNew : IsReal(other));
            if (choice == Choice.Skip && !folders)
            {
                Add(Meets.Leaves, null);
            }
            else if (isNew || choice == Choice.KeepBoth)
            {
                string output = Free(to, one.IsFolder);
                brought.Add(output);
                Add(isNew ? Meets.BothNew : Meets.Both, output);
            }
            else if (folders)
            {
                Add(Meets.Joins, to);
                foreach (string name in NamesIn(from))
                    Compare(Path.Join(from, name), Path.Join(to, name), isNamed: false);
            }
            else if (Differ(one, found!.Value))
            {
                Add(Meets.Differs, null);
            }
            else if (choice == Choice.ReplaceOlder && found.Value.ModifiedTicksUtc >= one.ModifiedTicksUtc - 2 * TimeSpan.TicksPerSecond)
            {
                Add(Meets.Leaves, null);
            }
            else
            {
                brought.Add(to);
                Add(Meets.Replaces, to);
            }

            void Add(Meets what, string? output) => all.Add(new(from, to, what, output, isNamed));
        }

        List<string> NamesIn(string of)
        {
            var names = new List<string>();
            try
            {
                Folder.Read(of, portion => names.AddRange(portion.Select(entry => entry.Name)), stop);
            }
            catch (IOException)
            {
                // The job says it better when it comes to this folder.
            }

            return names;
        }

        // The numbers of the job, also for what is not there yet.
        string Free(string path, bool isFolder)
        {
            string at = Path.GetDirectoryName(path)!, name = Path.GetFileName(path), extension = isFolder ? "" : Names.Extension(name), start = name[..^extension.Length];
            int number = 2;
            if (Numbered().Match(start) is { Success: true } match && int.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) is >= 2 and var old)
                (start, number) = (match.Groups[1].Value, old + 1);
            for (; ; number++)
                if (Path.Join(at, $"{start} ({number}){extension}") is var free && !brought.Contains(free) && Working.Look(free) is null)
                    return free;
        }
    }

    [GeneratedRegex(@"^(.+) \(([0-9]{1,3})\)$", RegexOptions.Singleline)]
    private static partial Regex Numbered();

    public static bool IsIn(string file, string folder) => Path.GetDirectoryName(file) is { } parent && Say.Same(parent, folder);

    private static bool IsReal(Entry entry) => entry is { IsFolder: true, IsLink: false };

    /// <summary>Whether one would put away something of another kind: a whole folder for a file, or a link that leads elsewhere.</summary>
    public static bool Differ(Entry one, Entry there) => IsReal(one) != IsReal(there) || one.IsFolder != there.IsFolder || there is { IsFolder: true, IsLink: true };
}
