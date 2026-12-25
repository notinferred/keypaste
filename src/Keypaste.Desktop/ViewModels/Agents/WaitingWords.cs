using Keypaste.Core.Approval;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>The words of a request that waits for the person: its line in the list, and what its card adds when opened again. Never a value.</summary>
internal static class WaitingWords
{
    internal const string Heading = "Waiting for you";

    /// <summary>What a request asks, in one line.</summary>
    /// <param name="prompt">What its card showed.</param>
    internal static string Asks(object prompt) => prompt switch
    {
        RunPrompt { Project.Length: > 0 } run => run.Profile.Length > 0 ? $"Use {run.Project} {run.Profile} keys" : $"Use {run.Project} keys",
        RunPrompt run => $"Run {run.Program[(run.Program.LastIndexOfAny(['/', '\\']) + 1)..]}",
        ApprovalPrompt value => $"Use {value.ItemTitle} {value.Field}",
        SetPrompt { Fields: [var only] } => $"Use {only.ItemTitle} {only.Field}",
        SetPrompt set => $"Use {Resources.UseText.Count(set.Fields.Count)} fields",
        SavePrompt save => $"Save {save.Field} to {save.Place}",
        SuppliedValuePrompt supplied => $"Save {supplied.Field} to {supplied.Place}",
        ValuePrompt missing => $"Enter {missing.Variable} for {missing.Place}",
        ItemChangePrompt { DeletesForGood: true } change => $"Delete {change.ItemTitle} for good",
        ItemChangePrompt { Change: Core.Requests.ItemChangeKind.MoveToTrash } change => $"Move {change.ItemTitle} to Trash",
        ItemChangePrompt change => $"Mark {change.ItemTitle} as expired",
        _ => "A request",
    };

    /// <summary>Who asks, named as the Agents page names it.</summary>
    /// <param name="prompt">What its card showed.</param>
    internal static string Who(object prompt) => (prompt switch
    {
        RunPrompt run => run.Identity,
        ApprovalPrompt value => value.Identity,
        SetPrompt set => set.Identity,
        SavePrompt save => save.Identity,
        SuppliedValuePrompt supplied => supplied.Identity,
        ValuePrompt missing => missing.Identity,
        ItemChangePrompt change => change.Identity,
        _ => null,
    })?.Agent is { } agent ? AccessStripViewModel.Shown(agent) : "An agent";

    /// <summary>What follows an allow while no agent's call waits on the card: who acts next. Empty where the card's own answers say it.</summary>
    /// <param name="prompt">What the card shows.</param>
    /// <param name="agent">The agent, as the card names it.</param>
    /// <param name="agentAsksAgain">Whether the answer waits for the agent to ask again, rather than keypaste acting on it.</param>
    internal static string Afterwards(object prompt, string agent, bool agentAsksAgain) => prompt switch
    {
        RunPrompt => $"Runs when {agent} asks again",
        _ when agentAsksAgain => $"Given when {agent} asks again",
        SavePrompt or SuppliedValuePrompt => "Saved as soon as you allow it",
        ItemChangePrompt => "Done as soon as you allow it",
        _ => string.Empty,
    };

    /// <summary>How long ago a request was asked, on its line, which lasts an hour.</summary>
    /// <param name="elapsed">The time since.</param>
    internal static string Age(TimeSpan elapsed) =>
        elapsed < TimeSpan.FromMinutes(1) ? Resources.Strings.TimeJustNow : $"{Resources.UseText.Count((int)elapsed.TotalMinutes)} min ago";

    /// <summary>When a request was asked, on its card.</summary>
    /// <param name="ago">How long ago, as "12 minutes ago".</param>
    internal static string Asked(string ago) => $"Asked {ago}";
}
