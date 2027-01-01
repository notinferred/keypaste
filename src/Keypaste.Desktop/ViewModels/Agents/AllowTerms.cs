using Keypaste.Access;
using Keypaste.Core.Agents;
using Keypaste.Desktop.Resources;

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

    /// <summary>Which program the agent's settings are for, or null for all agents.</summary>
    internal AgentStanding? Standing => standing;

    private bool EndsWithItsRun => standing?.EndsWithItsRun == true;

    private string? RunOf => EndsWithItsRun ? _tool : null;

    /// <summary>Why it can't be set now, and what to do first, or null while it can.</summary>
    internal string? WhyNot => standing switch
    {
        null or { CanAllow: true } => null,
        { CanBeAnyProgram: true, Confirmed: not AgentConfirmation.No } => $"{Reason(standing)} {Strings.OrLetAnyProgram}",
        _ => Reason(standing),
    };

    /// <summary>How long it lasts as it is first given: until the person changes it, or for a tool nobody can check until it quits.</summary>
    internal string LastsAtFirst => RunOf is { } tool ? UseText.Until(SettingWords.Until(null, default, tool)) : Strings.UntilYouChangeIt;

    /// <summary>When a row's answer ends, after it.</summary>
    /// <param name="row">The row.</param>
    /// <param name="now">The time, whose offset is the person's.</param>
    internal string EndWords(AccessNode row, DateTimeOffset now) => Lasts(row.End) && row.EndsWithRunOf is null && row.Answers.Contains(AccessRule.Allow) && row.Source != AccessSource.Default
        ? Strings.UntilYouChangeItAfterAnAnswer : row.EndWords(now, RunOf);

    /// <summary>When an end comes, after an answer.</summary>
    /// <param name="end">The end, or null for none.</param>
    /// <param name="now">The time, whose offset is the person's.</param>
    internal string EndWords(AccessEnd? end, DateTimeOffset now) => Lasts(end) ? Strings.UntilYouChangeItAfterAnAnswer : SettingWords.EndWords(end, now, RunOf);

    /// <summary>Whether an answer with this end stays until the person changes it.</summary>
    /// <param name="end">The end, or null for none.</param>
    internal bool Lasts(AccessEnd? end) => end is null && RunOf is null;

    /// <summary>The ends it can have, as a menu offers them.</summary>
    /// <param name="now">The time, whose offset is the person's.</param>
    internal IEnumerable<(AccessEnd? End, string Words)> Ends(DateTimeOffset now) =>
        EndsFrom(now).Select(end => (end, Lasts(end) ? Strings.UntilYouChangeIt : UseText.Until(SettingWords.Until(end, now, RunOf))));

    /// <summary>The lines of a menu where Without asking can't be chosen: itself, and why.</summary>
    /// <param name="why">Why.</param>
    /// <param name="isChosen">Whether it is what holds once the person can say so.</param>
    internal static IEnumerable<AgentSettingChoice> Blocked(string why, bool isChosen) =>
        [new AgentSettingChoice(SettingWords.Answer(AccessRule.Allow), isChosen, null) { Signs = AnswerSigns.Of([AccessRule.Allow]), Off = why }, AgentSettingChoice.Why(why)];

    // At the lock, at the next 18:00 that is an hour away, or never by itself.
    private static IReadOnlyList<AccessEnd?> EndsFrom(DateTimeOffset now)
    {
        DateTimeOffset six = new(now.Date.AddHours(18), now.Offset);
        return [AccessEnd.AtLock, AccessEnd.At(now.AddHours(1) <= six ? six : six.AddDays(1)), null];
    }

    private string Reason(AgentStanding held) => held switch
    {
        { Confirmed: AgentConfirmation.No } => Strings.FirstConnectItAgain,
        { Allows: AllowHolds.NotConfirmed } => UseText.SayFirstIfStillYours(_tool),
        { Allows: AllowHolds.SeveralConnected, Connected: < 2 } => Strings.AnotherRunHoldsWhatYouAllowed,
        { Allows: AllowHolds.SeveralConnected } => Strings.QuitAllButOne,
        { Connected: > 0 } => UseText.CantTellWhich(_tool),
        _ => UseText.StartFirst(_tool),
    };
}
