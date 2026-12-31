using System.Buffers;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Keypaste.Core.Agents;

namespace Keypaste.Core.Projects;

/// <summary>The project and stage a folder's <c>.env</c> holds, by their IDs, so a rename of either changes nothing.</summary>
/// <param name="ProjectId">The project's ID.</param>
/// <param name="StageId">The stage's ID.</param>
internal sealed record KeptEnvPlace(string ProjectId, string StageId)
{
    /// <summary>The place a project and stage are at, each given an ID where it has none. The caller saves.</summary>
    internal static KeptEnvPlace Ensure(Vault vault, string project, string stage)
    {
        ProjectRecords.EnsurePlace(vault, project, stage);
        return Find(vault.ReadEnvSnapshot(), project, stage)!;
    }

    /// <summary>The place a project and stage are at, or null when either has no ID yet.</summary>
    internal static KeptEnvPlace? Find(EnvSnapshot snapshot, string project, string stage) =>
        new ProjectPlaces(ProjectRecordText.Parse(snapshot.Records)).LiveNamed(project)
            .SelectMany(place => place.LiveStages(stage).Select(found => new KeptEnvPlace(place.Id, found.Id)))
            .FirstOrDefault();

    /// <summary>The names the place goes by now, or null once it was deleted, here or in a copy merged since, whatever goes by its name now.</summary>
    internal (string Project, string Stage)? Names(EnvSnapshot snapshot)
    {
        var places = new ProjectPlaces(ProjectRecordText.Parse(snapshot.Records));
        return places.Find(places.KeyOf(ProjectId)) is { } project
            && project.Stages.FirstOrDefault(each => string.Equals(each.Key, places.KeyOf(StageId), StringComparison.Ordinal)) is { IsLive: true } stage
            && snapshot.Entries.Any(entry => !entry.IsInReservedGroup && entry.IsTaggedInto(project.Names[0], stage.Names[0]))
            ? (project.Names[0], stage.Names[0]) : null;
    }

    /// <summary>The project's name now, whether or not the stage is still there, or null once it was deleted or has no items.</summary>
    internal string? ProjectName(EnvSnapshot snapshot)
    {
        var places = new ProjectPlaces(ProjectRecordText.Parse(snapshot.Records));
        return places.Find(places.KeyOf(ProjectId)) is { IsLive: true } project && EnvResolution.ProjectExists(snapshot, project.Names[0]) ? project.Names[0] : null;
    }

    /// <summary>The vault's entries without those of another project that goes by the same name, as two made on two computers do.</summary>
    internal EnvSnapshot Own(EnvSnapshot snapshot, Func<ProjectMemberships> memberships)
    {
        if (Names(snapshot) is not var (project, _) || new ProjectPlaces(ProjectRecordText.Parse(snapshot.Records)).LiveNamed(project).Count < 2)
        {
            return snapshot;
        }

        var read = memberships();
        return snapshot with
        {
            Entries = [.. snapshot.Entries.Where(entry => !entry.IsTaggedInto(project) || (entry.Uuid is { } item && read.Of(item, ProjectId) == StageMembership.Member))],
        };
    }
}

/// <summary>One folder's file the person turned on.</summary>
/// <param name="Folder">The folder, by its canonical path.</param>
/// <param name="Name">The file's name, such as <c>.env</c>.</param>
/// <param name="Place">What it holds.</param>
/// <param name="Reader">What reads it.</param>
/// <param name="GitTold">The most Git exposure the person was told of and went on with.</param>
internal sealed record KeptEnvChoice(string Folder, string Name, KeptEnvPlace Place, KeptEnvReader Reader, KeptEnvGit GitTold)
{
    /// <summary>Its parts a later keypaste added (<see cref="LaterParts"/>).</summary>
    internal string? Later { get; init; }

    /// <summary>Whether this is the file of that name in that folder.</summary>
    internal bool IsAt(string folder, string name) => string.Equals(Folder, folder, PathIdentity.Comparison) && string.Equals(Name, name, PathIdentity.Comparison);
}

/// <summary>A folder a project is linked to, whether or not a file is kept there.</summary>
/// <param name="Folder">The folder, by its canonical path.</param>
/// <param name="Place">The project, and the stage its file holds or last held.</param>
internal sealed record KeptEnvLink(string Folder, KeptEnvPlace Place)
{
    /// <summary>Its parts a later keypaste added (<see cref="LaterParts"/>).</summary>
    internal string? Later { get; init; }

    internal bool IsAt(string folder) => string.Equals(Folder, folder, PathIdentity.Comparison);
}

/// <summary>
/// This computer's kept files, in the vault: only a program holding the open vault can turn one on, switch it or name a folder, so no
/// agent and no file on the disk can. The record is the home's own, since a folder's path means nothing on another computer.
/// </summary>
internal static class KeptEnvChoices
{
    internal const string FilesField = "files";

    private const string _keyField = "key";
    private const string _foldersField = "folders";

    /// <summary>The title of a home's record.</summary>
    internal static string Title(string home) => $"env-files-{home}";

    /// <summary>The choices a home made that this version can read, or none.</summary>
    internal static IReadOnlyList<KeptEnvChoice> Read(Vault vault, string home) => [.. Held(vault, home, _files).Select(each => each.Read).OfType<KeptEnvChoice>()];

    /// <summary>The folders a home linked, in the order they were, or none.</summary>
    internal static IReadOnlyList<KeptEnvLink> ReadLinks(Vault vault, string home) => [.. Held(vault, home, _links).Select(each => each.Read).OfType<KeptEnvLink>()];

    /// <summary>Replaces a home's linked folders. The caller saves.</summary>
    /// <exception cref="VaultNotSavedException">A newer keypaste keeps them in a form this one can't read.</exception>
    internal static bool WriteLinks(Vault vault, string home, IReadOnlyList<KeptEnvLink> links) =>
        (links.Count > 0 || Field(vault, home, _foldersField) is not null) && Set(vault, home, _links, links, off: null);

    /// <summary>Replaces a home's choices, leaving those this version can't read as they are. The caller saves.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="home">The home.</param>
    /// <param name="choices">The choices.</param>
    /// <param name="off">A file the person turned off, whose choice goes even where this version can't read it, or null.</param>
    /// <exception cref="VaultNotSavedException">A newer keypaste keeps them in a form this one can't read.</exception>
    internal static bool Write(Vault vault, string home, IReadOnlyList<KeptEnvChoice> choices, (string Folder, string Name)? off = null) =>
        Set(vault, home, _files, choices, off)
        | (Key(vault, home) is null && Set(vault, home, _keyField, Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))));

    /// <summary>Whether a choice for a file is one this version can't read, as a newer keypaste may leave.</summary>
    internal static bool HoldsUnread(Vault vault, string home, string folder, string name) =>
        Held(vault, home, _files).Any(each => each.Read is null && IsPlace(each, _files, folder, name));

    /// <summary>Whether a newer keypaste may keep any file in a form that doesn't tell this version which, so none can be said to be off.</summary>
    internal static bool MayHoldAny(Vault vault, string home) =>
        ItemsOf(Field(vault, home, FilesField), _files) is not { } held || held.Exists(each => each is { Read: null } and ({ Folder: null } or { Name: null }));

    /// <summary>One kind of record: its field, how its items are read and written, and the parts this version knows.</summary>
    private sealed record Kind<T>(string Field, JsonTypeInfo<T> Type, string[] Parts, Func<T, T?> Whole, Func<T, string?> LaterOf, Func<T, string?, T> With, Func<T, (string Folder, string? Name)> PlaceOf)
        where T : class;

    private static readonly Kind<KeptEnvChoice> _files = new(
        FilesField, KeptEnvJson.Default.KeptEnvChoice, ["folder", "name", "place", "reader", "gitTold"],
        choice => choice is { Folder: not null, Name: not null, Place: { ProjectId: not null, StageId: not null } }
            ? choice with
            {
                // What this version doesn't know counts as the strictest: a form every reader takes, and the person told of no exposure.
                Reader = Enum.IsDefined(choice.Reader) ? choice.Reader : KeptEnvReader.Any,
                GitTold = Enum.IsDefined(choice.GitTold) ? choice.GitTold : KeptEnvGit.Ignored,
            }
            : null,
        choice => choice.Later, (choice, later) => choice with { Later = later }, choice => (choice.Folder, choice.Name));

    private static readonly Kind<KeptEnvLink> _links = new(
        _foldersField, KeptEnvJson.Default.KeptEnvLink, ["folder", "place"],
        link => link is { Folder: not null, Place: { ProjectId: not null, StageId: not null } } ? link : null,
        link => link.Later, (link, later) => link with { Later = later }, link => (link.Folder, null));

    /// <summary>One item as stored: what it reads as, or null, its text, and the file or folder it is for where that can be told.</summary>
    private sealed record Item<T>(T? Read, string Text, string? Folder, string? Name)
        where T : class;

    private static List<Item<T>> Held<T>(Vault vault, string home, Kind<T> kind)
        where T : class =>
        ItemsOf(Field(vault, home, kind.Field), kind) ?? [];

    /// <summary>Each item of a stored list; none where nothing is stored or the text is damaged, which the next choice replaces, and null for JSON that is no list, as a newer keypaste may write.</summary>
    private static List<Item<T>>? ItemsOf<T>(string? text, Kind<T> kind)
        where T : class
    {
        if (text is not { Length: > 0 })
        {
            return [];
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.ValueKind == JsonValueKind.Array ? [.. document.RootElement.EnumerateArray().Select(element => ItemOf(element, kind))] : null;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static Item<T> ItemOf<T>(JsonElement element, Kind<T> kind)
        where T : class
    {
        T? read = null;

        if (element.ValueKind == JsonValueKind.Object)
        {
            try
            {
                read = element.Deserialize(kind.Type) is { } item && kind.Whole(item) is { } whole ? kind.With(whole, LaterParts.Of(element, kind.Parts)) : null;
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                // Kept as it is.
            }
        }

        return new(read, element.GetRawText(), Text("folder"), Text("name"));

        string? Text(string part)
        {
            try
            {
                return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(part, out var held) && held.ValueKind == JsonValueKind.String ? held.GetString() : null;
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }
    }

    private static bool IsPlace<T>(Item<T> item, Kind<T> kind, string folder, string? name)
        where T : class =>
        string.Equals(item.Folder, folder, PathIdentity.Comparison) && (kind.Field == _foldersField || string.Equals(item.Name, name, PathIdentity.Comparison));

    /// <summary>
    /// Writes a list: what of an item is as it was read stays as it was written, and an item this version can't read stays too, unless the
    /// list has one for its file or folder.
    /// </summary>
    private static bool Set<T>(Vault vault, string home, Kind<T> kind, IReadOnlyList<T> items, (string Folder, string Name)? off)
        where T : class
    {
        var held = ItemsOf(Field(vault, home, kind.Field), kind)
            ?? throw new VaultNotSavedException("a newer keypaste keeps this computer's project folders in a form this version can't read; update keypaste to change them");

        var buffer = new ArrayBufferWriter<byte>();

        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();

            foreach (var item in items)
            {
                if (held.Find(each => item.Equals(each.Read)) is { } same)
                {
                    writer.WriteRawValue(same.Text);
                    continue;
                }

                var before = held.Find(each => each.Read is { } read && kind.PlaceOf(read) == kind.PlaceOf(item));
                var asRead = before is null ? default : JsonSerializer.SerializeToElement(before.Read!, kind.Type);
                var asWritten = before is null ? default : JsonElement.Parse(before.Text);
                writer.WriteStartObject();

                foreach (var part in JsonSerializer.SerializeToElement(item, kind.Type).EnumerateObject())
                {
                    var stays = before is not null && asRead.TryGetProperty(part.Name, out var read) && JsonElement.DeepEquals(read, part.Value);
                    writer.WritePropertyName(part.Name);
                    (stays && asWritten.TryGetProperty(part.Name, out var written) ? written : part.Value).WriteTo(writer);
                }

                LaterParts.Write(writer, kind.LaterOf(item));
                writer.WriteEndObject();
            }

            foreach (var unread in held.Where(each => each.Read is null
                && !items.Any(item => kind.PlaceOf(item) is var (folder, name) && IsPlace(each, kind, folder, name))
                && !(off is var (offFolder, offName) && IsPlace(each, kind, offFolder, offName))))
            {
                writer.WriteRawValue(unread.Text);
            }

            writer.WriteEndArray();
        }

        return Set(vault, home, kind.Field, Encoding.UTF8.GetString(buffer.WrittenSpan));
    }

    /// <summary>The key a home's marks are made with, which is nowhere but in the vault, or null before its first choice.</summary>
    internal static byte[]? Key(Vault vault, string home)
    {
        var key = new byte[32];
        return Field(vault, home, _keyField) is { } text && Convert.TryFromBase64String(text, key, out var length) && length == key.Length ? key : null;
    }

    private static string? Field(Vault vault, string home, string field) =>
        vault.ReadRecords(ReservedGroups.Keys, field).FirstOrDefault(record => string.Equals(record.Title, Title(home), StringComparison.Ordinal))?.Value;

    private static bool Set(Vault vault, string home, string field, string value) =>
        vault.WriteRecord(new EntryName(ReservedGroups.Keys, Title(home)), AcafIds.Agent, field, value);
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(KeptEnvChoice))]
[JsonSerializable(typeof(KeptEnvLink))]
[JsonSerializable(typeof(List<KeptEnvMark>))]
internal sealed partial class KeptEnvJson : JsonSerializerContext;
