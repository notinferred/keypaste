using System.Globalization;
using Keypaste.Core.Agents;

namespace Keypaste.Core;

/// <summary>What resolving a project's env set came to.</summary>
public enum EnvOutcome
{
    /// <summary>Every entry is usable, and the set may be released.</summary>
    Resolved = 0,

    /// <summary>The vault has no such project: no entry is tagged into it.</summary>
    NoProject = 1,

    /// <summary>At least one entry cannot be released; <see cref="EnvResolved.Problems"/> names each.</summary>
    Unusable = 2,

    /// <summary>The open vault holds a change its file does not.</summary>
    Unsaved = 3,

    /// <summary>Another program saved the file since the vault read or wrote it.</summary>
    ChangedOnDisk = 4,

    /// <summary>The file could not be read, so it could not be confirmed as unchanged.</summary>
    Unreadable = 5,

    /// <summary>The session the request belonged to is locked or has ended.</summary>
    Locked = 6,

    /// <summary>The person asked did not confirm.</summary>
    Declined = 7,

    /// <summary>The set's names changed while the person was being asked about them, or a reload withdrew the question.</summary>
    ChangedWhileAsked = 8,

    /// <summary>The request did not come from a connection attached to the session holding the vault.</summary>
    NoSession = 9,

    /// <summary>The set is larger than one reply on the owner's endpoint can carry.</summary>
    TooLarge = 10,

    /// <summary>The request itself could not be asked about, such as a command too long to show whole.</summary>
    Invalid = 11,

    /// <summary>The project exists but no entry is tagged into the environment asked for.</summary>
    NoProfile = 12,

    /// <summary>The token that authorized the request does not cover this set.</summary>
    Unauthorized = 13,
}

/// <summary>Why one variable of an env set cannot be released. Never carries its value.</summary>
/// <param name="Key">The variable's name.</param>
/// <param name="Reason">What is wrong with it, ending with the entries it concerns in parentheses.</param>
public sealed record EnvProblem(string Key, string Reason)
{
    /// <summary>What kind of problem it is, which a front end decides by; the words of <see cref="Reason"/> are for a person to read.</summary>
    /// <remarks>Not sent to another keypaste, so one read from a reply is <see cref="EnvProblemKind.Other"/>.</remarks>
    public EnvProblemKind Kind { get; init; }
}

/// <summary>The kinds of problem a front end says or acts on in its own way.</summary>
public enum EnvProblemKind
{
    /// <summary>Any other, told by its reason.</summary>
    Other = 0,

    /// <summary>Its item expired.</summary>
    Expired = 1,

    /// <summary>Its value holds a KeePass placeholder keypaste can't fill in.</summary>
    Placeholder = 2,

    /// <summary>Several items hold it with different values and the person picked none.</summary>
    OnSeveralItems = 3,

    /// <summary>It is a reference that leads to no value keypaste gives.</summary>
    Reference = 4,
}

/// <summary>A variable a set names that its stage does not hold, which the person may be asked to type. Holds no value.</summary>
/// <param name="Name">The name the set gives it: a file's line's name, or the key.</param>
/// <param name="Project">The project.</param>
/// <param name="Stage">The stage.</param>
/// <param name="Key">The variable.</param>
/// <param name="Id">The variable's ID a reference carries, or null.</param>
public sealed record EnvMissing(string Name, string Project, string Stage, string Key, string? Id = null);

/// <summary>One item holding a variable a stage has on more than one item. Holds no value.</summary>
/// <param name="Source">Where it lives.</param>
/// <param name="Item">The item's UUID, which tells two items of one path apart.</param>
public sealed record EnvHolder(EnvSource Source, string Item);

/// <summary>
/// A variable a stage has on two or more items with different values and no pick yet, which the person settles by picking the item
/// that answers for it. Holds no value.
/// </summary>
/// <param name="Project">The project.</param>
/// <param name="Stage">The stage.</param>
/// <param name="Key">The variable.</param>
/// <param name="Holders">Each item holding it, in the vault's order.</param>
public sealed record EnvClash(string Project, string Stage, string Key, IReadOnlyList<EnvHolder> Holders)
{
    /// <summary>The name the set gives it: a file's line's name, or the key.</summary>
    public string Name { get; init; } = Key;
}

/// <summary>A variable a stage has on more than one item that resolved to one: their values are equal, or the person picked one.</summary>
/// <param name="Key">The variable.</param>
/// <param name="Chosen">The item that answers.</param>
/// <param name="Others">The items it answers for in place of.</param>
/// <param name="Picked">Whether the person picked it; false when the values are equal.</param>
public sealed record EnvSettled(string Key, EnvHolder Chosen, IReadOnlyList<EnvHolder> Others, bool Picked);

/// <summary>Where one variable released from the vault lives. Holds no value.</summary>
/// <param name="Key">The variable's name as the child gets it.</param>
/// <param name="Entry">The entry holding its value.</param>
/// <param name="Field">The custom field holding it, named as the key.</param>
public sealed record EnvSource(string Key, EntryName Entry, string Field)
{
    /// <summary>The entry's UUID as hex, which tells it from another made later under its name; null for a source named without a vault.</summary>
    /// <remarks>Two sources read alike whatever their items, as two <see cref="EntryName"/>s do; <see cref="EnvPreview.SameAs"/> compares this.</remarks>
    internal string? Item { get; init; }

    /// <summary><see cref="Entry"/> with its UUID, for a person's screen, which reaches that item alone when another shares its name.</summary>
    public EntryName HeldBy => Entry with { Uuid = Item };

    /// <summary>Whether the two are one field of one item, which two items of one name are not.</summary>
    /// <param name="other">The other source.</param>
    /// <returns>Whether their items and fields are the same.</returns>
    public bool IsSameField(EnvSource other)
    {
        ArgumentNullException.ThrowIfNull(other);

        return string.Equals(Item, other.Item, StringComparison.OrdinalIgnoreCase) && string.Equals(Field, other.Field, StringComparison.Ordinal);
    }

    /// <summary>Whether the two read alike: one variable, from one field of an entry of one name.</summary>
    /// <param name="other">The other source.</param>
    /// <returns>Whether their keys, entry names and fields are the same.</returns>
    public bool Equals(EnvSource? other) =>
        other is not null
        && string.Equals(Key, other.Key, StringComparison.Ordinal)
        && Entry == other.Entry
        && string.Equals(Field, other.Field, StringComparison.Ordinal);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Key, Entry, Field);
}

/// <summary>What a person is asked about before a set is released: names, never values.</summary>
/// <param name="Project">The project.</param>
/// <param name="Keys">The variable names, ordinal-sorted, or in the order a key subset asked for them.</param>
public sealed record EnvPreview(string Project, IReadOnlyList<string> Keys)
{
    /// <summary>The profile the set belongs to.</summary>
    public string Profile { get; init; } = EnvProfileNames.Default;

    /// <summary>Where each variable's value lives, in <see cref="Keys"/> order, a literal having none; empty for a preview made without a vault.</summary>
    public IReadOnlyList<EnvSource> Sources { get; init; } = [];

    /// <summary>Whether an entry of the set belongs to a protected environment by any of its own tags, so its release is asked live with Allow once only.</summary>
    public bool RequiresLiveApproval { get; init; }

    /// <summary>Whether another preview names the same keys, from the same entries, under the same protection; an entry made later under the same name is another.</summary>
    /// <param name="other">The other preview.</param>
    /// <returns><see langword="true"/> when a person's answer to one covers the other.</returns>
    public bool SameAs(EnvPreview other)
    {
        ArgumentNullException.ThrowIfNull(other);

        return Keys.SequenceEqual(other.Keys, StringComparer.Ordinal)
            && Sources.SequenceEqual(other.Sources)
            && Sources.Select(source => source.Item).SequenceEqual(other.Sources.Select(source => source.Item), StringComparer.OrdinalIgnoreCase)
            && RequiresLiveApproval == other.RequiresLiveApproval;
    }

    /// <summary>Whether another preview names nothing this one did not: each key from the same item, under the same protection.</summary>
    /// <param name="other">The other preview.</param>
    /// <returns><see langword="true"/> when a person's answer to this one covers the other, a removed variable needing no new one.</returns>
    internal bool Covers(EnvPreview other) =>
        RequiresLiveApproval == other.RequiresLiveApproval
        && other.Keys.Except(Keys, StringComparer.Ordinal).Any() == false
        && other.Sources.All(source => Sources.Any(shown => shown.Equals(source) && string.Equals(shown.Item, source.Item, StringComparison.OrdinalIgnoreCase)));
}

/// <summary>The result of resolving one project's env set.</summary>
public sealed class EnvResolved
{
    private readonly string? _refusal;

    private EnvResolved(
        string project,
        string profile,
        EnvOutcome outcome,
        IReadOnlyList<EnvVariable> variables,
        IReadOnlyList<EnvProblem> problems,
        IReadOnlyList<EnvSource> sources,
        bool requiresLiveApproval,
        IReadOnlyList<EnvVariable> fills,
        string? refusal = null)
    {
        Project = project;
        Profile = profile;
        Outcome = outcome;
        Variables = variables;
        Problems = problems;
        Sources = sources;
        RequiresLiveApproval = requiresLiveApproval;
        Fills = fills;
        _refusal = refusal;
    }

    /// <summary>The project resolved.</summary>
    public string Project { get; }

    /// <summary>The profile resolved.</summary>
    public string Profile { get; }

    /// <summary>What resolving came to.</summary>
    public EnvOutcome Outcome { get; }

    /// <summary>The whole set, ordinal-sorted by name or in the order a key subset asked for, when <see cref="Outcome"/> is <see cref="EnvOutcome.Resolved"/>; otherwise empty.</summary>
    public IReadOnlyList<EnvVariable> Variables { get; }

    /// <summary>Every variable that cannot be released and why, when <see cref="Outcome"/> is <see cref="EnvOutcome.Unusable"/>; otherwise empty.</summary>
    public IReadOnlyList<EnvProblem> Problems { get; }

    /// <summary>Where each variable released from the vault lives, in <see cref="Variables"/> order, a literal having none; empty for a set that came over the owner's endpoint or out of a bundle.</summary>
    public IReadOnlyList<EnvSource> Sources { get; }

    /// <summary>Whether a source entry belongs to a protected environment by any of its own tags.</summary>
    public bool RequiresLiveApproval { get; }

    /// <summary>
    /// Each text a placeholder filled into a value of <see cref="Variables"/>, under that variable's name, so what a
    /// run prints can be scrubbed of it; empty when nothing was filled in or the set was not released.
    /// </summary>
    public IReadOnlyList<EnvVariable> Fills { get; }

    /// <summary>Each variable's name, in <see cref="Variables"/> order.</summary>
    public IReadOnlyList<string> Keys => [.. Variables.Select(variable => variable.Key)];

    /// <summary>Every text what a run prints is scrubbed of: each value of <see cref="Variables"/>, then each of <see cref="Fills"/>.</summary>
    public IReadOnlyList<EnvVariable> ScrubbedFromOutput => [.. Variables, .. Fills];

    /// <summary>Each reference of a file that resolved by its ID to a name it no longer spells, whose ID named nothing, or that reached what its project's record could not match back; empty for any other set.</summary>
    public IReadOnlyList<EnvReferenceWarning> Warnings { get; private init; } = [];

    /// <summary>Each variable the set names that its stage does not hold; empty for a released set, and for one refused for any other reason alone.</summary>
    public IReadOnlyList<EnvMissing> Missing { get; private init; } = [];

    /// <summary>
    /// The names a released set goes without: those a file names that its stage does not hold, and those the project's default stage holds
    /// that this one does not. A command starts without them, and is told which.
    /// </summary>
    public IReadOnlyList<string> Lacks { get; private init; } = [];

    /// <summary>The names a set refused only for what its stage lacks starts without; empty for any other set.</summary>
    public IReadOnlySet<string> StartsWithout() =>
        LacksOnlyMissing ? Missing.Select(gap => gap.Name).ToHashSet(StringComparer.Ordinal) : new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Whether the variable named <paramref name="key"/> is one of <see cref="Missing"/>.</summary>
    /// <param name="key">The variable's name.</param>
    /// <returns><see langword="true"/> when the set's stage does not hold it.</returns>
    public bool IsMissing(string key) => Missing.Any(gap => string.Equals(gap.Key, key, StringComparison.Ordinal));

    /// <summary>Whether nothing but missing variables refused the set, so typing them is all it lacks.</summary>
    public bool LacksOnlyMissing =>
        Missing.Count > 0
        && Clashes.Count == 0
        && (Outcome is EnvOutcome.NoProfile
            || (Outcome == EnvOutcome.Unusable && Problems.All(problem => Missing.Any(gap => string.Equals(gap.Name, problem.Key, StringComparison.Ordinal)))));

    /// <summary>Each variable on two or more items with different values that nobody picked between; empty for a released set.</summary>
    public IReadOnlyList<EnvClash> Clashes { get; private init; } = [];

    /// <summary>Each variable on more than one item that resolved to one item, by equal values or a pick.</summary>
    public IReadOnlyList<EnvSettled> Settled { get; private init; } = [];

    /// <summary>Whether a run asks which item gives the variable <paramref name="name"/>, so what is wrong with one of them stops nothing by itself.</summary>
    /// <param name="name">The name the set gives the variable.</param>
    /// <returns><see langword="true"/> when it is one of <see cref="Clashes"/>.</returns>
    public bool AsksWhichItem(string name) => Clashes.Any(clash => string.Equals(clash.Name, name, StringComparison.Ordinal));

    /// <summary>Whether nothing but clashes and missing variables refused the set, so the person's picks, and then typing, are all it lacks.</summary>
    public bool LacksOnlyPicks =>
        Clashes.Count > 0
        && Outcome == EnvOutcome.Unusable
        && Problems.All(problem => AsksWhichItem(problem.Key)
            || Missing.Any(gap => string.Equals(gap.Name, problem.Key, StringComparison.Ordinal)));

    /// <summary>Whether nothing but clashes refused the set, so the person's picks are all it lacks, with nothing to type.</summary>
    public bool LacksPicksAlone => LacksOnlyPicks && Missing.Count == 0;

    /// <summary>This set, with the warnings its file's references gave.</summary>
    internal EnvResolved WithWarnings(IReadOnlyList<EnvReferenceWarning> warnings) =>
        warnings.Count == 0 ? this : new(Project, Profile, Outcome, Variables, Problems, Sources, RequiresLiveApproval, Fills, _refusal) { Warnings = warnings, Missing = Missing, Lacks = Lacks, Clashes = Clashes, Settled = Settled };

    /// <summary>This refused set, naming the variables its stage lacks.</summary>
    internal EnvResolved WithMissing(IReadOnlyList<EnvMissing> missing) =>
        missing.Count == 0 || Outcome == EnvOutcome.Resolved ? this : new(Project, Profile, Outcome, Variables, Problems, Sources, RequiresLiveApproval, Fills, _refusal) { Warnings = Warnings, Missing = missing, Clashes = Clashes, Settled = Settled };

    /// <summary>This released set, naming what it goes without beside what it already did; a refused one as it is.</summary>
    public EnvResolved WithLacks(IEnumerable<string> names) =>
        Outcome != EnvOutcome.Resolved || Lacks.Union(names, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList() is not { Count: > 0 } lacks ? this
            : new(Project, Profile, Outcome, Variables, Problems, Sources, RequiresLiveApproval, Fills, _refusal) { Warnings = Warnings, Missing = Missing, Lacks = lacks, Clashes = Clashes, Settled = Settled };

    /// <summary>This set, with what settling its variables on more than one item found.</summary>
    internal EnvResolved WithSettling(IReadOnlyList<EnvClash> clashes, IReadOnlyList<EnvSettled> settled) =>
        clashes.Count == 0 && settled.Count == 0 ? this : new(Project, Profile, Outcome, Variables, Problems, Sources, RequiresLiveApproval, Fills, _refusal) { Warnings = Warnings, Missing = Missing, Lacks = Lacks, Clashes = clashes, Settled = settled };

    /// <summary>This set under another project and stage name, as a sealed file's set is named by its project's record and the chosen stage.</summary>
    internal EnvResolved Labelled(string project, string profile) =>
        new(project, profile, Outcome, Variables, Problems, Sources, RequiresLiveApproval, Fills, _refusal) { Warnings = Warnings, Missing = Missing, Lacks = Lacks, Clashes = Clashes, Settled = Settled };

    /// <summary>This released set with values the person typed for this one command added after its own, which no item holds.</summary>
    /// <param name="typed">Each typed value under the name the set gives it.</param>
    /// <returns>The set with them; a refused set, or none typed, as it is.</returns>
    public EnvResolved Including(IReadOnlyList<EnvVariable> typed)
    {
        ArgumentNullException.ThrowIfNull(typed);

        return typed.Count == 0 || Outcome != EnvOutcome.Resolved
            ? this
            : new(Project, Profile, Outcome, [.. Variables, .. typed], Problems, Sources, RequiresLiveApproval, Fills, _refusal) { Warnings = Warnings, Lacks = [.. Lacks.Except(typed.Select(value => value.Key), StringComparer.Ordinal)] };
    }

    /// <summary>The source entries, each once, in the order their first variable comes out.</summary>
    public IReadOnlyList<EntryName> Entries => [.. Sources.Select(source => source.Entry).Distinct()];

    /// <summary>The variable of <see cref="Variables"/> named <paramref name="key"/>, or null when the set holds none.</summary>
    /// <param name="key">The variable's name.</param>
    /// <returns>The first variable of that name.</returns>
    public EnvVariable? VariableOf(string key) =>
        Variables.FirstOrDefault(variable => string.Equals(variable.Key, key, StringComparison.Ordinal));

    /// <summary>Where the variable named <paramref name="key"/> lives, or null when no source of <see cref="Sources"/> names it.</summary>
    /// <param name="key">The variable's name.</param>
    /// <returns>The first source of that name.</returns>
    public EnvSource? SourceOf(string key) =>
        Sources.FirstOrDefault(source => string.Equals(source.Key, key, StringComparison.Ordinal));

    /// <summary>Each text a placeholder filled into the value of the variable named <paramref name="key"/>, in <see cref="Fills"/> order.</summary>
    /// <param name="key">The variable's name.</param>
    /// <returns>The texts; empty when none were filled in.</returns>
    public IEnumerable<string> FillsOf(string key) =>
        Fills.Where(fill => string.Equals(fill.Key, key, StringComparison.Ordinal)).Select(fill => fill.Value);

    /// <summary>Each problem of <see cref="Problems"/> on one of the variables named, in the order resolving found them.</summary>
    /// <param name="keys">The variables' names.</param>
    /// <returns>The problems; empty when those variables have none.</returns>
    public IReadOnlyList<EnvProblem> ProblemsOf(IReadOnlyCollection<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);

        return [.. Problems.Where(problem => keys.Contains(problem.Key, StringComparer.Ordinal))];
    }

    /// <summary>The names a person is asked about.</summary>
    public EnvPreview Preview => new(Project, Keys)
    {
        Profile = Profile,
        Sources = Sources,
        RequiresLiveApproval = RequiresLiveApproval,
    };

    /// <summary>Why nothing was released, in words a front end prefixes with its own verb, or empty when the set was.</summary>
    public string Refusal => _refusal ?? Outcome switch
    {
        EnvOutcome.Resolved => string.Empty,
        EnvOutcome.NoProject => $"no project '{Project}'",
        EnvOutcome.NoProfile => $"'{Project}' has no '{Profile}' stage",
        EnvOutcome.Unusable => $"'{Project}/{Profile}' cannot be used: " +
            string.Join("; ", Problems.Select(problem => $"{problem.Key} {problem.Reason}")),
        EnvOutcome.Unsaved => "the vault holds a change that has not been saved",
        EnvOutcome.ChangedOnDisk => "another program saved the vault file; reload it before using it",
        EnvOutcome.Unreadable => "the vault file could not be read to confirm it is unchanged",
        EnvOutcome.Locked => "the vault was locked before the set was released",
        EnvOutcome.Declined => "the set was not confirmed",
        EnvOutcome.ChangedWhileAsked => "the set's names changed while it was being confirmed",
        EnvOutcome.NoSession => "the request belongs to no unlock of the vault",
        EnvOutcome.TooLarge => "the set is too large to send in one reply",
        EnvOutcome.Unauthorized => "the token does not authorize this set",
        _ => "the request could not be asked about",
    };

    internal static EnvResolved Released(
        string project,
        IReadOnlyList<EnvVariable> variables,
        string profile = EnvProfileNames.Default,
        IReadOnlyList<EnvSource>? sources = null,
        bool requiresLiveApproval = false,
        IReadOnlyList<EnvVariable>? fills = null) =>
        new(project, profile, EnvOutcome.Resolved, variables, [], sources ?? [], requiresLiveApproval, fills ?? []);

    /// <summary>A set nothing of which was released.</summary>
    /// <param name="project">The project.</param>
    /// <param name="outcome">Why nothing was released.</param>
    /// <param name="problems">Each variable that cannot be released, for <see cref="EnvOutcome.Unusable"/>.</param>
    /// <param name="profile">The profile.</param>
    /// <param name="refusal">What <see cref="Refusal"/> says in place of the outcome's own words, or null for those.</param>
    internal static EnvResolved Refused(
        string project,
        EnvOutcome outcome,
        IReadOnlyList<EnvProblem>? problems = null,
        string profile = EnvProfileNames.Default,
        string? refusal = null) =>
        new(project, profile, outcome, [], problems ?? [], [], false, [], refusal);
}

/// <summary>One environment's variables as a listing reads them, unjudged.</summary>
/// <param name="Outcome"><see cref="EnvOutcome.Resolved"/>, or <see cref="EnvOutcome.NoProject"/> or <see cref="EnvOutcome.NoProfile"/> when it is not there.</param>
/// <param name="Variables">Its variables, ordinal by key; a key two entries hold is listed twice.</param>
/// <param name="Sources">Where each lives, in <see cref="Variables"/> order.</param>
public sealed record EnvListing(EnvOutcome Outcome, IReadOnlyList<EnvVariable> Variables, IReadOnlyList<EnvSource> Sources);

/// <summary>One variable an environment holds before anything is judged, with the entry it came from.</summary>
/// <param name="Key">The variable's name, which is its field's.</param>
/// <param name="Value">Its value.</param>
/// <param name="Entry">The entry holding it.</param>
/// <param name="Field">The field holding it (<see cref="EnvSource.Field"/>), or for a File variable its attachment's <see cref="RequestSubject.Key"/>.</param>
internal sealed record EnvMember(string Key, string Value, EnvEntry Entry, string Field)
{
    /// <summary>Whether it is a File variable, whose value is its content as base64.</summary>
    public bool IsFile { get; init; }

    /// <summary>A File variable's length in bytes.</summary>
    public long Size { get; init; }

    /// <summary>Where it lives, without its value.</summary>
    public EnvSource Source => new(Key, Entry.Name, Field) { Item = Entry.Uuid };

    /// <summary>Its key only, so a log line or a debugger never shows its value.</summary>
    /// <returns>The key.</returns>
    public override string ToString() => Key;
}

/// <summary>
/// Resolves a project's environment for release, whole or not at all. The set is the variable
/// fields of every entry whose own tag puts it in the environment; no entry belongs to a
/// project by its group.
/// </summary>
/// <remarks>
/// <para>
/// Reading stays permissive elsewhere (<see cref="List"/>) so KeePassXC's view of the file
/// is never hidden; this is the moment a value leaves the vault, where a silently incomplete set
/// becomes a program running with the wrong credentials. A deleted entry is not in the set at all:
/// the recycle bin is outside every traversal, and keypaste's own groups hold no project.
/// </para>
/// <para>
/// Each value leaves with the KeePass placeholders naming its own entry's fields filled in
/// (<see cref="KeePassPlaceholders"/>). A refusal names each variable, why and the entries
/// concerned, never a value: a key on two entries, an expired entry, a custom field named like a
/// standard one in another case, two keys differing only in case, which a project's own items can hold since a
/// variable there may be lower case (<see cref="EnvConvention.IsVariableField"/>), and a value holding a placeholder
/// keypaste cannot fill in.
/// </para>
/// </remarks>
public static class EnvResolution
{
    private const string _notInSet = "is not in this stage's set";

    /// <summary>How a sentence says a key is on more than one item.</summary>
    public const string OnSeveralItems = "is on more than one item";

    /// <summary>Resolves a project's default profile from the vault as its file holds it.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project name.</param>
    /// <param name="clock">What expiry is judged against.</param>
    /// <returns>The set, or why it cannot be released.</returns>
    public static EnvResolved Resolve(Vault vault, string project, TimeProvider clock) =>
        Resolve(vault, project, EnvProfileNames.Default, clock);

    /// <summary>Resolves one profile of a project from the vault as its file holds it.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project name.</param>
    /// <param name="profile">The profile name.</param>
    /// <param name="clock">What expiry is judged against.</param>
    /// <param name="toPerson">Whether the set goes to the person's own command (<see cref="FieldRelease.ReachesEnvironment"/>).</param>
    /// <returns>The set, or why it cannot be released.</returns>
    public static EnvResolved Resolve(Vault vault, string project, string profile, TimeProvider clock, bool toPerson = false) =>
        Resolve(vault, project, profile, keys: null, clock, toPerson);

    /// <summary>Resolves one profile of a project, or only some of its keys, from the vault as its file holds it.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project name.</param>
    /// <param name="profile">The profile name.</param>
    /// <param name="keys">The keys to release, in the order they come out, or null for the whole set.</param>
    /// <param name="clock">What expiry is judged against.</param>
    /// <param name="toPerson">Whether the set goes to the person's own command (<see cref="FieldRelease.ReachesEnvironment"/>).</param>
    /// <returns>The set, or why it cannot be released.</returns>
    public static EnvResolved Resolve(Vault vault, string project, string profile, IReadOnlyList<string>? keys, TimeProvider clock, bool toPerson = false)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(clock);

        var state = vault.ReadSavedEnv(out var snapshot);

        return state switch
        {
            SavedRead.Current => Resolve(snapshot!, project, profile, keys, clock.GetUtcNow(), toPerson),
            SavedRead.Unsaved => EnvResolved.Refused(project, EnvOutcome.Unsaved, profile: profile),
            SavedRead.ChangedOnDisk => EnvResolved.Refused(project, EnvOutcome.ChangedOnDisk, profile: profile),
            _ => EnvResolved.Refused(project, EnvOutcome.Unreadable, profile: profile),
        };
    }

    /// <summary>Resolves one profile of a project, or only some of its keys, from one read of a vault.</summary>
    /// <param name="snapshot">The vault's entries, tags and group paths, read together.</param>
    /// <param name="project">The project name.</param>
    /// <param name="profile">The profile name.</param>
    /// <param name="keys">The keys to release, in the order they come out, or null for the whole set.</param>
    /// <param name="now">What expiry is judged against.</param>
    /// <param name="toPerson">Whether the set goes to the person's own command.</param>
    /// <returns>The set, or why it cannot be released.</returns>
    /// <remarks>A key subset is taken before any entry is judged, so an unusable key nobody asked for refuses nothing.</remarks>
    internal static EnvResolved Resolve(EnvSnapshot snapshot, string project, string profile, IReadOnlyList<string>? keys, DateTimeOffset now, bool toPerson) =>
        Resolve(snapshot, project, profile, keys, now, toPerson, out _);

    /// <summary><see cref="Resolve(EnvSnapshot, string, string, IReadOnlyList{string}?, DateTimeOffset, bool)"/>, handing back the members it judged.</summary>
    /// <param name="snapshot">The vault's entries, tags and group paths, read together.</param>
    /// <param name="project">The project name.</param>
    /// <param name="profile">The profile name.</param>
    /// <param name="keys">The keys to release, in the order they come out, or null for the whole set.</param>
    /// <param name="now">What expiry is judged against.</param>
    /// <param name="toPerson">Whether the set goes to the person's own command.</param>
    /// <param name="filled">
    /// Each member of the profile, or of the key subset, in the vault's order, its value filled in where its
    /// placeholders could be and as stored where they could not; a key two entries hold is there twice.
    /// </param>
    /// <returns>The set, or why it cannot be released.</returns>
    internal static EnvResolved Resolve(EnvSnapshot snapshot, string project, string profile, IReadOnlyList<string>? keys, DateTimeOffset now, bool toPerson, out IReadOnlyList<EnvMember> filled)
    {
        var members = Members(snapshot, project, profile, out var exists, files: true);
        filled = members;

        if (!exists)
        {
            var absent = EnvResolved.Refused(project, ProjectExists(snapshot, project) ? EnvOutcome.NoProfile : EnvOutcome.NoProject, profile: profile);

            // A stage with nothing in it yet lacks every key asked of it; a project with none does not, since its name could be anything.
            return absent.Outcome == EnvOutcome.NoProfile && keys is not null
                ? absent.WithMissing([.. keys.Distinct(StringComparer.Ordinal).Select(key => new EnvMissing(key, project, profile, key))])
                : absent;
        }

        List<EnvMissing> gaps = [];
        var problems = new SortedSet<EnvProblem>(Comparer<EnvProblem>.Create(static (a, b) =>
            string.CompareOrdinal(a.Key, b.Key) is var byKey and not 0 ? byKey : string.CompareOrdinal(a.Reason, b.Reason)));

        if (keys is not null)
        {
            members = [.. members.Where(member => keys.Contains(member.Key, StringComparer.Ordinal))];
            filled = members;

            foreach (var missing in keys.Where(key => !members.Any(member => string.Equals(member.Key, key, StringComparison.Ordinal))))
            {
                problems.Add(new EnvProblem(missing, _notInSet));
                gaps.Add(new EnvMissing(missing, project, profile, missing));
            }
        }

        // A key on more than one item answers from one of them when their values are equal or the person picked one (S-0001j).
        List<EnvClash> clashes = [];
        List<EnvSettled> settled = [];
        members = Settle(snapshot, project, profile, members, clashes, settled);
        filled = members;

        // A released set holds each key once, so its filled-in texts are kept by key.
        var parts = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

        for (var i = 0; i < members.Count; i++)
        {
            var member = members[i];
            var fill = Fill(member, now, toPerson);

            if (fill.Value is { } value)
            {
                members[i] = member with { Value = value };
                parts[member.Key] = fill.Parts;
            }
            else
            {
                problems.Add(Unfilled(member, fill));
            }
        }

        foreach (var problem in Judge(members, now))
        {
            problems.Add(problem);
        }

        if (problems.Count > 0)
        {
            return EnvResolved.Refused(project, EnvOutcome.Unusable, [.. problems], profile).WithMissing(gaps).WithSettling(clashes, settled);
        }

        if (keys is null)
        {
            // A sorted copy, so the members handed back keep the vault's order.
            members = [.. members.OrderBy(member => member.Key, StringComparer.Ordinal)];
        }
        else
        {
            members = [.. keys.Distinct(StringComparer.Ordinal)
                .Select(key => members.Single(member => string.Equals(member.Key, key, StringComparison.Ordinal)))];
        }

        return EnvResolved.Released(
            project,
            [.. members.Select(member => new EnvVariable(member.Key, member.Value) { IsFile = member.IsFile })],
            profile,
            [.. members.Select(member => member.Source)],
            EnvProfileNames.IsProtected(profile) || members.Any(member => member.Entry.RequiresLiveApproval),
            [.. members.SelectMany(member => parts[member.Key].Select(part => new EnvVariable(member.Key, part)))])
            .WithSettling([], settled)
            .WithLacks(keys is null ? LackedOfDefault(snapshot, project, profile, members.Select(member => member.Key)) : []);
    }

    /// <summary>The names a project's default stage holds and a set of another stage does not, which is what a command started in that stage may miss.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project name.</param>
    /// <param name="profile">The stage the set is of.</param>
    /// <param name="held">The names the set holds.</param>
    /// <returns>The names; none for the default stage itself.</returns>
    internal static IEnumerable<string> LackedOfDefault(Vault vault, string project, string profile, IEnumerable<string> held) =>
        LackedOfDefault(vault.ReadEnvSnapshot(), project, profile, held);

    private static IEnumerable<string> LackedOfDefault(EnvSnapshot snapshot, string project, string profile, IEnumerable<string> held) =>
        string.Equals(profile, EnvProfileNames.Default, StringComparison.Ordinal) ? []
            : Members(snapshot, project, EnvProfileNames.Default, out _, files: true).Select(member => member.Key).Except(held, StringComparer.Ordinal);

    /// <summary>One environment's variables as the vault holds them now, saved or not, unjudged: what a listing or an export shows, KeePassXC's view never hidden.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project name.</param>
    /// <param name="profile">The environment's name.</param>
    /// <returns>Its variables ordinal by key, then by entry, each with its source; or why there are none.</returns>
    /// <remarks>Each value is the stored text, its placeholders as written.</remarks>
    public static EnvListing List(Vault vault, string project, string profile)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(profile);

        return Listing(Listed(vault.ReadEnvSnapshot(), project, profile, out var outcome), outcome);
    }

    /// <summary>Where a run takes each variable of a stage from: where several items hold one, the item that answers for it, as <see cref="Settle"/> finds it.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project name.</param>
    /// <param name="profile">The environment's name.</param>
    /// <returns>One source for each variable, in the vault's order; none for one whose items differ and nobody picked, or one an attached file gives.</returns>
    public static IReadOnlyList<EnvSource> Answering(Vault vault, string project, string profile)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(profile);

        var snapshot = vault.ReadEnvSnapshot();
        List<EnvClash> clashes = [];
        var members = Settle(snapshot, project, profile, Members(snapshot, project, profile, out _, files: true), clashes, []);

        return [.. members.Where(member => !member.IsFile && !clashes.Any(clash => string.Equals(clash.Key, member.Key, StringComparison.Ordinal))).Select(member => member.Source)];
    }

    /// <summary>
    /// <see cref="List"/> with each value as it leaves keypaste, its own entry's placeholders filled in
    ///: what a plaintext export writes, which refuses an expired entry as a run does.
    /// </summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project name.</param>
    /// <param name="profile">The environment's name.</param>
    /// <param name="clock">What expiry is judged against.</param>
    /// <param name="refused">
    /// Each variable that cannot leave and why, naming its entry and never a value, ordinal by key: one whose entry
    /// expired at or before now, and one whose value cannot be filled in. Each is left out of the listing.
    /// </param>
    /// <returns>Its variables ordinal by key, then by entry, each with its source; or why there are none.</returns>
    public static EnvListing ListFilled(Vault vault, string project, string profile, TimeProvider clock, out IReadOnlyList<EnvProblem> refused)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(clock);

        var now = clock.GetUtcNow();
        var members = Listed(vault.ReadEnvSnapshot(), project, profile, out var outcome);
        List<EnvMember> filled = [];
        List<EnvProblem> problems = [];

        foreach (var member in members)
        {
            if (Expired(member, now) is { } expired)
            {
                problems.Add(expired);
                continue;
            }

            var fill = Fill(member, now);

            if (fill.Value is { } value)
            {
                filled.Add(member with { Value = value });
            }
            else
            {
                problems.Add(Unfilled(member, fill));
            }
        }

        refused = problems;
        return Listing(filled, outcome);
    }

    /// <summary>Every variable one environment holds, unjudged, and whether the environment exists at all.</summary>
    /// <param name="snapshot">The vault's entries, tags and group paths.</param>
    /// <param name="project">The project name.</param>
    /// <param name="profile">The environment's name.</param>
    /// <param name="exists">Whether an entry is tagged into it, even with no variables.</param>
    /// <param name="files">Whether its File variables are members too, after each entry's fields: only a run is served them.</param>
    /// <returns>Each tagged entry's variable fields, in the vault's order.</returns>
    internal static List<EnvMember> Members(EnvSnapshot snapshot, string project, string profile, out bool exists, bool files = false)
    {
        var tagged = snapshot.Entries
            .Where(entry => !entry.IsInReservedGroup && entry.IsTaggedInto(project, profile))
            .ToList();

        exists = tagged.Count > 0;
        return [.. tagged.SelectMany(entry => entry.VariableFields(project)
            .Select(field => new EnvMember(field.Key, field.Value, entry, field.Key))
            .Concat(files
                ? entry.VariableFiles(project).Select(file => new EnvMember(file.Name, file.Base64 ?? string.Empty, entry, RequestSubject.OfAttachment(file.Name).Key) { IsFile = true, Size = file.Size })
                : []))];
    }

    /// <summary>
    /// Every stage of any project a change to one variable's value can change: each its item is in, and each with a variable whose
    /// reference passes through it, however many references that takes and whether or not it leads anywhere now.
    /// </summary>
    /// <param name="vault">The vault.</param>
    /// <param name="item">The item holding the value; with its UUID, that item alone when another shares its name.</param>
    /// <param name="field">The field holding it.</param>
    /// <returns>The stages, in the order <see cref="ProjectCatalog.Stages"/> gives.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public static IReadOnlyList<ProjectMembership> StagesReading(Vault vault, EntryName item, string field)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(field);

        var snapshot = vault.ReadEnvSnapshot();
        var catalog = ProjectCatalog.Read(snapshot);
        var held = snapshot.Entries
            .Where(entry => entry.Name == item && (item.Uuid is null || string.Equals(entry.Uuid, item.Uuid, StringComparison.Ordinal)))
            .Select(entry => entry.Uuid)
            .ToHashSet(StringComparer.Ordinal);
        var own = catalog.EnvironmentsOf(item).ToHashSet();

        return
        [
            .. catalog.Stages.Where(stage => own.Contains(stage)
                || Members(snapshot, stage.Project, stage.Environment, out _).Exists(member =>
                    member.Entry.References.GetValueOrDefault(member.Field) is { } followed && PassesThrough(followed, held, field))),
        ];
    }

    /// <summary>Whether a reference reads this field on its way, or fills in from it where its source's value holds a placeholder.</summary>
    private static bool PassesThrough(FollowedReference followed, HashSet<string?> items, string field) =>
        followed.Steps.Any(step => items.Contains(step.Item) && string.Equals(step.Field, field, StringComparison.Ordinal))
        || (followed.Source is { } source && items.Contains(source.Uuid)
            && KeePassPlaceholders.Reads(followed.Value, () => followed.Fields!).Contains(field));

    /// <summary>
    /// Each key once where the items holding it agree: one item when their values are equal as stored, or the item the project's record
    /// says the person picked for this stage; every holder of a key whose values differ and nobody picked, named in <paramref name="clashes"/>.
    /// </summary>
    /// <param name="snapshot">The vault read, its records with it.</param>
    /// <param name="project">The project.</param>
    /// <param name="stage">The stage.</param>
    /// <param name="members">The stage's members, in the vault's order.</param>
    /// <param name="clashes">Gains each key whose holders differ with no pick.</param>
    /// <param name="settled">Gains each key on more than one item that resolved to one.</param>
    /// <returns>The members, a settled key's chosen holder alone, in the vault's order.</returns>
    internal static List<EnvMember> Settle(EnvSnapshot snapshot, string project, string stage, List<EnvMember> members, List<EnvClash> clashes, List<EnvSettled> settled)
    {
        var dropped = new HashSet<EnvMember>(ReferenceEqualityComparer.Instance);
        IReadOnlyList<Projects.ProjectRecord>? records = null;

        foreach (var same in members.GroupBy(member => member.Key, StringComparer.Ordinal).Where(group => group.Count() > 1))
        {
            var holders = same.ToList();
            EnvMember? chosen = null;
            var picked = false;

            if (holders.TrueForAll(holder => string.Equals(holder.Value, holders[0].Value, StringComparison.Ordinal)))
            {
                chosen = holders[0];
            }
            else
            {
                records ??= Projects.ProjectRecords.Parse(snapshot.Records);

                if (Projects.ProjectRecords.Picked(records, project, stage, same.Key) is { } pick)
                {
                    chosen = holders.FirstOrDefault(holder => string.Equals(holder.Entry.Uuid, pick.Item, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(holder.Field, pick.Field, StringComparison.Ordinal));
                    picked = chosen is not null;
                }
            }

            if (chosen is null)
            {
                clashes.Add(new EnvClash(project, stage, same.Key, [.. holders.Select(Holder)]));
                continue;
            }

            dropped.UnionWith(holders.Where(holder => !ReferenceEquals(holder, chosen)));
            settled.Add(new EnvSettled(same.Key, Holder(chosen), [.. holders.Where(holder => !ReferenceEquals(holder, chosen)).Select(Holder)], picked));
        }

        return dropped.Count == 0 ? members : [.. members.Where(member => !dropped.Contains(member))];

        static EnvHolder Holder(EnvMember member) => new(member.Source, member.Entry.Uuid ?? string.Empty);
    }

    /// <summary>Whether a vault holds a project: an entry tagged into any of its environments.</summary>
    internal static bool ProjectExists(EnvSnapshot snapshot, string project) =>
        snapshot.Entries.Any(entry => !entry.IsInReservedGroup && entry.IsTaggedInto(project));

    /// <summary>Whether a variable is a custom field named like a standard one in another case, which keypaste never releases.</summary>
    /// <param name="source">Where the variable lives.</param>
    /// <returns><see langword="true"/> for such a field.</returns>
    public static bool IsNamedLikeStandard(EnvSource source)
    {
        ArgumentNullException.ThrowIfNull(source);

        return FieldNameRules.IsStandard(source.Key);
    }

    /// <summary>Every reason each variable cannot be released, naming the entries concerned.</summary>
    internal static IEnumerable<EnvProblem> Judge(IReadOnlyList<EnvMember> members, DateTimeOffset now)
    {
        foreach (var member in members)
        {
            var at = Where([member]);

            if (IsNamedLikeStandard(member.Source))
            {
                yield return new EnvProblem(member.Key, $"is a custom field named like a standard one, which keypaste never releases ({at})");
            }

            if (Expired(member, now) is { } expired)
            {
                yield return expired;
            }
        }

        foreach (var same in members.GroupBy(member => member.Key, StringComparer.Ordinal).Where(group => group.Count() > 1))
        {
            yield return new EnvProblem(same.Key, $"{OnSeveralItems} with different values ({Where([.. same])}); the person picks the one this stage uses") { Kind = EnvProblemKind.OnSeveralItems };
        }

        // Windows holds one variable where Linux holds two, so a set with names differing only in case means different things.
        foreach (var alike in members.GroupBy(member => member.Key, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Select(member => member.Key).Distinct(StringComparer.Ordinal).Count() > 1))
        {
            foreach (var member in alike)
            {
                var others = alike.Select(other => other.Key).Where(key => !string.Equals(key, member.Key, StringComparison.Ordinal)).Distinct(StringComparer.Ordinal);
                yield return new EnvProblem(member.Key, $"differs only in case from {string.Join(", ", others)} ({Where([member])})");
            }
        }
    }

    /// <summary>
    /// A member's value as it leaves: its placeholders filled in, then in its type's environment form, a one-time code as its current code
    /// (<see cref="FieldRelease.TryGiveToEnvironment"/>).
    /// </summary>
    private static PlaceholderFill Fill(EnvMember member, DateTimeOffset now, bool toPerson = false)
    {
        if (member.IsFile)
        {
            return FileFill(member);
        }

        if (member.Entry.References.GetValueOrDefault(member.Field) is { } followed)
        {
            return Through(followed, now, forEnvironment: true, toPerson);
        }

        var type = member.Entry.TypeOf(member.Field);

        if (!FieldRelease.ReachesEnvironment(type, toPerson))
        {
            return PlaceholderFill.Refused(FieldRelease.Refusal(type));
        }

        var fill = KeePassPlaceholders.Fill(member.Value, () => member.Entry.Placeholders);

        if (fill.Value is not { } value)
        {
            return fill;
        }

        if (!FieldRelease.TryGiveToEnvironment(type, member.Field, value, now, out var given, out var refusal, toPerson))
        {
            return PlaceholderFill.Refused(refusal);
        }

        return string.Equals(given, value, StringComparison.Ordinal) ? fill
            : FieldTypes.Of(type).Release == ReleaseForm.CurrentCode ? PlaceholderFill.Filled(given, [given])
            : PlaceholderFill.Filled(given, fill.Parts);
    }

    /// <summary>
    /// What a value whose whole text is a reference gives on a path no agent rule decides: its source's value as the source's type releases
    /// it, a one-time code its current code, the source's own placeholders filled in; or why nothing, never the reference's text.
    /// </summary>
    /// <param name="followed">Where the reference led.</param>
    /// <param name="now">The moment a current code is computed for.</param>
    /// <param name="forEnvironment">Whether it goes into a run's environment, in its source type's environment form (<see cref="FieldRelease.TryGiveToEnvironment"/>).</param>
    /// <param name="toPerson">Whether that run is the person's own.</param>
    /// <returns>The value, or the refusal.</returns>
    internal static PlaceholderFill Through(FollowedReference followed, DateTimeOffset now, bool forEnvironment = false, bool toPerson = false)
    {
        if (followed.Refusal is { } refusal)
        {
            return PlaceholderFill.Refused(refusal);
        }

        if (!(forEnvironment
            ? FieldRelease.TryGiveToEnvironment(followed.Type, followed.Field, followed.Value, now, out var given, out var why, toPerson)
            : FieldRelease.TryGive(followed.Type, followed.Field, followed.Value, now, out given, out why)))
        {
            return PlaceholderFill.Refused($"is a reference to {followed.Shown}, which {why}");
        }

        return FieldTypes.Of(followed.Type).Release == ReleaseForm.CurrentCode
            ? PlaceholderFill.Filled(given, [given])
            : KeePassPlaceholders.Fill(given, () => followed.Fields!);
    }

    /// <summary>
    /// A File variable as it leaves for a run: its content as base64, which the run serves from memory, and the content as text where it
    /// reads as text, so what the run prints is scrubbed of it.
    /// </summary>
    private static PlaceholderFill FileFill(EnvMember member)
    {
        if (member.Size == 0)
        {
            return PlaceholderFill.Refused("is an empty file");
        }

        if (member.Size > EntryAttachment.MaximumSize)
        {
            return PlaceholderFill.Refused("is a file larger than 5 MiB, the most keypaste serves to a run");
        }

        // Read for no release, so judged by its size alone; nothing serves an empty value (ServedFiles).
        if (member.Value.Length == 0)
        {
            return PlaceholderFill.Filled(string.Empty, []);
        }

        var bytes = Convert.FromBase64String(member.Value);

        try
        {
            var text = _strictText.GetString(bytes).Trim();
            return PlaceholderFill.Filled(member.Value, text.Length > 0 ? [text] : []);
        }
        catch (DecoderFallbackException)
        {
            return PlaceholderFill.Filled(member.Value, []);
        }
        finally
        {
            Array.Clear(bytes);
        }
    }

    private static readonly UTF8Encoding _strictText = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Why a member's value cannot leave, naming its entry and never a value.</summary>
    private static EnvProblem Unfilled(EnvMember member, PlaceholderFill fill) =>
        new(member.Key, $"{fill.Refusal} ({Where([member])})")
        {
            Kind = fill.IsPlaceholder ? EnvProblemKind.Placeholder
                : !member.IsFile && member.Entry.References.ContainsKey(member.Field) ? EnvProblemKind.Reference
                : EnvProblemKind.Other,
        };

    /// <summary>That a member's entry expired at or before now, naming it, or null when it has not.</summary>
    private static EnvProblem? Expired(EnvMember member, DateTimeOffset now) =>
        member.Entry.ExpiredAt(now) is { } expires
            ? new EnvProblem(member.Key, $"expired {expires.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss'Z'", CultureInfo.InvariantCulture)} ({Where([member])})") { Kind = EnvProblemKind.Expired }
            : null;

    /// <summary>Every variable one environment holds, ordinal by key and then by entry, and whether the environment is there.</summary>
    private static List<EnvMember> Listed(EnvSnapshot snapshot, string project, string profile, out EnvOutcome outcome)
    {
        var members = Members(snapshot, project, profile, out var exists);
        outcome = exists ? EnvOutcome.Resolved : ProjectExists(snapshot, project) ? EnvOutcome.NoProfile : EnvOutcome.NoProject;

        return [.. members
            .OrderBy(member => member.Key, StringComparer.Ordinal)
            .ThenBy(member => EntryName.Shown(member.Entry.Name), StringComparer.Ordinal)];
    }

    private static EnvListing Listing(List<EnvMember> members, EnvOutcome outcome) =>
        new(outcome, [.. members.Select(member => new EnvVariable(member.Key, member.Value))], [.. members.Select(member => member.Source)]);

    /// <summary>The entries holding some members, as a prompt shows them, in ordinal order; two entries sharing a path are both named.</summary>
    private static string Where(IReadOnlyList<EnvMember> members) =>
        string.Join(", ", members.Select(member => EntryName.Shown(member.Entry.Name)).Order(StringComparer.Ordinal));
}
