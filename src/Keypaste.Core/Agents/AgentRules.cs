using Keypaste.Core.Requests;

namespace Keypaste.Core.Agents;

/// <summary>One agent this computer knows by the name <c>setup</c> or Connect gave its bridge, and its own run switch, if any.</summary>
/// <param name="Name">The name, the bridge's <c>--client-label</c>.</param>
/// <param name="Run">Whether its <c>run</c> tool may ask to start a command, each run still asked; null while it follows Every agent.</param>
public sealed record KnownAgent(string Name, bool? Run);

/// <summary>One agent's own rule for a category, in place of the one Every agent sets.</summary>
/// <param name="Agent">The agent's name.</param>
/// <param name="Category">One of <see cref="FieldCategories.Ruled"/>.</param>
/// <param name="Rule">Its rule for that agent.</param>
public sealed record AgentCategoryRule(string Agent, FieldCategory Category, CategoryRule Rule);

/// <summary>A person's Always allow or Always block for one agent and one item's field, kept once they chose it.</summary>
/// <param name="Agent">The agent's name.</param>
/// <param name="Item">The item's UUID as hex.</param>
/// <param name="Field">What a request names within the item: the field, or <c>attachment:</c> and the attachment's name.</param>
/// <param name="Rule">Allow or Block.</param>
public sealed record RememberedAnswer(string Agent, string Item, string Field, CategoryRule Rule);

/// <summary>The item a person picked with Always allow when more than one answered to a name, released to that agent for that name and field without asking.</summary>
/// <param name="Agent">The agent's name.</param>
/// <param name="Name">The name exactly as the agent's request gave it.</param>
/// <param name="Field">What the request named within the item, as <see cref="RememberedAnswer.Field"/>.</param>
/// <param name="Item">The picked item's UUID as hex.</param>
public sealed record RememberedPick(string Agent, string Name, string Field, string Item);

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
    /// <summary>What Every agent sets, or a category's fixed rule.</summary>
    Settings = 0,

    /// <summary>The agent's own rule for the category.</summary>
    Agent = 1,

    /// <summary>A person's remembered answer for this agent and this item's field.</summary>
    Item = 2,
}

/// <summary>The rule a request is decided by and where it was set.</summary>
/// <param name="Rule">The rule.</param>
/// <param name="Level">Which answer set it.</param>
public readonly record struct DecidedRule(CategoryRule Rule, RuleLevel Level);

/// <summary>
/// What agents get on this computer: Every agent's rules, which are whether usernames, and hosts and references, are shown, each category's
/// rule and whether agents may run commands; each agent's own exceptions to them; and the answers a person told keypaste to remember, kept in
/// <c>agents.toml</c> under the keypaste home and never in a vault, so a synced or edited vault releases nothing more.
/// </summary>
/// <remarks>
/// Every category is Ask until the person sets it. An Allow, for every agent or for one, and every remembered answer are
/// taken only with the person's confirmation, as is letting every agent run commands. A passkey's fields are Blocked whatever is set.
/// The most specific answer decides: an item's field, then the agent's own rule, then Every agent.
/// </remarks>
public sealed record AgentRules
{
    /// <summary>The most agents the file keeps.</summary>
    public const int MaximumAgents = 64;

    /// <summary>The most remembered answers and picks the file keeps, together.</summary>
    public const int MaximumRemembered = 128;

    private Dictionary<FieldCategory, CategoryRule> Rules { get; init; } = [];
    private readonly IReadOnlyList<KnownAgent> _agents = [];

    /// <summary>The username shown, hosts and references hidden, every category asked, no agent running commands.</summary>
    public static AgentRules Defaults { get; } = new();

    /// <summary>Whether agents see each item's username without asking; its title, group, tags and URL they always see.</summary>
    public bool ShowsUsername { get; init; } = true;

    /// <summary>Whether every agent may ask to run commands, each run still asked, unless its own switch says otherwise; an unnamed bridge never may.</summary>
    public bool EveryAgentRuns { get; init; }

    /// <summary>
    /// Whether a search shows agents the host an item's <see cref="IndexedEntry.HostField"/> names when its URL names none, and links
    /// the items one's KeePass field references name by UUID; while off, neither is read.
    /// </summary>
    public bool ShowsLinkedHosts { get; init; }

    /// <summary>How long a new Always allow lasts; an answer already kept stays until removed whatever this says.</summary>
    public AlwaysAllowLasts AlwaysAllowLasts { get; init; }

    /// <summary>Whether the rules keep an Always allow or a pick until removed, as every one an install upgraded from 1.0.0 kept.</summary>
    public bool KeepsAnAlwaysAllow => Answers.Any(answer => answer.Rule == CategoryRule.Allow) || Picks.Count > 0;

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

    /// <summary>Each agent's own rules, every agent among <see cref="Agents"/>.</summary>
    public IReadOnlyList<AgentCategoryRule> AgentCategories { get; private init; } = [];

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

    /// <summary>The rule Every agent sets for a category.</summary>
    /// <param name="category">The category.</param>
    /// <returns>Block for a passkey, Allow for a URL, the username by <see cref="ShowsUsername"/>, otherwise what is set, Ask by default.</returns>
    public CategoryRule RuleFor(FieldCategory category) => category switch
    {
        FieldCategory.Passkey => CategoryRule.Block,
        FieldCategory.Url => CategoryRule.Allow,
        FieldCategory.Username => ShowsUsername ? CategoryRule.Allow : CategoryRule.Ask,
        _ => Rules.TryGetValue(category, out var rule) ? rule : CategoryRule.Ask,
    };

    /// <summary>An agent's own rule for a category, or null when Every agent decides it.</summary>
    /// <param name="agent">The agent's name.</param>
    /// <param name="category">The category.</param>
    /// <returns>The rule, or null.</returns>
    public CategoryRule? RuleFor(string agent, FieldCategory category) =>
        AgentCategories.FirstOrDefault(own => Same(own.Agent, agent) && own.Category == category)?.Rule;

    /// <summary>The rule one request is decided by, from the most specific answer that holds.</summary>
    /// <param name="agent">The bridge's raw label, or null; an unnamed agent is decided by Every agent alone.</param>
    /// <param name="item">The item's UUID as hex, or null when it cannot be read.</param>
    /// <param name="field">What the request names within the item, as <see cref="RememberedAnswer.Field"/>.</param>
    /// <param name="category">The field's category.</param>
    /// <returns>Block for a passkey; otherwise the item's remembered answer, then the agent's rule, then Every agent's.</returns>
    public DecidedRule Decide(string? agent, string? item, string field, FieldCategory category)
    {
        ArgumentNullException.ThrowIfNull(field);

        if (category == FieldCategory.Passkey || !AgentNames.IsNamed(agent))
        {
            return new DecidedRule(RuleFor(category), RuleLevel.Settings);
        }

        if (item is not null && Answers.FirstOrDefault(answer => Same(answer.Agent, agent) && SameItem(answer.Item, item) && Same(answer.Field, field)) is { } remembered)
        {
            return new DecidedRule(remembered.Rule, RuleLevel.Item);
        }

        return FieldCategories.Ruled.Contains(category) && RuleFor(agent, category) is { } own
            ? new DecidedRule(own, RuleLevel.Agent)
            : new DecidedRule(RuleFor(category), RuleLevel.Settings);
    }

    /// <summary>
    /// The rule a remembered pick's item is released under: Allow, as the pick answers the question an Ask would put, unless what decides
    /// the item's field now blocks it: a passkey, the item's own answer, the agent's rule or Every agent.
    /// </summary>
    /// <param name="agent">The agent's name.</param>
    /// <param name="item">The picked item's UUID as hex.</param>
    /// <param name="field">What the request names within the item.</param>
    /// <param name="category">The field's category now.</param>
    /// <returns>Block when the field is blocked now, the item's remembered answer, otherwise Allow.</returns>
    public CategoryRule DecidePicked(string agent, string item, string field, FieldCategory category) =>
        Decide(agent, item, field, category) switch
        {
            { Rule: CategoryRule.Block } => CategoryRule.Block,
            { Level: RuleLevel.Item } remembered => remembered.Rule,
            _ => CategoryRule.Allow,
        };

    /// <summary>Everything that can decide one item's field for any agent, so a change to the rules can tell whether that field's decision moved.</summary>
    /// <param name="item">The item's UUID as hex, or null.</param>
    /// <param name="field">What a request names within the item.</param>
    /// <param name="category">The field's category.</param>
    /// <returns>A text equal for two rules exactly when they decide the field alike.</returns>
    internal string Governing(string? item, string field, FieldCategory category) => string.Join(
        '\n',
        RuleFor(category).ToString(),
        string.Join(',', AgentCategories.Where(own => own.Category == category).Select(own => $"{own.Agent}={own.Rule}").Order(StringComparer.Ordinal)),
        string.Join(',', Answers.Where(answer => item is not null && SameItem(answer.Item, item) && Same(answer.Field, field)).Select(answer => $"{answer.Agent}={answer.Rule}")),
        string.Join(',', Picks.Where(pick => Same(pick.Field, field)).Select(pick => $"{pick.Agent}:{pick.Name}={pick.Item}")));

    /// <summary>Every rule that can decide a request of one agent, every agent's included, so a change to any of them can be told.</summary>
    /// <param name="agent">The agent's name.</param>
    /// <returns>A text equal for two rules exactly when they hold the same rules for that agent; how long an Always allow lasts is left out.</returns>
    internal string GoverningAgent(string agent) => string.Join(
        '\n',
        ShowsUsername.ToString(),
        ShowsLinkedHosts.ToString(),
        _agents.Any(known => Same(known.Name, agent)).ToString(),
        string.Join(',', FieldCategories.Ruled.Select(category => RuleFor(category).ToString())),
        Runs(agent).ToString(),
        string.Join(',', AgentCategories.Where(own => Same(own.Agent, agent)).Select(own => $"{own.Category}={own.Rule}").Order(StringComparer.Ordinal)),
        string.Join(',', Answers.Where(answer => Same(answer.Agent, agent)).Select(answer => $"{answer.Item}:{answer.Field}={answer.Rule}")),
        string.Join(',', Picks.Where(pick => Same(pick.Agent, agent)).Select(pick => $"{pick.Name}:{pick.Field}={pick.Item}")));

    /// <summary>The item a person always picks for an agent's request naming more than one, or null.</summary>
    /// <param name="agent">The bridge's raw label, or null.</param>
    /// <param name="name">The name as the request gave it.</param>
    /// <param name="field">What the request names within the item.</param>
    /// <returns>The picked item's UUID as hex, or null.</returns>
    public string? PickFor(string? agent, string name, string field) =>
        AgentNames.IsNamed(agent)
            ? Picks.FirstOrDefault(pick => Same(pick.Agent, agent) && Same(pick.Name, name) && Same(pick.Field, field))?.Item
            : null;

    /// <summary>These rules with one category set to Ask or Block for every agent.</summary>
    /// <param name="category">One of <see cref="FieldCategories.Ruled"/>.</param>
    /// <param name="rule">Ask or Block; Allow needs <see cref="Allowing(FieldCategory, bool)"/>.</param>
    /// <returns>The new rules.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The category is not ruled, or the rule is Allow.</exception>
    public AgentRules With(FieldCategory category, CategoryRule rule)
    {
        Unconfirmed(rule);
        return Set(category, rule);
    }

    /// <summary>These rules with one category set to Allow for every agent, once the person confirmed <see cref="AllowConfirmation(FieldCategory)"/>.</summary>
    /// <param name="category">One of <see cref="FieldCategories.Ruled"/>.</param>
    /// <param name="confirmed">Whether the person confirmed it; without that nothing changes.</param>
    /// <returns>The new rules, or these when it was not confirmed.</returns>
    public AgentRules Allowing(FieldCategory category, bool confirmed) => confirmed ? Set(category, CategoryRule.Allow) : this;

    /// <summary>What the person confirms before every agent may ask to run commands.</summary>
    public const string RunConfirmation = "Every agent will be able to ask to run commands with a project's values in their environment. Each run is still asked.";

    /// <summary>What the person confirms before a category is set to Allow for every agent.</summary>
    /// <param name="category">The category.</param>
    /// <returns>The sentence.</returns>
    public static string AllowConfirmation(FieldCategory category) =>
        $"Every agent will receive every {FieldCategories.One(category)} value without asking.";

    /// <summary>These rules with an agent's own rule for a category set to Ask or Block, or removed so Every agent decides it.</summary>
    /// <param name="agent">A named agent's label, added if it is new.</param>
    /// <param name="category">One of <see cref="FieldCategories.Ruled"/>.</param>
    /// <param name="rule">Ask, Block, or null for what Every agent sets; Allow needs <see cref="Allowing(string, FieldCategory, bool)"/>.</param>
    /// <returns>The new rules.</returns>
    /// <exception cref="ArgumentException">The name is not one agent's.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The category is not ruled, or the rule is Allow.</exception>
    public AgentRules With(string agent, FieldCategory category, CategoryRule? rule)
    {
        if (rule is { } set)
        {
            Unconfirmed(set);
        }

        return SetFor(agent, category, rule);
    }

    /// <summary>These rules with an agent's own rule for a category set to Allow, once the person confirmed <see cref="AllowConfirmation(string, FieldCategory)"/>.</summary>
    /// <param name="agent">A named agent's label, added if it is new.</param>
    /// <param name="category">One of <see cref="FieldCategories.Ruled"/>.</param>
    /// <param name="confirmed">Whether the person confirmed it; without that nothing changes.</param>
    /// <returns>The new rules, or these when it was not confirmed.</returns>
    public AgentRules Allowing(string agent, FieldCategory category, bool confirmed) =>
        confirmed ? SetFor(agent, category, CategoryRule.Allow) : this;

    /// <summary>What the person confirms before a category is set to Allow for one agent.</summary>
    /// <param name="agent">The agent's name.</param>
    /// <param name="category">The category.</param>
    /// <returns>The sentence.</returns>
    public static string AllowConfirmation(string agent, FieldCategory category) =>
        $"{agent} will receive every {FieldCategories.One(category)} value without asking.";

    /// <summary>These rules remembering a person's Always allow or Always block, once they chose it, in place of any earlier one for that agent and field.</summary>
    /// <param name="answer">The answer, its rule Allow or Block.</param>
    /// <param name="confirmed">Whether the person chose it themselves; without that nothing changes.</param>
    /// <returns>The new rules, or these when the person did not choose it.</returns>
    /// <exception cref="ArgumentException">The answer names no agent, item or field, or its rule is Ask.</exception>
    /// <exception cref="InvalidOperationException">Nothing more can be remembered (<see cref="HasRoom"/>).</exception>
    public AgentRules Remembering(RememberedAnswer answer, bool confirmed)
    {
        ArgumentNullException.ThrowIfNull(answer);

        if (!AgentNames.IsNamed(answer.Agent) || !IsItem(answer.Item) || answer.Field.Length == 0 || answer.Rule == CategoryRule.Ask)
        {
            throw new ArgumentException("a remembered answer names an agent, an item and a field, and allows or blocks", nameof(answer));
        }

        if (!confirmed)
        {
            return this;
        }

        List<RememberedAnswer> kept = [.. Answers.Where(held => !(Same(held.Agent, answer.Agent) && SameItem(held.Item, answer.Item) && Same(held.Field, answer.Field)))];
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

        if (!AgentNames.IsNamed(pick.Agent) || pick.Name.Length == 0 || pick.Field.Length == 0 || !IsItem(pick.Item))
        {
            throw new ArgumentException("a remembered pick names an agent, the name it asked for, a field and an item", nameof(pick));
        }

        if (!confirmed)
        {
            return this;
        }

        List<RememberedPick> kept = [.. Picks.Where(held => !(Same(held.Agent, pick.Agent) && Same(held.Name, pick.Name) && Same(held.Field, pick.Field)))];
        Room(Answers.Count + kept.Count);

        return this with { Picks = [.. kept, pick with { Item = pick.Item.ToLowerInvariant() }] };
    }

    /// <summary>These rules without the remembered answer for an agent, item and field, so the next request is decided as if it were never given.</summary>
    /// <param name="answer">The answer.</param>
    /// <returns>The new rules.</returns>
    public AgentRules Forgetting(RememberedAnswer answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        return this with { Answers = [.. Answers.Where(held => !(Same(held.Agent, answer.Agent) && SameItem(held.Item, answer.Item) && Same(held.Field, answer.Field)))] };
    }

    /// <summary>These rules without the remembered pick for an agent, name and field, so the next request naming more than one item is asked again.</summary>
    /// <param name="pick">The pick.</param>
    /// <returns>The new rules.</returns>
    public AgentRules Forgetting(RememberedPick pick)
    {
        ArgumentNullException.ThrowIfNull(pick);
        return this with { Picks = [.. Picks.Where(held => !(Same(held.Agent, pick.Agent) && Same(held.Name, pick.Name) && Same(held.Field, pick.Field)))] };
    }

    /// <summary>The short key a terminal names a remembered answer by, the same however the answers are ordered.</summary>
    /// <param name="answer">The answer.</param>
    /// <returns>Twelve lower-case hex characters.</returns>
    public static string KeyOf(RememberedAnswer answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        return Key($"answer\n{answer.Agent}\n{answer.Item.ToLowerInvariant()}\n{answer.Field}");
    }

    /// <summary>The short key a terminal names a remembered pick by, the same however the picks are ordered.</summary>
    /// <param name="pick">The pick.</param>
    /// <returns>Twelve lower-case hex characters.</returns>
    public static string KeyOf(RememberedPick pick)
    {
        ArgumentNullException.ThrowIfNull(pick);
        return Key($"pick\n{pick.Agent}\n{pick.Name}\n{pick.Field}");
    }

    /// <summary>
    /// These rules with an agent's own rule for a category changed from a terminal, which proves no person agreed, so only to
    /// what releases nothing more unasked: Ask, Block, or what Every agent sets unless that is an Allow the agent did not have.
    /// </summary>
    /// <param name="agent">A named agent's label, added if it is new.</param>
    /// <param name="category">One of <see cref="FieldCategories.Ruled"/>.</param>
    /// <param name="rule">Ask, Block, or null for what Every agent sets.</param>
    /// <returns>The new rules.</returns>
    /// <exception cref="ArgumentException">The change would release more without asking, or the name is not one agent's.</exception>
    public AgentRules Narrowing(string agent, FieldCategory category, CategoryRule? rule)
    {
        if (rule == CategoryRule.Allow || (rule is null && RuleFor(category) == CategoryRule.Allow && RuleFor(agent, category) != CategoryRule.Allow))
        {
            throw new ArgumentException(
                $"that would give {agent} {FieldCategories.Shown(category)} without asking, which only the app's agent page sets, once you confirm it");
        }

        return With(agent, category, rule);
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
            return answer.Rule == CategoryRule.Block
                ? throw new ArgumentException($"{key} is an Always block, which is removed on {agent}'s page in the app, since removing it may release more")
                : Forgetting(answer);
        }

        return Picks.FirstOrDefault(pick => Same(pick.Agent, agent) && Same(KeyOf(pick), key)) is { } pick
            ? Forgetting(pick)
            : throw new ArgumentException($"no answer kept for {agent} has the key {key}");
    }

    private static string Key(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..12];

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
        AgentCategories = [.. AgentCategories.Where(own => !Same(own.Agent, name))],
        Answers = [.. Answers.Where(answer => !Same(answer.Agent, name))],
        Picks = [.. Picks.Where(pick => !Same(pick.Agent, name))],
    };

    /// <summary>
    /// What removing an agent would loosen, in keypaste's words: each of its own rules stricter than Every agent's, each Always block
    /// kept for it, and its own run off while Every agent's is on. Empty when removing it gives it nothing more.
    /// </summary>
    /// <param name="name">Its label.</param>
    /// <returns>One line per loosening, holding no secret value.</returns>
    public IReadOnlyList<string> LoosenedWithout(string name)
    {
        var categories = AgentCategories
            .Where(own => Same(own.Agent, name) && Strictness(own.Rule) > Strictness(RuleFor(own.Category)))
            .Select(own => $"{FieldCategories.Shown(own.Category)}: its own {Word(own.Rule)} becomes Every agent's {Word(RuleFor(own.Category))}");
        var blocks = Answers
            .Where(answer => Same(answer.Agent, name) && answer.Rule == CategoryRule.Block)
            .Select(answer => $"its Always block on {EntryNameSanitizer.Sanitize(answer.Field).Text} of item {answer.Item} is forgotten");
        var run = RunFor(name) == false && EveryAgentRuns ? ["run commands: its own off becomes Every agent's on, each run still asked"] : Array.Empty<string>();

        return [.. categories, .. blocks, .. run];
    }

    /// <summary>
    /// What a change from <c>keypaste agents</c> would loosen, in keypaste's words: a run turned on, a rule for a kind of value made
    /// less strict than the one that decides it now, or an agent removed as <see cref="LoosenedWithout"/> says. Empty when the change
    /// narrows or leaves what agents get as it is, and for a change the rules refuse anyway, which gives nothing.
    /// </summary>
    /// <param name="change">What changes.</param>
    /// <param name="agent">The agent's name, or empty for Every agent.</param>
    /// <param name="target">A set's <c>category=rule</c>, otherwise ignored.</param>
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
            RulesChangeKind.Set when AgentRuleTarget.TryParse(target, out var category, out var rule) => LoosenedBySetting(agent, category, rule),
            RulesChangeKind.Remove => LoosenedWithout(agent),
            _ => [],
        };
    }

    private IReadOnlyList<string> LoosenedBySetting(string agent, FieldCategory category, CategoryRule? rule)
    {
        var own = RuleFor(agent, category);
        var before = own ?? RuleFor(category);
        var after = rule ?? RuleFor(category);

        // An Allow reached from a terminal is either the rule already deciding it or refused by Narrowing, so it loosens nothing here.
        if (after == CategoryRule.Allow || Strictness(after) >= Strictness(before))
        {
            return [];
        }

        var was = own is null ? $"Every agent's {Word(before)}" : $"its own {Word(before)}";
        var becomes = rule is null ? $"Every agent's {Word(after)}" : $"its own {Word(after)}";
        return [$"{FieldCategories.Shown(category)}: {was} becomes {becomes}"];
    }

    private static int Strictness(CategoryRule rule) => rule switch
    {
        CategoryRule.Allow => 0,
        CategoryRule.Ask => 1,
        _ => 2,
    };

    private static string Word(CategoryRule rule) => rule switch
    {
        CategoryRule.Allow => "Allow",
        CategoryRule.Block => "Block",
        _ => "Ask",
    };

    /// <inheritdoc/>
    public bool Equals(AgentRules? other) =>
        other is not null
        && ShowsUsername == other.ShowsUsername
        && ShowsLinkedHosts == other.ShowsLinkedHosts
        && EveryAgentRuns == other.EveryAgentRuns
        && AlwaysAllowLasts == other.AlwaysAllowLasts
        && FieldCategories.Ruled.All(category => RuleFor(category) == other.RuleFor(category))
        && _agents.SequenceEqual(other._agents)
        && AgentCategories.ToHashSet().SetEquals(other.AgentCategories)
        && Answers.SequenceEqual(other.Answers)
        && Picks.SequenceEqual(other.Picks);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(ShowsUsername, ShowsLinkedHosts, EveryAgentRuns, AlwaysAllowLasts, _agents.Count, Answers.Count, Picks.Count);

    /// <summary>These rules as a file holds them, its sections read in turn, nothing confirmed by a person.</summary>
    internal AgentRules Read(IReadOnlyList<AgentCategoryRule> agentCategories, IReadOnlyList<RememberedAnswer> answers, IReadOnlyList<RememberedPick> picks) =>
        this with { AgentCategories = [.. agentCategories], Answers = [.. answers], Picks = [.. picks] };

    private static bool Same(string left, string? right) => string.Equals(left, right, StringComparison.Ordinal);

    private static bool SameItem(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a value is an item's UUID as hex.</summary>
    internal static bool IsItem(string item) => item.Length == 32 && item.All(char.IsAsciiHexDigit);

    private static void Unconfirmed(CategoryRule rule)
    {
        if (rule is not (CategoryRule.Ask or CategoryRule.Block))
        {
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "Allow is set only with the person's confirmation");
        }
    }

    private static void Ruled(FieldCategory category)
    {
        if (!FieldCategories.Ruled.Contains(category))
        {
            throw new ArgumentOutOfRangeException(nameof(category), category, "Every agent sets no rule for this category");
        }
    }

    private static void Room(int count)
    {
        if (count >= MaximumRemembered)
        {
            throw new InvalidOperationException($"keypaste remembers at most {MaximumRemembered} answers and picks");
        }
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

    private AgentRules Set(FieldCategory category, CategoryRule rule)
    {
        Ruled(category);
        return this with { Rules = new Dictionary<FieldCategory, CategoryRule>(Rules) { [category] = rule } };
    }

    private AgentRules SetFor(string agent, FieldCategory category, CategoryRule? rule)
    {
        Ruled(category);
        var known = Known(agent);
        List<AgentCategoryRule> kept = [.. known.AgentCategories.Where(own => !(Same(own.Agent, agent) && own.Category == category))];

        return known with { AgentCategories = rule is { } set ? [.. kept, new AgentCategoryRule(agent, category, set)] : kept };
    }
}
