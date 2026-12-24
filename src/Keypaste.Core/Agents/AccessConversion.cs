namespace Keypaste.Core.Agents;

/// <summary>Writes today's rules as sentences that give the same answers.</summary>
/// <remarks>
/// <para>Today an agent's rule beats a project's, which beats a type's, by weight. Sentences go by what each one says, so where two rules
/// overlap and the sentences alone would answer otherwise, the answer that won is written for the overlap.</para>
/// <para>One answer changes, and only to a stricter one: for an item in two projects whose rules disagree, today the weightier or
/// earlier-written rule wins, and sentences take the strictest.</para>
/// <para>What is not a rule stays with whoever asks: the every-time question for a value the person typed for an agent, the stricter of a
/// field's type and the type recorded for it, and remembered picks.</para>
/// </remarks>
public static class AccessConversion
{
    private static readonly bool[] _outsideThenIn = [false, true];

    /// <summary>The sentences for one vault's rules.</summary>
    /// <param name="rules">The rules, as this vault reads them.</param>
    /// <param name="vault">The vault's key, which its own rules are written for.</param>
    /// <returns>The sentences, with the defaults the rules started from.</returns>
    public static AccessSentences Convert(AgentRules rules, string vault)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentException.ThrowIfNullOrEmpty(vault);

        List<AccessSentence> written = [];
        var converted = new AccessSentences(written, Defaults());
        var elsewhere = rules.Read([.. rules.Rules.Where(rule => !rule.ThisVault)], rules.Records, rules.RecordsFull, rules.Answers, rules.Picks);
        var stranger = Stranger(rules);

        // An item can be in several projects, so once two have rules, each one's answer is written for the strictest to be found.
        var overlaps = rules.Rules.Select(rule => rule.Project).OfType<string>().Distinct(StringComparer.Ordinal).Skip(1).Any();

        // A scope is reached after every wider one, so each sentence written is one the wider ones got wrong.
        foreach (var scope in Scopes(rules, vault).OrderBy(scope => scope.Parts))
        {
            if (rules.Rules.FirstOrDefault(rule => scope.Is(rule)) is { } every && !scope.Production)
            {
                written.Add(new AccessSentence(scope.Agent, AccessActions.Read, scope.Place, null, every.Rule));

                if (every.Rule == AccessRule.Block)
                {
                    written.Add(new AccessSentence(scope.Agent, AccessActions.Commands, scope.Place, null, AccessRule.Block));
                }
            }

            foreach (var kind in RuledType.All)
            {
                var today = (scope.Vault is null ? elsewhere : rules).ForTarget(kind, scope.Agent, scope.Project is null ? [] : [scope.Project]).Rule;
                var always = overlaps && scope.Project is not null;
                Correct(converted, written, scope, stranger, always, AccessActions.Read, kind, scope.Production && today == AccessRule.Allow ? AccessRule.Ask : today);
                Correct(converted, written, scope, stranger, always, AccessActions.Commands, kind, today != AccessRule.Block && Runs(rules, scope.Agent) ? AccessRule.Ask : AccessRule.Block);
            }
        }

        foreach (var answer in rules.Answers)
        {
            var place = new AccessPlace { Item = answer.Item, Field = answer.Field };
            written.Add(new AccessSentence(answer.Agent, AccessActions.Read, place, null, answer.Rule));

            // An answer for the word totp is about the current code, and a command is given a field of that name.
            if (answer.Field.IsAttachment || CredentialFields.IsStandard(answer.Field.Name) || !CredentialFields.IsRequestWord(answer.Field.Name))
            {
                written.Add(new AccessSentence(answer.Agent, AccessActions.Commands, place, null, answer.Rule == AccessRule.Allow && Runs(rules, answer.Agent) ? AccessRule.Ask : AccessRule.Block));
            }

            if (answer.Rule == AccessRule.Allow)
            {
                written.Add(new AccessSentence(answer.Agent, AccessActions.Read, place with { Production = true }, null, AccessRule.Ask));
            }
        }

        return converted;
    }

    private static List<AccessSentence> Defaults() =>
    [
        .. RuledType.All.SelectMany(kind => new[]
        {
            new AccessSentence(null, AccessActions.Read, AccessPlace.Everywhere, kind, kind.Default),
            new AccessSentence(null, AccessActions.Commands, AccessPlace.Everywhere, kind, kind.Default == AccessRule.Block ? AccessRule.Block : AccessRule.Ask),
        }),
        .. RuledType.All
            .Where(kind => kind.Default == AccessRule.Allow)
            .Select(kind => new AccessSentence(null, AccessActions.Read, new AccessPlace { Production = true }, kind, AccessRule.Ask)),
    ];

    private static void Correct(AccessSentences converted, List<AccessSentence> written, Scope scope, string stranger, bool always, AccessActions action, RuledType kind, AccessRule today)
    {
        if (always || converted.Decide(scope.Request(stranger, action, kind)) != today)
        {
            written.Add(new AccessSentence(scope.Agent, action, scope.Place, kind, today));
        }
    }

    /// <summary>A name no rule or agent has, so a request under it is answered as all agents are.</summary>
    private static string Stranger(AgentRules rules)
    {
        var name = "another-agent";

        while (rules.Agents.Any(agent => agent.Name == name) || rules.Rules.Any(rule => rule.Agent == name))
        {
            name += "-";
        }

        return name;
    }

    private static bool Runs(AgentRules rules, string? agent) => agent is null ? rules.EveryAgentRuns : rules.Runs(agent);

    private static IEnumerable<Scope> Scopes(AgentRules rules, string vault)
    {
        IEnumerable<string?> agents = [null, .. rules.Rules.Select(rule => rule.Agent).Concat(rules.Agents.Where(agent => agent.Run is not null).Select(agent => agent.Name)).OfType<string>().Distinct(StringComparer.Ordinal)];
        IEnumerable<string?> projects = [null, .. rules.Rules.Select(rule => rule.Project).OfType<string>().Distinct(StringComparer.Ordinal)];
        IEnumerable<string?> vaults = rules.Rules.Any(rule => rule.ThisVault) ? [null, vault] : [null];

        return from agent in agents
               from project in projects
               from inVault in vaults
               from production in _outsideThenIn
               select new Scope(agent, inVault, project, production);
    }

    private sealed record Scope(string? Agent, string? Vault, string? Project, bool Production)
    {
        // No vault, project, stage or item is named this, so only a sentence that names none of them covers a request made with one.
        private const string _other = "\0other";

        internal int Parts => (Agent is null ? 0 : 1) + (Vault is null ? 0 : 1) + (Project is null ? 0 : 1) + (Production ? 1 : 0);

        internal AccessPlace Place => new() { Vault = Vault, Project = Project, Production = Production };

        internal bool Is(TypeRule rule) => rule.Type is null
            && string.Equals(rule.Agent, Agent, StringComparison.Ordinal)
            && string.Equals(rule.Project, Project, StringComparison.Ordinal)
            && rule.ThisVault == Vault is not null;

        internal AccessRequest Request(string stranger, AccessActions action, RuledType kind) =>
            new(Agent ?? stranger, action, Vault ?? _other, _other, _other, kind, Production || Project is not null ? [new KeyStage(Project ?? _other, _other, Production)] : []);
    }
}
