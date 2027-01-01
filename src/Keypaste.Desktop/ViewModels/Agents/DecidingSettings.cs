using Keypaste.Access;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>The settings that decide a request, for the page of the agent that asks, or of all agents, to open and mark: rows of Scope where it has some, or else of Access.</summary>
/// <param name="Agent">The agent, by the name its requests carry, or null for all agents.</param>
internal sealed record DecidingSettings(string? Agent)
{
    /// <summary>What decides what happens when it uses something.</summary>
    internal IReadOnlyList<AccessSetting> Access { get; init; } = [];

    /// <summary>What decides whether it can find something.</summary>
    internal IReadOnlyList<ScopeSetting> Scope { get; init; } = [];

    /// <summary>The page they are on.</summary>
    internal AgentTab Tab => Scope.Count > 0 ? AgentTab.Scope : AgentTab.Access;

    /// <summary>The settings that keep a question from going through now.</summary>
    /// <param name="agent">The agent that asks, or null for one that has no page.</param>
    /// <param name="question">The question.</param>
    /// <param name="access">What decides.</param>
    /// <param name="contents">What the vault holds.</param>
    /// <param name="now">The time.</param>
    internal static DecidingSettings Of(string? agent, AgentQuestion question, LinkedAccess access, VaultContents contents, DateTimeOffset now)
    {
        var ask = question.Ask;
        IReadOnlyList<ScopeSetting> scope = ask.SwitchesOff.Count > 0 ? [.. ask.SwitchesOff.Select(kind => new ScopeSetting(kind))]
            : ask.HiddenKeyExists ? [Hides(ask, contents)]
            : question.IsReadingOff ? [new ScopeSetting(ScopeKind.ReadValues)]
            : [];

        if (scope.Count > 0)
        {
            return new(agent) { Scope = scope };
        }

        var parts = Parts(ask).ToList();
        var asking = parts.Where(part => Answer(part, access, now) != AccessRule.Allow).ToList();
        return new(agent) { Access = [.. (asking.Count > 0 ? asking : parts).Select(part => Setting(part.Ask, part.Actions)).Distinct()] };
    }

    /// <summary>What a request gets by some settings: the strictest answer for anything it does with any of its keys.</summary>
    /// <param name="ask">The request.</param>
    /// <param name="access">What decides.</param>
    /// <param name="now">The time.</param>
    internal static AccessRule AnswerTo(AgentAsk ask, LinkedAccess access, DateTimeOffset now)
    {
        var answers = Parts(ask).Select(part => Answer(part, access, now)).ToHashSet();
        return answers.Contains(AccessRule.Block) ? AccessRule.Block : answers.SetEquals([AccessRule.Allow]) ? AccessRule.Allow : AccessRule.Ask;
    }

    // A command that can reveal what it is given is decided as reading too.
    private static IEnumerable<(AgentAsk Ask, AccessActions Actions)> Parts(AgentAsk ask) => ask.Keys.Select(key => ask with { Keys = [key] }).SelectMany(one => (IEnumerable<(AgentAsk, AccessActions)>)
    [
        (one, one.IsOverAKey ? one.Doing | AccessActions.Save : one.Doing),
        .. one is { For: AskedFor.Command, Exposure.Strictest: not CommandEffect.Uses } ? [(one with { For = AskedFor.Read }, AccessActions.Read)] : (IEnumerable<(AgentAsk, AccessActions)>)[],
    ]);

    private static AccessRule Answer((AgentAsk Ask, AccessActions Actions) part, LinkedAccess access, DateTimeOffset now) => part.Ask.Decide(access, now).Answer;

    private static AccessSetting Setting(AgentAsk ask, AccessActions actions)
    {
        var key = ask.Keys[0];
        var place = key.In ?? ask.In;
        return new(actions, new AccessPlace { Project = place?.ProjectId, Stage = place?.EnvironmentId, Item = key.Item, Field = key.Item is null ? null : key.Field }) { Kind = key.Kind.NamedOnly ? key.Kind : null };
    }

    // An item in a project is hidden by that project's tick, and any other by the switch for its kind.
    private static ScopeSetting Hides(AgentAsk ask, VaultContents contents)
    {
        var key = ask.Keys[0];
        var item = contents.Items.FirstOrDefault(each => string.Equals(each.Id, key.Item, StringComparison.OrdinalIgnoreCase));
        var project = (key.In ?? ask.In)?.ProjectId ?? (item is { Projects: [var first, ..] } ? first : null);
        return project is not null ? new(ScopeKind.Projects, project)
            : item is null ? new(ScopeKind.Everything)
            : new(AgentScopeViewModel.SwitchOf(OutsideKinds.Of(item.Kind)));
    }
}

/// <summary>One setting of what happens when an agent uses something.</summary>
/// <param name="Actions">What the request does.</param>
/// <param name="Place">Where, a project, environment, folder or item by its ID.</param>
internal sealed record AccessSetting(AccessActions Actions, AccessPlace Place)
{
    /// <summary>The kind of value, for one that is given only by naming it, such as a private key.</summary>
    internal RuledType? Kind { get; init; }
}

/// <summary>One setting of what an agent can find.</summary>
/// <param name="Kind">The switch.</param>
/// <param name="Project">The ID of the project in its list, or null for the switch itself.</param>
internal sealed record ScopeSetting(ScopeKind Kind, string? Project = null);
