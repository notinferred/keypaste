namespace Keypaste.Access;

/// <summary>
/// What agents and terminals may do and see, as sentences: those the person wrote and the defaults under them. It decides nothing until
/// <see cref="LinkedAccess"/> has found what each sentence means in the open vault, which also adds one (<see cref="LinkedAccess.With(AccessSentence)"/>).
/// </summary>
/// <param name="Access">What they may do.</param>
/// <param name="Seen">What they can see.</param>
/// <param name="Reading">Whether agents may have values put into the conversation, which they may not where nothing is said.</param>
public sealed record AccessSentences(IReadOnlyList<AccessSentence> Access, IReadOnlyList<SightSentence> Seen, IReadOnlyList<ReadingSentence> Reading)
{
    private const AccessActions _asked =
        AccessActions.Read | AccessActions.Use | AccessActions.Save | AccessActions.Edit | AccessActions.Replace | AccessActions.DeleteForever;

    /// <summary>
    /// What holds before the person writes anything: every project is seen, no value is read into a conversation, every other action asks, and the value of a private key, a passkey or
    /// a setup key itself is not read. Making a secret has no default of its own, since it follows using that stage's keys.
    /// </summary>
    public static AccessSentences Defaults { get; } = new([.. DefaultsFor(Who.AllAgents, "default"), .. DefaultsFor(Who.Terminals, "default-terminals")], [DefaultSight(Who.AllAgents, "default"), DefaultSight(Who.Terminals, "default-terminals")], []);

    /// <summary>How many values agents may ask for in one request, where the person said.</summary>
    public IReadOnlyList<TogetherSentence> Together { get; init; } = [];

    /// <summary>
    /// The stages that are production, by ID: each one ever read under a production name, however it got it and whatever it is called now,
    /// and each the person put there; and those the person took out, which no name puts back. One read here only under other names isn't known to be one.
    /// </summary>
    public IReadOnlyList<KnownStage> Stages { get; init; } = [];

    /// <summary>Each vault the sentences were read in, which their places name by <see cref="KnownVault.Id"/>.</summary>
    public IReadOnlyList<KnownVault> Vaults { get; init; } = [];

    /// <summary>How many sentences there are, which the file they are kept in bounds.</summary>
    internal int Count => Access.Count + Seen.Count + Reading.Count + Together.Count;

    /// <summary>How many values an agent may ask for in one request: by its own sentence, then all agents', then <see cref="SetRequestRules.DefaultFields"/>; of two for one, the lower.</summary>
    /// <param name="who">The agent.</param>
    /// <returns>The number.</returns>
    public int MostTogether(Who who) =>
        (Together.Where(sentence => sentence.Who == who) is var own && own.Any() ? own : Together.Where(sentence => sentence.Who == Who.AllAgents))
            .Select(sentence => sentence.Most).DefaultIfEmpty(SetRequestRules.DefaultFields).Min();

    /// <summary>When one answer is split by action, the settings that set it aside still cover both parts.</summary>
    internal AccessSentences AlsoNaming(string held, string part) => this with
    {
        Access = [.. Access.Select(sentence => sentence.SetsAside.Contains(held, StringComparer.Ordinal) ? sentence with { SetsAside = [.. sentence.SetsAside, part] } : sentence)],
        Reading = [.. Reading.Select(sentence => sentence.SetsAside.Contains(held, StringComparer.Ordinal) ? sentence with { SetsAside = [.. sentence.SetsAside, part] } : sentence)],
        Seen = [.. Seen.Select(sentence => sentence.ProjectsOf.TryGetValue(held, out var projects)
            ? sentence with { ProjectsOf = new Dictionary<string, IReadOnlySet<string>>(sentence.ProjectsOf, StringComparer.Ordinal) { [part] = projects } }
            : sentence)],
    };

    /// <summary>The IDs of the sentences that end when keypaste locks.</summary>
    internal IReadOnlySet<string> UntilLock => Access.Concat<AccessStatement>(Seen).Where(held => held.End is { Time: null }).Select(held => held.Id).ToHashSet(StringComparer.Ordinal);

    /// <summary>These without the sentences a lock has ended, which are all that end with one but those said since. Told so, and not taken out as keypaste locks, none outlives a crash.</summary>
    /// <param name="said">The IDs of those said since the unlock.</param>
    internal AccessSentences SinceUnlock(IReadOnlySet<string> said)
    {
        return UntilLock.IsSubsetOf(said) ? this : this with { Access = [.. Access.Where(Lasts)], Seen = [.. Seen.Where(Lasts)] };

        bool Lasts(AccessStatement held) => held.End is not { Time: null } || said.Contains(held.Id);
    }

    /// <summary>These without every yes, for a program none counts for: a yes that lifts a never lifts it for the agent alone.</summary>
    internal AccessSentences WithoutYeses() => this with { Access = [.. Access.Where(sentence => sentence.Answer != AccessRule.Allow)] };

    /// <summary>What any of several sets of sentences refuse, over the defaults: every never, and each stage and vault they know.</summary>
    internal static AccessSentences OnlyRefusing(IReadOnlyList<AccessSentences> several) => Defaults with
    {
        Access = [.. Defaults.Access, .. CombiningRefusals(several.SelectMany(each => each.Access).Where(sentence => sentence is { IsDefault: false, Answer: AccessRule.Block }))],
        Seen = [.. Defaults.Seen, .. several.SelectMany(each => each.Seen).Where(sentence => sentence is { IsDefault: false, Sight: not Sight.Shown }).Select(sentence => sentence.WithoutChoices()).DistinctBy(sentence => sentence.Id, StringComparer.Ordinal)],
        Reading = [.. several.SelectMany(each => each.Reading).Where(sentence => !sentence.IsOn).DistinctBy(sentence => sentence.Id, StringComparer.Ordinal)],
        Together = [.. several.SelectMany(each => each.Together).Where(sentence => sentence.Most < SetRequestRules.DefaultFields).DistinctBy(sentence => sentence.Id, StringComparer.Ordinal)],
        Stages = [.. several.SelectMany(each => each.Stages).GroupBy(stage => stage.Id, StringComparer.Ordinal).Select(same => new KnownStage(same.Key, same.Any(stage => stage.IsProduction)))],
        Vaults = [.. several.SelectMany(each => each.Vaults).DistinctBy(known => known.Id, StringComparer.Ordinal)],
    };

    /// <summary>These, and what others refuse that these don't have.</summary>
    /// <param name="others">What <see cref="OnlyRefusing"/> left of others.</param>
    internal AccessSentences AlsoRefusing(AccessSentences others) => this with
    {
        Access = [.. CombiningRefusals(Access.Concat(others.Access))],
        Seen = [.. Seen.Concat(others.Seen).DistinctBy(sentence => sentence.Id, StringComparer.Ordinal)],
        Reading = [.. Reading.Concat(others.Reading).DistinctBy(sentence => sentence.Id, StringComparer.Ordinal)],
        Together = [.. Together.Concat(others.Together).DistinctBy(sentence => sentence.Id, StringComparer.Ordinal)],
        Stages = [.. Stages.Concat(others.Stages).DistinctBy(stage => stage.Id, StringComparer.Ordinal)],
        Vaults = [.. Vaults.Concat(others.Vaults).DistinctBy(known => known.Id, StringComparer.Ordinal)],
    };

    // Replacing part of a Never leaves its ID on the actions that remain, which can differ between copies.
    private static IEnumerable<AccessSentence> CombiningRefusals(IEnumerable<AccessSentence> sentences) =>
        sentences.GroupBy(sentence => sentence.Id, StringComparer.Ordinal).Select(same => same.Aggregate((one, other) =>
            other.Answer != AccessRule.Block ? one : one.Answer != AccessRule.Block ? other : one with { Actions = one.Actions | other.Actions }));

    private static IEnumerable<AccessSentence> DefaultsFor(Who who, string id) =>
    [
        new($"{id}-ask", who, _asked, AccessPlace.Everywhere, null, AccessRule.Ask) { IsDefault = true },
        .. RuledType.All.Where(kind => kind.NamedOnly)
            .Select(kind => new AccessSentence($"{id}-read-{kind.Token}", who, AccessActions.Read, AccessPlace.Everywhere, kind, AccessRule.Block) { IsDefault = true }),
    ];

    private static SightSentence DefaultSight(Who who, string id) => new($"{id}-projects", who, new AccessPlace { Stages = StageKind.Any }, Sight.Shown) { IsDefault = true };
}

/// <summary>A vault the sentences were read in. A file that has its path or its root group, and not both, may be another vault, so the person says.</summary>
/// <param name="Id">Its own random ID, which a sentence for it holds (<see cref="AccessPlace.Vault"/>), whatever happens to its file.</param>
/// <param name="Key">Its path when last known, as a key, which another vault's file can take.</param>
/// <param name="Root">Its root group's UUID as hex, which a copy of its file shares.</param>
/// <param name="Path">That path as the person reads it, to say which vault is meant. It stays in keypaste on this computer: no log and no answer to an agent has it.</param>
public sealed record KnownVault(string Id, string Key, string Root, string Path)
{
    /// <summary>Its ID alone, so its path reaches no text by accident.</summary>
    /// <returns><see cref="Id"/>.</returns>
    public override string ToString() => Id;
}

/// <summary>What is kept of a stage that is production, or was until the person took it out (<see cref="LinkedAccess.WithProduction"/>).</summary>
/// <param name="Id">Any ID it has.</param>
/// <param name="IsProduction">Whether it is.</param>
public sealed record KnownStage(string Id, bool IsProduction);
