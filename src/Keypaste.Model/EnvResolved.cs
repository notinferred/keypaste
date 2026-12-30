namespace Keypaste.Model;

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

    /// <summary>When the entry expired, or null when it has not.</summary>
    public DateTimeOffset? Expired { get; init; }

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

    /// <summary>Whether an entry of the set belongs to a protected environment by any of its own tags, so a person asked before it did is asked again.</summary>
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

    /// <summary>Each variable the set names that its stage does not hold; empty for a released set, and for one refused for any other reason alone.</summary>
    public IReadOnlyList<EnvMissing> Missing { get; private init; } = [];

    /// <summary>Whether the variable named <paramref name="key"/> is one of <see cref="Missing"/>.</summary>
    /// <param name="key">The variable's name.</param>
    /// <returns><see langword="true"/> when the set's stage does not hold it.</returns>
    public bool IsMissing(string key) => Missing.Any(gap => string.Equals(gap.Key, key, StringComparison.Ordinal));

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

    /// <summary>This refused set, naming the variables its stage lacks.</summary>
    internal EnvResolved WithMissing(IReadOnlyList<EnvMissing> missing) =>
        missing.Count == 0 || Outcome == EnvOutcome.Resolved ? this : new(Project, Profile, Outcome, Variables, Problems, Sources, RequiresLiveApproval, Fills, _refusal) { Missing = missing, Clashes = Clashes, Settled = Settled };

    /// <summary>This set, with what settling its variables on more than one item found.</summary>
    internal EnvResolved WithSettling(IReadOnlyList<EnvClash> clashes, IReadOnlyList<EnvSettled> settled) =>
        clashes.Count == 0 && settled.Count == 0 ? this : new(Project, Profile, Outcome, Variables, Problems, Sources, RequiresLiveApproval, Fills, _refusal) { Missing = Missing, Clashes = clashes, Settled = settled };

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
