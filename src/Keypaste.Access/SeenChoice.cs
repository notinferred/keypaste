using System.Globalization;

namespace Keypaste.Access;

/// <summary>Which of its three forms what an agent can see takes.</summary>
public enum SeenKind
{
    /// <summary>Every item's name.</summary>
    All = 0,

    /// <summary>Projects: all of them, those added later included, or those ticked.</summary>
    Projects = 1,

    /// <summary>The projects, kinds, folders and items ticked one by one.</summary>
    Picked = 2,
}

/// <summary>What an agent can see, as the person ticked it. It sees names, never values.</summary>
/// <param name="Kind">Which form it takes.</param>
/// <param name="AllProjects">Whether every project is ticked, those added later included.</param>
/// <param name="Projects">The IDs of the projects ticked one by one.</param>
/// <param name="Folders">The UUIDs of the folders ticked, as hex.</param>
/// <param name="Items">The UUIDs of the items ticked, as hex.</param>
public sealed record SeenChoice(SeenKind Kind, bool AllProjects, IReadOnlySet<string> Projects, IReadOnlySet<string> Folders, IReadOnlySet<string> Items)
{
    private static readonly IReadOnlySet<string> _none = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Every item.</summary>
    public static SeenChoice Everything { get; } = new(SeenKind.All, true, _none, _none, _none);

    /// <summary>Every project, which connecting starts with.</summary>
    public static SeenChoice EveryProject { get; } = new(SeenKind.Projects, true, _none, _none, _none);

    /// <summary>The kinds outside projects ticked, every one where <see cref="Kind"/> is <see cref="SeenKind.All"/>.</summary>
    public IReadOnlySet<OutsideKind> Outside { get; init; } = Kind == SeenKind.All ? OutsideKinds.All.ToHashSet() : new HashSet<OutsideKind>();

    /// <summary>What else is shown that no list has a row for, such as the patterns an AI tool's own settings had.</summary>
    internal IReadOnlyList<AccessPlace> Others { get; init; } = [];

    /// <summary>What an asker can see now, by its own scope, or by all agents' where it has none.</summary>
    /// <param name="access">What decides.</param>
    /// <param name="who">Who.</param>
    /// <returns>What it can see.</returns>
    public static SeenChoice Of(LinkedAccess access, Who who)
    {
        ArgumentNullException.ThrowIfNull(access);

        return access.HasOwnScope(who) ? OfOwn(Own(access, who)) : Of(Own(access, Who.AllAgents));
    }

    /// <summary>What sentences about what is seen show together, for one asker.</summary>
    internal static SeenChoice Of(IReadOnlyList<SightSentence> said) => said.Count == 0 ? EveryProject : OfOwn(said);

    private static SeenChoice OfOwn(IReadOnlyList<SightSentence> said)
    {
        var shown = said.Where(sentence => sentence.Sight == Sight.Shown).Select(sentence => sentence.Place).ToList();
        var isAll = shown.Exists(place => !place.IsPartOfAVault);
        SeenChoice ticked = new(
            isAll ? SeenKind.All : SeenKind.Picked,
            isAll || shown.Exists(place => place is { Stages: StageKind.Any, Folder: null, Item: null, Pattern: null }),
            Ids(shown.Where(place => place is { Stage: null, Stages: null, Pattern: null }).Select(place => place.Project)),
            Ids(shown.Where(IsPickedFolder).Select(place => place.Folder)),
            Ids(shown.Where(IsPickedItem).Select(place => place.Item)))
        {
            Others = [.. shown.Where(place => place.IsPartOfAVault && !IsPickedFolder(place) && !IsPickedItem(place)
                && place is not { Stages: StageKind.Any, Pattern: null, Folder: null, Item: null } and not { Project: not null, Stage: null, Stages: null, Pattern: null } and not { Outside: not null, Folder: null })],
        };

        ticked = isAll ? ticked : ticked with { Outside = shown.Where(place => place.Folder is null).Select(place => place.Outside).OfType<OutsideKind>().ToHashSet() };
        return !isAll && ticked is { Folders.Count: 0, Items.Count: 0, Outside.Count: 0, Others.Count: 0 } && (ticked.AllProjects || ticked.Projects.Count > 0) ? ticked with { Kind = SeenKind.Projects } : ticked;
    }

    /// <summary>What of this is in projects, as a scope that finds nothing else.</summary>
    internal SeenChoice InProjects(string? vault) => Kind == SeenKind.All ? EveryProject : this with
    {
        Kind = SeenKind.Picked,
        Outside = new HashSet<OutsideKind>(),
        Folders = _none,
        Items = _none,
        Others =
        [
            .. Folders.Order(StringComparer.Ordinal).Select(folder => new AccessPlace { Vault = vault, Folder = folder, Stages = StageKind.Any }),
            .. Items.Order(StringComparer.Ordinal).Select(item => new AccessPlace { Vault = vault, Item = item, Stages = StageKind.Any }),
            .. Others.Select(place => place.Project is null && place.Names is null ? place with { Stages = StageKind.Any } : place),
        ],
    };

    /// <summary>What a wide yes given now is for.</summary>
    /// <param name="vault">The vault's <see cref="LinkedAccess.Vault"/>.</param>
    internal ScopeKept Kept(string? vault)
    {
        AccessPlace here = new() { Vault = vault };
        return new ScopeKept([.. PlacesIn(here).Where(place => place.IsPartOfAVault && place.Outside is null)], [.. Outside.Order().SelectMany(OutsideKinds.TypesOf).Where(type => type != ItemKind.SshKey)], Outside.Contains(OutsideKind.PrivateKeys));
    }

    /// <summary>What is left of what a wide yes was given for once this is all that is seen, so what was turned off asks again when it is turned on.</summary>
    internal ScopeKept Narrowed(ScopeKept kept) => Kind == SeenKind.All ? kept : new ScopeKept(
        [.. kept.Places.SelectMany(Left).DistinctBy(place => place with { Names = null, FolderName = null })],
        [.. kept.Kinds.Where(type => Outside.Contains(OutsideKinds.Of(type)))],
        kept.HasPrivateKeys && Outside.Contains(OutsideKind.PrivateKeys));

    private IEnumerable<AccessPlace> Left(AccessPlace place) => place switch
    {
        { Stages: StageKind.Any, Pattern: null, Folder: null, Item: null } => AllProjects ? [place] : Projects.Select(project => new AccessPlace { Vault = place.Vault, Project = project }),
        { Project: { } project, Stage: null, Stages: null, Pattern: null } => AllProjects || Projects.Contains(project) ? [place] : [],
        _ when IsPickedFolder(place) => Folders.Contains(place.Folder!) ? [place] : [],
        _ when IsPickedItem(place) => Items.Contains(place.Item!) ? [place] : [],
        _ => Others.Any(other => other with { Names = null, FolderName = null } == place with { Names = null, FolderName = null }) ? [place] : [],
    };

    /// <summary>Whether something set for an agent, or for all, hides from it what a newly connected one sees.</summary>
    /// <param name="sentences">The sentences.</param>
    /// <param name="who">The agent.</param>
    internal static bool IsLessThanNew(AccessSentences sentences, Who who)
    {
        var said = sentences.Seen.Where(sentence => !sentence.IsDefault && sentence.Who.Includes(who)).ToList();
        var scope = said.Where(sentence => sentence.Sight != Sight.Never && sentence.Who == who).ToList() is { Count: > 0 } own ? own : said.Where(sentence => sentence.Sight != Sight.Never && sentence.Who == Who.AllAgents).ToList();
        return said.Exists(sentence => sentence.Sight == Sight.Never) || !Of(scope).AllProjects;
    }

    /// <summary>The sentences once an asker sees this and nothing else. What the person set to be hidden stays hidden, and what went unasked by a wide yes and is seen no more asks from then on.</summary>
    /// <param name="access">What decides.</param>
    /// <param name="who">Who it is for.</param>
    /// <param name="places">The vault's environments, for the names of projects.</param>
    /// <param name="read">Reads sentences in the open vault.</param>
    /// <returns>The sentences to keep.</returns>
    public AccessSentences Keep(LinkedAccess access, Who who, IReadOnlyList<AskedPlace> places, Func<AccessSentences, LinkedAccess> read)
    {
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(places);
        ArgumentNullException.ThrowIfNull(read);

        var rest = Without(access, who);

        if (this is { Kind: SeenKind.Projects, AllProjects: true } && who.Kind == AskerKind.AllAgents)
        {
            return Narrowing(read(rest), who);
        }

        AccessPlace vault = new() { Vault = access.Vault };
        List<(AccessPlace Place, Sight Sight)> seen =
        [
            .. Kind == SeenKind.All ? [] : new[] { (vault, Sight.Unlisted) },
            .. PlacesIn(vault).Where(place => Kind != SeenKind.All || place.Stages is null).Select(place => (place.Project is { } project && place.Names is null ? place with { Names = Named(project) } : place, Sight.Shown)),
        ];

        return Narrowing(read(seen.Aggregate(rest, (sentences, one) => read(sentences).With(new SightSentence(AccessStatement.NewId(), who, one.Place, one.Sight)))), who);

        ProjectNames? Named(string project) =>
            places.FirstOrDefault(place => string.Equals(place.ProjectId, project, StringComparison.OrdinalIgnoreCase)) is { } found ? new ProjectNames(found.Project, null) : null;
    }

    /// <summary>The sentences without what an asker's own scope says.</summary>
    internal static AccessSentences Without(LinkedAccess access, Who who)
    {
        var before = Own(access, who).Select(sentence => sentence.Id).ToHashSet(StringComparer.Ordinal);
        return access.Sentences with { Seen = [.. access.Sentences.Seen.Where(sentence => !before.Contains(sentence.Id))] };
    }

    /// <summary>The sentences with each wide yes of an asker for no more than it sees now; all agents' change counts for each agent that follows them.</summary>
    /// <param name="after">What decides once the asker's scope changed.</param>
    /// <param name="who">Whose scope it was.</param>
    internal static AccessSentences Narrowing(LinkedAccess after, Who who)
    {
        return after.Sentences with { Access = [.. after.Sentences.Access.Select(Left).Where(sentence => sentence is not { Answer: AccessRule.Allow, Kept.IsEmpty: true } && !IsOfProjectOff(sentence))] };

        bool IsIts(AccessSentence sentence) => IsHere(sentence.Place, after.Vault) && (sentence.Who == who || (who == Who.AllAgents && !after.HasOwnScope(sentence.Who)));

        // A yes to a project itself, or an environment of it, ends with the project's switch; one to an item in it was given to that item.
        bool IsOfProjectOff(AccessSentence sentence) => sentence is { Answer: AccessRule.Allow, IsDefault: false, Place: { Project: { } project, Item: null } }
            && IsIts(sentence) && Of(after, sentence.Who) is { AllProjects: false, Kind: not SeenKind.All } seen && !seen.Projects.Contains(project);

        AccessSentence Left(AccessSentence sentence) =>
            sentence is { Answer: AccessRule.Allow, Kept: { } kept } && IsIts(sentence)
                ? sentence with { Kept = Of(after, sentence.Who).Narrowed(kept) } : sentence;
    }

    /// <summary>Whether another choice shows the same. Two records are compared by their sets' contents, not by the sets themselves.</summary>
    /// <param name="other">The other.</param>
    /// <returns>Whether it does.</returns>
    public bool IsSame(SeenChoice other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Kind == other.Kind && AllProjects == other.AllProjects && Projects.SetEquals(other.Projects) && Folders.SetEquals(other.Folders) && Items.SetEquals(other.Items) && Outside.SetEquals(other.Outside);
    }

    /// <summary>What it comes to, as its row says it.</summary>
    /// <returns>The words.</returns>
    public string Words()
    {
        return (Kind, AllProjects) switch
        {
            (SeenKind.All, _) => "All items",
            (SeenKind.Projects, true) => "All projects",
            (SeenKind.Projects, _) => Count(Projects.Count, "project"),
            _ => string.Join(", ", ((IEnumerable<string>)
            [
                AllProjects ? "All projects" : Projects.Count > 0 ? Count(Projects.Count, "project") : string.Empty,
                .. Outside.Order().Select(kind => SettingWords.Outside(kind)),
                Folders.Count > 0 ? Count(Folders.Count, "folder") : string.Empty,
                Items.Count > 0 ? Count(Items.Count, "item") : string.Empty,
            ]).Where(part => part.Length > 0).DefaultIfEmpty("Nothing")),
        };

        static string Count(int count, string what) => $"{count.ToString(CultureInfo.InvariantCulture)} {what}{(count == 1 ? string.Empty : "s")}";
    }

    // Each place it shows, everything last to be found by, and beside it what was picked, which stays picked once everything is off.
    private IEnumerable<AccessPlace> PlacesIn(AccessPlace vault) =>
    [
        .. Kind == SeenKind.All ? [vault] : (IEnumerable<AccessPlace>)[],
        .. AllProjects ? [vault with { Stages = StageKind.Any }] : Projects.Order(StringComparer.Ordinal).Select(project => vault with { Project = project }),
        .. Kind == SeenKind.Projects ? [] : (IEnumerable<AccessPlace>)
        [
            .. Kind == SeenKind.All ? [] : Outside.Order().Select(kind => vault with { Outside = kind }),
            .. Folders.Order(StringComparer.Ordinal).Select(folder => vault with { Folder = folder }),
            .. Items.Order(StringComparer.Ordinal).Select(item => vault with { Item = item }),
            .. Others,
        ],
    ];

    private static bool IsPickedFolder(AccessPlace place) => place is { Folder: not null, Stages: null, Outside: null, Item: null, Pattern: null };

    private static bool IsPickedItem(AccessPlace place) => place is { Item: not null, Field: null, Stages: null, Folder: null, Pattern: null };

    private static bool IsHere(AccessPlace place, string? vault) => place.Vault is null || string.Equals(place.Vault, vault, StringComparison.Ordinal);

    // A never is a wall the person put up, which no choice of what to show takes down.
    private static List<SightSentence> Own(LinkedAccess access, Who who) =>
        [.. access.Sentences.Seen.Where(sentence => sentence is { IsDefault: false, HasEnded: false } && sentence.Who == who && sentence.Sight != Sight.Never && IsHere(sentence.Place, access.Vault))];

    private static HashSet<string> Ids(IEnumerable<string?> ids) => ids.OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
}
