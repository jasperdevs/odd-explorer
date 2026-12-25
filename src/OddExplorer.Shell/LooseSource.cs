using System.Text;

namespace OddExplorer.Shell;

public enum LooseKind { Files, Picture, Address, Text }

/// <summary>
/// What another program drags or has copied that is not a file on a disk: a mail, an attachment, a picture of a web page.
/// Made and closed on the window's thread. When it can wait, Receive runs on another one, and before it is closed.
/// </summary>
public abstract class LooseSource : IDisposable
{
    /// <summary>What there is, the best first. Only looks, and reads nothing.</summary>
    public abstract IReadOnlyList<LooseKind> Kinds { get; }

    /// <summary>
    /// Called once when it was let go, before Receive. false: the other program gives it only until it has its answer, so
    /// Receive has to run right here.
    /// </summary>
    public virtual bool Begin(LooseFolder folder) => false;

    /// <summary>Writes all files into the folder and returns when that is done. What did not work is in its Problems.</summary>
    public void Receive(LooseFolder folder)
    {
        try
        {
            Read(folder);
            // It said that it has files, and then there were none. Often there is an address, at least.
            if (folder.Results.Count == 0 && folder.Problems.Count == 0)
                folder.Add(new("", LooseTrouble.BrokeOff));
        }
        catch (LooseException ex) { folder.Add(new("", ex.Why)); }
        folder.Finish();
    }

    private protected abstract void Read(LooseFolder folder);

    private protected static void WriteLink((string Address, string? Title)? page, LooseFolder folder)
    {
        if (page is { } there && WebLinks.Make(there.Address, there.Title) is { } link)
            folder.Write(link.Name, -1, null, null, output => output.Write(link.Content));
    }

    /// <summary>".png" and ".jpg" can be saved as they are, ".bmp" is what Windows keeps on its clipboard.</summary>
    public virtual (byte[] Data, string Extension)? Picture() => null;
    public virtual (string Address, string? Title)? Address() => null;
    public virtual string? Text() => null;

    public virtual void Dispose() => GC.SuppressFinalize(this);
}

/// <summary>A web address as a file that the system opens in the browser.</summary>
public static class WebLinks
{
    /// <summary>null when it is not the address of a page: "javascript:" and "file:" are not kept.</summary>
    public static (string Name, byte[] Content)? Make(string address, string? title)
    {
        if (Check(address) is not { } page)
            return null;
        string url = page.AbsoluteUri; // without line breaks: a second line would be a setting of its own
        string name = title?.Trim() is { Length: > 0 } said && Check(said) is null ? said : page.Host + (page.AbsolutePath is "/" ? "" : " " + Uri.UnescapeDataString(page.Segments[^1]).Trim('/'));
        name = LooseNames.Clean(name.ReplaceLineEndings(" ").Replace('/', '-').Replace('\\', '-'));
        if (OperatingSystem.IsWindows())
            return (name + ".url", Encoding.ASCII.GetBytes($"[InternetShortcut]\r\nURL={url}\r\n"));
        if (OperatingSystem.IsMacOS())
            return (name + ".webloc", Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" \"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">\n"
                + $"<plist version=\"1.0\">\n<dict>\n\t<key>URL</key>\n\t<string>{System.Security.SecurityElement.Escape(url)}</string>\n</dict>\n</plist>\n"));
        return (name + ".desktop", Encoding.UTF8.GetBytes($"[Desktop Entry]\nType=Link\nName={name.Replace("\\", "\\\\")}\nURL={url}\nIcon=text-html\n"));
    }

    private static Uri? Check(string address) => Uri.TryCreate(address.Trim('\0', ' ', '\r', '\n'), UriKind.Absolute, out var page) && (page.Scheme == Uri.UriSchemeHttp || page.Scheme == Uri.UriSchemeHttps) && page.Host.Length > 0 ? page : null;

    /// <summary>text/x-moz-url and _NETSCAPE_URL: the address, a line break, and the title. The first is UTF-16, the second mostly not.</summary>
    internal static (string Address, string? Title)? ReadPair(byte[]? data)
    {
        if (data is not { Length: > 1 })
            return null;
        string[] lines = (data[1] == 0 ? Encoding.Unicode : Encoding.UTF8).GetString(data).Trim('\uFEFF', '\0').Split('\n');
        return Check(lines[0]) is null ? null : (lines[0].Trim(), lines.Length > 1 && lines[1].Trim().Length > 0 ? lines[1].Trim() : null);
    }

    /// <summary>The first page of a text/uri-list.</summary>
    internal static (string Address, string? Title)? ReadList(byte[]? data) => data is null ? null
        : Encoding.UTF8.GetString(data).Split(['\r', '\n', '\0'], StringSplitOptions.RemoveEmptyEntries).Where(line => !line.StartsWith('#')).Select(line => Check(line) is null ? ((string, string?)?)null : (line.Trim(), null)).FirstOrDefault(page => page is not null);

    internal static bool IsPng(byte[] data) => data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

    /// <summary>For what a program calls an address itself. Then a space in it is only a mistake.</summary>
    internal static bool IsPage(string address) => Check(address) is not null;

    /// <summary>Whether a text is only one address.</summary>
    public static bool IsAddress(string text) => !text.Trim().Any(char.IsWhiteSpace) && Check(text) is not null;
}

/// <summary>Text that was copied.</summary>
public static class LooseText
{
    /// <summary>Each line says where a file is. That is no text somebody wants to keep: most likely the files were meant.</summary>
    public static bool IsPaths(string text)
    {
        string[] lines = [.. text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(line => line.Trim().Trim('"')).Where(line => line.Length > 0)];
        if (lines.Length == 0)
            return false;
        if (OperatingSystem.IsWindows())
            return lines.All(line => line.StartsWith("file://", StringComparison.OrdinalIgnoreCase) || line.IndexOfAny(['<', '>', '|', '*', '?']) < 0
                && (line.Length > 2 && char.IsAsciiLetter(line[0]) && line[1] == ':' && line[2] is '\\' or '/' || line.StartsWith(@"\\", StringComparison.Ordinal) && line.IndexOf('\\', 2) > 2));
        // Here a comment in a program starts like a path, so one of them has to be there.
        return lines.All(line => line.StartsWith('/') || line.StartsWith("file://", StringComparison.Ordinal))
            && lines.Take(50).Any(line => line.StartsWith("file://", StringComparison.Ordinal) || File.Exists(line) || Directory.Exists(line));
    }
}
