using System.Runtime.InteropServices;

namespace OddExplorer.Shell;

/// <summary>
/// The desktop itself (gvfs) puts phones and cameras among the folders, as "mtp:host=Google_Pixel_7_1A2B3C". There they are read and
/// copied like everything else, so only their names are made readable here.
/// </summary>
internal sealed class LinuxPhones(string? folder = null) : IPhoneLink
{
    [DllImport("libc")] private static extern uint getuid();

    private readonly string _folder = folder ?? Path.Combine(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } run ? run : $"/run/user/{getuid()}", "gvfs");

    /// <summary>gvfs tells nobody but its own programs.</summary>
    public event Action? Changed { add { } remove { } }

    public IReadOnlyList<Phone> Connected()
    {
        try { return [.. Directory.EnumerateDirectories(_folder).Select(Of).OfType<Phone>().OrderBy(phone => phone.Name, StringComparer.CurrentCultureIgnoreCase)]; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>null: it is something else that is mounted there, like a share.</summary>
    internal static Phone? Of(string path)
    {
        string name = Path.GetFileName(path);
        int colon = name.IndexOf(':');
        string kind = colon < 0 ? "" : name[..colon];
        if (kind is not ("mtp" or "gphoto2" or "afc"))
            return null;
        string host = name[(colon + 1)..].Split(',').FirstOrDefault(part => part.StartsWith("host=", StringComparison.Ordinal))?[5..] ?? "";
        string named = kind == "afc" ? "iPhone" : NameOf(Uri.UnescapeDataString(host));
        // An iPhone gives its pictures like a camera, too.
        return new Phone(path, named, kind == "gphoto2" && !named.Contains("iPhone", StringComparison.Ordinal) ? PhoneKind.Camera : PhoneKind.Phone, path);
    }

    /// <summary>"Google_Pixel_7_1A2B3C4D" is the maker, the model and a number nobody knows. "[usb:001,012]" is only a place.</summary>
    private static string NameOf(string host)
    {
        if (host.StartsWith('['))
            return "";
        var words = host.Split('_', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (words.Count > 1 && words[^1].Length >= 6 && words[^1].Any(char.IsAsciiDigit))
            words.RemoveAt(words.Count - 1);
        return string.Join(' ', words);
    }

    public IEnumerable<PhoneItem> Read(string phone, string? folder) => throw new PhoneException(PhoneTrouble.Missing);
    public PhoneItem? Look(string phone, string id) => null;
    public byte[]? Picture(string phone, string file) => null;
    public Stream Open(string phone, string file) => throw new PhoneException(PhoneTrouble.Missing);
}
