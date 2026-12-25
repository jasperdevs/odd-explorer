using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using OddExplorer.Engine;

namespace OddExplorer.Commands;

// What --json writes. Other people's scripts read these, so a field never goes away and never gets another meaning.

public sealed record FileRow(string Path, string Name, string Folder, string Kind, bool IsFolder, long? Size, DateTimeOffset? Modified, DateTimeOffset? Created = null, bool? Hidden = null, bool? Link = null, string? Excerpt = null);
public sealed record CountRow(long Count);
public sealed record DoneRow(string? File, string? Output = null, string? Error = null, string? Message = null);
public sealed record StepRow(string Step, int Count, string Name, IReadOnlyList<string>? Outputs = null);
public sealed record TrashRow(string? File, string Name, string Trashed, bool IsFolder, long? Size, DateTimeOffset? Deleted);
public sealed record UnfinishedRow(int Number, string Step, IReadOnlyList<string> Files, string? ToFolder, DateTimeOffset? Started, bool CanUndo);
public sealed record SizeRow(string Path, string Name, bool IsFolder, long Size, long Files);
public sealed record DuplicateRow(long Size, long Wasted, IReadOnlyList<string> Files);
public sealed record CompareRow(string File, string Copy, string State);
public sealed record PlaceRow(string Name, string? Path, string Kind, long? Size = null, long? Free = null, string? Format = null, bool? CanEject = null);
public sealed record FactsRow(string File, string Kind, bool IsFolder, long? Size, DateTimeOffset? Modified, DateTimeOffset? Created, IReadOnlyDictionary<string, string> Facts);
public sealed record TextRow(string File, string Text);
public sealed record StatusRow(string State, long Files, long Folders, long UnreadableFolders, IReadOnlyList<SearchedRow> Searched, InsideRow Inside, DateTimeOffset? Saved, string Data, bool IsAppOpen, IReadOnlyList<string> Notes);
public sealed record SearchedRow(string Folder, bool IsConnected, bool IsWatched);
public sealed record InsideRow(bool IsOn, long Read, long Waiting, long Skipped, long Size);
public sealed record FolderRow(string Folder);
public sealed record SettingRow(string Name, string Value, string Values, string About);
public sealed record UpdateRow(string Version, string Newest, bool IsNewer);
public sealed record NewsRow(string Version, string Text);
public sealed record AboutRow(string Version, string Data, string Index, string Log, string Website, string Source, string Help, string Support);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(FileRow))]
[JsonSerializable(typeof(CountRow))]
[JsonSerializable(typeof(DoneRow))]
[JsonSerializable(typeof(StepRow))]
[JsonSerializable(typeof(TrashRow))]
[JsonSerializable(typeof(UnfinishedRow))]
[JsonSerializable(typeof(SizeRow))]
[JsonSerializable(typeof(DuplicateRow))]
[JsonSerializable(typeof(CompareRow))]
[JsonSerializable(typeof(PlaceRow))]
[JsonSerializable(typeof(FactsRow))]
[JsonSerializable(typeof(TextRow))]
[JsonSerializable(typeof(StatusRow))]
[JsonSerializable(typeof(FolderRow))]
[JsonSerializable(typeof(SettingRow))]
[JsonSerializable(typeof(UpdateRow))]
[JsonSerializable(typeof(NewsRow))]
[JsonSerializable(typeof(AboutRow))]
internal sealed partial class RowJson : JsonSerializerContext
{
    /// <summary>Names of files in all alphabets stay readable.</summary>
    public static RowJson Rows => s_rows ??= new(new JsonSerializerOptions(Default.GeneratedSerializerOptions!) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    private static RowJson? s_rows;
}

/// <summary>For docs/COMMANDS.md: which command writes what, and what each field says.</summary>
public static class JsonFields
{
    public static IReadOnlyList<(string Commands, Type Row)> Rows { get; } =
    [
        ("search, list, recent, phone", typeof(FileRow)),
        ("search --count", typeof(CountRow)),
        ("copy, move, duplicate, rename, rename-many, new-folder, new-file, link, delete, zip, extract, rotate, print, background, keep-here, free-up, put-back, empty-trash, duplicates --delete, eject, phone -o", typeof(DoneRow)),
        ("trash", typeof(TrashRow)),
        ("undo, redo", typeof(StepRow)),
        ("unfinished", typeof(UnfinishedRow)),
        ("sizes, largest", typeof(SizeRow)),
        ("duplicates", typeof(DuplicateRow)),
        ("compare", typeof(CompareRow)),
        ("places", typeof(PlaceRow)),
        ("facts", typeof(FactsRow)),
        ("text", typeof(TextRow)),
        ("index", typeof(StatusRow)),
        ("each part of searched", typeof(SearchedRow)),
        ("inside", typeof(InsideRow)),
        ("folders, left-out, inside-files, favorites", typeof(FolderRow)),
        ("settings", typeof(SettingRow)),
        ("update", typeof(UpdateRow)),
        ("news", typeof(NewsRow)),
        ("about", typeof(AboutRow)),
    ];

    public static IReadOnlyDictionary<string, string> About { get; } = new Dictionary<string, string>
    {
        ["path"] = "where it is, in full", ["name"] = "what it is called", ["folder"] = "the folder it is in, or a folder of the list", ["kind"] = "`folder`, `document`, `picture`, `video`, `audio`, `archive`, `code`, `app`, or `other`. For `places`: `drive`, `phone`, `camera`, `favorite`, `cloud`, `network`, or `trash`",
        ["isFolder"] = "`true` for a folder", ["size"] = "bytes", ["modified"] = "when it was changed", ["created"] = "when it was made", ["hidden"] = "it is kept out of sight", ["link"] = "it leads to something else",
        ["excerpt"] = "the words around what was found in it", ["count"] = "how many", ["file"] = "what the command worked on, in full", ["output"] = "where it is now, or the new one", ["error"] = "a short word that never changes, see below",
        ["message"] = "the same for people. It can change", ["step"] = "`copy`, `move`, `delete`, `delete-forever`, `rename`, `new`, `link`, or `put-back`", ["outputs"] = "what is there now", ["trashed"] = "where it is in the trash", ["deleted"] = "when it was deleted",
        ["number"] = "its number for `unfinished`", ["files"] = "the files, or how many", ["toFolder"] = "where it was going", ["started"] = "when it began", ["canUndo"] = "nothing of it was deleted for good", ["wasted"] = "bytes that the extra copies take",
        ["copy"] = "the other file", ["state"] = "`same`, `different`, `missing`, or `extra`. For `index`: `ready`, `loading`, or `reading`", ["free"] = "free bytes", ["format"] = "how the drive is formatted", ["canEject"] = "it can be taken out",
        ["facts"] = "what the file says about itself, such as `Title`, `Length`, or `Camera`", ["text"] = "the words", ["folders"] = "how many folders", ["unreadableFolders"] = "folders that need more rights", ["searched"] = "the folders that are searched",
        ["inside"] = "the search inside files", ["saved"] = "when the list was saved", ["data"] = "where OddExplorer keeps its things", ["isAppOpen"] = "the app answered, so the list is up to date", ["notes"] = "what is worth knowing",
        ["isConnected"] = "the drive is there", ["isWatched"] = "changes are seen at once", ["isOn"] = "it is used", ["read"] = "files that were read", ["waiting"] = "files that are still to be read", ["skipped"] = "files that could not be read",
        ["value"] = "how it is set", ["values"] = "what it can be", ["about"] = "what it does", ["version"] = "the version that you have, or that the news are about", ["newest"] = "the newest version", ["isNewer"] = "there is a newer one",
        ["index"] = "where the list of your files is", ["log"] = "where the logs are", ["website"] = "the website", ["source"] = "the source code", ["help"] = "where to ask", ["support"] = "where to donate",
    };

    /// <summary>All that `error` can be.</summary>
    public static IReadOnlyList<string> Problems { get; } =
        ["not-found", "no-access", "in-use", "name-taken", "name-empty", "name-not-allowed", "name-too-long", "no-space", "too-large", "not-read", "not-written", "check-failed", "may-be-torn", "copy-not-safe", "changed", "drive-gone", "into-itself", "kind-differs",
         "no-trash", "not-in-trash", "place-unknown", "online-only", "damaged", "needs-password", "needs-rights", "lost-parts", "not-a-file", "not-a-folder", "not-ready", "offline", "other"];
}

internal static class Kinds
{
    public static string Name(FileKind kind) => kind.ToString().ToLowerInvariant();
    public const string Choices = "folder|document|picture|video|audio|archive|code|app|other";
}
