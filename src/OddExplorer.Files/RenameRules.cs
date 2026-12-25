using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace OddExplorer.Files;

public enum Capitals { AsIs, Lower, Upper, Title, Sentence }
/// <summary>Where something is added.</summary>
public enum NamePart { Before, After }
public enum ExtensionRule { Keep, Change, Lower, Upper }

/// <summary>One line of the preview. Problem or IsDuplicate: this name does not work, and the button should wait.</summary>
public sealed record RenamePreview(string Path, string OldName, string NewName, NameProblem? Problem, bool IsDuplicate)
{
    public bool IsChanged => !string.Equals(OldName, NewName, StringComparison.Ordinal);
    public bool Works => Problem == null && !IsDuplicate;
}

/// <summary>
/// Renaming many at once. The rules work in this order: remove a range, find and replace, capitals, text before and after,
/// date, number, extension. They see the name without its extension. Only Preview looks at the disk, for names that are taken.
/// </summary>
public sealed class RenameRules
{
    public string Find { get; set; } = "";
    public string Replace { get; set; } = "";
    /// <summary>Find is a regular expression, and Replace may use $1.</summary>
    public bool UseRegex { get; set; }
    public bool MatchCapitals { get; set; }

    public Capitals Capitals { get; set; }
    public string Before { get; set; } = "";
    public string After { get; set; } = "";

    public bool Number { get; set; }
    public int NumberStart { get; set; } = 1;
    public int NumberStep { get; set; } = 1;
    /// <summary>3: 001.</summary>
    public int NumberDigits { get; set; } = 1;
    public NamePart NumberPlace { get; set; } = NamePart.After;
    public string NumberSeparator { get; set; } = " ";
    /// <summary>Only the number (and what stands before and after): the old name goes.</summary>
    public bool DropOldName { get; set; }

    /// <summary>For example "yyyy-MM-dd". Empty: no date. Taken from when the file was changed, in local time.</summary>
    public string DateFormat { get; set; } = "";
    public NamePart DatePlace { get; set; } = NamePart.Before;
    public string DateSeparator { get; set; } = " ";

    /// <summary>Counted from 0, in letters as people see them.</summary>
    public int RemoveFrom { get; set; }
    public int RemoveCount { get; set; }
    /// <summary>RemoveFrom counts from the end.</summary>
    public bool RemoveFromEnd { get; set; }

    public ExtensionRule Extension { get; set; }
    /// <summary>With or without the dot. Empty with Change: no extension.</summary>
    public string NewExtension { get; set; } = "";

    /// <summary>What is wrong with the regular expression or the date, in the words of .NET. null: nothing.</summary>
    public string? Mistake
    {
        get
        {
            try { MakeRegex(); if (DateFormat != "") DateTime.Now.ToString(DateFormat, CultureInfo.CurrentCulture); return null; }
            catch (Exception e) when (e is ArgumentException or FormatException) { return e.Message; }
        }
    }

    private Regex? MakeRegex() => Find == "" ? null
        : new Regex(UseRegex ? Find : Regex.Escape(Find), (MatchCapitals ? 0 : RegexOptions.IgnoreCase) | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

    /// <summary>The new name of one file. <paramref name="index"/>: its place in the list, for the number.</summary>
    public string Apply(Entry entry, int index)
    {
        try { return Apply(entry, index, MakeRegex()); } catch (Exception e) when (e is ArgumentException or FormatException) { return entry.Name; }
    }

    private string Apply(Entry entry, int index, Regex? regex)
    {
        bool folder = entry.IsFolder && (entry.Flags & EntryFlags.Package) == 0;
        string extension = folder ? "" : Names.Extension(entry.Name), name = entry.Name[..^extension.Length];

        if (RemoveCount > 0) name = Remove(name);
        if (regex != null)
        {
            try { name = UseRegex ? regex.Replace(name, Replace) : regex.Replace(name, _ => Replace); }
            catch (RegexMatchTimeoutException) { }   // a pattern that would take for ever changes nothing
        }
        name = Capitals switch
        {
            Capitals.Lower => name.ToLower(CultureInfo.CurrentCulture),
            Capitals.Upper => name.ToUpper(CultureInfo.CurrentCulture),
            Capitals.Title => CultureInfo.CurrentCulture.TextInfo.ToTitleCase(name.ToLower(CultureInfo.CurrentCulture)),
            Capitals.Sentence => Sentence(name.ToLower(CultureInfo.CurrentCulture)),
            _ => name,
        };
        if (DropOldName && (Number || Before != "" || After != "" || DateFormat != "")) name = "";
        name = Before + name + After;
        if (DateFormat != "" && entry.ModifiedTicksUtc > 0)
            name = Add(name, new DateTime(entry.ModifiedTicksUtc, DateTimeKind.Utc).ToLocalTime().ToString(DateFormat, CultureInfo.CurrentCulture), DatePlace, DateSeparator);
        if (Number)
        {
            long number = NumberStart + (long)index * NumberStep;
            string text = Math.Abs(number).ToString(CultureInfo.InvariantCulture).PadLeft(Math.Clamp(NumberDigits, 1, 20), '0');
            name = Add(name, number < 0 ? "-" + text : text, NumberPlace, NumberSeparator);
        }
        if (!folder)
            extension = Extension switch
            {
                ExtensionRule.Change => NewExtension.Trim() is { Length: > 0 } wanted ? "." + wanted.TrimStart('.') : "",
                ExtensionRule.Lower => extension.ToLowerInvariant(),
                ExtensionRule.Upper => extension.ToUpperInvariant(),
                _ => extension,
            };
        return name + extension;
    }

    private static string Add(string name, string text, NamePart place, string separator) =>
        name == "" ? text : place == NamePart.Before ? text + separator + name : name + separator + text;

    private string Remove(string name)
    {
        var letters = new StringInfo(name);   // so that no emoji is cut in two
        int count = letters.LengthInTextElements, from = Math.Clamp(RemoveFrom, 0, count), size = Math.Min(RemoveCount, count - from);
        if (size == 0) return name;
        if (RemoveFromEnd) from = count - from - size;
        return (from > 0 ? letters.SubstringByTextElements(0, from) : "") + (from + size < count ? letters.SubstringByTextElements(from + size) : "");
    }

    private static string Sentence(string text)
    {
        for (int i = 0; i < text.Length; i++)
            if (char.IsLetter(text[i])) return text[..i] + char.ToUpper(text[i], CultureInfo.CurrentCulture) + text[(i + 1)..];
        return text;
    }

    /// <summary>What every file would be called, in the order given (which is also the order of the numbers).</summary>
    public IReadOnlyList<RenamePreview> Preview(IReadOnlyList<(string Path, Entry Entry)> files)
    {
        Regex? regex;
        try { regex = MakeRegex(); if (DateFormat != "") DateTime.Now.ToString(DateFormat, CultureInfo.CurrentCulture); }
        catch (Exception e) when (e is ArgumentException or FormatException) { return [.. files.Select(f => new RenamePreview(f.Path, f.Entry.Name, f.Entry.Name, null, false))]; }

        var rules = new Dictionary<string, Names.Rules>();
        var lines = new (string Path, string Folder, string Key, string Old, string New, NameProblem? Problem)[files.Count];
        var wanted = new Dictionary<string, int>(files.Count);
        var leaving = new HashSet<string>(files.Count);   // names that become free, because their file gets another one
        for (int i = 0; i < files.Count; i++)
        {
            string path = Paths.Full(files[i].Path), folder = Paths.Parent(path) ?? path;
            if (!rules.TryGetValue(folder, out var rule)) rules[folder] = rule = Names.Rules.For(folder);
            string Key(string name) => Paths.Join(folder, rule.CapitalsCount ? name : Paths.Fold(name));
            string old = Paths.Name(path), made = Apply(files[i].Entry with { Name = old }, i, regex), key = Key(made);
            // A name that is odd already and stays as it is needs no complaint.
            lines[i] = (path, folder, key, old, made, made == old ? null : rule.Check(folder, made));
            wanted[key] = wanted.GetValueOrDefault(key) + 1;
            leaving.Add(Key(old));
        }
        var result = new RenamePreview[files.Count];
        for (int i = 0; i < files.Count; i++)
        {
            var line = lines[i];
            var problem = line.Problem;
            if (problem == null && line.New != line.Old && !leaving.Contains(line.Key) && Folder.Get(Paths.Join(line.Folder, line.New)) != null) problem = NameProblem.Exists;
            result[i] = new RenamePreview(files[i].Path, line.Old, line.New, problem, wanted[line.Key] > 1);
        }
        return result;
    }
}
