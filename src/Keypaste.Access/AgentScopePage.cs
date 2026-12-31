using System.Globalization;

namespace Keypaste.Access;

/// <summary>One switch as a page shows it.</summary>
/// <param name="Kind">Which switch.</param>
/// <param name="State">Whether it is on.</param>
/// <param name="On">How many are on: of projects, those chosen; of <see cref="ScopeKind.Everything"/>, the switches; otherwise the items it lets the agent find.</param>
/// <param name="Of">How many there are.</param>
public sealed record ScopeSwitch(ScopeKind Kind, SwitchState State, int On, int Of)
{
    /// <summary>What tells it from the other rows, whatever its state is.</summary>
    public string Key => $"{Kind}";

    /// <summary>Whether it is for what is added later too: every project, or everything.</summary>
    public bool IsForLater { get; init; }
}

/// <summary>A project the person can tick.</summary>
/// <param name="Id">Its ID.</param>
/// <param name="Name">Its name.</param>
/// <param name="IsOn">Whether the agent can find what is in it.</param>
public sealed record ScopeProject(string Id, string Name, bool IsOn);

/// <summary>A folder, an item or another place shown separately from the switches.</summary>
/// <param name="Id">Its UUID, or the setting's ID for a restricted place.</param>
/// <param name="Name">Its name, or null where it is gone from the vault.</param>
/// <param name="IsFolder">Whether it is a folder.</param>
public sealed record ScopePick(string Id, string? Name, bool IsFolder)
{
    /// <summary>What tells it from the other rows.</summary>
    public string Key => $"{(Restriction is not null ? "place" : IsFolder ? "folder" : "item")} {Id}";

    /// <summary>What limits this choice, such as a pattern or only what is in projects.</summary>
    public AccessPlace? Restriction { get; init; }
}

/// <summary>
/// What one agent, or all of them, can find, as the person switches it. Each change is made of the sentences that hold when it is saved, and
/// gives back the very sentences it was given where nothing can be written. A change on the page of an agent that follows all agents gives it a
/// scope of its own, which starts as what it could find until then and from there on no longer follows theirs. Reading values is a switch of its
/// own: setting it leaves what the agent can find, and what all agents may do, as they were.
/// </summary>
/// <param name="reader">What decides.</param>
/// <param name="who">Whose page it is: one agent, or all agents.</param>
/// <param name="contents">What the vault holds, which the counts are of.</param>
public sealed class AgentScopePage(IAccessReader reader, Who who, VaultContents contents)
{
    /// <summary>Whose page it is.</summary>
    public Who Who => who;

    /// <summary>Whether a change can be written: until the person says which vault this is, nothing is.</summary>
    public bool CanChange => reader.Current.MayBe.Count == 0;

    /// <summary>Whether the agent has a scope of its own. All agents always do.</summary>
    public bool IsOwn => who.Kind != AskerKind.Agent || reader.Current.HasOwnScope(who);

    /// <summary>Whether reading values is set for the agent alone. All agents' always is.</summary>
    public bool IsReadingOwn => who.Kind != AskerKind.Agent || reader.Current.HasOwnReading(who);

    /// <summary>Every switch, in the order it is shown, <see cref="ScopeKind.ReadValues"/> last.</summary>
    public IReadOnlyList<ScopeSwitch> Switches
    {
        get
        {
            var seen = Seen(reader.Current);
            var projects = Projects;
            var chosen = projects.Count(project => project.IsOn);
            List<ScopeSwitch> each =
            [
                new(ScopeKind.Projects, seen.AllProjects ? SwitchState.On : chosen == 0 ? SwitchState.Off : SwitchState.Partly, chosen, projects.Count) { IsForLater = seen.AllProjects },
                .. OutsideKinds.All.Select(kind => Switch(kind, seen.Outside.Contains(kind))),
            ];
            var isAll = seen.Kind == SeenKind.All;
            var on = each.Count(row => row.State != SwitchState.Off);
            return
            [
                new(ScopeKind.Everything, isAll ? SwitchState.On : on == 0 ? SwitchState.Off : SwitchState.Partly, isAll ? each.Count : on, each.Count) { IsForLater = isAll },
                .. each,
                reader.Current.Reads(who).IsOn ? new(ScopeKind.ReadValues, SwitchState.On, 1, 1) : new(ScopeKind.ReadValues, SwitchState.Off, 0, 1),
            ];
        }
    }

    /// <summary>The vault's projects, by name.</summary>
    public IReadOnlyList<ScopeProject> Projects
    {
        get
        {
            var seen = Seen(reader.Current);
            return [.. contents.Places.DistinctBy(place => place.ProjectId, StringComparer.Ordinal).Select(place => new ScopeProject(place.ProjectId, place.Project, seen.AllProjects || seen.Projects.Contains(place.ProjectId)))];
        }
    }

    /// <summary>Each separate choice, the folders first, by name, then what an earlier setting shows.</summary>
    public IReadOnlyList<ScopePick> Picks
    {
        get
        {
            var seen = Seen(reader.Current);
            return
            [
                .. seen.Folders.Select(folder => new ScopePick(folder, Folders[folder].FirstOrDefault()?.Name, IsFolder: true)).OrderBy(pick => pick.Name, StringComparer.CurrentCultureIgnoreCase),
                .. seen.Items.Select(item => new ScopePick(item, ItemName(item), IsFolder: false)).OrderBy(pick => pick.Name, StringComparer.CurrentCultureIgnoreCase),
                .. Restricted(seen),
            ];
        }
    }

    private ILookup<string, ContentFolder> Folders => field ??= contents.Folders.ToLookup(folder => folder.Id, StringComparer.OrdinalIgnoreCase);

    private ILookup<string, ContentItem> Items => field ??= contents.Items.ToLookup(item => item.Id, StringComparer.OrdinalIgnoreCase);

    private string? ItemName(string id) => Items[id].FirstOrDefault()?.Name.Title;

    private IEnumerable<ScopePick> Restricted(SeenChoice seen)
    {
        var projects = contents.Places.Select(place => place.ProjectId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var other = seen.Others.ToHashSet();
        var by = IsOwn ? who : Who.AllAgents;
        var shown = reader.Current.Sentences.Seen.Where(sentence => sentence is { IsDefault: false, HasEnded: false } && sentence.Who == by && (sentence.Place.Vault is null || sentence.Place.Vault == reader.Current.Vault))
            .SelectMany(sentence => sentence.Shown.Select((place, index) => (sentence.Id, Index: index, Place: place)));
        foreach (var (id, index, place) in shown.DistinctBy(each => each.Place))
        {
            if (other.Contains(place) || (place.Project is { } project && !projects.Contains(project)))
            {
                yield return new ScopePick(string.Create(CultureInfo.InvariantCulture, $"{id}-{index}"), Word.Join(SettingWords.Place(place, ItemName)), place.Folder is not null) { Restriction = place };
            }
        }
    }

    /// <summary>The sentences once a switch is on or off. What was turned off asks again once it is turned on.</summary>
    /// <param name="kind">The switch. Turning <see cref="ScopeKind.Everything"/> off leaves only what the person picked.</param>
    /// <param name="isOn">Whether it is on.</param>
    /// <returns>The change.</returns>
    public Func<LinkedAccess, AccessSentences> Turn(ScopeKind kind, bool isOn) => kind switch
    {
        ScopeKind.ReadValues => access => Reading(access, who == Who.AllAgents && !isOn ? null : isOn),
        ScopeKind.Everything => Changed(seen => isOn ? seen with { Kind = SeenKind.All, AllProjects = true, Projects = _none, Outside = OutsideKinds.All.ToHashSet() }
            : seen with { Kind = SeenKind.Picked, AllProjects = false, Projects = _none, Outside = new HashSet<OutsideKind>() }),
        ScopeKind.Projects => Choose(isOn ? null : []),
        _ => Changed(seen => isOn == seen.Outside.Contains(OutsideKinds.OfSwitch(kind)!.Value) ? seen
            : seen with { Kind = SeenKind.Picked, Outside = isOn ? seen.Outside.Append(OutsideKinds.OfSwitch(kind)!.Value).ToHashSet() : seen.Outside.Where(held => held != OutsideKinds.OfSwitch(kind)).ToHashSet() }),
    };

    /// <summary>The sentences once it can find what is in some projects, or in all of them.</summary>
    /// <param name="projects">The IDs of those chosen, or null for all, those added later included.</param>
    /// <returns>The change.</returns>
    public Func<LinkedAccess, AccessSentences> Choose(IReadOnlyCollection<string>? projects) => Changed(seen => projects is null
        ? seen.AllProjects ? seen : seen with { Kind = SeenKind.Picked, AllProjects = true, Projects = _none }
        : seen with { Kind = SeenKind.Picked, AllProjects = false, Projects = projects.ToHashSet(StringComparer.OrdinalIgnoreCase) });

    /// <summary>The sentences once it can find a folder or an item the person picked.</summary>
    /// <param name="folders">The UUIDs of folders, as hex.</param>
    /// <param name="items">The UUIDs of items, as hex.</param>
    /// <returns>The change.</returns>
    public Func<LinkedAccess, AccessSentences> Pick(IReadOnlyCollection<string> folders, IReadOnlyCollection<string> items) => Changed(seen => Picked(seen) with
    {
        Folders = seen.Folders.Concat(folders).ToHashSet(StringComparer.OrdinalIgnoreCase),
        Items = seen.Items.Concat(items).ToHashSet(StringComparer.OrdinalIgnoreCase),
    });

    /// <summary>The sentences once a picked folder or item is picked no more.</summary>
    /// <param name="pick">The folder or item.</param>
    /// <returns>The change.</returns>
    public Func<LinkedAccess, AccessSentences> Remove(ScopePick pick)
    {
        ArgumentNullException.ThrowIfNull(pick);
        return Changed(Removing);

        SeenChoice? Removing(SeenChoice seen) => pick.Restriction switch
        {
            { } place when seen.Others.Contains(place) => Picked(seen) with { Others = [.. seen.Others.Where(other => other != place)] },
            { Project: { } project } place when SeenChoice.IsProject(place) && seen.Projects.Contains(project) => Picked(seen) with { Projects = Without(seen.Projects, project) },
            null when pick.IsFolder && seen.Folders.Contains(pick.Id) => Picked(seen) with { Folders = Without(seen.Folders, pick.Id) },
            null when !pick.IsFolder && seen.Items.Contains(pick.Id) => Picked(seen) with { Items = Without(seen.Items, pick.Id) },
            _ => null,
        };

        static IReadOnlySet<string> Without(IReadOnlySet<string> held, string removed) => held.Where(id => !string.Equals(id, removed, StringComparison.OrdinalIgnoreCase)).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The sentences once the agent has no scope of its own and finds what all agents do. What went unasked for it alone and all agents don't find asks from then on.</summary>
    /// <returns>The change.</returns>
    public Func<LinkedAccess, AccessSentences> FollowAll() => access => access.MayBe.Count > 0 || !access.HasOwnScope(who) ? access.Sentences
        : SeenChoice.Narrowing(reader.Read(SeenChoice.Without(access, who)), who);

    /// <summary>The sentences once reading values is no longer set for the agent alone and goes by all agents'. What it can find stays.</summary>
    /// <returns>The change.</returns>
    public Func<LinkedAccess, AccessSentences> FollowAllReading() => access => access.HasOwnReading(who) ? Reading(access, null) : access.Sentences;

    private static readonly IReadOnlySet<string> _none = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    private SeenChoice Seen(LinkedAccess access) => SeenChoice.Of(access, who);

    // Everything stays everything, with what was picked beside it.
    private static SeenChoice Picked(SeenChoice seen) => seen.Kind == SeenKind.All ? seen : seen with { Kind = SeenKind.Picked };

    private Func<LinkedAccess, AccessSentences> Changed(Func<SeenChoice, SeenChoice?> change) => access =>
        access.MayBe.Count == 0 && change(Seen(access)) is { } after ? after.Keep(access, who, reader.Places, reader.Read) : access.Sentences;

    // Null says nothing of it, which is off for all agents and all agents' setting for one.
    private AccessSentences Reading(LinkedAccess access, bool? isOn)
    {
        if (access.MayBe.Count > 0)
        {
            return access.Sentences;
        }

        var before = access.Sentences.Reading.FirstOrDefault(sentence => sentence.Who == who);
        IReadOnlyList<string> spent = who.Kind != AskerKind.Agent || isOn != true ? []
            : access.Reads(who).IsOn ? before?.SetsAside ?? []
            : [.. access.Sentences.Access.Where(sentence => sentence is { IsDefault: false, Who.Kind: AskerKind.AllAgents } && IsYesToRead(sentence)).Select(sentence => sentence.Id)];
        var after = reader.Read(access.Sentences with { Reading = [.. access.Sentences.Reading.Where(sentence => sentence.Who != who), .. isOn is { } said ? new[] { new ReadingSentence(AccessStatement.NewId(), who, said) { SetsAside = spent } } : []] });

        // What was turned off asks again once it is on, so no yes to read outlasts it.
        var off = access.Askers.Append(who).Distinct().Where(each => access.Reads(each).IsOn && !after.Reads(each).IsOn).ToHashSet();
        return after.Sentences with
        {
            Access = [.. after.Sentences.Access.Select(sentence => off.Contains(sentence.Who) && IsYesToRead(sentence) ? sentence with { Actions = sentence.Actions & ~AccessActions.Read } : sentence).Where(sentence => sentence.Actions != AccessActions.None)],
        };
    }

    private static bool IsYesToRead(AccessSentence sentence) => sentence.Answer == AccessRule.Allow && (sentence.Actions & AccessActions.Read) != 0;

    // How many items a kind has, and how many of them it lets the agent find.
    private ScopeSwitch Switch(OutsideKind kind, bool isOn)
    {
        var count = reader.Current.Items.Count(item => !item.Tags.Select(ProjectTag.Read).Any(tag => tag.Kind == ProjectTagKind.Member)
            && (item.Outside == kind || (kind == OutsideKind.PrivateKeys && !item.IsKindUnknown && item.Subjects.Any(subject => OutsideKinds.IsPrivateKey(item.KindOf(subject))))));
        return new(OutsideKinds.SwitchOf(kind), isOn ? SwitchState.On : SwitchState.Off, isOn ? count : 0, count);
    }
}
