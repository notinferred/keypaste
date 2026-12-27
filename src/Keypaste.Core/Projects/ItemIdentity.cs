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
    private readonly LinkState _state = State;

    /// <summary>What the link says. Said anew, it takes the place of a state a later keypaste wrote.</summary>
    public LinkState State
    {
        get => _state;
        init
        {
            _state = value;
            UnknownState = null;
        }
    }

    /// <summary>The state as a later keypaste wrote it, in JSON, while <see cref="State"/> is the <see cref="LinkState.Ask"/> one this version doesn't know reads as; otherwise null.</summary>
    internal string? UnknownState { get; init; }

    /// <summary>The link's other parts a later keypaste added (<see cref="LaterParts"/>).</summary>
    internal string? Later { get; init; }

    /// <summary>Whether another link says the same, two states this version doesn't know compared as written.</summary>
    internal bool SaysAs(ItemLink other) => State == other.State && string.Equals(UnknownState, other.UnknownState, StringComparison.Ordinal);

    /// <summary>Whether another link is to the same stage by the same tag, whatever either says.</summary>
    internal bool IsAt(ItemLink other) =>
        string.Equals(Project, other.Project, StringComparison.Ordinal) && string.Equals(Stage, other.Stage, StringComparison.Ordinal) && string.Equals(Tag, other.Tag, StringComparison.Ordinal);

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

    /// <summary>The parts of the whole a later keypaste added (<see cref="LaterParts"/>).</summary>
    internal string? Later { get; init; }

    private static readonly (LinkState State, string Name)[] _states = [(LinkState.Member, "member"), (LinkState.Left, "left"), (LinkState.Ask, "ask")];

    /// <summary>Reads the stored form. Text that is not one reads as links to nothing, and a state this version doesn't know as <see cref="LinkState.Ask"/>, kept as written with every other unknown part.</summary>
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
                        links.Add(new ItemLink(Text(link, "project"), stage, Text(link, "tag"), known < 0 ? LinkState.Ask : _states[known].State)
                        {
                            UnknownState = known < 0 && link.TryGetProperty("state", out var unknown) && unknown.GetRawText() is { Length: <= LaterParts.MaxLength } written ? written : null,
                            Later = LaterParts.Of(link, "project", "stage", "tag", "state"),
                        });
                    }
                }
            }

            return new ItemIdentity(Text(root, "item"), number, links) { Later = LaterParts.Of(root, "item", "n", "in") };
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            // A text that is none, such as half a character, is the InvalidOperationException.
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

                if (link.UnknownState is { } unknown)
                {
                    writer.WritePropertyName("state");
                    writer.WriteRawValue(unknown);
                }
                else
                {
                    writer.WriteString("state", _states.First(each => each.State == link.State).Name);
                }

                LaterParts.Write(writer, link.Later);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            LaterParts.Write(writer, Later);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>
    /// The links of an item both copies of a vault hold, whichever is merged into which. The higher number wins where only one copy's
    /// links changed since <paramref name="shared"/>, and links equal but for undated ones are joined; a link the copies state
    /// differently asks. A number that went down where one copy descends from the other shows links another app put back or wiped, so
    /// they ask too. What a later keypaste added to them is the merge's to join (<see cref="LaterHeld.Merged"/>).
    /// </summary>
    /// <param name="chosen">The item in the copy whose tags the merge took, as that copy held it.</param>
    /// <param name="other">The item in the other copy.</param>
    /// <param name="tags">The merged item's tags.</param>
    /// <param name="bothChanged">Whether both copies changed the item.</param>
    /// <param name="shared">The number of the latest version both copies hold, or -1 for none.</param>
    /// <returns>The merged links, or null when neither copy keeps any.</returns>
    internal static ItemIdentity? Merged(IdentifiedItem chosen, IdentifiedItem other, IReadOnlyList<string> tags, bool bothChanged, long shared)
    {
        if (other.Identity is not { } theirs)
        {
            return chosen.Identity;
        }

        if (chosen.Identity is not { } mine)
        {
            return chosen.IsNew ? theirs : Questioned([], theirs);
        }

        var number = Math.Max(mine.Number, theirs.Number);
        var sameTags = chosen.Named.ToHashSet().SetEquals(other.Named);

        if (!bothChanged || sameTags)
        {
            return mine.Number == theirs.Number ? Joined(chosen.Uuid, mine, theirs, number)
                : mine.Number < theirs.Number ? bothChanged && mine.Number <= shared ? theirs : bothChanged ? Joined(chosen.Uuid, mine, theirs, number) : Questioned(mine.Links, theirs)
                : !bothChanged || theirs.Number <= shared ? mine : Joined(chosen.Uuid, mine, theirs, number);
        }

        return mine with
        {
            Number = number + 1,
            Links =
            [
                .. mine.Links.Select(link => theirs.Links.FirstOrDefault(link.IsAt) is { } same ? JoinedLink(link, same, asks: theirs.Number > shared) : link),
                .. theirs.Links.Where(link => !mine.Links.Any(link.IsAt)).Select(link => link with { State = LinkState.Left }),
            ],
        };

        ItemIdentity Questioned(IReadOnlyList<ItemLink> links, ItemIdentity later)
        {
            var tagged = tags.Select(ProjectTag.Read).Where(tag => tag.Kind == ProjectTagKind.Member).Select(tag => new ProjectMembership(tag.Project!, tag.Environment!)).ToHashSet();
            return later with
            {
                Item = chosen.Uuid,
                Links = [.. links.Select(link => later.Links.FirstOrDefault(link.IsAt) is { } same ? JoinedLink(link, same, asks: false) : link).Concat(later.Links.Where(link => !links.Any(link.IsAt))).Select(link => link with { State = link.Named is { } named && tagged.Contains(named) ? LinkState.Ask : LinkState.Left })],
            };
        }
    }

    /// <summary>One link as two copies hold it: it asks where they say different things and <paramref name="asks"/>.</summary>
    private static ItemLink JoinedLink(ItemLink link, ItemLink same, bool asks) =>
        link.SaysAs(same) || !asks ? link : link with { State = LinkState.Ask };

    private static ItemIdentity Joined(string item, ItemIdentity one, ItemIdentity other, long number) => new(
        string.Equals(one.Item, item, StringComparison.OrdinalIgnoreCase) ? other.Item : one.Item,
        number,
        [
            .. one.Links.Select(link => other.Links.FirstOrDefault(link.IsAt) is { } same ? JoinedLink(link, same, asks: true) : link),
            .. other.Links.Where(link => !one.Links.Any(link.IsAt)),
        ]);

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

    /// <summary>
    /// Each project and stage named by the tags of a version kept without its links after the last one that has them, or without any hidden
    /// data where neither the item nor a version has them, as KeePassXC 2.7 keeps the item it puts an old version back into. Where the item
    /// was until then is known by name alone.
    /// </summary>
    public IReadOnlyList<ProjectMembership> UnlinkedNamed { get; init; } = [];

    /// <summary>Each project and stage one of its tags names, once.</summary>
    public IReadOnlyList<ProjectMembership> Named { get; } =
        [.. Tags.Select(ProjectTag.Read).Where(tag => tag.Kind == ProjectTagKind.Member).Select(tag => new ProjectMembership(tag.Project!, tag.Environment!)).Distinct()];

    /// <summary>The highest number an earlier version's links carry, or -1 when none keeps any.</summary>
    internal long EarlierNumber => EarlierIdentities.Count == 0 ? -1 : EarlierIdentities.Max(earlier => earlier.Number);

    /// <summary>Whether an item never held a link, as far as it can tell: no version keeps one or was in another project, and another app editing it left keypaste's other hidden data in place.</summary>
    internal bool IsNew => Identity is null && EarlierIdentities.Count == 0 && (!HasHistory || HoldsKeypasteData) && !EarlierNamed.Except(Named).Any();

    /// <summary>Each place of <see cref="UnlinkedNamed"/> that neither a tag nor a link of the item names now.</summary>
    internal IEnumerable<ProjectMembership> Lost => UnlinkedNamed.Except(Named).Except((Identity?.Links ?? []).Select(link => link.Named).OfType<ProjectMembership>());

    /// <summary>Whether the links can't be taken at their word: written for another item, or older than, or gone from, what an earlier version shows.</summary>
    internal bool IsUnclear =>
        Lost.Any() || (Identity is { } held && !string.Equals(held.Item, Uuid, StringComparison.OrdinalIgnoreCase)) || EarlierNumber > (Identity?.Number ?? -1);

    /// <summary>Every link that still says something of the item: its own, what a merge by another app displaced, and while they are unclear those of the latest earlier versions.</summary>
    internal IEnumerable<ItemLink> EveryLink =>
        (Identity?.Links ?? []).Concat(Displaced).Concat(IsUnclear ? EarlierIdentities.Where(earlier => earlier.Number == EarlierNumber).SelectMany(earlier => earlier.Links) : []).Distinct();

    /// <summary>
    /// The links, as left, that a copy of the vault made and another app's merge put behind the other copy's. One copy never gives two
    /// different sets of links one number, so two versions that do came from two copies, and every link since then counts.
    /// </summary>
    internal IReadOnlyList<ItemLink> Displaced
    {
        get
        {
            if (EarlierIdentities.Count == 0 || Identity is not { } held)
            {
                return [];
            }

            var forked = EarlierIdentities.Append(held).GroupBy(version => version.Number)
                .Where(same => same.Select(version => string.Join(' ', version.Links.Select(link => $"{link.Project}/{link.Stage}/{link.Tag}").Order(StringComparer.Ordinal))).Distinct(StringComparer.Ordinal).Skip(1).Any())
                .Select(same => (long?)same.Key).Min();
            return forked is not { } since
                ? []
                : [.. EarlierIdentities.Where(earlier => earlier.Number >= since).SelectMany(earlier => earlier.Links).Where(link => !held.Links.Any(link.IsAt)).Select(link => link with { State = LinkState.Left }).DistinctBy(link => (link.Project, link.Stage, link.Tag))];
        }
    }
}
