using System.Buffers;
using System.Text.Json;

namespace Keypaste.Core.Projects;

/// <summary>What a link on an item says of the project and stage it names.</summary>
internal enum LinkState
{
    /// <summary>The item is in the stage.</summary>
    Member = 0,

    /// <summary>The item was left behind by the stage, so only refusals still reach it there.</summary>
    Left = 1,

    /// <summary>Whether the item is in the stage waits for the person, so agents ask.</summary>
    Ask = 2,
}

/// <summary>One link from an item to a project's stage.</summary>
/// <param name="Project">The project's ID.</param>
/// <param name="Stage">The stage's ID, or empty while the stage has none.</param>
/// <param name="Tag">The tag the link was written with, which tells which membership another app changed.</param>
/// <param name="State">What the link says.</param>
internal sealed record ItemLink(string Project, string Stage, string Tag, LinkState State)
{
    /// <summary>The project and stage the tag names, or null when it is no project tag.</summary>
    internal ProjectMembership? Named { get; } =
        ProjectTag.Read(Tag) is { Kind: ProjectTagKind.Member } read ? new ProjectMembership(read.Project!, read.Environment!) : null;
}

/// <summary>
/// An item's hidden links to the projects and stages it is in (<c>keypaste.identity</c>), kept beside its tags: a tag says which stage the
/// person's commands find it in, and the link says which project that tag meant.
/// </summary>
/// <param name="Item">The UUID, as hex, of the item the links were written for, which tells a copy made in another app from the item.</param>
/// <param name="Number">Goes up with every link change made or confirmed in keypaste, so an older version put back is noticed.</param>
/// <param name="Links">The links.</param>
internal sealed record ItemIdentity(string Item, long Number, IReadOnlyList<ItemLink> Links)
{
    /// <summary>The entry's custom data holding it.</summary>
    internal const string CustomDataKey = "keypaste.identity";

    private static readonly (LinkState State, string Name)[] _states = [(LinkState.Member, "member"), (LinkState.Left, "left"), (LinkState.Ask, "ask")];

    /// <summary>Reads the stored form. Text that is not one reads as links to nothing, and a state this version doesn't know as <see cref="LinkState.Ask"/>.</summary>
    /// <param name="stored">The stored value, or null when the entry keeps none.</param>
    /// <returns>The links, or null when the entry keeps none.</returns>
    internal static ItemIdentity? Read(string? stored)
    {
        if (stored is null)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(stored);
            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
            {
                return new ItemIdentity(string.Empty, 0, []);
            }

            var number = root.TryGetProperty("n", out var n) && n.ValueKind == JsonValueKind.Number && n.TryGetInt64(out var held) ? Math.Max(0, held) : 0;
            List<ItemLink> links = [];

            if (root.TryGetProperty("in", out var listed) && listed.ValueKind == JsonValueKind.Array)
            {
                foreach (var link in listed.EnumerateArray().Where(element => element.ValueKind == JsonValueKind.Object))
                {
                    var stage = Text(link, "stage");

                    if (ProjectIds.IsValid(Text(link, "project")) && (stage.Length == 0 || ProjectIds.IsValid(stage)))
                    {
                        var state = Text(link, "state");
                        var known = Array.FindIndex(_states, each => string.Equals(each.Name, state, StringComparison.Ordinal));
                        links.Add(new ItemLink(Text(link, "project"), stage, Text(link, "tag"), known < 0 ? LinkState.Ask : _states[known].State));
                    }
                }
            }

            return new ItemIdentity(Text(root, "item"), number, links);
        }
        catch (JsonException)
        {
            return new ItemIdentity(string.Empty, 0, []);
        }

        static string Text(JsonElement element, string name) =>
            element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : string.Empty;
    }

    /// <summary>The stored form, its links in one order, so two copies holding the same links write the same text.</summary>
    /// <returns>The JSON.</returns>
    internal string Written()
    {
        ArrayBufferWriter<byte> buffer = new();

        using (Utf8JsonWriter writer = new(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("item", Item);
            writer.WriteNumber("n", Number);
            writer.WriteStartArray("in");

            foreach (var link in Links.OrderBy(link => link.Tag, StringComparer.Ordinal).ThenBy(link => link.Project, StringComparer.Ordinal).ThenBy(link => link.Stage, StringComparer.Ordinal))
            {
                writer.WriteStartObject();
                writer.WriteString("project", link.Project);
                writer.WriteString("stage", link.Stage);
                writer.WriteString("tag", link.Tag);
                writer.WriteString("state", _states.First(each => each.State == link.State).Name);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>Whether two hold the same thing, their links in any order.</summary>
    internal static bool Same(ItemIdentity? one, ItemIdentity? other) =>
        one is null || other is null ? ReferenceEquals(one, other) : string.Equals(one.Written(), other.Written(), StringComparison.Ordinal);
}

/// <summary>What an item holds that says which projects it is in, read without a value.</summary>
/// <param name="Uuid">The item's UUID, as hex.</param>
/// <param name="Tags">Its own tags.</param>
/// <param name="Identity">Its links, or null when it keeps none.</param>
internal sealed record IdentifiedItem(string Uuid, IReadOnlyList<string> Tags, ItemIdentity? Identity)
{
    /// <summary>Whether it is in the recycle bin.</summary>
    public bool InTrash { get; init; }

    /// <summary>When it was created, in the whole seconds KDBX keeps.</summary>
    public DateTime Created { get; init; }

    /// <summary>Whether it keeps an earlier version.</summary>
    public bool HasHistory { get; init; }

    /// <summary>Whether it holds other hidden data keypaste writes on every item, which another app wiping it takes along with the links.</summary>
    public bool HoldsKeypasteData { get; init; }

    /// <summary>The links its earlier versions keep.</summary>
    public IReadOnlyList<ItemIdentity> EarlierIdentities { get; init; } = [];

    /// <summary>Each project and stage a tag of an earlier version names.</summary>
    public IReadOnlyList<ProjectMembership> EarlierNamed { get; init; } = [];

    /// <summary>Each project and stage one of its tags names, once.</summary>
    public IReadOnlyList<ProjectMembership> Named { get; } =
        [.. Tags.Select(ProjectTag.Read).Where(tag => tag.Kind == ProjectTagKind.Member).Select(tag => new ProjectMembership(tag.Project!, tag.Environment!)).Distinct()];

    /// <summary>The highest number an earlier version's links carry, or -1 when none keeps any.</summary>
    internal long EarlierNumber => EarlierIdentities.Count == 0 ? -1 : EarlierIdentities.Max(earlier => earlier.Number);

    /// <summary>Whether the links can't be taken at their word: written for another item, or older than, or gone from, what an earlier version keeps.</summary>
    internal bool IsUnclear =>
        (Identity is { } held && !string.Equals(held.Item, Uuid, StringComparison.OrdinalIgnoreCase)) || EarlierNumber > (Identity?.Number ?? -1);

    /// <summary>Every link that still says something of the item: its own, and while they are unclear those of the latest earlier versions.</summary>
    internal IEnumerable<ItemLink> EveryLink =>
        (Identity?.Links ?? []).Concat(IsUnclear ? EarlierIdentities.Where(earlier => earlier.Number == EarlierNumber).SelectMany(earlier => earlier.Links) : []).Distinct();
}
