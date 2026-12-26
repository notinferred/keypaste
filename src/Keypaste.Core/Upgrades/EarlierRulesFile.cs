using System.Diagnostics.CodeAnalysis;
using Keypaste.Core.Agents;
using Keypaste.Infrastructure;

namespace Keypaste.Core.Upgrades;

/// <summary>
/// The rules file keypaste 1.0.2 or earlier wrote, which carries no format version: read whole or not at all, with the text its seal covers as
/// that keypaste rendered it. Its rules become sentences (<see cref="AccessConversion"/>), and the owner writes the file again in the current form once.
/// </summary>
/// <remarks>
/// keypaste 1.0.0 kept no run for every agent and wrote each agent's run as the number 0 or 1: 1 as that agent's own On, 0 as following Every
/// agent, whose run such a file leaves off. It also kept each login a browser filled on a site, in <c>[[fill]]</c>, which nothing reads now.
/// </remarks>
internal static class EarlierRulesFile
{
    /// <summary>The most remembered answers and picks such a file holds, together.</summary>
    internal const int MaximumRemembered = 128;

    /// <summary>The most <c>[[fill]]</c> sections such a file holds.</summary>
    internal const int MaximumFills = 128;

    private const string _rulesTable = "rules";
    private const string _agentTable = "agent";
    private const string _alwaysTable = "always";
    private const string _pickTable = "pick";
    private const string _fillTable = "fill";
    private const string _usernameKey = "username";
    private const string _hostsKey = "hosts_and_references";
    private const string _runKey = "run";
    private const string _nameKey = "name";
    private const string _agentKey = "agent";
    private const string _itemKey = "item";
    private const string _fieldKey = "field";
    private const string _ruleKey = "rule";
    private const string _pairingKey = "pairing";
    private const string _pairedKey = "paired";
    private const string _originKey = "origin";
    private const string _siteKey = "site";
    private const string _numberedRunComment = "1 lets it ask to run commands, each run asked";

    // The category keys, in the order those builds wrote them and EarlierCategory lists them.
    private static readonly string[] _categoryKeys = ["password", "custom", "variable", "card", "identity", "totp", "notes", "attachment"];

    /// <summary>Reads such a file's sections, its seal apart.</summary>
    /// <param name="document">The file.</param>
    /// <param name="limits">What a rules file may hold.</param>
    /// <param name="rules">What it says, when it reads.</param>
    /// <param name="covered">The text its seal covers.</param>
    /// <param name="error">Why it does not read, otherwise empty.</param>
    /// <returns>Whether it reads.</returns>
    internal static bool TryParse(TomlDocument document, TomlLimits limits, [NotNullWhen(true)] out EarlierRules? rules, out string covered, out string error)
    {
        rules = null;
        covered = string.Empty;
        Written written = new();
        var sawRules = false;

        foreach (var table in document.Tables)
        {
            switch (table.Name)
            {
                case AgentRulesFile.SealTable:
                    continue;
                case _rulesTable when sawRules:
                    error = $"{AgentRulesFile.At(table.Line)}: only one [[{_rulesTable}]] section is read";
                    return false;
                case _rulesTable:
                    sawRules = true;

                    if (!TryRules(table, written, out error))
                    {
                        return false;
                    }

                    continue;
                case _agentTable:
                    if (!TryAgent(table, written, out error))
                    {
                        return false;
                    }

                    continue;
                case _alwaysTable:
                    if (!TryTexts(table, [_agentKey, _itemKey, _fieldKey, _ruleKey], out var answer, out error))
                    {
                        return false;
                    }

                    if (!AgentNames.IsNamed(answer[0]) || !AgentRules.IsItem(answer[1]) || answer[2].Length == 0 || !TryWord(answer[3], out var rule) || rule == AccessRule.Ask)
                    {
                        error = $"{AgentRulesFile.At(table.Line)}: an [[{_alwaysTable}]] section names an agent, an item's UUID and a field, and its rule is allow or block";
                        return false;
                    }

                    written.Answers.Add(new EarlierAnswer(answer[0], answer[1].ToLowerInvariant(), RequestSubject.Parse(answer[2]), rule));
                    continue;
                case _pickTable:
                    if (!TryTexts(table, [_agentKey, _nameKey, _fieldKey, _itemKey], out var pick, out error))
                    {
                        return false;
                    }

                    if (!AgentNames.IsNamed(pick[0]) || pick[1].Length == 0 || pick[2].Length == 0 || !AgentRules.IsItem(pick[3]))
                    {
                        error = $"{AgentRulesFile.At(table.Line)}: a [[{_pickTable}]] section names an agent, the name it asked for, a field and an item's UUID";
                        return false;
                    }

                    written.Picks.Add((pick[0], pick[1], pick[2], pick[3].ToLowerInvariant()));
                    continue;
                case _fillTable:
                    var siteKey = table.TryGet(_siteKey, out _) ? _siteKey : _originKey;

                    if (!TryTexts(table, [_pairingKey, _pairedKey, siteKey, _itemKey], out var fill, out error))
                    {
                        return false;
                    }

                    written.Fills.Add((siteKey, fill));
                    continue;
                default:
                    error = $"{AgentRulesFile.At(table.Line)}: [[{table.Name}]] is not a section keypaste reads here";
                    return false;
            }
        }

        // keypaste 1.0.0 had no run for every agent, so a file with numbered runs and one is no file it wrote.
        if (written.HasNumberedRuns && written.EveryRun)
        {
            error = "an [[agent]] run that is a number goes with no run in [[rules]]";
            return false;
        }

        if (written.Agents.Select(agent => agent.Name).Distinct(StringComparer.Ordinal).Count() != written.Agents.Count)
        {
            error = "two [[agent]] sections name the same agent";
            return false;
        }

        if (written.Answers.Count + written.Picks.Count > MaximumRemembered)
        {
            error = $"keypaste reads at most {MaximumRemembered} [[{_alwaysTable}]] and [[{_pickTable}]] sections";
            return false;
        }

        if (written.Answers.GroupBy(answer => (answer.Agent, answer.Item, answer.Field)).Any(same => same.Count() > 1)
            || written.Picks.GroupBy(pick => (pick.Agent, pick.Name, pick.Field)).Any(same => same.Count() > 1))
        {
            error = "two sections remember an answer for the same agent and field";
            return false;
        }

        rules = new EarlierRules(
            [
                .. written.Rules.Where(rule => rule.Key != _usernameKey).Select(rule => new EarlierRule(null, CategoryOf(rule.Key), Ruled(rule.Text))),
                .. written.Agents.SelectMany(agent => agent.Rules.Select(rule => new EarlierRule(agent.Name, CategoryOf(rule.Key), Ruled(rule.Text)))),
            ],
            [.. written.Agents.Select(agent => new EarlierRun(agent.Name, agent.Run))],
            written.Answers)
        {
            Reset = written.Rules.Concat(written.Agents.SelectMany(agent => agent.Rules)).Count(rule => rule.Text is "allow" or "shown")
                + written.Answers.Count(answer => answer.Rule == AccessRule.Allow) + written.Picks.Count,
        };
        covered = Render(new TomlWriter(limits), written);
        error = string.Empty;
        return true;

        static AccessRule Ruled(string word) => TryWord(word, out var rule) ? rule : throw new ArgumentException($"{word} is no rule", nameof(word));
    }

    private static bool TryRules(TomlTable table, Written written, out string error)
    {
        foreach (var pair in table.Pairs)
        {
            if (pair.Value.Kind != TomlValueKind.Text)
            {
                error = $"{AgentRulesFile.At(pair.Line)}: {pair.Key} is a quoted word";
                return false;
            }

            var text = pair.Value.Text;

            switch (pair.Key)
            {
                case _runKey when TryOnOff(text, out var run):
                    written.EveryRun = run;
                    continue;
                case _runKey:
                    error = $"{AgentRulesFile.At(pair.Line)}: {_runKey} is \"on\" or \"off\"";
                    return false;
                case _hostsKey when text is "shown" or "hidden":
                    written.ShowsHosts = text == "shown";
                    continue;
                case _hostsKey:
                    error = $"{AgentRulesFile.At(pair.Line)}: {_hostsKey} is \"shown\" or \"hidden\"";
                    return false;
                case _usernameKey when text is "shown" or "hidden":
                case var key when _categoryKeys.Contains(key, StringComparer.Ordinal) && TryWord(text, out _):
                    written.Rules.Add((pair.Key, text));
                    continue;
                default:
                    error = $"{AgentRulesFile.At(pair.Line)}: {pair.Key} = \"{text}\" is not a rule keypaste reads";
                    return false;
            }
        }

        error = string.Empty;
        return true;
    }

    private static bool TryAgent(TomlTable table, Written written, out string error)
    {
        if (!AgentRulesFile.TryName(table, out var name, out error))
        {
            return false;
        }

        bool? run = null;
        List<(string Key, string Text)> rules = [];

        foreach (var pair in table.Pairs.Where(pair => pair.Key != _nameKey))
        {
            switch (pair.Value)
            {
                case { Kind: TomlValueKind.Number, Number: 0 or 1 } when pair.Key == _runKey:
                    written.HasNumberedRuns = true;
                    run = pair.Value.Number == 1 ? true : null;
                    continue;
                case { Kind: TomlValueKind.Text } when pair.Key == _runKey && TryOnOff(pair.Value.Text, out var own):
                    run = own;
                    continue;
                case { Kind: TomlValueKind.Text } when _categoryKeys.Contains(pair.Key, StringComparer.Ordinal) && TryWord(pair.Value.Text, out _):
                    rules.Add((pair.Key, pair.Value.Text));
                    continue;
                default:
                    error = $"{AgentRulesFile.At(pair.Line)}: {pair.Key} is not a rule keypaste reads in [[{_agentTable}]]";
                    return false;
            }
        }

        written.Agents.Add((name, run, rules));
        return true;
    }

    /// <summary>The file without its seal, as the keypaste that wrote it rendered it, so a seal over it is checked.</summary>
    private static string Render(TomlWriter writer, Written written)
    {
        writer.Table(_rulesTable);

        // The usernames came first and the categories after the switches, each switch only while on.
        foreach (var (key, text) in written.Rules.Where(rule => rule.Key == _usernameKey))
        {
            writer.Text(key, text);
        }

        if (written.ShowsHosts)
        {
            writer.Text(_hostsKey, "shown");
        }

        if (written.EveryRun)
        {
            writer.Text(_runKey, "on");
        }

        foreach (var (key, text) in written.Rules.Where(rule => rule.Key != _usernameKey))
        {
            writer.Text(key, text);
        }

        foreach (var (name, run, rules) in written.Agents)
        {
            writer.BlankLine().Table(_agentTable).Text(_nameKey, name);

            if (written.HasNumberedRuns)
            {
                writer.Number(_runKey, run == true ? 1 : 0, _numberedRunComment);
            }
            else if (run is { } own)
            {
                writer.Text(_runKey, own ? "on" : "off");
            }

            foreach (var (key, text) in rules)
            {
                writer.Text(key, text);
            }
        }

        foreach (var answer in written.Answers)
        {
            writer.BlankLine().Table(_alwaysTable).Text(_agentKey, answer.Agent).Text(_itemKey, answer.Item).Text(_fieldKey, answer.Field.Key).Text(_ruleKey, answer.Rule == AccessRule.Allow ? "allow" : "block");
        }

        foreach (var (agent, name, field, item) in written.Picks)
        {
            writer.BlankLine().Table(_pickTable).Text(_agentKey, agent).Text(_nameKey, name).Text(_fieldKey, field).Text(_itemKey, item);
        }

        foreach (var (siteKey, texts) in written.Fills)
        {
            writer.BlankLine().Table(_fillTable).Text(_pairingKey, texts[0]).Text(_pairedKey, texts[1]).Text(siteKey, texts[2]).Text(_itemKey, texts[3].ToLowerInvariant());
        }

        return writer.ToString();
    }

    private static EarlierCategory CategoryOf(string key) => (EarlierCategory)Array.IndexOf(_categoryKeys, key);

    /// <summary>A section's quoted words, exactly these keys and no other.</summary>
    private static bool TryTexts(TomlTable table, string[] keys, [NotNullWhen(true)] out string[]? texts, out string error)
    {
        texts = null;

        if (table.Pairs.Count != keys.Length || keys.Any(key => !table.TryGet(key, out var pair) || pair.Value.Kind != TomlValueKind.Text))
        {
            error = $"{AgentRulesFile.At(table.Line)}: [[{table.Name}]] holds {string.Join(", ", keys)}, each a quoted word";
            return false;
        }

        texts = [.. keys.Select(key => table.TryGet(key, out var pair) ? pair.Value.Text : string.Empty)];
        error = string.Empty;
        return true;
    }

    private static bool TryOnOff(string word, out bool on)
    {
        on = word == "on";
        return on || word == "off";
    }

    private static bool TryWord(string word, out AccessRule rule)
    {
        (var known, rule) = word switch
        {
            "ask" => (true, AccessRule.Ask),
            "allow" => (true, AccessRule.Allow),
            "block" => (true, AccessRule.Block),
            _ => (false, AccessRule.Ask),
        };

        return known;
    }

    /// <summary>What the file holds, in its order.</summary>
    private sealed class Written
    {
        public bool ShowsHosts { get; set; }

        public bool EveryRun { get; set; }

        public bool HasNumberedRuns { get; set; }

        public List<(string Key, string Text)> Rules { get; } = [];

        public List<(string Name, bool? Run, List<(string Key, string Text)> Rules)> Agents { get; } = [];

        public List<EarlierAnswer> Answers { get; } = [];

        public List<(string Agent, string Name, string Field, string Item)> Picks { get; } = [];

        public List<(string SiteKey, string[] Texts)> Fills { get; } = [];
    }
}
