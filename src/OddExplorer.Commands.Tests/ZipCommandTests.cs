namespace OddExplorer.Commands.Tests;

public sealed class ZipCommandTests : IDisposable
{
    private readonly Room _room = new();
    public void Dispose() => _room.Dispose();

    [Fact]
    public async Task Zip_and_extract_give_the_same_files_and_can_be_undone()
    {
        string folder = _room.Folder("Papers");
        _room.File("Papers/a.txt", "one");
        _room.File("Papers/In/b.txt", "two");
        string zip = Path.Combine(_room.Files, "Papers.zip");
        Assert.Equal(zip, (await _room.Do("zip", folder, "--dry-run")).Lines.Single());
        Assert.False(File.Exists(zip));
        Assert.Equal([zip], (await _room.Do("zip", folder)).Lines);
        Assert.Equal(["Papers/In/b.txt", "Papers/a.txt"], (await _room.Do("extract", zip, "--list")).Lines.Order(StringComparer.Ordinal));
        string to = Path.Combine(_room.Files, "Out");
        Assert.Equal([Path.Combine(to, "Papers")], (await _room.Do("extract", zip, "-o", to)).Lines);
        Assert.Equal("two", _room.Text("Out/Papers/In/b.txt"));
        await _room.Do("undo");
        Assert.False(Directory.Exists(Path.Combine(to, "Papers")));
        // The name is taken now.
        Assert.Equal([Path.Combine(_room.Files, "Papers (2).zip")], (await _room.Do("zip", folder)).Lines);
    }

    [Fact]
    public async Task Zip_adds_to_one_that_is_there()
    {
        string a = _room.File("a.txt", "one"), b = _room.File("b.txt", "two"), zip = Path.Combine(_room.Files, "a.zip");
        Assert.Equal("not-found", (await _room.Run("zip", a, "-o", zip, "--add", "--json")).Row.GetProperty("error").GetString());
        await _room.Do("zip", a);
        await _room.Do("zip", b, "-o", zip, "--add", "--dry-run");
        Assert.Equal(["a.txt"], (await _room.Do("extract", zip, "--list")).Lines);
        await _room.Do("zip", b, "-o", zip, "--add");
        Assert.Equal(["a.txt", "b.txt"], (await _room.Do("extract", zip, "--list")).Lines.Order());
        await _room.Do("undo");
        Assert.Equal(["a.txt"], (await _room.Do("extract", zip, "--list")).Lines);
        Assert.Equal(["a.txt", "a.zip", "b.txt"], _room.Names());
    }

    [Fact]
    public async Task Extract_says_what_is_no_zip()
    {
        Assert.Equal("damaged", (await _room.Run("extract", _room.File("a.zip"), "--list", "--json")).Row.GetProperty("error").GetString());
        Assert.Equal("damaged", (await _room.Run("extract", _room.File("b.zip"), "--json")).Row.GetProperty("error").GetString());
        Assert.Equal("kind-differs", (await _room.Run("extract", _room.Folder("F.zip"), "--json")).Row.GetProperty("error").GetString());
        Assert.Equal(["F.zip", "a.zip", "b.zip"], _room.Names());
    }
}
