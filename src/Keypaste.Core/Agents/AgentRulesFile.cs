using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Keypaste.Core.Home;
using Keypaste.Core.Requests;
using Keypaste.Infrastructure;

namespace Keypaste.Core.Agents;

/// <summary>Where a vault's owner reads the rules every agent's request is decided by.</summary>
public interface IAgentRules
{
    /// <summary>Rules that are always <see cref="AgentRules.Defaults"/>, kept nowhere.</summary>
    static IAgentRules Defaults { get; } = new Fixed(AgentRules.Defaults);

    /// <summary>The rules now.</summary>
    /// <param name="rules">The rules, when they could be read.</param>
    /// <param name="problem">Why not, otherwise empty.</param>
    /// <returns>False when the file holds what keypaste cannot read, which refuses every agent request.</returns>
    bool TryRead([NotNullWhen(true)] out AgentRules? rules, out string problem);

    /// <summary>Rules that never change, for a test or a process that keeps none.</summary>
    /// <param name="rules">The rules.</param>
    /// <returns>A source answering them.</returns>
    static IAgentRules Of(AgentRules rules) => new Fixed(rules ?? throw new ArgumentNullException(nameof(rules)));

    /// <summary>Why the rules on file are ignored and the defaults hold, or null when nothing is ignored.</summary>
    string? Ignored => null;

    /// <summary>Changes the rules as the vault's owner does, sealing what it writes.</summary>
    /// <param name="change">The new rules from those that hold now.</param>
    /// <param name="problem">Why nothing changed, otherwise empty.</param>
    /// <returns>Whether the rules now hold the change.</returns>
    bool TryChange(Func<AgentRules, AgentRules> change, out string problem)
    {
        problem = "this keypaste process keeps no agent rules";
        return false;
    }

    /// <summary>
    /// Writes again, sealed and in this keypaste's form, a file whose seal holds and that an earlier keypaste wrote in its own: one still
    /// naming the sites a browser filled a login on, or keeping a run switch for each agent where Every agent now holds the one most follow.
    /// </summary>
    /// <param name="mayWrite">Asked only once there is something to write, and nothing is written unless it says yes.</param>
    /// <param name="problem">Why it was not written when it needed to be, otherwise empty.</param>
    /// <returns>Whether it was written.</returns>
    bool TryRewriteEarlierForm(Func<bool> mayWrite, out string problem)
    {
        problem = string.Empty;
        return false;
    }

    private sealed class Fixed(AgentRules rules) : IAgentRules
    {
        public bool TryRead([NotNullWhen(true)] out AgentRules? read, out string problem)
        {
            read = rules;
            problem = string.Empty;
            return true;
        }
    }
}

/// <summary>What <c>agents.toml</c> says, before its seal is checked.</summary>
/// <param name="Rules">The rules the file says, <see cref="AgentRules.Defaults"/> when there is no file.</param>
/// <param name="Seal">The seal the file carries, or null.</param>
/// <param name="Present">Whether there is a file at all.</param>
public sealed record RulesFileRead(AgentRules Rules, string? Seal, bool Present)
{
    /// <summary>The text the seal covers, as the keypaste that wrote the file rendered it: the rules' sections, then any <c>[[fill]]</c> sections an earlier keypaste wrote.</summary>
    public string Covered { get; init; } = AgentRulesFile.Canonical(Rules);

    /// <summary>
    /// Whether an earlier keypaste wrote the file in a form this one writes differently: with <c>[[fill]]</c> sections, which nothing reads,
    /// or with each agent's run as a number, which this keypaste reads as the same rules.
    /// </summary>
    public bool HoldsEarlierForm => !string.Equals(Covered, AgentRulesFile.Canonical(Rules), StringComparison.Ordinal);
}

/// <summary>
/// One vault's agent rules under the keypaste home, <c>agents/&lt;vault&gt;.toml</c>: Every agent's rules in <c>[[rules]]</c>, each known
/// agent's exceptions in its <c>[[agent]]</c>, and the seal its owner wrote, which <see cref="SealedAgentRules"/> checks; and
/// <c>agents.id</c>, this home's random identity, which the seal covers so a file copied from another home is not valid here.
/// </summary>
/// <remarks>
/// <para>
/// A file that cannot be read or parsed refuses every agent request and is never rewritten, so a rule a person wrote is
/// not silently lost or lifted.
/// </para>
/// <para>
/// keypaste 1.0.0 kept no run for every agent and wrote each agent's run as the number 0 or 1. Such a file is read as the same rules:
/// 1 as that agent's own On, 0 as following Every agent, whose run such a file leaves off, so no agent may run more than it could. Its
/// seal is checked over the text as 1.0.0 rendered it, and the owner writes it again in this form once (<see cref="IAgentRules.TryRewriteEarlierForm"/>).
/// </para>
/// </remarks>
/// <param name="path">The rules, from <see cref="KeypasteHome.AgentsPath"/>.</param>
/// <param name="homeIdPath">This home's identity, from <see cref="KeypasteHome.HomeIdPath"/>.</param>
public sealed class AgentRulesFile(string path, string homeIdPath)
{
    private const string _sealTable = "seal";
    private const string _macKey = "mac";
    private const string _rulesTable = "rules";
    private const string _agentTable = "agent";
    private const string _usernameKey = "username";
    private const string _linkedHostsKey = "hosts_and_references";
    private const string _nameKey = "name";
    private const string _runKey = "run";
    private const string _on = "on";
    private const string _off = "off";
    private const string _alwaysTable = "always";
    private const string _pickTable = "pick";
    private const string _agentKey = "agent";
    private const string _itemKey = "item";
    private const string _fieldKey = "field";
    private const string _ruleKey = "rule";
    private const string _fillTable = "fill";
    private const string _pairingKey = "pairing";
    private const string _pairedKey = "paired";
    private const string _originKey = "origin";
    private const string _siteKey = "site";

    // The most [[fill]] sections an earlier keypaste wrote, each remembering a login filled on a site.
    private const int _retiredFills = 128;

    // Room for every agent, every remembered answer, each naming a field or an attachment and a name up to a request's length, and an earlier keypaste's [[fill]] sections.
    private static readonly TomlLimits _limits = TomlLimits.Policy with
    {
        Tables = AgentRules.MaximumAgents + AgentRules.MaximumRemembered + _retiredFills + 2,
        Pairs = FieldCategories.Ruled.Count + 3,
        Lines = 2048 + (_retiredFills * 6),
        Bytes = 256 * 1024,
        LineLength = 1024,
        StringLength = CredentialRequestRules.MaximumEntryLength + 128,
    };

    /// <summary>The file the rules are read from and written to.</summary>
    public string Path { get; } = path ?? throw new ArgumentNullException(nameof(path));

    /// <summary>This home's identity, which every vault's rules in the home share.</summary>
    public string HomeIdPath { get; } = homeIdPath ?? throw new ArgumentNullException(nameof(homeIdPath));

    /// <summary>A vault's rules in a home.</summary>
    /// <param name="home"><c>KEYPASTE_HOME</c>, or null for the default home.</param>
    /// <param name="vault">The vault.</param>
    /// <returns>The file.</returns>
    public static AgentRulesFile For(string? home, VaultIdentity vault) =>
        new(KeypasteHome.AgentsPath(home, vault), KeypasteHome.HomeIdPath(home));

    /// <summary>The one <c>agents.toml</c> every vault in a home shared before each vault kept its own, read only to move its rules to the vault that sealed them.</summary>
    /// <param name="home"><c>KEYPASTE_HOME</c>, or null for the default home.</param>
    /// <returns>The file.</returns>
    public static AgentRulesFile Shared(string? home) =>
        new(KeypasteHome.SharedAgentsPath(home), KeypasteHome.HomeIdPath(home));

    /// <summary>The rules the file says, unverified: what <c>keypaste agents</c> lists.</summary>
    /// <param name="rules">The rules, when the file could be read.</param>
    /// <param name="problem">Why not, otherwise empty.</param>
    /// <returns>False when the file holds what keypaste cannot read.</returns>
    public bool TryRead([NotNullWhen(true)] out AgentRules? rules, out string problem)
    {
        rules = TryReadFile(out var read, out problem) ? read.Rules : null;
        return rules is not null;
    }

    /// <summary>The rules the file says and the seal it carries.</summary>
    /// <param name="read">What it says, when the file could be read.</param>
    /// <param name="problem">Why not, otherwise empty.</param>
    /// <returns>False when the file holds what keypaste cannot read.</returns>
    public bool TryReadFile([NotNullWhen(true)] out RulesFileRead? read, out string problem)
    {
        byte[] bytes;

        try
        {
            bytes = File.ReadAllBytes(Path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            read = new RulesFileRead(AgentRules.Defaults, null, Present: false);
            problem = string.Empty;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            read = null;
            problem = $"{Path} could not be read: {ex.Message}";
            return false;
        }

        if (!Toml.TryDecode(bytes, _limits, out var text, out var error)
            || !Toml.TryParse(text, _limits, out var document, out error)
            || !TryParse(document, out var rules, out var seal, out var covered, out error))
        {
            read = null;
            problem = $"{Path}: {error}";
            return false;
        }

        read = new RulesFileRead(rules, seal, Present: true) { Covered = covered };
        problem = string.Empty;
        return true;
    }

    /// <summary>This home's identity, or null when there is none yet or it is not one keypaste wrote.</summary>
    /// <returns>The identity.</returns>
    public string? HomeId()
    {
        try
        {
            var id = File.ReadAllText(HomeIdPath).Trim();
            return id.Length == 32 && id.All(char.IsAsciiHexDigitLower) ? id : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>This home's identity, made at random and written beside the file when there is none.</summary>
    /// <param name="id">The identity, when there is one.</param>
    /// <param name="problem">Why not, otherwise empty.</param>
    /// <returns>Whether there is one.</returns>
    public bool TryEnsureHomeId([NotNullWhen(true)] out string? id, out string problem)
    {
        id = HomeId();
        problem = string.Empty;

        if (id is not null)
        {
            return true;
        }

        try
        {
            var made = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
            HomeFiles.Replace(HomeIdPath, Encoding.UTF8.GetBytes(made + "\n"));
            id = made;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = $"{HomeIdPath} could not be written: {ex.Message}";
            return false;
        }
    }

    /// <summary>The rules as the seal covers them: the file's sections, without its comments or its seal.</summary>
    /// <param name="rules">The rules.</param>
    /// <returns>The text.</returns>
    /// <exception cref="ArgumentException">An agent's name cannot be written.</exception>
    public static string Canonical(AgentRules rules)
    {
        ArgumentNullException.ThrowIfNull(rules);

        return Render(new TomlWriter(_limits), rules, numberedRuns: false).ToString();
    }

    /// <summary>Writes the rules in place of what the file holds, in one rename.</summary>
    /// <param name="rules">The rules.</param>
    /// <param name="seal">The seal the owner computed for them, or null to write them unsealed, which no owner then follows.</param>
    /// <param name="problem">Why it was not written, otherwise empty.</param>
    /// <returns>Whether the file holds them.</returns>
    /// <remarks>A file that cannot be read now is left as it is, so a hand edit part-way through is not lost.</remarks>
    public bool TryWrite(AgentRules rules, string? seal, out string problem)
    {
        ArgumentNullException.ThrowIfNull(rules);

        if (File.Exists(Path) && !TryReadFile(out _, out problem))
        {
            problem = $"{problem}; keypaste left it as it is";
            return false;
        }

        if (rules.Agents.FirstOrDefault(agent => !CanWrite(agent.Name)) is { } unwritable)
        {
            problem = $"an agent's name cannot be written: {unwritable.Name}";
            return false;
        }

        if (rules.Answers.Any(answer => !CanWrite(answer.Field)) || rules.Picks.Any(pick => !CanWrite(pick.Name) || !CanWrite(pick.Field)))
        {
            problem = "a remembered answer names a field or an item that cannot be written";
            return false;
        }

        var writer = new TomlWriter(_limits)
            .Comment(" What every AI agent gets on this computer. keypaste writes this file and seals it with a key the vault holds;")
            .Comment(" a change made anywhere else is ignored, and every value is asked about, until it is set again in keypaste.");
        Render(writer, rules, numberedRuns: false);

        if (seal is not null)
        {
            writer.BlankLine().Table(_sealTable).Text(_macKey, seal);
        }

        try
        {
            HomeFiles.Replace(Path, Encoding.UTF8.GetBytes(writer.ToString()));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = $"{Path} could not be written: {ex.Message}";
            return false;
        }

        problem = string.Empty;
        return true;
    }

    /// <summary>The rules' sections.</summary>
    /// <param name="writer">Where they go.</param>
    /// <param name="rules">The rules.</param>
    /// <param name="numberedRuns">Whether to render them as keypaste 1.0.0 did, every agent's run a number, to check a seal it wrote.</param>
    private static TomlWriter Render(TomlWriter writer, AgentRules rules, bool numberedRuns)
    {
        writer.Table(_rulesTable).Text(_usernameKey, rules.ShowsUsername ? "shown" : "hidden");

        // Written only while shown, so a file sealed before the switch existed still renders, and seals, as it did.
        if (rules.ShowsLinkedHosts)
        {
            writer.Text(_linkedHostsKey, "shown");
        }

        // Written only while on, for the same reason.
        if (rules.EveryAgentRuns)
        {
            writer.Text(_runKey, _on);
        }

        foreach (var category in FieldCategories.Ruled)
        {
            writer.Text(FieldCategories.Key(category), Word(rules.RuleFor(category)));
        }

        foreach (var agent in rules.Agents)
        {
            writer.BlankLine().Table(_agentTable).Text(_nameKey, agent.Name);

            if (numberedRuns)
            {
                writer.Number(_runKey, agent.Run == true ? 1 : 0, "1 lets it ask to run commands, each run asked");
            }
            else if (agent.Run is { } run)
            {
                writer.Text(_runKey, run ? _on : _off);
            }

            foreach (var category in FieldCategories.Ruled)
            {
                if (rules.RuleFor(agent.Name, category) is { } own)
                {
                    writer.Text(FieldCategories.Key(category), Word(own));
                }
            }
        }

        foreach (var answer in rules.Answers)
        {
            writer.BlankLine().Table(_alwaysTable).Text(_agentKey, answer.Agent).Text(_itemKey, answer.Item).Text(_fieldKey, answer.Field).Text(_ruleKey, Word(answer.Rule));
        }

        foreach (var pick in rules.Picks)
        {
            writer.BlankLine().Table(_pickTable).Text(_agentKey, pick.Agent).Text(_nameKey, pick.Name).Text(_fieldKey, pick.Field).Text(_itemKey, pick.Item);
        }

        return writer;
    }

    /// <summary>What the seal covers in a file an earlier keypaste wrote: the rules, then its <c>[[fill]]</c> sections as it rendered them.</summary>
    private static string Covered(AgentRules rules, bool numberedRuns, IReadOnlyList<(string SiteKey, string[] Texts)> fills)
    {
        var writer = Render(new TomlWriter(_limits), rules, numberedRuns);

        foreach (var (siteKey, texts) in fills)
        {
            writer.BlankLine().Table(_fillTable).Text(_pairingKey, texts[0]).Text(_pairedKey, texts[1]).Text(siteKey, texts[2]).Text(_itemKey, texts[3]);
        }

        return writer.ToString();
    }

    private static bool CanWrite(string value) => new TomlWriter(_limits).CanWrite(_nameKey, value);

    private static bool TryParse(TomlDocument document, [NotNullWhen(true)] out AgentRules? rules, out string? seal, out string covered, out string error)
    {
        rules = null;
        seal = null;
        covered = string.Empty;
        var parsed = AgentRules.Defaults;
        List<KnownAgent> agents = [];
        List<AgentCategoryRule> agentCategories = [];
        List<RememberedAnswer> answers = [];
        List<RememberedPick> picks = [];
        List<(string SiteKey, string[] Texts)> fills = [];
        var sawRules = false;
        var numberedRuns = false;

        foreach (var table in document.Tables)
        {
            switch (table.Name)
            {
                case _sealTable when seal is not null:
                    error = $"{At(table.Line)}: only one [[{_sealTable}]] section is read";
                    return false;
                case _sealTable:
                    if (table.Pairs is not [{ Key: _macKey, Value: { Kind: TomlValueKind.Text, Text: var mac } }])
                    {
                        error = $"{At(table.Line)}: [[{_sealTable}]] holds one mac";
                        return false;
                    }

                    seal = mac;
                    break;
                case _rulesTable when sawRules:
                    error = $"{At(table.Line)}: only one [[{_rulesTable}]] section is read";
                    return false;
                case _rulesTable:
                    sawRules = true;

                    if (!TryRules(table, parsed, out parsed, out error))
                    {
                        return false;
                    }

                    break;
                case _agentTable:
                    if (!TryAgent(table, out var agent, out var numbered, agentCategories, out error))
                    {
                        return false;
                    }

                    numberedRuns |= numbered;

                    agents.Add(agent);
                    break;
                case _alwaysTable:
                    if (!TryAnswer(table, out var answer, out error))
                    {
                        return false;
                    }

                    answers.Add(answer);
                    break;
                case _pickTable:
                    if (!TryPick(table, out var pick, out error))
                    {
                        return false;
                    }

                    picks.Add(pick);
                    break;
                case _fillTable:
                    if (!TryRetiredFill(table, out var fill, out error))
                    {
                        return false;
                    }

                    fills.Add(fill);
                    break;
                default:
                    error = $"{At(table.Line)}: [[{table.Name}]] is not a section keypaste reads here";
                    return false;
            }
        }

        // keypaste 1.0.0 had no run for every agent, so a file with numbered runs and one is no file it wrote.
        if (numberedRuns && parsed.EveryAgentRuns)
        {
            error = "an [[agent]] run that is a number goes with no run in [[rules]]";
            return false;
        }

        if (agents.Select(agent => agent.Name).Distinct(StringComparer.Ordinal).Count() != agents.Count)
        {
            error = "two [[agent]] sections name the same agent";
            return false;
        }

        if (answers.Count + picks.Count > AgentRules.MaximumRemembered)
        {
            error = $"keypaste reads at most {AgentRules.MaximumRemembered} [[{_alwaysTable}]] and [[{_pickTable}]] sections";
            return false;
        }

        if (answers.GroupBy(answer => (answer.Agent, answer.Item, answer.Field)).Any(same => same.Count() > 1)
            || picks.GroupBy(pick => (pick.Agent, pick.Name, pick.Field)).Any(same => same.Count() > 1))
        {
            error = "two sections remember an answer for the same agent and field";
            return false;
        }

        rules = (parsed with { Agents = agents }).Read(agentCategories, answers, picks);
        covered = Covered(rules, numberedRuns, fills);
        error = string.Empty;
        return true;
    }

    private static bool TryRules(TomlTable table, AgentRules start, out AgentRules rules, out string error)
    {
        rules = start;

        foreach (var pair in table.Pairs)
        {
            if (pair.Value.Kind != TomlValueKind.Text)
            {
                error = $"{At(pair.Line)}: {pair.Key} is a quoted word";
                return false;
            }

            if (string.Equals(pair.Key, _usernameKey, StringComparison.Ordinal))
            {
                switch (pair.Value.Text)
                {
                    case "shown":
                        rules = rules with { ShowsUsername = true };
                        continue;
                    case "hidden":
                        rules = rules with { ShowsUsername = false };
                        continue;
                    default:
                        error = $"{At(pair.Line)}: {_usernameKey} is \"shown\" or \"hidden\"";
                        return false;
                }
            }

            if (string.Equals(pair.Key, _runKey, StringComparison.Ordinal))
            {
                if (!TryOnOff(pair.Value.Text, out var everyRuns))
                {
                    error = $"{At(pair.Line)}: {_runKey} is \"{_on}\" or \"{_off}\"";
                    return false;
                }

                rules = rules with { EveryAgentRuns = everyRuns };
                continue;
            }

            if (string.Equals(pair.Key, _linkedHostsKey, StringComparison.Ordinal))
            {
                switch (pair.Value.Text)
                {
                    case "shown":
                        rules = rules with { ShowsLinkedHosts = true };
                        continue;
                    case "hidden":
                        rules = rules with { ShowsLinkedHosts = false };
                        continue;
                    default:
                        error = $"{At(pair.Line)}: {_linkedHostsKey} is \"shown\" or \"hidden\"";
                        return false;
                }
            }

            var category = FieldCategories.Ruled.FirstOrDefault(ruled => string.Equals(FieldCategories.Key(ruled), pair.Key, StringComparison.Ordinal));

            // The username is no ruled category, so it is what no key found.
            if (category == FieldCategory.Username || !TryWord(pair.Value.Text, out var rule))
            {
                error = $"{At(pair.Line)}: {pair.Key} = \"{pair.Value.Text}\" is not a rule keypaste reads; each is ask, allow or block";
                return false;
            }

            rules = rule == CategoryRule.Allow ? rules.Allowing(category, confirmed: true) : rules.With(category, rule);
        }

        error = string.Empty;
        return true;
    }

    /// <summary>An <c>[[agent]]</c> section: its name, its run, and its own rules.</summary>
    /// <param name="table">The section.</param>
    /// <param name="agent">The agent, when the section reads.</param>
    /// <param name="numbered">Whether its run is a number, as keypaste 1.0.0 wrote it: 1 its own On, 0 following Every agent, which was off.</param>
    /// <param name="agentCategories">Where its own rules are added.</param>
    /// <param name="error">Why it does not read, otherwise empty.</param>
    private static bool TryAgent(TomlTable table, [NotNullWhen(true)] out KnownAgent? agent, out bool numbered, List<AgentCategoryRule> agentCategories, out string error)
    {
        agent = null;
        numbered = false;

        if (!table.TryGet(_nameKey, out var name) || name.Value.Kind != TomlValueKind.Text || !AgentNames.IsNamed(name.Value.Text))
        {
            error = $"{At(table.Line)}: an [[agent]] section needs a name, its bridge's --client-label";
            return false;
        }

        bool? run = null;

        if (table.TryGet(_runKey, out var runs))
        {
            switch (runs.Value)
            {
                case { Kind: TomlValueKind.Number, Number: 0 or 1 }:
                    numbered = true;
                    run = runs.Value.Number == 1 ? true : null;
                    break;
                case { Kind: TomlValueKind.Text } when TryOnOff(runs.Value.Text, out var own):
                    run = own;
                    break;
                default:
                    error = $"{At(runs.Line)}: run is \"{_on}\" or \"{_off}\"";
                    return false;
            }
        }

        foreach (var pair in table.Pairs.Where(pair => pair.Key is not (_nameKey or _runKey)))
        {
            var category = FieldCategories.Ruled.FirstOrDefault(ruled => string.Equals(FieldCategories.Key(ruled), pair.Key, StringComparison.Ordinal));

            if (category == FieldCategory.Username)
            {
                error = $"{At(pair.Line)}: {pair.Key} is not a key keypaste reads in [[agent]]";
                return false;
            }

            if (pair.Value.Kind != TomlValueKind.Text || !TryWord(pair.Value.Text, out var rule))
            {
                error = $"{At(pair.Line)}: {pair.Key} is ask, allow or block";
                return false;
            }

            agentCategories.Add(new AgentCategoryRule(name.Value.Text, category, rule));
        }

        agent = new KnownAgent(name.Value.Text, run);
        error = string.Empty;
        return true;
    }

    private static bool TryAnswer(TomlTable table, [NotNullWhen(true)] out RememberedAnswer? answer, out string error)
    {
        answer = null;

        if (!TryTexts(table, [_agentKey, _itemKey, _fieldKey, _ruleKey], out var texts, out error))
        {
            return false;
        }

        if (!AgentNames.IsNamed(texts[0]) || !AgentRules.IsItem(texts[1]) || texts[2].Length == 0 || !TryWord(texts[3], out var rule) || rule == CategoryRule.Ask)
        {
            error = $"{At(table.Line)}: an [[{_alwaysTable}]] section names an agent, an item's UUID and a field, and its rule is allow or block";
            return false;
        }

        answer = new RememberedAnswer(texts[0], texts[1].ToLowerInvariant(), texts[2], rule);
        return true;
    }

    private static bool TryPick(TomlTable table, [NotNullWhen(true)] out RememberedPick? pick, out string error)
    {
        pick = null;

        if (!TryTexts(table, [_agentKey, _nameKey, _fieldKey, _itemKey], out var texts, out error))
        {
            return false;
        }

        if (!AgentNames.IsNamed(texts[0]) || texts[1].Length == 0 || texts[2].Length == 0 || !AgentRules.IsItem(texts[3]))
        {
            error = $"{At(table.Line)}: a [[{_pickTable}]] section names an agent, the name it asked for, a field and an item's UUID";
            return false;
        }

        pick = new RememberedPick(texts[0], texts[1], texts[2], texts[3].ToLowerInvariant());
        return true;
    }

    /// <summary>
    /// A <c>[[fill]]</c> section an earlier keypaste wrote to remember a login filled on a site, its site encrypted or in the clear:
    /// nothing reads it any more, and it is kept only for the seal over it, until the owner's next write leaves it out.
    /// </summary>
    private static bool TryRetiredFill(TomlTable table, out (string SiteKey, string[] Texts) fill, out string error)
    {
        fill = default;
        var siteKey = table.TryGet(_siteKey, out _) ? _siteKey : _originKey;

        if (!TryTexts(table, [_pairingKey, _pairedKey, siteKey, _itemKey], out var texts, out error))
        {
            return false;
        }

        // As the earlier keypaste read it, so the text the seal covers is the one it sealed.
        texts[3] = texts[3].ToLowerInvariant();
        fill = (siteKey, texts);
        return true;
    }

    /// <summary>A section's quoted words, exactly these keys and no other.</summary>
    private static bool TryTexts(TomlTable table, string[] keys, [NotNullWhen(true)] out string[]? texts, out string error)
    {
        texts = null;

        if (table.Pairs.Count != keys.Length || keys.Any(key => !table.TryGet(key, out var pair) || pair.Value.Kind != TomlValueKind.Text))
        {
            error = $"{At(table.Line)}: [[{table.Name}]] holds {string.Join(", ", keys)}, each a quoted word";
            return false;
        }

        texts = [.. keys.Select(key => table.TryGet(key, out var pair) ? pair.Value.Text : string.Empty)];
        error = string.Empty;
        return true;
    }

    private static string At(int line) => string.Create(CultureInfo.InvariantCulture, $"line {line}");

    private static bool TryOnOff(string word, out bool on)
    {
        on = word == _on;
        return on || word == _off;
    }

    private static string Word(CategoryRule rule) => rule switch
    {
        CategoryRule.Allow => "allow",
        CategoryRule.Block => "block",
        _ => "ask",
    };

    private static bool TryWord(string word, out CategoryRule rule)
    {
        (var known, rule) = word switch
        {
            "ask" => (true, CategoryRule.Ask),
            "allow" => (true, CategoryRule.Allow),
            "block" => (true, CategoryRule.Block),
            _ => (false, CategoryRule.Ask),
        };

        return known;
    }
}
