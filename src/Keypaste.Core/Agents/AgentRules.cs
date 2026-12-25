using Keypaste.Core.Requests;

namespace Keypaste.Core.Agents;

/// <summary>One agent this computer knows by the name <c>setup</c> or Connect gave its bridge, and its own run switch, if any.</summary>
/// <param name="Name">The name, the bridge's <c>--client-label</c>.</param>
/// <param name="Run">Whether its <c>run</c> tool may ask to start a command, each run still asked; null while it follows Every agent.</param>
public sealed record KnownAgent(string Name, bool? Run);

/// <summary>A person's Always allow or Always block for one agent and one item's field, kept once they chose it.</summary>
/// <param name="Agent">The agent's name.</param>
/// <param name="Item">The item's UUID as hex.</param>
/// <param name="Field">What a request names within the item: a field, or an attachment.</param>
/// <param name="Rule">Allow or Block.</param>
public sealed record RememberedAnswer(string Agent, string Item, RequestSubject Field, AccessRule Rule);

/// <summary>The item a person picked with Always allow when more than one answered to a name, released to that agent for that name and field without asking.</summary>
/// <param name="Agent">The agent's name.</param>
/// <param name="Name">The name exactly as the agent's request gave it.</param>
/// <param name="Field">What the request named within the item, as <see cref="RememberedAnswer.Field"/>.</param>
/// <param name="Item">The picked item's UUID as hex.</param>
public sealed record RememberedPick(string Agent, string Name, RequestSubject Field, string Item);

/// <summary>How long a new Always allow lasts, one setting for every agent of a vault.</summary>
public enum AlwaysAllowLasts
{
    /// <summary>Kept in the owner's memory alone and ended by the vault's lock, by quitting and by any change to that agent's rules; the default.</summary>
    UntilLocked = 0,

    /// <summary>Kept in the rules file until the person removes it.</summary>
    UntilRemoved = 1,
}


/// <summary>Which answer decided a request, from the most specific.</summary>
public enum RuleLevel
{
    /// <summary>The type's default, which no rule the person set changes.</summary>
    Default = 0,

    /// <summary>A rule the person set, <see cref="DecidedRule.By"/>.</summary>
    Rule = 1,

    /// <summary>A person's remembered answer for this agent and this item's field.</summary>
    Item = 2,
}

/// <summary>How a request is decided, by what, and what a release of it carries.</summary>
/// <param name="Rule">Ask, Allow or Block.</param>
/// <param name="Level">Which answer set it.</param>
/// <param name="Target">What the deciding rule names: the field's type, or a one-time code's setup key.</param>
/// <param name="Release">What a release carries, whatever the answer.</param>
public readonly record struct DecidedRule(AccessRule Rule, RuleLevel Level, RuledType Target, ReleaseForm Release)
{
    /// <summary>
    /// The decision for a value whose key the person marked "not secret": the mark answers what would be asked, whether by default or by a
    /// rule, and never undoes a Block. A looser type this computer hasn't confirmed is still asked about, so a mark made elsewhere waits for that,
    /// and so is every value while the rules a person set can't be followed.
    /// </summary>
    /// <returns>This decision, an Ask turned into Allow.</returns>
    public DecidedRule ForNotSecret() => Rule == AccessRule.Ask && !Unconfirmed ? this with { Rule = AccessRule.Allow } : this;

    /// <summary>The rule that decided it at <see cref="RuleLevel.Rule"/>, otherwise null.</summary>
    public TypeRule? By { get; init; }

    /// <summary>The sentence that decided it, a default's included, or null when none did.</summary>
    public AccessStatement? Said { get; init; }

    /// <summary>What within the item was asked for, which tells a sentence about it from one about what it was called before.</summary>
    internal RequestSubject? Asked { get; init; }

    /// <summary>Whether a type confirmed in this computer's app decided it, stricter than the type the vault now stores, or the rules a person set can't be followed.</summary>
    public bool Unconfirmed { get; init; }

    /// <summary>The field's type as the request was decided for it, before any confirmed type, so a read can tell it changed since.</summary>
    public FieldType Type { get; init; } = Target.Type;

    /// <summary>The field's type and what a release gives, as a prompt and a log line name them, such as <c>one-time code: current code only</c>.</summary>
    public string Named => $"{Target.One}: {FieldTypes.Gives(Release)}";

    /// <summary>Whether this decision gives less than another: a stricter rule, or the same rule with less released.</summary>
    /// <param name="other">The other decision.</param>
    /// <returns>True when this one is stricter.</returns>
    public bool IsStricterThan(DecidedRule other) =>
        Strictness(Rule) != Strictness(other.Rule)
            ? Strictness(Rule) > Strictness(other.Rule)
            : FieldTypes.Strictness(Release) > FieldTypes.Strictness(other.Release);

    internal static int Strictness(AccessRule rule) => rule switch
    {
        AccessRule.Allow => 0,
        AccessRule.Ask => 1,
        _ => 2,
    };
}

/// <summary>
/// What agents get on this computer from one vault: the person's rules by field type, agent, vault and project; whether agents may run
/// commands, and see hosts and references; the answers a person told keypaste to remember; and the field types this computer's app
/// confirmed. Kept in <c>agents.toml</c> under the keypaste home and never in a vault, so a synced or edited vault releases nothing more.
/// </summary>
/// <remarks>
/// A request is decided by its field's type (<see cref="FieldTypes.OfRequest"/>): the most specific rule that covers it, otherwise the
/// type's default, and the type's release form always applies. A rule that gives more than what decides now, and every remembered
/// answer, is taken only with the person's confirmation in the app. A setup key, a Private key and a Passkey are loosened only by a rule
/// naming them; a rule for every type and a remembered Allow leave them blocked.
/// </remarks>
public sealed record AgentRules
{
    /// <summary>The most agents the file keeps.</summary>
    public const int MaximumAgents = 64;

    /// <summary>The most remembered answers and picks the file keeps, together.</summary>
    public const int MaximumRemembered = 128;

    /// <summary>The most rules the file keeps.</summary>
    public const int MaximumRules = 256;

    /// <summary>The most field types the file records; past it, <see cref="RecordsFull"/> decides every unrecorded field as at least a Secret.</summary>
    public const int MaximumRecords = 8192;

    private readonly IReadOnlyList<KnownAgent> _agents = [];

    /// <summary>Every type at its default, hosts and references hidden, no agent running commands.</summary>
    public static AgentRules Defaults { get; } = new();

    /// <summary>Whether every agent may ask to run commands, each run still asked, unless its own switch says otherwise; an unnamed bridge never may.</summary>
    public bool EveryAgentRuns { get; init; }

    /// <summary>
    /// Whether a search shows agents the host an item's <see cref="IndexedEntry.HostField"/> names when its URL names none, and links
    /// the items one's KeePass field references name by UUID; while off, neither is read.
    /// </summary>
    public bool ShowsLinkedHosts { get; init; }

    /// <summary>How long a new Always allow lasts; an answer already kept stays until removed whatever this says.</summary>
    public AlwaysAllowLasts AlwaysAllowLasts { get; init; }

    /// <summary>What the person said agents may do and see, as sentences, which decide nothing yet.</summary>
    public AccessSentences Sentences { get; init; } = AccessSentences.Defaults;

    /// <summary>The agents this computer knows, by name.</summary>
    /// <exception cref="ArgumentException">Two share a name, or there are more than <see cref="MaximumAgents"/>.</exception>
    public IReadOnlyList<KnownAgent> Agents
    {
        get => _agents;
        init
        {
            ArgumentNullException.ThrowIfNull(value);

            if (value.Select(agent => agent.Name).Distinct(StringComparer.Ordinal).Count() != value.Count || value.Count > MaximumAgents)
            {
                throw new ArgumentException($"agents need distinct names, at most {MaximumAgents}", nameof(value));
            }

            _agents = [.. value];
        }
    }

    /// <summary>The rules the person set, each scope once.</summary>
    public IReadOnlyList<TypeRule> Rules { get; private init; } = [];

    /// <summary>
    /// The type this computer last knew each item's field by, keyed by <see cref="RecordKey"/>: the type the person set or confirmed in this
    /// app, or, for a type stricter than Text, the strictest it was seen with; a looser type stored since is decided as the recorded one.
    /// </summary>
    public IReadOnlyDictionary<string, FieldType> Records { get; private init; } = new Dictionary<string, FieldType>(StringComparer.Ordinal);

    /// <summary>Whether a record could not be kept because <see cref="MaximumRecords"/> are, so every unrecorded field counts as at least a Secret.</summary>
    public bool RecordsFull { get; private init; }

    /// <summary>Whether the rules a person set can't be followed, so every value not blocked is asked about, one marked "not secret" too (<see cref="AskingByDefault"/>).</summary>
    internal bool AsksUnlessBlocked { get; private init; }

    /// <summary>The Always allow and Always block answers kept, in the order they were given.</summary>
    public IReadOnlyList<RememberedAnswer> Answers { get; private init; } = [];

    /// <summary>The picks kept, in the order they were given.</summary>
    public IReadOnlyList<RememberedPick> Picks { get; private init; } = [];

    /// <summary>Whether another answer or pick can be remembered.</summary>
    public bool HasRoom => Answers.Count + Picks.Count < MaximumRemembered;

    /// <summary>Whether any answer or pick is kept.</summary>
    public bool KeepsAnyAnswer => Answers.Count + Picks.Count > 0;

    /// <summary>The answers kept for one agent, in the order they were given.</summary>
    /// <param name="agent">The agent's name.</param>
    /// <returns>Its answers.</returns>
    public IEnumerable<RememberedAnswer> AnswersOf(string agent) => Answers.Where(answer => Same(answer.Agent, agent));

    /// <summary>The picks kept for one agent, in the order they were given.</summary>
    /// <param name="agent">The agent's name.</param>
    /// <returns>Its picks.</returns>
    public IEnumerable<RememberedPick> PicksOf(string agent) => Picks.Where(pick => Same(pick.Agent, agent));

    /// <summary>The rule set for exactly one scope, or null when none is.</summary>
    /// <param name="type">The target, or null for every type.</param>
    /// <param name="agent">The agent's name, or null for Every agent.</param>
    /// <param name="project">The project, or null for every item.</param>
    /// <param name="thisVault">Whether the rule holds for this vault alone.</param>
    /// <returns>The rule, or null.</returns>
    public AccessRule? RuleFor(RuledType? type, string? agent, string? project = null, bool thisVault = false) =>
        Rules.FirstOrDefault(rule => rule.SameScope(new TypeRule(type, agent, thisVault, project, AccessRule.Ask)))?.Rule;

    /// <summary>The type this computer recorded for an item's field, or null; a Secret for any unrecorded field once <see cref="RecordsFull"/>.</summary>
    /// <param name="item">The item's UUID as hex.</param>
    /// <param name="field">The custom field's name.</param>
    /// <returns>The type, or null.</returns>
    public FieldType? ConfirmedFor(string item, string field) =>
        Records.TryGetValue(RecordKey(item, field), out var type) ? FieldTypes.OfText(type) : RecordsFull ? FieldType.Secret : null;

    /// <summary>The key a field's record is kept under: a short hash of its item and name, so the file names neither.</summary>
    /// <param name="item">The item's UUID as hex, in any case.</param>
    /// <param name="field">The field's name.</param>
    /// <returns>Sixteen lower-case hex characters.</returns>
    public static string RecordKey(string item, string field)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(field);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{item.ToLowerInvariant()}\n{field}")))[..16];
    }

    /// <summary>The rule one request is decided by, and what its release carries.</summary>
    /// <param name="agent">The bridge's raw label, or null; an unnamed agent is decided by rules for Every agent alone.</param>
    /// <param name="item">The item's UUID as hex, or null when it cannot be read.</param>
    /// <param name="field">What the request names within the item, as <see cref="RememberedAnswer.Field"/>.</param>
    /// <param name="type">The type that decides the field, from <see cref="FieldTypes.OfRequest"/>.</param>
    /// <param name="projects">The projects the item's tags put it in.</param>
    /// <returns>
    /// For the field's type, and for the type this computer's app confirmed for it when that one is stricter: the item's remembered answer,
    /// then the most specific rule covering it, then the type's default; a one-time code's setup key first, which gives the stored value
    /// only when something other than Block decides it, and otherwise the current code as its own target decides.
    /// </returns>
    /// <remarks>An attachment and a request's word, such as <c>totp</c>, have a fixed type, so the record of a custom field called the same never decides it.</remarks>
    public DecidedRule Decide(string? agent, string? item, RequestSubject field, FieldType type, IReadOnlyList<string> projects)
    {
        ArgumentNullException.ThrowIfNull(field);

        var confirmed = item is null ? null
            : field.IsAttachment || CredentialFields.IsRequestWord(field.Name) ? RecordsFull ? FieldType.Secret : null
            : ConfirmedFor(item, field.Name);
        return Decide(agent, item, field, type, confirmed, projects);
    }

    /// <summary>
    /// The rule one custom field an item holds is decided by, whatever its name, as <see cref="Decide(string?, string?, RequestSubject, FieldType, IReadOnlyList{string})"/>
    /// decides a request: by its own record, and never by an answer remembered for a request's word, such as an Always allow for the current
    /// code when the field is called <c>totp</c>.
    /// </summary>
    /// <param name="agent">The bridge's raw label, or null.</param>
    /// <param name="item">The item's UUID as hex, or null when it cannot be read.</param>
    /// <param name="field">The custom field's name.</param>
    /// <param name="type">The type that decides the field, from <see cref="FieldTypes.OfCustom"/>.</param>
    /// <param name="projects">The projects the item's tags put it in.</param>
    /// <returns>The decision.</returns>
    public DecidedRule DecideHeld(string? agent, string? item, string field, FieldType type, IReadOnlyList<string> projects)
    {
        ArgumentNullException.ThrowIfNull(field);

        return Decide(agent, item, CredentialFields.IsRequestWord(field) ? null : RequestSubject.OfField(field), type, item is null ? null : ConfirmedFor(item, field), projects);
    }

    /// <summary>Decides under the answers remembered for <paramref name="answered"/>, none when null, and the type recorded for the field.</summary>
    private DecidedRule Decide(string? agent, string? item, RequestSubject? answered, FieldType type, FieldType? recorded, IReadOnlyList<string> projects)
    {
        ArgumentNullException.ThrowIfNull(projects);

        var named = AgentNames.IsNamed(agent) ? agent : null;
        var decided = DecideType(named, item, answered, type, projects);

        if (recorded is { } confirmed && confirmed != type)
        {
            // The stricter answer and the stricter release form are taken apart, so neither type's looser half decides.
            var held = DecideType(named, item, answered, confirmed, projects);
            var rule = DecidedRule.Strictness(held.Rule) > DecidedRule.Strictness(decided.Rule) ? held : decided;
            var release = FieldTypes.Strictness(held.Release) > FieldTypes.Strictness(decided.Release) ? held.Release : decided.Release;

            if (rule.Rule != decided.Rule || release != decided.Release)
            {
                return rule with { Release = release, Unconfirmed = true, Type = type };
            }
        }

        return AsksUnlessBlocked ? decided with { Unconfirmed = true } : decided;
    }

    /// <summary>
    /// The rule a remembered pick's item is released under: Allow, as the pick answers the question an Ask would put, unless what decides
    /// the item's field now blocks it: its type, the item's own answer or a rule.
    /// </summary>
    /// <param name="agent">The agent's name.</param>
    /// <param name="item">The picked item's UUID as hex.</param>
    /// <param name="field">What the request names within the item.</param>
    /// <param name="type">The field's type now.</param>
    /// <param name="projects">The projects the item's tags put it in.</param>
    /// <returns>Block when the field is blocked now, the item's remembered answer, otherwise Allow.</returns>
    public AccessRule DecidePicked(string agent, string item, RequestSubject field, FieldType type, IReadOnlyList<string> projects) =>
        Decide(agent, item, field, type, projects) switch
        {
            { Rule: AccessRule.Block } => AccessRule.Block,
            { Level: RuleLevel.Item } remembered => remembered.Rule,
            _ => AccessRule.Allow,
        };

    /// <summary>What rules alone decide for one target, with no item's remembered answer or confirmed type, as a rules page lists it.</summary>
    /// <param name="target">The type, or a one-time code's setup key.</param>
    /// <param name="agent">The agent's name, or null for Every agent.</param>
    /// <param name="projects">The projects weighed, none for an item in no project.</param>
    /// <returns>The decision.</returns>
    public DecidedRule ForTarget(RuledType target, string? agent = null, IReadOnlyList<string>? projects = null) =>
        DecideTarget(AgentNames.IsNamed(agent) ? agent : null, null, string.Empty, target, projects ?? []);

    /// <summary>
    /// What rules alone give the agent they give the most, of every agent this computer knows or a rule names, for one target: a page that
    /// says what agents get says it of that agent, so a rule for one agent is never understated by the rule for every agent.
    /// </summary>
    /// <param name="target">The type, or a one-time code's setup key.</param>
    /// <param name="projects">The projects weighed, none for an item in no project.</param>
    /// <returns>The loosest decision and the agent it is for, null when the rule for every agent gives as much as any.</returns>
    public (DecidedRule Decided, string? Agent) LoosestFor(RuledType target, IReadOnlyList<string> projects)
    {
        ArgumentNullException.ThrowIfNull(projects);

        var loosest = (Decided: ForTarget(target, null, projects), Agent: (string?)null);

        foreach (var agent in _agents.Select(known => known.Name).Concat(Rules.Select(rule => rule.Agent).OfType<string>()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var decided = ForTarget(target, agent, projects);

            if (loosest.Decided.IsStricterThan(decided))
            {
                loosest = (decided, agent);
            }
        }

        return loosest;
    }

    /// <summary>Whether an agent sees a type's values without asking wherever no project's rule says otherwise, as a search shows usernames.</summary>
    /// <param name="agent">The bridge's raw label, or null.</param>
    /// <param name="type">The type.</param>
    /// <returns>Whether it is allowed.</returns>
    public bool Shows(string? agent, FieldType type) => Decide(agent, null, string.Empty, type, []).Rule == AccessRule.Allow;

    private DecidedRule DecideType(string? agent, string? item, RequestSubject? field, FieldType type, IReadOnlyList<string> projects)
    {
        if (type == FieldType.OneTimeCode)
        {
            var setupKey = DecideTarget(agent, item, field, new RuledType(type, SetupKey: true), projects);

            if (setupKey.Rule != AccessRule.Block)
            {
                return setupKey;
            }
        }

        return DecideTarget(agent, item, field, new RuledType(type), projects);
    }

    private DecidedRule DecideTarget(string? agent, string? item, RequestSubject? field, RuledType target, IReadOnlyList<string> projects)
    {
        if (agent is not null && item is not null && field is not null
            && Answers.Where(answer => Same(answer.Agent, agent) && IsFor(answer, item, field)).OrderByDescending(answer => answer.Rule == AccessRule.Block).FirstOrDefault() is { } remembered
            && (remembered.Rule == AccessRule.Block || !target.NamedOnly))
        {
            return new DecidedRule(remembered.Rule, RuleLevel.Item, target, target.Release);
        }

        var rule = Rules
            .Where(held => Covers(held, agent, target, projects))
            .OrderByDescending(held => held.Specificity)
            .FirstOrDefault();

        return rule is null
            ? new DecidedRule(target.Default, RuleLevel.Default, target, target.Release)
            : new DecidedRule(rule.Rule, RuleLevel.Rule, target, target.Release) { By = rule };
    }

    /// <summary>Whether a remembered answer is for this item's subject; a block may be for more than one (<see cref="RequestSubject.IsUnderBlockOf"/>).</summary>
    private static bool IsFor(RememberedAnswer answer, string item, RequestSubject field) =>
        SameItem(answer.Item, item) && (answer.Rule == AccessRule.Block ? field.IsUnderBlockOf(answer.Field) : answer.Field == field);

    /// <summary>Whether a rule covers a request: its type or every type, which never loosens a target only a named rule loosens; its agent or every agent; its project or every item.</summary>
    private static bool Covers(TypeRule rule, string? agent, RuledType target, IReadOnlyList<string> projects) =>
        (rule.Type is { } type ? type == target : !target.NamedOnly || rule.Rule == AccessRule.Block)
        && (rule.Agent is null || (agent is not null && Same(rule.Agent, agent)))
        && (rule.Project is null || projects.Contains(rule.Project, StringComparer.Ordinal));

    /// <summary>Everything that can decide one item's field for any agent, so a change to the rules can tell whether that field's decision moved.</summary>
    /// <param name="item">The item's UUID as hex, or null.</param>
    /// <param name="field">What a request names within the item.</param>
    /// <param name="type">The field's type, whose rules and rules for every type weigh; null weighs every rule.</param>
    /// <returns>A text equal for two rules exactly when they decide the field alike.</returns>
    internal string Governing(string? item, RequestSubject field, FieldType? type) => string.Join(
        '\n',
        string.Join(',', Rules.Where(rule => type is null || rule.Type is null || rule.Type.Value.Type == type).Select(Written).Order(StringComparer.Ordinal)),
        string.Join(',', Answers.Where(answer => item is not null && IsFor(answer, item, field)).Select(answer => $"{answer.Agent}={answer.Rule}")),
        string.Join(',', Picks.Where(pick => pick.Field == field).Select(pick => $"{pick.Agent}:{pick.Name}={pick.Item}")),
        item is not null && !field.IsAttachment && ConfirmedFor(item, field.Name) is { } confirmed ? FieldTypes.Token(confirmed) : string.Empty);

    /// <summary>Every rule that can decide a request of one agent, every agent's included, so a change to any of them can be told.</summary>
    /// <param name="agent">The agent's name.</param>
    /// <returns>A text equal for two rules exactly when they hold the same rules for that agent; how long an Always allow lasts is left out.</returns>
    internal string GoverningAgent(string agent) => string.Join(
        '\n',
        ShowsLinkedHosts.ToString(),
        _agents.Any(known => Same(known.Name, agent)).ToString(),
        string.Join(',', Rules.Where(rule => rule.Agent is null || Same(rule.Agent, agent)).Select(Written).Order(StringComparer.Ordinal)),
        Runs(agent).ToString(),
        string.Join(',', Answers.Where(answer => Same(answer.Agent, agent)).Select(answer => $"{answer.Item}:{answer.Field.Key}={answer.Rule}")),
        string.Join(',', Picks.Where(pick => Same(pick.Agent, agent)).Select(pick => $"{pick.Name}:{pick.Field.Key}={pick.Item}")));

    private static string Written(TypeRule rule) => $"{rule.Type?.Token}|{rule.Agent}|{rule.ThisVault}|{rule.Project}={rule.Rule}";

    /// <summary>The item a person always picks for an agent's request naming more than one, or null.</summary>
    /// <param name="agent">The bridge's raw label, or null.</param>
    /// <param name="name">The name as the request gave it.</param>
    /// <param name="field">What the request names within the item.</param>
    /// <returns>The picked item's UUID as hex, or null.</returns>
    public string? PickFor(string? agent, string name, RequestSubject field) =>
        AgentNames.IsNamed(agent)
            ? Picks.FirstOrDefault(pick => Same(pick.Agent, agent) && Same(pick.Name, name) && pick.Field == field)?.Item
            : null;

    /// <summary>
    /// These rules with one scope's rule set, or removed when <paramref name="rule"/> is null, once the person confirmed in the app
    /// what it gives (<see cref="LoosenedBy(TypeRule, AccessRule?)"/>); a change that gives nothing more needs no confirmation.
    /// </summary>
    /// <param name="scope">The scope; its <see cref="TypeRule.Rule"/> is ignored.</param>
    /// <param name="rule">The rule, or null to remove the scope's rule.</param>
    /// <param name="confirmed">Whether the person confirmed it in the app.</param>
    /// <returns>The new rules, or these when it gives more and was not confirmed.</returns>
    /// <exception cref="ArgumentException">The scope names an agent that is not one, or nothing more can be kept.</exception>
    public AgentRules Setting(TypeRule scope, AccessRule? rule, bool confirmed)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return confirmed || Loosening(scope, rule, unaskedOnly: true).Count == 0 ? Set(scope, rule) : this;
    }

    /// <summary>
    /// These rules with one scope's rule changed from a terminal, a file or an agent, which prove no person agreed, so never to what releases
    /// a value without asking that is asked or blocked now, nor to what lets a setup key, a Private key or a Passkey leave at all.
    /// </summary>
    /// <param name="scope">The scope; its <see cref="TypeRule.Rule"/> is ignored.</param>
    /// <param name="rule">The rule, or null to remove the scope's rule.</param>
    /// <returns>The new rules.</returns>
    /// <exception cref="ArgumentException">The change would give more, or the scope names an agent that is not one.</exception>
    public AgentRules Narrowing(TypeRule scope, AccessRule? rule)
    {
        ArgumentNullException.ThrowIfNull(scope);

        return Loosening(scope, rule, unaskedOnly: true) is { Count: > 0 } loosened
            ? throw new ArgumentException($"that would give more ({loosened[0]}), which only the app sets, once you confirm it")
            : Set(scope, rule);
    }

    /// <summary>
    /// What the person confirms in the app before a rule holds that releases a value without asking that is asked or blocked now, or lets a
    /// setup key, a Private key or a Passkey leave at all, naming what it allows.
    /// </summary>
    /// <param name="scope">The scope.</param>
    /// <param name="rule">The rule, or null to remove the scope's rule.</param>
    /// <returns>The sentence, or empty when the change gives nothing more.</returns>
    public string AllowConfirmation(TypeRule scope, AccessRule? rule)
    {
        ArgumentNullException.ThrowIfNull(scope);

        var loosened = Loosening(scope, rule, unaskedOnly: true);
        return loosened.Count == 0 ? string.Empty : $"{string.Join("; ", loosened)}.";
    }

    /// <summary>
    /// What a rule for one scope would give that what decides now does not, in keypaste's words, one line per type: empty when it narrows
    /// or changes nothing. Every agent this computer knows and every project a rule names is weighed, with and without the project.
    /// </summary>
    /// <param name="scope">The scope; its <see cref="TypeRule.Rule"/> is ignored.</param>
    /// <param name="rule">The rule, or null to remove the scope's rule.</param>
    /// <returns>The lines, holding no secret value.</returns>
    public IReadOnlyList<string> LoosenedBy(TypeRule scope, AccessRule? rule) => Loosening(scope, rule, unaskedOnly: false);

    /// <summary>The lines of <see cref="LoosenedBy(TypeRule, AccessRule?)"/>, or only those that release unasked or let a never-released target leave.</summary>
    private List<string> Loosening(TypeRule scope, AccessRule? rule, bool unaskedOnly)
    {
        ArgumentNullException.ThrowIfNull(scope);

        var after = Set(scope, rule, checkRoom: false);
        IEnumerable<string?> agents = scope.Agent is { } one ? [one] : [null, .. _agents.Select(agent => agent.Name), .. Rules.Select(held => held.Agent).OfType<string>()];
        IEnumerable<string?> projects = scope.Project is { } project ? [project] : [null, .. Rules.Select(held => held.Project).OfType<string>()];
        List<string> lines = [];

        foreach (var target in scope.Type is { } named ? [named] : RuledType.All)
        {
            var found = agents.Distinct(StringComparer.Ordinal).SelectMany(agent => projects.Distinct(StringComparer.Ordinal).Select(project => (Agent: agent, Projects: project is null ? Array.Empty<string>() : [project])))
                .Select(context => (context.Agent, Before: Settled(this, context.Agent, target, context.Projects), After: Settled(after, context.Agent, target, context.Projects)))
                .Where(context => context.Before.IsStricterThan(context.After)
                    && (!unaskedOnly
                        || (context.After.Rule == AccessRule.Allow && context.Before.Rule != AccessRule.Allow)
                        || (target.NamedOnly && context.Before.Rule == AccessRule.Block)))
                .ToList();

            if (found is [var gives, ..])
            {
                // Every agent the change gives more to is named; when that is the rule for every agent, every agent is.
                var loosened = found.Select(context => context.Agent).Distinct(StringComparer.Ordinal).ToList();
                var who = loosened.Contains(null) ? "Every agent" : string.Join(", ", loosened);
                lines.Add(target.NamedOnly
                    ? $"{who} will be able to get {target.Shown} themselves ({Word(gives.After.Rule)})"
                    : gives.After.Rule == AccessRule.Allow
                        ? $"{who} will receive every {target.One} value without asking ({FieldTypes.Gives(target.Release)})"
                        : $"{target.Shown}: {Word(gives.Before.Rule)} becomes {Word(gives.After.Rule)} for {who}");
            }
        }

        return lines;
    }

    /// <summary>What rules alone decide for one target, with no remembered answer or confirmed type.</summary>
    private static DecidedRule Settled(AgentRules rules, string? agent, RuledType target, IReadOnlyList<string> projects) =>
        rules.DecideTarget(agent, null, string.Empty, target, projects);

    /// <summary>These rules remembering a person's Always allow or Always block, once they chose it, in place of any earlier one for that agent and field.</summary>
    /// <param name="answer">The answer, its rule Allow or Block.</param>
    /// <param name="confirmed">Whether the person chose it themselves; without that nothing changes.</param>
    /// <returns>The new rules, or these when the person did not choose it.</returns>
    /// <exception cref="ArgumentException">The answer names no agent, item or field, or its rule is Ask.</exception>
    /// <exception cref="InvalidOperationException">Nothing more can be remembered (<see cref="HasRoom"/>).</exception>
    public AgentRules Remembering(RememberedAnswer answer, bool confirmed)
    {
        ArgumentNullException.ThrowIfNull(answer);

        if (!AgentNames.IsNamed(answer.Agent) || !IsItem(answer.Item) || answer.Field.Name.Length == 0 || answer.Rule == AccessRule.Ask)
        {
            throw new ArgumentException("a remembered answer names an agent, an item and a field, and allows or blocks", nameof(answer));
        }

        if (!confirmed)
        {
            return this;
        }

        List<RememberedAnswer> kept = [.. Answers.Where(held => !(Same(held.Agent, answer.Agent) && SameItem(held.Item, answer.Item) && held.Field == answer.Field))];
        Room(kept.Count + Picks.Count);

        return this with { Answers = [.. kept, answer with { Item = answer.Item.ToLowerInvariant() }] };
    }

    /// <summary>These rules remembering a person's pick, once they chose Always allow for it, in place of any earlier one for that agent, name and field.</summary>
    /// <param name="pick">The pick.</param>
    /// <param name="confirmed">Whether the person chose it themselves; without that nothing changes.</param>
    /// <returns>The new rules, or these when the person did not choose it.</returns>
    /// <exception cref="ArgumentException">The pick names no agent, name, field or item.</exception>
    /// <exception cref="InvalidOperationException">Nothing more can be remembered (<see cref="HasRoom"/>).</exception>
    public AgentRules Remembering(RememberedPick pick, bool confirmed)
    {
        ArgumentNullException.ThrowIfNull(pick);

        if (!AgentNames.IsNamed(pick.Agent) || pick.Name.Length == 0 || pick.Field.Name.Length == 0 || !IsItem(pick.Item))
        {
            throw new ArgumentException("a remembered pick names an agent, the name it asked for, a field and an item", nameof(pick));
        }

        if (!confirmed)
        {
            return this;
        }

        List<RememberedPick> kept = [.. Picks.Where(held => !(Same(held.Agent, pick.Agent) && Same(held.Name, pick.Name) && held.Field == pick.Field))];
        Room(Answers.Count + kept.Count);

        return this with { Picks = [.. kept, pick with { Item = pick.Item.ToLowerInvariant() }] };
    }

    /// <summary>These rules recording a field's type as the person set or confirmed it in this computer's app, in place of any earlier record for that field.</summary>
    /// <param name="confirmed">The item's field and its type.</param>
    /// <returns>The new rules; when <see cref="MaximumRecords"/> are kept and the field has none, <see cref="RecordsFull"/>, never a record let go.</returns>
    /// <exception cref="ArgumentException">The record names no item or field.</exception>
    public AgentRules Confirming(ConfirmedType confirmed)
    {
        ArgumentNullException.ThrowIfNull(confirmed);

        if (!IsItem(confirmed.Item) || confirmed.Field.Length == 0 || !Enum.IsDefined(confirmed.Type))
        {
            throw new ArgumentException("a confirmed type names an item, a field and a type", nameof(confirmed));
        }

        return Recording(RecordKey(confirmed.Item, confirmed.Field), confirmed.Type);
    }

    /// <summary>
    /// These rules recording types seen in the vault, each only where it is stricter than Text and than what is recorded, so a looser type
    /// written later by another program or a synced copy keeps the stricter rule.
    /// </summary>
    /// <param name="seen">Types by <see cref="RecordKey"/>.</param>
    /// <returns>The new rules.</returns>
    public AgentRules Seeing(IReadOnlyDictionary<string, FieldType> seen)
    {
        ArgumentNullException.ThrowIfNull(seen);

        var rules = this;

        foreach (var (key, type) in seen.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (FieldTypes.Strictness(type) > 0 && (!rules.Records.TryGetValue(key, out var held) || FieldTypes.Strictness(type) > FieldTypes.Strictness(held)))
            {
                rules = rules.Recording(key, type);
            }
        }

        return rules;
    }

    /// <summary>These rules recording the types this computer's keypaste decided for values it wrote, each in place of the one recorded, looser or stricter.</summary>
    /// <param name="decided">Types by <see cref="RecordKey"/>.</param>
    /// <returns>The new rules.</returns>
    internal AgentRules Deciding(IReadOnlyDictionary<string, FieldType> decided) =>
        decided.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Where(pair => Records.ContainsKey(pair.Key))
            .Aggregate(this, (rules, pair) => rules.Recording(pair.Key, pair.Value));

    /// <summary>
    /// These rules with each Always block kept for a renamed field kept for its new name too, whatever was allowed under that name. The old
    /// name keeps its own, for whatever is next called that, unless there is no room for both; an Always allow follows no rename.
    /// </summary>
    /// <param name="renames">The renames, in order.</param>
    /// <returns>The new rules, or these when none holds a block to follow.</returns>
    internal AgentRules Following(IReadOnlyList<FieldRename> renames)
    {
        List<RememberedAnswer> answers = [.. Answers];
        var changed = false;

        foreach (var (item, from, to) in renames)
        {
            foreach (var block in answers.Where(answer => answer.Rule == AccessRule.Block && IsFor(answer, item, RequestSubject.OfField(from))).ToList())
            {
                var follows = block with { Field = RequestSubject.OfField(to) };

                if (answers.Exists(answer => Same(answer.Agent, block.Agent) && answer.Rule == AccessRule.Block && IsFor(answer, item, follows.Field)))
                {
                    continue;
                }

                answers.RemoveAll(answer => Same(answer.Agent, block.Agent) && SameItem(answer.Item, item) && answer.Field == follows.Field);

                if (answers.Count + Picks.Count >= MaximumRemembered)
                {
                    answers.Remove(block);
                }

                answers.Add(follows);
                changed = true;
            }
        }

        return changed ? this with { Answers = answers } : this;
    }

    private AgentRules Recording(string key, FieldType type)
    {
        if (!Records.ContainsKey(key) && Records.Count >= MaximumRecords)
        {
            return this with { RecordsFull = true };
        }

        return this with { Records = new Dictionary<string, FieldType>(Records, StringComparer.Ordinal) { [key] = type } };
    }

    /// <summary>These rules without the remembered answer for an agent, item and field, so the next request is decided as if it were never given.</summary>
    /// <param name="answer">The answer.</param>
    /// <returns>The new rules.</returns>
    public AgentRules Forgetting(RememberedAnswer answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        return this with { Answers = [.. Answers.Where(held => !(Same(held.Agent, answer.Agent) && SameItem(held.Item, answer.Item) && held.Field == answer.Field))] };
    }

    /// <summary>These rules without the remembered pick for an agent, name and field, so the next request naming more than one item is asked again.</summary>
    /// <param name="pick">The pick.</param>
    /// <returns>The new rules.</returns>
    public AgentRules Forgetting(RememberedPick pick)
    {
        ArgumentNullException.ThrowIfNull(pick);
        return this with { Picks = [.. Picks.Where(held => !(Same(held.Agent, pick.Agent) && Same(held.Name, pick.Name) && held.Field == pick.Field))] };
    }

    /// <summary>The short key a terminal names a remembered answer by, the same however the answers are ordered.</summary>
    /// <param name="answer">The answer.</param>
    /// <returns>Twelve lower-case hex characters.</returns>
    public static string KeyOf(RememberedAnswer answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        return Key($"answer\n{answer.Agent}\n{answer.Item.ToLowerInvariant()}\n{answer.Field.Key}");
    }

    /// <summary>The short key a terminal names a remembered pick by, the same however the picks are ordered.</summary>
    /// <param name="pick">The pick.</param>
    /// <returns>Twelve lower-case hex characters.</returns>
    public static string KeyOf(RememberedPick pick)
    {
        ArgumentNullException.ThrowIfNull(pick);
        return Key($"pick\n{pick.Agent}\n{pick.Name}\n{pick.Field.Key}");
    }

    /// <summary>
    /// These rules without the Always allow or the pick a terminal names by its key; an Always block is removed only on the
    /// agent's page, since a terminal proves no person agreed to what removing it may release.
    /// </summary>
    /// <param name="agent">The agent's name.</param>
    /// <param name="key">From <see cref="KeyOf(RememberedAnswer)"/> or <see cref="KeyOf(RememberedPick)"/>.</param>
    /// <returns>The new rules.</returns>
    /// <exception cref="ArgumentException">No Always allow or pick of that agent has the key, or it names an Always block.</exception>
    public AgentRules ForgettingKey(string agent, string key)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(key);

        if (Answers.FirstOrDefault(answer => Same(answer.Agent, agent) && Same(KeyOf(answer), key)) is { } answer)
        {
            return answer.Rule == AccessRule.Block
                ? throw new ArgumentException($"{key} is an Always block, which is removed on {agent}'s page in the app, since removing it may release more")
                : Forgetting(answer);
        }

        return Picks.FirstOrDefault(pick => Same(pick.Agent, agent) && Same(KeyOf(pick), key)) is { } pick
            ? Forgetting(pick)
            : throw new ArgumentException($"no answer kept for {agent} has the key {key}");
    }

    private static string Key(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..12];

    /// <summary>What the person confirms before every agent may ask to run commands.</summary>
    public const string RunConfirmation = "Every agent will be able to ask to run commands with a project's values in their environment. Each run is still asked.";

    /// <summary>Whether an agent may ask to run commands.</summary>
    /// <param name="label">The bridge's raw label, or null.</param>
    /// <returns>For a named agent, its own run switch, else Every agent's; never for an unnamed bridge, which has no page to make an exception on.</returns>
    public bool Runs(string? label) =>
        AgentNames.IsNamed(label) && (_agents.FirstOrDefault(agent => Same(agent.Name, label))?.Run ?? EveryAgentRuns);

    /// <summary>An agent's own run switch, or null while it follows Every agent.</summary>
    /// <param name="name">The agent's name.</param>
    /// <returns>Its own switch, or null.</returns>
    public bool? RunFor(string name) => _agents.FirstOrDefault(agent => Same(agent.Name, name))?.Run;

    /// <summary>These rules with an agent's own run switch on or off, or removed so it follows Every agent, adding the agent if it is new.</summary>
    /// <param name="name">A named agent's label.</param>
    /// <param name="run">Whether it may ask to run commands, or null to follow Every agent.</param>
    /// <returns>The new rules.</returns>
    /// <exception cref="ArgumentException">The name is not one agent's, or a new one would pass <see cref="MaximumAgents"/>.</exception>
    public AgentRules WithRun(string name, bool? run)
    {
        var known = Known(name);
        return known with { Agents = [.. known._agents.Select(agent => Same(agent.Name, name) ? agent with { Run = run } : agent)] };
    }

    /// <summary>These rules without an agent, its own rules and what was remembered for it.</summary>
    /// <param name="name">Its label.</param>
    /// <returns>The new rules.</returns>
    public AgentRules Without(string name) => this with
    {
        Agents = [.. _agents.Where(agent => !Same(agent.Name, name))],
        Rules = [.. Rules.Where(rule => rule.Agent is null || !Same(rule.Agent, name))],
        Answers = [.. Answers.Where(answer => !Same(answer.Agent, name))],
        Picks = [.. Picks.Where(pick => !Same(pick.Agent, name))],
    };

    /// <summary>
    /// What removing an agent would loosen, in keypaste's words: each type its own rules decide more strictly than what would decide
    /// without them, each Always block kept for it, and its own run off while Every agent's is on. Empty when removing it gives it nothing more.
    /// </summary>
    /// <param name="name">Its label.</param>
    /// <returns>One line per loosening, holding no secret value.</returns>
    public IReadOnlyList<string> LoosenedWithout(string name)
    {
        var without = Without(name);
        IEnumerable<string?> projects = [null, .. Rules.Select(rule => rule.Project).OfType<string>().Distinct(StringComparer.Ordinal)];
        var types = RuledType.All
            .SelectMany(target => projects
                .Select(project => (Before: Settled(this, name, target, project is null ? [] : [project]), After: Settled(without, name, target, project is null ? [] : [project])))
                .Where(pair => pair.Before.IsStricterThan(pair.After))
                .Take(1))
            .Select(pair => $"{pair.Before.Target.Shown}: its own {Word(pair.Before.Rule)} becomes {Word(pair.After.Rule)}");
        var blocks = Answers
            .Where(answer => Same(answer.Agent, name) && answer.Rule == AccessRule.Block)
            .Select(answer => $"its Always block on {answer.Field.Shown} of item {answer.Item} is forgotten");
        var run = RunFor(name) == false && EveryAgentRuns ? ["run commands: its own off becomes Every agent's on, each run still asked"] : Array.Empty<string>();

        return [.. types, .. blocks, .. run];
    }

    /// <summary>
    /// What a change from <c>keypaste agents</c> would loosen, in keypaste's words: a run turned on, a rule for a type made less strict than
    /// the one that decides it now, or an agent removed as <see cref="LoosenedWithout"/> says. Empty when the change narrows or leaves what
    /// agents get as it is.
    /// </summary>
    /// <param name="change">What changes.</param>
    /// <param name="agent">The agent's name, or empty for Every agent.</param>
    /// <param name="target">A set's <c>type=rule</c>, otherwise ignored.</param>
    /// <returns>One line per loosening, holding no secret value.</returns>
    public IReadOnlyList<string> LoosenedBy(RulesChangeKind change, string agent, string target)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(target);

        return change switch
        {
            RulesChangeKind.EveryRunOn when !EveryAgentRuns => ["may run commands: on, for every agent without a switch of its own", "each run is still asked"],
            RulesChangeKind.RunOn => RunFor(agent) switch
            {
                true => [],
                false => ["run commands: its own off becomes on, each run still asked"],
                null when EveryAgentRuns => ["run commands: its own on, which holds even if Every agent's goes off, each run still asked"],
                null => ["run commands: Every agent's off becomes its own on, each run still asked"],
            },
            // One that releases unasked, or lets a never-released target leave, Narrowing refuses whatever the person says.
            RulesChangeKind.Set when AgentRuleTarget.TryParse(target, out var type, out var rule)
                && new TypeRule(type, agent.Length == 0 ? null : agent, ThisVault: false, Project: null, AccessRule.Ask) is var scope
                && Loosening(scope, rule, unaskedOnly: true).Count == 0 => LoosenedBy(scope, rule),
            RulesChangeKind.Remove => LoosenedWithout(agent),
            _ => [],
        };
    }

    private static string Word(AccessRule rule) => rule switch
    {
        AccessRule.Allow => "Allow",
        AccessRule.Block => "Block",
        _ => "Ask",
    };

    /// <inheritdoc/>
    public bool Equals(AgentRules? other) =>
        other is not null
        && ShowsLinkedHosts == other.ShowsLinkedHosts
        && EveryAgentRuns == other.EveryAgentRuns
        && AlwaysAllowLasts == other.AlwaysAllowLasts
        && _agents.SequenceEqual(other._agents)
        && Rules.ToHashSet().SetEquals(other.Rules)
        && RecordsFull == other.RecordsFull
        && AsksUnlessBlocked == other.AsksUnlessBlocked
        && Records.Count == other.Records.Count
        && Records.All(record => other.Records.TryGetValue(record.Key, out var type) && type == record.Value)
        && Answers.SequenceEqual(other.Answers)
        && Picks.SequenceEqual(other.Picks)
        && (ReferenceEquals(Sentences, other.Sentences) || string.Equals(AgentRulesFile.Canonical(Defaults with { Sentences = Sentences }), AgentRulesFile.Canonical(Defaults with { Sentences = other.Sentences }), StringComparison.Ordinal));

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(ShowsLinkedHosts, EveryAgentRuns, AlwaysAllowLasts, _agents.Count, Rules.Count, Answers.Count, Picks.Count);

    /// <summary>These rules as a file holds them, its sections read in turn, nothing confirmed by a person.</summary>
    internal AgentRules Read(IReadOnlyList<TypeRule> rules, IReadOnlyDictionary<string, FieldType> records, bool recordsFull, IReadOnlyList<RememberedAnswer> answers, IReadOnlyList<RememberedPick> picks) =>
        this with { Rules = [.. rules], Records = records, RecordsFull = recordsFull, Answers = [.. answers], Picks = [.. picks] };

    /// <summary>These rules with every field type unrecorded counting as at least a Secret, as when the file's seal does not hold.</summary>
    internal AgentRules WithRecordsFull() => this with { RecordsFull = true };

    /// <summary>
    /// What any of several rules refuse, over the defaults, with every type not recorded counted as at least a Secret: every block, each
    /// agent's run that is off, with the agents they name, and each recorded type no looser than a Secret, the strictest where they differ;
    /// nothing they allow, or ask in a block's place, is left.
    /// </summary>
    /// <param name="several">The rules.</param>
    internal static AgentRules OnlyBlocks(IReadOnlyList<AgentRules> several)
    {
        List<TypeRule> rules = [.. several.SelectMany(each => each.Rules).Where(rule => rule.Rule == AccessRule.Block).Distinct()];
        List<RememberedAnswer> answers = [.. several.SelectMany(each => each.Answers).Where(answer => answer.Rule == AccessRule.Block).Distinct()];
        var named = rules.Select(rule => rule.Agent).Concat(answers.Select(answer => answer.Agent)).ToHashSet(StringComparer.Ordinal);

        // Those a block or an off names come first, since only so many are kept and a block can't be written without its agent.
        var agents = several.SelectMany(each => each.Agents).GroupBy(agent => agent.Name, StringComparer.Ordinal)
            .Select(same => new KnownAgent(same.Key, same.Any(agent => agent.Run == false) ? false : null))
            .OrderByDescending(agent => agent.Run == false || named.Contains(agent.Name))
            .Take(MaximumAgents);

        // Of two as strict, the one a rule blocks; a Secret is what an unrecorded field counts as.
        var records = several.SelectMany(each => each.Records)
            .Where(record => record.Value != FieldType.Secret && FieldTypes.Strictness(record.Value) >= FieldTypes.Strictness(FieldType.Secret))
            .GroupBy(record => record.Key, record => record.Value, StringComparer.Ordinal)
            .Select(same => (same.Key, Type: same.OrderByDescending(type => FieldTypes.Strictness(type)).ThenByDescending(type => rules.Exists(rule => rule.Type == new RuledType(type))).First()))
            .OrderByDescending(record => FieldTypes.Strictness(record.Type))
            .Take(MaximumRecords)
            .ToDictionary(record => record.Key, record => record.Type, StringComparer.Ordinal);

        return Defaults.WithRecordsFull() with { Agents = [.. agents], Rules = rules, Answers = answers, Records = records, Sentences = AccessSentences.OnlyRefusing([.. several.Select(each => each.Sentences)]) };
    }

    /// <summary>These rules asking about each type an agent would get unasked by default, while the rules a person set can't be followed; what they block stays blocked.</summary>
    internal AgentRules AskingByDefault() => this with
    {
        AsksUnlessBlocked = true,
        Rules = Rules.Any(rule => rule.Specificity == 0)
            ? Rules
            :
            [
                .. Rules,
                .. RuledType.All.Where(type => Defaults.ForTarget(type).Rule == AccessRule.Allow && !Rules.Any(rule => rule.Specificity == 1 && rule.Type == type))
                    .Select(type => new TypeRule(type, Agent: null, ThisVault: false, Project: null, AccessRule.Ask)),
            ],
    };

    private static bool Same(string left, string? right) => string.Equals(left, right, StringComparison.Ordinal);

    private static bool SameItem(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a value is an item's UUID as hex.</summary>
    internal static bool IsItem(string item) => item.Length == 32 && item.All(char.IsAsciiHexDigit);

    private static void Room(int count)
    {
        if (count >= MaximumRemembered)
        {
            throw new InvalidOperationException($"keypaste remembers at most {MaximumRemembered} answers and picks");
        }
    }

    /// <summary>These rules with an agent connected in the vault: one that isn't gets nothing of it.</summary>
    /// <param name="name">A named agent's label.</param>
    /// <returns>The new rules.</returns>
    /// <exception cref="ArgumentException">The name is not one agent's.</exception>
    public AgentRules Connecting(string name) => Known(name);

    /// <summary>
    /// These rules with an agent no longer connected in the vault: what it may do without asking ends and what refuses it stays. The last
    /// agent takes what all agents may do without asking with it, since the only agent's page sets that.
    /// </summary>
    /// <param name="name">Its label.</param>
    /// <returns>The new rules.</returns>
    public AgentRules Disconnecting(string name)
    {
        var isLast = _agents.All(agent => Same(agent.Name, name));

        // A rule from before the sentences can't be read back without its agent.
        return Without(name) with { Sentences = Sentences with { Access = [.. Sentences.Access.Where(sentence => sentence.Answer != AccessRule.Allow || !IsIts(sentence.Who))] } };

        bool IsIts(Who who) => (who.Name is { } one && Same(one, name)) || (isLast && who == Who.AllAgents);
    }

    /// <summary>These rules knowing an agent, added following Every agent's run if it is new.</summary>
    private AgentRules Known(string name)
    {
        if (!AgentNames.IsNamed(name))
        {
            throw new ArgumentException("an agent's name is the one setup or Connect gave its bridge", nameof(name));
        }

        return _agents.Any(agent => Same(agent.Name, name)) ? this : this with { Agents = [.. _agents, new KnownAgent(name, Run: null)] };
    }

    private AgentRules Set(TypeRule scope, AccessRule? rule, bool checkRoom = true)
    {
        var known = scope.Agent is { } agent ? Known(agent) : this;

        if (scope.Project is { Length: 0 })
        {
            throw new ArgumentException("a rule's project has a name", nameof(scope));
        }

        List<TypeRule> kept = [.. known.Rules.Where(held => !held.SameScope(scope))];

        if (rule is { } set)
        {
            if (checkRoom && kept.Count >= MaximumRules)
            {
                throw new InvalidOperationException($"keypaste keeps at most {MaximumRules} rules");
            }

            kept.Add(scope with { Rule = set });
        }

        return known with { Rules = kept };
    }
}
