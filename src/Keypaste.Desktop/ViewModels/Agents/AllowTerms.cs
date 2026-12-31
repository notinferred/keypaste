using Keypaste.Core.Agents;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels.Cards;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>What Without asking comes to on an agent's page now: why it can't be set, and when it ends.</summary>
/// <param name="standing">Which program the agent's settings are for, or null for all agents.</param>
/// <param name="title">What the agent is called.</param>
internal sealed class AllowTerms(AgentStanding? standing, string title)
{
    private const int _nameLength = 24;

    /// <summary>All agents' terms, which wait for no program.</summary>
    internal static AllowTerms OfAllAgents { get; } = new(null, string.Empty);

    private readonly string _tool = ShownName.Of(title, _nameLength);

    /// <summary>The terms of a tool about to be connected, which holds what it is allowed for one run where nobody can check who made it.</summary>
    /// <param name="agent">The tool's name.</param>
    /// <param name="title">What it is called.</param>
    /// <param name="isChecked">Whether its maker can be checked here.</param>
    internal static AllowTerms OfNew(string agent, string title, bool isChecked) =>
        new(isChecked ? null : new AgentStanding(agent, AgentConfirmation.Yes, AllowHolds.NotConnected), title);

    // One the person wasn't asked about is tied to a run by their yes where nobody can check it.
    private bool EndsWithItsRun => standing is { Maker: null, IsAnyProgram: false } && (standing.CanBeAnyProgram || standing.Confirmed == AgentConfirmation.Yes);

    private string? RunOf => EndsWithItsRun ? _tool : null;

    /// <summary>Why it can't be set now, and what to do first, or null while it can.</summary>
    internal string? WhyNot => standing switch
    {
        null or { CanAllow: true } => null,
        { CanBeAnyProgram: true, Confirmed: not AgentConfirmation.No } => $"{Reason(standing)} {Strings.OrLetAnyProgram}",
        _ => Reason(standing),
    };

    /// <summary>The end it is given first: the lock, or for a tool nobody can check none but its run's own.</summary>
    internal AccessEnd? FirstEnd => EndsWithItsRun ? null : AccessEnd.AtLock;

    /// <summary>When a row's answer ends, after it.</summary>
    /// <param name="row">The row.</param>
    /// <param name="now">The time, whose offset is the person's.</param>
    internal string EndWords(AccessRow row, DateTimeOffset now) => row.EndWords(now, RunOf);

    /// <summary>When an end comes, after an answer.</summary>
    /// <param name="end">The end, or null for none.</param>
    /// <param name="now">The time, whose offset is the person's.</param>
    internal string EndWords(AccessEnd? end, DateTimeOffset now) => AccessRow.EndWords(end, now, RunOf);

    /// <summary>The ends it can have, as a menu offers them.</summary>
    /// <param name="now">The time, whose offset is the person's.</param>
    internal IEnumerable<(AccessEnd? End, string Words)> Ends(DateTimeOffset now) =>
        AgentCardViewModel.Ends(now).Select(end => (end, UseText.Until(SettingWords.Until(end, now, RunOf))));

    /// <summary>The lines of a menu where Without asking can't be chosen: itself, and why.</summary>
    /// <param name="why">Why.</param>
    /// <param name="isChosen">Whether it is what holds once the person can say so.</param>
    internal static IEnumerable<AgentSettingChoice> Blocked(string why, bool isChosen) =>
        [new AgentSettingChoice(SettingWords.Answer(AccessRule.Allow), isChosen, null) { Signs = AnswerSigns.Of([AccessRule.Allow]), Off = why }, AgentSettingChoice.Why(why)];

    private string Reason(AgentStanding held) => held switch
    {
        { Confirmed: AgentConfirmation.No } => Strings.FirstConnectItAgain,
        { Allows: AllowHolds.NotConfirmed } => UseText.SayFirstIfStillYours(_tool),
        { Allows: AllowHolds.SeveralConnected, Connected: < 2 } => Strings.AnotherRunHoldsWhatYouAllowed,
        { Allows: AllowHolds.SeveralConnected } => UseText.QuitAllButOne(held.Connected),
        { Connected: > 0 } => UseText.CantTellWhich(_tool),
        _ => UseText.StartFirst(_tool),
    };
}
