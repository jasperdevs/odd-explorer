using System.Text;
using System.Text.Json;
using Odd.Commands;
using OddExplorer.Files;

namespace OddExplorer.Commands.Tests;

/// <param name="Code">What a script asks for first.</param>
internal sealed record Said(int Code, string Out, string Error)
{
    public string[] Lines => Out.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
    public JsonElement[] Rows => [.. Lines.Select(line => JsonDocument.Parse(line).RootElement)];
    public JsonElement Row => Assert.Single(Rows);
    public override string ToString() => $"{Code}\n{Out}\n{Error}";
}

/// <summary>A made-up computer: a folder for files, one for what OddExplorer keeps, and a trash. Nothing of the real one is read or changed.</summary>
internal sealed class Room : IDisposable
{
    public string Root { get; }
    public string Files { get; }
    public Home Home { get; init; }

    /// <summary>Not connected, until a test wants it.</summary>
    public OddExplorer.Tests.MadeUpPhone Phone { get; } = new() { IsAway = true };

    public Room()
    {
        string temp = Path.GetTempPath();
        if (OperatingSystem.IsMacOS() && temp.StartsWith("/var/", StringComparison.Ordinal))
            temp = "/private" + temp; // it is behind a link there
        Root = Path.Combine(temp, "oddexplorer-commands-tests", Guid.NewGuid().ToString("N")[..10]);
        Files = Path.Combine(Root, "files");
        Directory.CreateDirectory(Files);
        Directory.CreateDirectory(Path.Combine(Root, "data"));
        Home = Home.In(Path.Combine(Root, "data")) with
        {
            Trash = new FolderTrash(Path.Combine(Root, "trash")),
            Starts = (_, _) => Assert.Fail("A command started the app."), Opens = _ => Assert.Fail("A command opened a file."), Web = new Nowhere(),
            Prints = _ => throw new InvalidOperationException("A command printed."), SetsBackground = _ => throw new InvalidOperationException("A command changed the background."),
            Phones = new(Phone),
        };
        // Without folders of its own it would read all drives of this computer.
        Settings($$"""{"HasSetUp":true,"Folders":[{{JsonSerializer.Serialize(Files)}}]}""");
    }

    public void Settings(string json) => System.IO.File.WriteAllText(Home.Settings, json);

    public string this[string name] => Path.Combine(Files, name.Replace('/', Path.DirectorySeparatorChar));

    public string File(string name, string text = "text")
    {
        string path = this[name];
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path, text);
        return path;
    }

    public string Folder(string name) => Directory.CreateDirectory(this[name]).FullName;
    public bool Has(string name) => Path.Exists(this[name]);
    public string Text(string name) => System.IO.File.ReadAllText(this[name]);
    public string[] Names(string name = "") => [.. Directory.EnumerateFileSystemEntries(this[name]).Select(path => Path.GetFileName(path)!).Order(StringComparer.Ordinal)];

    /// <summary>As in a script, where nobody can answer.</summary>
    public Task<Said> Run(params string[] words) => Run(words, answers: null);

    /// <param name="answers">What somebody types in a terminal. Null: there is none.</param>
    /// <param name="input">What comes through the pipe.</param>
    public async Task<Said> Run(string[] words, string? answers, string? input = null, CancellationToken stop = default)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        using var terminal = new Terminal(output, error, answers, input is null ? null : new MemoryStream(Encoding.UTF8.GetBytes(input)));
        int code = await ExplorerCommands.For(Home).RunAsync(words, terminal, stop);
        return new Said(code, output.ToString(), error.ToString());
    }

    public async Task<Said> Do(params string[] words)
    {
        var said = await Run(words);
        Assert.True(said.Code == 0, string.Join(' ', words) + ": " + said);
        return said;
    }

    public void Dispose()
    {
        for (int i = 0; ; i++)
        {
            try
            {
                Directory.Delete(Root, recursive: true);
                return;
            }
            catch (Exception ex) when (i < 20 && ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(50);
            }
        }
    }

    private sealed class Nowhere : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop) => throw new HttpRequestException("There is no internet in a test.");
    }
}

/// <summary>A trash in a folder that several processes, or several homes in a test, can share: what it knows is on the disk.</summary>
internal sealed class FolderTrash(string folder) : ITrash
{
    public Func<string, bool> Takes { get; set; } = _ => true;

    public TrashedItem? Put(string path)
    {
        if (!Takes(path))
            return null;
        if (Folder.Get(path) is not { } entry)
            throw new FileNotFoundException(null, path);
        Directory.CreateDirectory(folder);
        string to = Path.Combine(folder, Guid.NewGuid().ToString("N"));
        File.WriteAllText(to + ".from", path);
        Move(path, to);
        return new TrashedItem(to, path, File.GetLastWriteTimeUtc(to + ".from"), entry);
    }

    public void Restore(TrashedItem item, string to)
    {
        if (Path.Exists(to))
            throw new IOException("It is taken.");
        Move(item.Path, to);
        File.Delete(item.Path + ".from");
    }

    private static void Move(string from, string to)
    {
        if (File.Exists(from))
            File.Move(from, to);
        else
            Directory.Move(from, to);
    }

    public IReadOnlyList<TrashedItem> List() => !Directory.Exists(folder) ? [] : [.. Directory.EnumerateFiles(folder, "*.from").Select(note =>
    {
        string from = File.ReadAllText(note);
        return new TrashedItem(note[..^5], from, File.GetLastWriteTimeUtc(note), Folder.Get(note[..^5])!.Value with { Name = Path.GetFileName(from) });
    })];

    public void Remove(TrashedItem item)
    {
        if (Directory.Exists(item.Path))
            Directory.Delete(item.Path, recursive: true);
        else
            File.Delete(item.Path);
        File.Delete(item.Path + ".from");
    }

    public void Empty()
    {
        foreach (var item in List())
            Remove(item);
    }

    public bool Works(string path) => Takes(path);
}
