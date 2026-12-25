using System.Runtime.InteropServices;

namespace OddExplorer.Shell;

/// <summary>What Spotlight knows about a file already. It is not read again for this.</summary>
internal static class MacFacts
{
    [DllImport("/System/Library/Frameworks/CoreServices.framework/CoreServices")] private static extern nint MDItemCreate(nint allocator, nint path);
    [DllImport("/System/Library/Frameworks/CoreServices.framework/CoreServices")] private static extern nint MDItemCopyAttribute(nint item, nint name);

    internal static Dictionary<string, string> Read(string path) => Apple.Pool(() =>
    {
        var facts = new Dictionary<string, string>();
        nint item = MDItemCreate(0, Apple.Text(path));
        if (item == 0) return facts;
        try
        {
            if (Number("kMDItemPixelWidth") is > 0 and var width && Number("kMDItemPixelHeight") is > 0 and var height) facts["Size"] = Words.Size((long)width, (long)height);
            if (Number("kMDItemDurationSeconds") is > 0 and var length) facts["Length"] = Words.Length(TimeSpan.FromSeconds(length));
            if (Number("kMDItemNumberOfPages") is > 0 and var pages) facts["Pages"] = ((long)pages).ToString();
            foreach (var (name, attribute) in (ReadOnlySpan<(string, string)>)[("Title", "kMDItemTitle"), ("Artist", "kMDItemAuthors"), ("Album", "kMDItemAlbum"), ("Camera", "kMDItemAcquisitionModel"), ("Version", "kMDItemVersion")])
                if (TextOf(attribute) is { Length: > 0 } text) facts[name] = text;
            // Only a camera takes pictures. For the others this is the day the file was made.
            if (facts.ContainsKey("Camera") && Number("kMDItemContentCreationDate", "timeIntervalSince1970") is > 0 and var taken) Words.Taken(facts, DateTime.UnixEpoch.AddSeconds(taken).ToLocalTime());
            // Spotlight gives a file without a title its name, which everybody can see already.
            if (facts.TryGetValue("Title", out string? title) && (title == Path.GetFileName(path) || title == Path.GetFileNameWithoutExtension(path))) facts.Remove("Title");
            // The same list holds the musicians of a song and the writers of a document.
            if (Number("kMDItemDurationSeconds") <= 0 && facts.Remove("Artist", out string? author)) facts["Author"] = author;
        }
        finally { Apple.Release(item); }
        return facts;

        double Number(string attribute, string how = "doubleValue")
        {
            nint value = MDItemCopyAttribute(item, Apple.Text(attribute));
            double number = value == 0 ? 0 : Apple.Number(value, how);
            Apple.Release(value);
            return number;
        }

        string? TextOf(string attribute)
        {
            nint value = MDItemCopyAttribute(item, Apple.Text(attribute));
            if (value == 0) return null;
            bool isList = Apple.Is(value, "isKindOfClass:", Apple.Class("NSArray", "Foundation"));
            string? text = Apple.Text(isList ? Apple.Send(value, "componentsJoinedByString:", Apple.Text(", ")) : Apple.Send(value, "description"));
            Apple.Release(value);
            return text;
        }
    });
}
