using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Clients;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>The words of a request that waits for the person: its line in the list, and what its card adds when opened again. Never a value.</summary>
internal static class WaitingWords
{
    internal const string Heading = "Waiting for you";

    /// <summary>What a request asks, in one line, with its projects, keys and programs as names.</summary>
    /// <param name="prompt">What its card showed.</param>
    internal static IReadOnlyList<Word> Asks(object prompt) => prompt switch
    {
        RunPrompt { Project.Length: > 0 } run => [new("Use "), Name(run.Project), new(run.Profile.Length > 0 ? $" {run.Profile} keys" : " keys")],
        RunPrompt run => [new("Run "), Name(run.Program[(run.Program.LastIndexOfAny(['/', '\\']) + 1)..])],
        ApprovalPrompt value => [new("Use "), Item(value.ItemTitle), new(" "), Field(value.Field)],
        SetPrompt { Fields: [var only] } => [new("Use "), Item(only.ItemTitle), new(" "), Field(only.Field)],
        SetPrompt set => [new($"Use {UseText.Count(set.Fields.Count)} fields")],
        SavePrompt save => [new("Save "), Field(save.Field), new(" to "), .. Place(save.Place, save.ForProject)],
        SuppliedValuePrompt supplied => [new("Save "), Field(supplied.Field), new(" to "), .. Place(supplied.Place, supplied.ForProject)],
        ValuePrompt missing => [new("Enter "), Field(missing.Variable), new(" for "), .. Place(missing.Place, !missing.ForField)],
        ItemChangePrompt { DeletesForGood: true } change => [new("Delete "), Item(change.ItemTitle), new(" for good")],
        ItemChangePrompt { Change: Core.Requests.ItemChangeKind.MoveToTrash } change => [new("Move "), Item(change.ItemTitle), new(" to Trash")],
        ItemChangePrompt change => [new("Mark "), Item(change.ItemTitle), new(" as expired")],
        _ => [new("A request")],
    };

    private static Word Name(string name) => new(ShownName.Of(name), IsName: true);

    private static Word Field(string field) => new(ShownName.Of(field), EnvConvention.IsEnvNamedField(field));

    // In quotation marks unless it is a key, as an item's title can read as keypaste's own words.
    private static Word Item(string title) =>
        EnvConvention.IsEnvNamedField(title) ? Name(title) : ShownName.Of(title) is ['“', ..] quoted ? new(quoted) : new($"“{ShownName.Of(title)}”");

    /// <summary>An item, or a project and its environment, the project a name.</summary>
    internal static IReadOnlyList<Word> Place(string place, bool isProject) =>
        !isProject ? [Item(place)] : place.LastIndexOf(' ', StringComparison.Ordinal) is var at and > 0 ? [Name(place[..at]), new(place[at..])] : [Name(place)];

    /// <summary>The mark of the tool that asks, or null for one keypaste doesn't know.</summary>
    /// <param name="prompt">What its card showed.</param>
    internal static string? Mark(object prompt) => Identity(prompt) is { } asker ? Marks.OfTool(McpClientCatalog.Find(asker.Agent)?.Id) : null;

    /// <summary>Who asks, named as the Agents page names it.</summary>
    /// <param name="prompt">What its card showed.</param>
    internal static string Who(object prompt) => Identity(prompt) is { } asker ? AccessStripViewModel.Shown(asker.Agent) : "An agent";

    private static RequesterIdentity? Identity(object prompt) => prompt switch
    {
        RunPrompt run => run.Identity,
        ApprovalPrompt value => value.Identity,
        SetPrompt set => set.Identity,
        SavePrompt save => save.Identity,
        SuppliedValuePrompt supplied => supplied.Identity,
        ValuePrompt missing => missing.Identity,
        ItemChangePrompt change => change.Identity,
        _ => null,
    };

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
        elapsed < TimeSpan.FromMinutes(1) ? Strings.TimeJustNow : $"{UseText.Count((int)elapsed.TotalMinutes)} min ago";

    /// <summary>When a request was asked, on its card.</summary>
    /// <param name="ago">How long ago, as "12 minutes ago".</param>
    internal static string Asked(string ago) => $"Asked {ago}";
}
