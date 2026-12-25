namespace OddExplorer.Commands.Tests;

/// <summary>With a made-up phone: no test asks a real one.</summary>
public sealed class PhoneCommandTests : IDisposable
{
    private readonly Room _room = new();
    public PhoneCommandTests() => _room.Phone.IsAway = false;
    public void Dispose() => _room.Dispose();

    [Fact]
    public async Task Places_shows_it_and_phone_lists_it()
    {
        var place = (await _room.Do("places", "--kind", "phone", "--json")).Row;
        Assert.Equal(("Pixel 7", "phone"), (place.GetProperty("name").GetString(), place.GetProperty("kind").GetString()));
        Assert.Equal(["Pixel 7/Internal storage"], (await _room.Do("phone", "Pixel 7")).Lines);
        var rows = (await _room.Do("phone", "pixel 7\\Internal storage\\DCIM\\Camera", "--json")).Rows;
        Assert.Equal(["Pixel 7/Internal storage/DCIM/Camera/IMG_1.jpg", "Pixel 7/Internal storage/DCIM/Camera/IMG_2.jpg", "Pixel 7/Internal storage/DCIM/Camera/IMG_3.jpg"], rows.Select(row => row.GetProperty("path").GetString()));
        Assert.Equal((100_000, "picture"), (rows[0].GetProperty("size").GetInt64(), rows[0].GetProperty("kind").GetString()));
    }

    [Fact]
    public async Task It_copies_and_undo_takes_that_back()
    {
        string to = _room["From the phone"];
        Assert.Equal([Path.Combine(to, "DCIM"), Path.Combine(to, "notes.txt")], (await _room.Do("phone", "Pixel 7/Internal storage/DCIM", "Pixel 7/Internal storage/notes.txt", "-o", to, "--dry-run")).Lines);
        Assert.False(_room.Has("From the phone"));
        Assert.Equal([Path.Combine(to, "DCIM"), Path.Combine(to, "notes.txt")], (await _room.Do("phone", "Pixel 7/Internal storage/DCIM", "Pixel 7/Internal storage/notes.txt", "-o", to)).Lines.Order());
        Assert.Equal(["DCIM", "notes.txt"], _room.Names("From the phone")); // and no hidden folder
        Assert.Equal(200_000, new FileInfo(_room["From the phone/DCIM/Camera/IMG_2.jpg"]).Length);
        // The name is taken now, and nobody said what to do.
        var again = await _room.Run("phone", "Pixel 7/Internal storage/notes.txt", "-o", to, "--json");
        Assert.Equal((1, "name-taken"), (again.Code, again.Row.GetProperty("error").GetString()));
        await _room.Do("phone", "Pixel 7/Internal storage/notes.txt", "-o", to, "--if-exists", "keep-both");
        Assert.True(_room.Has("From the phone/notes (2).txt"));
        await _room.Do("undo");
        Assert.False(_room.Has("From the phone/notes (2).txt"));
        await _room.Do("undo");
        Assert.Empty(_room.Names("From the phone"));
    }

    [Fact]
    public async Task What_does_not_work_is_said()
    {
        async Task<string?> Error(params string[] words) => (await _room.Run([.. words, "--json"])).Row.GetProperty("error").GetString();
        Assert.Equal("not-found", await Error("phone", "Nokia"));
        Assert.Equal("not-found", await Error("phone", "Pixel 7/Internal storage/Nothing"));
        Assert.Equal("not-found", await Error("phone", "Pixel 7/Internal storage/Nothing", "-o", _room.Files));
        _room.Phone.IsLocked = true;
        Assert.Equal("no-access", await Error("phone", "Pixel 7"));
        _room.Phone.IsLocked = false;
        _room.Phone.EndsAfter = 1000;
        Assert.Equal("drive-gone", await Error("phone", "Pixel 7/Internal storage/DCIM/Camera/IMG_1.jpg", "-o", _room.Files));
        Assert.Empty(_room.Names());
        Assert.Equal("not-found", await Error("phone", "Pixel 7"));
    }
}
