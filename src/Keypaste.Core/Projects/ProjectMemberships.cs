namespace Keypaste.Core.Projects;

/// <summary>What an item is to a project or one of its stages, for what agents may do; the person's commands follow the tags alone.</summary>
/// <remarks>
/// A lasting yes for the place applies to a <see cref="Member"/> and to nothing else. A refusal for it applies to anything but
/// <see cref="NotIn"/>.
/// </remarks>
public enum StageMembership
{
    /// <summary>The item is not in it, and nothing says it was.</summary>
    NotIn = 0,

    /// <summary>The item left it: a refusal still reaches the item, a yes doesn't.</summary>
    Left = 1,

    /// <summary>The item is in it.</summary>
    Member = 2,

    /// <summary>The item's tag and what keypaste keeps beside it disagree, or can't be told apart, so agents ask until the person confirms.</summary>
    Asks = 3,
}

/// <summary>One project and stage an item's tags or hidden links name.</summary>
/// <param name="ProjectId">The project's ID, or null while it has none.</param>
/// <param name="StageId">The stage's ID, or null while it has none.</param>
/// <param name="Project">The project's name.</param>
/// <param name="Stage">The stage's name.</param>
/// <param name="Membership">What the item is to the stage.</param>
public sealed record ProjectItemPlace(string? ProjectId, string? StageId, string Project, string Stage, StageMembership Membership);

/// <summary>
/// Which projects and stages each item is in, by their IDs, read once from a vault: the one answer agents' access is decided by.
/// </summary>
/// <remarks>
/// An item is in a stage when its tag and its hidden link agree (<c>keypaste.identity</c>). Another app can change one without the other,
/// so any disagreement asks, and a refusal holds for the old place and the new one alike.
/// </remarks>
public sealed class ProjectMemberships
{
    private readonly ProjectPlaces _places;
    private readonly Lazy<Dictionary<string, IdentifiedItem>> _items;
    private readonly Lazy<HashSet<string>> _peopled;

    /// <param name="records">The vault's project records.</param>
    /// <param name="items">Reads its items, when first needed.</param>
    internal ProjectMemberships(IReadOnlyList<ProjectRecord> records, Func<IReadOnlyList<IdentifiedItem>> items)
    {
        _places = new ProjectPlaces(records);
        _items = new(() => items().DistinctBy(item => item.Uuid, StringComparer.OrdinalIgnoreCase).ToDictionary(item => item.Uuid, StringComparer.OrdinalIgnoreCase));
        _peopled = new(() => _items.Value.Values.Where(item => !item.InTrash)
            .SelectMany(item => (item.Identity?.Links ?? []).Where(link => OfLink(item, link) == StageMembership.Member))
            .Select(link => _places.KeyOf(link.Project))
            .ToHashSet(StringComparer.Ordinal));
    }

    /// <summary>The projects, by ID and by name.</summary>
    internal ProjectPlaces Places => _places;

    /// <summary>What each item holds that says where it is, the Trash's among them.</summary>
    internal IReadOnlyCollection<IdentifiedItem> Items => _items.Value.Values;

    /// <summary>Reads the vault as it is now, saved or not.</summary>
    /// <param name="vault">The open vault.</param>
    /// <returns>Every item's memberships.</returns>
    public static ProjectMemberships Read(Vault vault)
    {
        ArgumentNullException.ThrowIfNull(vault);

        return vault.ReadMemberships();
    }

    /// <summary>What an item is to a project, or to one of its stages.</summary>
    /// <param name="item">The item's UUID, as <see cref="VaultEntry.Uuid"/> spells it.</param>
    /// <param name="projectId">Any ID the project has or had.</param>
    /// <param name="stageId">Any ID the stage has or had, or null for the whole project, which answers as the strictest of its stages.</param>
    /// <returns>The membership. An ID the project no longer goes by never answers <see cref="StageMembership.Member"/>.</returns>
    public StageMembership Of(string item, string projectId, string? stageId = null)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(projectId);

        if (!_items.Value.TryGetValue(item, out var held))
        {
            return StageMembership.NotIn;
        }

        var project = _places.KeyOf(projectId);
        var stage = stageId is null ? null : _places.KeyOf(stageId);
        var found = Of(held, project, stage);

        foreach (var (followed, followedStage) in _places.Followed(project, stage))
        {
            found = Strictest(found, Of(held, followed, followedStage) is var there and not StageMembership.Member ? there : StageMembership.Asks);
        }

        return found;
    }

    /// <summary>
    /// What an item is to a project that has no ID yet, by its tags' names alone. A refusal kept by name until the project has an ID
    /// is decided by this; a yes can't last without an ID.
    /// </summary>
    /// <param name="item">The item's UUID.</param>
    /// <param name="project">The project's name.</param>
    /// <param name="stage">The stage's name, or null for the whole project.</param>
    /// <returns>The membership, <see cref="StageMembership.NotIn"/> for an item no tag puts there.</returns>
    public StageMembership OfNamed(string item, string project, string? stage = null)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(project);

        return !_items.Value.TryGetValue(item, out var held) || !held.Named.Any(named => string.Equals(named.Project, project, StringComparison.Ordinal)
                && (stage is null || string.Equals(named.Environment, stage, StringComparison.Ordinal)))
            ? StageMembership.NotIn
            : held.IsNew ? StageMembership.Member : StageMembership.Asks;
    }

    /// <summary>
    /// Whether anything in the vault holds the ID: a record, as a current, other or earlier one, or an item's link. A refusal whose ID is
    /// found nowhere can't be placed, so nothing in the vault may then be released on a lasting yes.
    /// </summary>
    /// <param name="id">A project's or stage's ID.</param>
    /// <returns>True for an ID the vault holds.</returns>
    public bool Knows(string id)
    {
        ArgumentNullException.ThrowIfNull(id);

        return _places.Knows(id) || _items.Value.Values.Any(item => (item.Identity?.Links ?? []).Concat(item.EarlierIdentities.SelectMany(earlier => earlier.Links))
            .Any(link => string.Equals(link.Project, id, StringComparison.Ordinal) || string.Equals(link.Stage, id, StringComparison.Ordinal)));
    }

    /// <summary>The ID of each live project of a name: none while it has no ID, and more than one while two made apart share the name.</summary>
    /// <param name="project">The name.</param>
    /// <returns>The IDs.</returns>
    public IReadOnlyList<string> IdsOf(string project)
    {
        ArgumentNullException.ThrowIfNull(project);

        return [.. _places.LiveNamed(project).Select(place => place.Id)];
    }

    /// <summary>The ID of each live stage of a name in one project.</summary>
    /// <param name="projectId">Any ID the project has.</param>
    /// <param name="stage">The stage's name.</param>
    /// <returns>The IDs.</returns>
    public IReadOnlyList<string> StageIdsOf(string projectId, string stage)
    {
        ArgumentNullException.ThrowIfNull(projectId);
        ArgumentNullException.ThrowIfNull(stage);

        return [.. (_places.Find(_places.KeyOf(projectId))?.LiveStages(stage) ?? []).Select(place => place.Id)];
    }

    /// <summary>Every place an item's tags or links name, the old one and the new alike where they disagree.</summary>
    /// <param name="item">The item's UUID.</param>
    /// <returns>Each place once; none for an item of no project.</returns>
    public IReadOnlyList<ProjectItemPlace> PlacesOf(string item)
    {
        ArgumentNullException.ThrowIfNull(item);

        return _items.Value.TryGetValue(item, out var held) ? PlacesOf(held) : [];
    }

    /// <summary>The same for one item as it was read, since another app can leave two with one UUID.</summary>
    internal IReadOnlyList<ProjectItemPlace> PlacesOf(IdentifiedItem held)
    {
        Dictionary<(string Project, string Stage), ProjectItemPlace> found = [];

        foreach (var link in held.EveryLink)
        {
            var project = _places.KeyOf(link.Project);
            var place = _places.Find(project);
            var stage = place is null ? null : StageOf(place, link);

            // A link no record places is shown by its own IDs and the names it was written with.
            Add(
                project,
                stage?.Key ?? link.Stage,
                new ProjectItemPlace(
                    place?.Id ?? link.Project,
                    stage?.Id ?? (link.Stage.Length == 0 ? null : link.Stage),
                    place?.Names[0] ?? link.Named?.Project ?? string.Empty,
                    stage?.Names[0] ?? link.Named?.Environment ?? string.Empty,
                    OfLink(held, link)));
        }

        foreach (var named in held.Named)
        {
            if (_places.LiveNamed(named.Project).Count == 0 && !held.EveryLink.Any(link => link.Named == named))
            {
                Add(string.Empty, named.ToString(), new ProjectItemPlace(null, null, named.Project, named.Environment, held.IsNew ? StageMembership.Member : StageMembership.Asks));
            }

            foreach (var project in _places.LiveMeant(named.Project).Where(project => project.IsNamed(named.Project) || !IsCertain(held, named)))
            {
                var stages = project.LiveStages(named.Environment);

                foreach (var stage in stages)
                {
                    Add(project.Key, stage.Key, new ProjectItemPlace(project.Id, stage.Id, named.Project, named.Environment, Of(held, project.Key, stage.Key)));
                }

                foreach (var stage in project.LiveStagesOnce(named.Environment))
                {
                    if (Of(held, project.Key, stage.Key) is var once and not StageMembership.NotIn)
                    {
                        Add(project.Key, stage.Key, new ProjectItemPlace(project.Id, stage.Id, named.Project, named.Environment, once));
                    }
                }

                if (stages.Count == 0)
                {
                    Add(project.Key, named.Environment, new ProjectItemPlace(project.Id, null, named.Project, named.Environment, OfUnlinkedTag(held, named, project)));
                }
            }
        }

        foreach (var lost in held.Lost)
        {
            foreach (var project in _places.LiveMeant(lost.Project))
            {
                foreach (var stage in project.LiveStages(lost.Environment))
                {
                    Add(project.Key, stage.Key, new ProjectItemPlace(project.Id, stage.Id, lost.Project, lost.Environment, StageMembership.Left));
                }
            }
        }

        return [.. found.Values];

        void Add(string project, string stage, ProjectItemPlace place) =>
            found[(project, stage)] = found.TryGetValue((project, stage), out var held)
                ? held with { Membership = Strictest(held.Membership, place.Membership) }
                : place;
    }

    /// <summary>
    /// The links an item should keep where its own no longer tell the whole of it, or null when they do: a question a later save would
    /// erase the reason for is written down, and a new tag that joins its project gets its link.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="founding">Projects just given their ID, whose tagged items are their first members.</param>
    /// <returns>The links to write, or null.</returns>
    internal ItemIdentity? Settled(IdentifiedItem item, IReadOnlySet<string>? founding = null)
    {
        List<ItemLink> links = [];

        if (item.IsUnclear)
        {
            foreach (var link in item.EveryLink.GroupBy(link => (_places.KeyOf(link.Project), _places.KeyOf(link.Stage), link.Tag)).Select(same => same.First()))
            {
                links.Add(link with { State = IsTagged(item, link) ? LinkState.Ask : LinkState.Left });
            }

            links.AddRange(item.Named.Where(named => !links.Exists(link => link.Named == named)).Select(named => Link(named, TagFor(item, named), LinkState.Ask)).OfType<ItemLink>());
            links.AddRange(item.Lost.SelectMany(lost => _places.LiveMeant(lost.Project).SelectMany(project => project.LiveStages(lost.Environment)
                .Select(stage => new ItemLink(project.Id, stage.Id, ProjectTag.TryFor(lost.Project, lost.Environment, out var tag, out _) ? tag : string.Empty, LinkState.Left)))));

            // With nothing to write, what its earlier versions say still counts, which links of its own would end.
            if (links.Count == 0 && item.Identity is null)
            {
                return null;
            }

            ItemIdentity settled = new(item.Uuid, Math.Max(item.Identity?.Number ?? 0, item.EarlierNumber), links) { Later = item.Identity?.Later };
            return ItemIdentity.Same(item.Identity, settled) ? null : settled;
        }

        if (item.Identity is { } held)
        {
            return item.Displaced is { Count: > 0 } displaced ? held with { Links = [.. held.Links, .. displaced] } : null;
        }

        foreach (var named in item.Named)
        {
            var joins = OfNewTag(item, named, founding) == StageMembership.Member;

            // While two projects share the name the question stays open by itself, and answers itself once one is renamed.
            if (_places.LiveNamed(named.Project).Count == 1 && Link(named, TagFor(item, named), joins ? LinkState.Member : LinkState.Ask) is { } link && (!joins || link.Stage.Length > 0))
            {
                links.Add(link);
            }
        }

        return links.Count == 0 ? null : new ItemIdentity(item.Uuid, 1, links);
    }

    /// <summary>The stage of a project a link names, by its ID, or by its tag while the stage had none; null when the project has no such stage.</summary>
    internal StagePlace? StageOf(ProjectPlace project, ItemLink link) =>
        link.Stage.Length > 0
            ? project.Stages.FirstOrDefault(stage => string.Equals(stage.Key, _places.KeyOf(link.Stage), StringComparison.Ordinal))
            : link.Named is { } named && project.LiveStages(named.Environment) is [var only, ..] ? only : null;

    private ItemLink? Link(ProjectMembership named, string tag, LinkState state) =>
        _places.LiveNamed(named.Project) is [var project, ..]
            ? new ItemLink(project.Id, project.LiveStages(named.Environment) is [var stage, ..] ? stage.Id : string.Empty, tag, state)
            : null;

    /// <summary>The tag of an item that names a project's stage, as the item spells it.</summary>
    internal static string TagFor(IdentifiedItem item, ProjectMembership named) =>
        item.Tags.First(tag => ProjectTag.Read(tag) is { Kind: ProjectTagKind.Member } read
            && string.Equals(read.Project, named.Project, StringComparison.Ordinal) && string.Equals(read.Environment, named.Environment, StringComparison.Ordinal));

    private StageMembership Of(IdentifiedItem item, string project, string? stage)
    {
        var place = _places.Find(project);
        var stagePlace = place?.Stages.FirstOrDefault(each => string.Equals(each.Key, stage, StringComparison.Ordinal));
        List<ItemLink> links = [.. item.EveryLink.Where(link => string.Equals(_places.KeyOf(link.Project), project, StringComparison.Ordinal)
            && (stage is null || (link.Stage.Length > 0 ? string.Equals(_places.KeyOf(link.Stage), stage, StringComparison.Ordinal) : link.Named is { } named && stagePlace?.Names.Contains(named.Environment, StringComparer.Ordinal) == true)))];
        var found = links.Select(link => OfLink(item, link)).Aggregate(StageMembership.NotIn, Strictest);

        // Nothing says which names a project or stage without a record went by, so an item whose own place is uncertain may be in it.
        if ((place is null && !_places.Knows(project)) || (place is { IsLive: true } && stage is not null && stagePlace is null && !_places.Knows(stage)))
        {
            return item.Named.Any(named => !IsCertain(item, named)) ? StageMembership.Asks : item.Lost.Any() ? Strictest(found, StageMembership.Left) : found;
        }

        if (place is not { IsLive: true } || (stage is not null && stagePlace is not { IsLive: true }))
        {
            return found;
        }

        if (item.Lost.Any(lost => _places.LiveMeant(lost.Project).Contains(place) && (stagePlace is null || stagePlace.Names.Contains(lost.Environment, StringComparer.Ordinal) || place.LiveStagesOnce(lost.Environment).Contains(stagePlace))))
        {
            found = Strictest(found, StageMembership.Left);
        }

        // A tag no link explains, spelled as the stage was before a rename, may be one the rename missed.
        if (stagePlace is not null && item.Named.Any(named => _places.LiveMeant(named.Project).Contains(place)
            && place.LiveStagesOnce(named.Environment).Contains(stagePlace) && !links.Exists(link => link.Named == named) && !IsCertain(item, named)))
        {
            found = Strictest(found, StageMembership.Asks);
        }

        return item.Named
            .Where(named => _places.LiveMeant(named.Project).Contains(place)
                && (stagePlace is null || stagePlace.Names.Contains(named.Environment, StringComparer.Ordinal))
                && !links.Exists(link => link.Named == named))
            .Select(named => OfUnlinkedTag(item, named, place))
            .Aggregate(found, Strictest);
    }

    private StageMembership OfLink(IdentifiedItem item, ItemLink link)
    {
        if (!IsTagged(item, link))
        {
            return StageMembership.Left;
        }

        return link.State == LinkState.Member
            && !item.IsUnclear
            && _places.Find(_places.KeyOf(link.Project)) is { IsLive: true } project
            && StageOf(project, link) is { IsLive: true } stage
            && !IsSpelledElsewhere(link.Named!, project, stage)
                ? StageMembership.Member
                : StageMembership.Asks;
    }

    /// <summary>What a tag no link explains makes the item to a project the tag may mean: one that only had the name before asks, unless the tag is certain to mean another.</summary>
    private StageMembership OfUnlinkedTag(IdentifiedItem item, ProjectMembership named, ProjectPlace project) =>
        project.IsNamed(named.Project) ? OfNewTag(item, named) : IsCertain(item, named) ? StageMembership.NotIn : StageMembership.Asks;

    /// <summary>Whether the item is a member of what one of its tags names, so no other project can claim the tag.</summary>
    private bool IsCertain(IdentifiedItem item, ProjectMembership named) =>
        item.EveryLink.Where(link => link.Named == named).ToList() is { Count: > 0 } links
            ? links.Exists(link => OfLink(item, link) == StageMembership.Member)
            : OfNewTag(item, named) == StageMembership.Member && _places.LiveNamed(named.Project).Any(project => project.LiveStages(named.Environment).Count > 0);

    // A tag written before a rename still means the project it was written for, unless another live project or stage has taken the name since.
    /// <summary>Whether a link's tag now names another live project or stage than the link does.</summary>
    internal bool IsSpelledElsewhere(ItemLink link)
    {
        if (link.Named is not { } named)
        {
            return false;
        }

        var project = _places.Find(_places.KeyOf(link.Project));

        // A stage no record holds any longer is no other's while its project has none of the name.
        return project is not { IsLive: true } || !project.IsNamed(named.Project) ? _places.LiveNamed(named.Project).Count > 0
            : StageOf(project, link) is { } stage ? IsSpelledElsewhere(named, project, stage)
            : project.LiveStages(named.Environment).Count > 0;
    }

    private bool IsSpelledElsewhere(ProjectMembership named, ProjectPlace project, StagePlace stage) =>
        project.IsNamed(named.Project)
            ? !stage.Names.Contains(named.Environment, StringComparer.Ordinal) && project.LiveStages(named.Environment).Count > 0
            : _places.LiveNamed(named.Project).Count > 0;

    /// <summary>What a tag no link explains makes the item: a member of a project that has members, when nothing suggests a link was lost.</summary>
    private StageMembership OfNewTag(IdentifiedItem item, ProjectMembership named, IReadOnlySet<string>? founding = null) =>
        item.IsNew
        && _places.LiveNamed(named.Project) is [var project]
        && project.LiveStages(named.Environment).Count <= 1
        && (founding?.Contains(project.Key) == true || _peopled.Value.Contains(project.Key))
            ? StageMembership.Member
            : StageMembership.Asks;

    private static bool IsTagged(IdentifiedItem item, ItemLink link) => link.Named is { } named && item.Named.Contains(named);

    private static StageMembership Strictest(StageMembership one, StageMembership other) => one > other ? one : other;
}
