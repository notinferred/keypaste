using System.Globalization;

namespace Keypaste.Core.Agents;

/// <summary>Which of its three forms what an agent can see takes.</summary>
public enum SeenKind
{
    /// <summary>Every item's name.</summary>
    All = 0,

    /// <summary>Projects: all of them, those added later included, or those ticked.</summary>
    Projects = 1,

    /// <summary>The projects, folders and items ticked one by one.</summary>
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

    /// <summary>What an asker can see now, by the sentences for it, or for all agents where it has none of its own.</summary>
    /// <param name="access">What decides.</param>
    /// <param name="who">Who.</param>
    /// <returns>What it can see.</returns>
    public static SeenChoice Of(LinkedAccess access, Who who)
    {
        ArgumentNullException.ThrowIfNull(access);

        var mine = Own(access, who);
        var isHeld = mine.Count > 0 && mine.TrueForAll(HidesTheRest);
        var said = mine.Count > 0 && !isHeld ? mine : Own(access, Who.AllAgents);

        if (said.Count == 0)
        {
            return EveryProject;
        }

        var shown = said.Where(sentence => sentence.Sight == Sight.Shown).Select(sentence => sentence.Place).ToList();

        if (shown.Exists(IsWhole))
        {
            return isHeld ? EveryProject : Everything;
        }

        SeenChoice ticked = new(
            SeenKind.Picked,
            shown.Exists(place => place.Stages == StageKind.Any),
            Ids(shown.Where(place => place.Stage is null).Select(place => place.Project)),
            Ids(shown.Select(place => place.Folder)),
            Ids(shown.Select(place => place.Item)));

        if (isHeld)
        {
            ticked = ticked with { Folders = _none, Items = Ids(ticked.Items.Where(item => access.StagesOf(item).Any()).Concat(ticked.Folders.SelectMany(access.InProjectsOf))) };
        }

        return ticked.Folders.Count == 0 && ticked.Items.Count == 0 && (ticked.AllProjects || ticked.Projects.Count > 0) ? ticked with { Kind = SeenKind.Projects } : ticked;
    }

    /// <summary>Whether something set for an agent, or for all, hides from it what a newly connected one sees.</summary>
    /// <param name="sentences">The sentences.</param>
    /// <param name="who">The agent.</param>
    internal static bool IsLessThanNew(AccessSentences sentences, Who who)
    {
        var said = sentences.Seen.Where(sentence => !sentence.IsDefault && sentence.Who.Includes(who)).ToList();
        return said.Exists(hides => hides.Sight != Sight.Shown && !HidesTheRest(hides) && !(hides.Sight == Sight.Unlisted && IsWhole(hides.Place)
            && said.Exists(shows => shows.Sight == Sight.Shown && (shows.Who == hides.Who || shows.Who == who) && (IsWhole(shows.Place) || shows.Place.Stages == StageKind.Any))));
    }

    /// <summary>The sentences once an asker sees this and nothing else. What the person set to be hidden stays hidden.</summary>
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

        var before = Own(access, who).Select(sentence => sentence.Id).ToHashSet(StringComparer.Ordinal);
        var rest = access.Sentences with { Seen = [.. access.Sentences.Seen.Where(sentence => !before.Contains(sentence.Id))] };

        if (Kind == SeenKind.Projects && AllProjects && who.Kind == AskerKind.AllAgents)
        {
            return rest;
        }

        AccessPlace vault = new() { Vault = access.Vault };
        List<(AccessPlace Place, Sight Sight)> seen = [(vault, Kind == SeenKind.All ? Sight.Shown : Sight.Unlisted)];

        if (Kind != SeenKind.All)
        {
            if (AllProjects)
            {
                seen.Add((vault with { Stages = StageKind.Any }, Sight.Shown));
            }
            else
            {
                seen.AddRange(Projects.Select(project => (vault with { Project = project, Names = Named(project) }, Sight.Shown)));
            }
        }

        if (Kind == SeenKind.Picked)
        {
            seen.AddRange(Folders.Select(folder => (vault with { Folder = folder }, Sight.Shown)));
            seen.AddRange(Items.Select(item => (vault with { Item = item }, Sight.Shown)));
        }

        return seen.Aggregate(rest, (sentences, one) => read(sentences).With(new SightSentence(AccessStatement.NewId(), who, one.Place, one.Sight)));

        ProjectNames? Named(string project) =>
            places.FirstOrDefault(place => string.Equals(place.ProjectId, project, StringComparison.OrdinalIgnoreCase)) is { } found ? new ProjectNames(found.Project, null) : null;
    }

    /// <summary>Whether another choice shows the same. Two records are compared by their sets' contents, not by the sets themselves.</summary>
    /// <param name="other">The other.</param>
    /// <returns>Whether it does.</returns>
    public bool IsSame(SeenChoice other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Kind == other.Kind && AllProjects == other.AllProjects && Projects.SetEquals(other.Projects) && Folders.SetEquals(other.Folders) && Items.SetEquals(other.Items);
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
            _ => string.Join(", ", new[]
            {
                AllProjects ? "All projects" : Projects.Count > 0 ? Count(Projects.Count, "project") : string.Empty,
                Folders.Count > 0 ? Count(Folders.Count, "folder") : string.Empty,
                Items.Count > 0 ? Count(Items.Count, "item") : string.Empty,
            }.Where(part => part.Length > 0).DefaultIfEmpty("Nothing")),
        };

        static string Count(int count, string what) => $"{count.ToString(CultureInfo.InvariantCulture)} {what}{(count == 1 ? string.Empty : "s")}";
    }

    private static bool IsWhole(AccessPlace place) =>
        place is { Project: null, Names: null, Stages: null, Folder: null, Item: null, Pattern: null };

    // What is in no project, which a newly connected agent doesn't see either: it takes from all agents' and shows nothing itself.
    private static bool HidesTheRest(SightSentence sentence) =>
        sentence is { Sight: Sight.Unlisted, Place: { Stages: StageKind.None, Project: null, Names: null, Folder: null, Item: null, Pattern: null } };

    // A never is a wall the person put up, which no choice of what to show takes down.
    private static List<SightSentence> Own(LinkedAccess access, Who who) =>
    [
        .. access.Sentences.Seen.Where(sentence => !sentence.IsDefault && !sentence.HasEnded && sentence.Who == who && sentence.Sight != Sight.Never
            && (sentence.Place.Vault is null || string.Equals(sentence.Place.Vault, access.Vault, StringComparison.Ordinal))),
    ];

    private static HashSet<string> Ids(IEnumerable<string?> ids) => ids.OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
}
