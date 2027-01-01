using Keypaste.Core.Agents;
using Keypaste.Messages.Requests;

namespace Keypaste.Core.Approval;

/// <summary>What the person said of switches of a tool's Scope that are off, once it was kept or could not be.</summary>
/// <param name="Agent">The agent's name.</param>
/// <param name="Switches">The switches they keep off.</param>
/// <param name="Problem">Why the answer wasn't kept, or null.</param>
internal sealed record SwitchesKeptOff(string Agent, IReadOnlyList<ScopeKind> Switches, string? Problem);

/// <summary>What becomes of a request that needs switches that are off.</summary>
/// <param name="IsJudgedAgain">Whether what is set changed, so it is decided again from the start.</param>
/// <param name="Refusal">Why it is refused for want of an answer, or null where the refusal it had stands.</param>
internal readonly record struct OffSwitches(bool IsJudgedAgain, (AuditMethod Method, string Reason)? Refusal = null);

// Whether switches of a connected tool's Scope stay off, asked once for each. What asks is what was asked for and never what the vault holds, so neither the card nor the wait says that anything matched.
public sealed partial class ApproverHandler
{
    private readonly Lock _switchesLock = new();
    private readonly Dictionary<string, List<AskingSwitches>> _askingSwitches = new(StringComparer.Ordinal);

    /// <summary>Raised, on the thread that kept it, once the person keeps switches off.</summary>
    internal event EventHandler<SwitchesKeptOff>? SwitchesKeptOff;

    /// <summary>The switches one of which something outside projects takes, whichever kind it is.</summary>
    internal static IReadOnlyList<ScopeKind> OutsideSwitches { get; } = [.. OutsideKinds.All.Select(OutsideKinds.SwitchOf)];

    /// <summary>Which of this owner's changes to what is set is the latest.</summary>
    internal int Changes => Volatile.Read(ref _changes);

    /// <summary>Waits, within the time the agent's call has, for what the person says of the switches a request needs that are off and nobody has answered about.</summary>
    /// <param name="asker">Who asks.</param>
    /// <param name="line">The patterns its setup line gives the bridge.</param>
    /// <param name="switches">Every switch it could need, whatever the vault holds.</param>
    /// <param name="requester">Who asks, in its own words.</param>
    /// <param name="cancellationToken">Cancelled when nobody waits for the request any more; the question stays up.</param>
    internal async ValueTask<OffSwitches> PastSwitchesAsync(AskingAgent asker, IReadOnlyList<string> line, IReadOnlyList<ScopeKind> switches, Requester requester, CancellationToken cancellationToken)
    {
        if (AskingAbout(asker, line, switches, requester, out var isFirst) is not { } asking)
        {
            return default;
        }

        var late = LateAsk.Current;
        ApprovalAnswer answer;

        try
        {
            answer = late is { AgentWaits: false } ? await BesideTheCallAsync().ConfigureAwait(false)
                : await asking.Answered.WaitAsync(late?.Call.Remaining(_gate.Clock) ?? _gate.Limits.Window, _gate.Clock, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            answer = await OutlastingTheCallAsync(ApprovalAnswer.TimedOut).ConfigureAwait(false);
        }

        if (late is not null)
        {
            late.HasWaited = true;
        }

        return answer switch
        {
            ApprovalAnswer.KeptOff or ApprovalAnswer.SettingsChanged => new OffSwitches(IsJudgedAgain: true),
            // It isn't about the request, whose own refusal then stands.
            ApprovalAnswer.Denied or ApprovalAnswer.Cooldown => default,
            ApprovalAnswer.Failed => new OffSwitches(false, (AuditMethod.Failed, "the question about what this agent can find went wrong")),
            _ => new OffSwitches(false, (answer.ToAuditMethod(), Explain(answer, [CooldownOf(asker)]))),
        };

        async ValueTask<ApprovalAnswer> BesideTheCallAsync()
        {
            await Task.WhenAny(asking.Answered, asking.Left).WaitAsync(cancellationToken).ConfigureAwait(false);
            return asking.Answered.IsCompleted ? await asking.Answered.ConfigureAwait(false) : await OutlastingTheCallAsync(ApprovalAnswer.AskedOnly).ConfigureAwait(false);
        }

        // Only the request that raised the question goes on once its call has ended, so a looping agent leaves no more waiting than it has questions.
        async ValueTask<ApprovalAnswer> OutlastingTheCallAsync(ApprovalAnswer otherwise)
        {
            if (!isFirst || late is not { Finishes: true } || asking.Late.Question is not { } open)
            {
                return otherwise;
            }

            late.Leave(open);
            return await asking.Answered.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Whether values may be read into its conversation, without which finding what it reads gives it nothing.</summary>
    internal bool IsReading(AskingAgent asker, IReadOnlyList<string> line) => TryAccess(asker, line, out var sight, out _) && sight.IsReading;

    // A search is answered with what it can find now, so nobody waits for what the person says.
    private void RaiseSwitches(AgentAccess sight, IReadOnlyList<ScopeKind> switches, Requester requester)
    {
        if (MayAskAboutSwitches(sight))
        {
            AskingAbout(sight.Asker, sight.Line, switches, requester, out _);
        }
    }

    // A tool keypaste can't recognize, and one the person lets do nothing at all, never raises it; nor does one whose answer couldn't be kept.
    private bool MayAskAboutSwitches(AgentAccess sight)
    {
        return sight is { IsRecognized: true, NeedsConfirming: false, Who.Kind: AskerKind.Agent, Rules.AsksUnlessBlocked: false, Linked.MayBe.Count: 0 } && _source.KeepsRules && !IsNever(sight.Who) && !IsNever(Who.AllAgents);

        bool IsNever(Who who) => sight.Linked.SaidOf(who, new AccessPlace { Vault = sight.Linked.Vault }, null).Concat(sight.Linked.SaidOf(who, AccessPlace.Everywhere, null))
            .Any(said => said.Answer == AccessRule.Block && said.Actions.HasFlag(AgentAccessTree.Every) && said.End?.HasPassed(sight.Now) != true);
    }

    private AskingSwitches? AskingAbout(AskingAgent asker, IReadOnlyList<string> line, IReadOnlyList<ScopeKind> switches, Requester requester, out bool isFirst)
    {
        isFirst = false;

        lock (_switchesLock)
        {
            if (!TryAccess(asker, line, out var sight, out _) || !MayAskAboutSwitches(sight) || sight.Linked.OffUnanswered(sight.Who).Intersect(switches).ToList() is not { Count: > 0 } off)
            {
                return null;
            }

            var name = sight.Who.Name!;

            if (!_askingSwitches.TryGetValue(name, out var asked))
            {
                _askingSwitches.Add(name, asked = []);
            }

            // Each switch is in one question at a time, so what a second request adds is asked alone.
            List<ScopeKind> unasked = [.. off.Except(asked.SelectMany(each => each.Switches))];

            if (unasked.Count == 0)
            {
                return asked.Find(each => each.Switches.Contains(off[0]));
            }

            LateAsk late = new(LateAsk.Current?.ConnectionId ?? asker.ConnectionId, finishes: true, $"switches {string.Join(',', unasked)}", requester.Reason)
            {
                AgentWaits = false,
                Call = Deadline.Starting(_gate.Clock, _gate.Limits.Window),
            };
            TaskCompletionSource isListed = new(TaskCreationOptions.RunContinuationsAsynchronously);

            // Taken before the question is asked, since it can be left before anybody waits for that.
            var left = late.NextLeft;
            AskingSwitches asking = new(unasked, Task.Run(() => AskAboutSwitchesAsync(sight, unasked, requester, late, isListed.Task), CancellationToken.None), left, late);
            asked.Add(asking);
            isListed.SetResult();
            isFirst = true;
            return asking;
        }
    }

    private async Task<ApprovalAnswer> AskAboutSwitchesAsync(AgentAccess sight, List<ScopeKind> switches, Requester requester, LateAsk late, Task isListed)
    {
        await isListed.ConfigureAwait(false);

        // The question is nobody's request: no call is told its place in the line, and none but the vault's own end withdraws it.
        LateAsk.Current = late;
        LinePlaces.Told = null;
        var withdrawn = Waiting();
        Withdrawals.AddOwner(withdrawn);

        try
        {
            var question = Question(sight, AskedFor.SwitchOn, [], requester);
            question = question with { Ask = question.Ask with { SwitchesOff = switches }, Standing = StandingOf(sight, Stands) };
            var answer = (await _gate.AskAsync([CooldownOf(sight.Asker)], question, withdrawn, sight.Asker.Key).ConfigureAwait(false)).Answer;

            if (answer != ApprovalAnswer.KeptOff)
            {
                return answer;
            }

            var problem = Remember(rules => !_source.TryLink(rules.Sentences, out var linked, out var failure)
                ? throw new InvalidOperationException(Explain(failure))
                : rules with { Sentences = new AgentScopePage(linked, sight.Who, VaultContents.None).KeepOff(switches)(linked) });
            SwitchesKeptOff?.Invoke(this, new SwitchesKeptOff(sight.Who.Name!, switches, problem));
            return problem is null ? answer : ApprovalAnswer.Failed;
        }
        finally
        {
            lock (_switchesLock)
            {
                _askingSwitches[sight.Who.Name!].RemoveAll(each => ReferenceEquals(each.Late, late));
            }
        }

        Standing Stands(AgentAccess now)
        {
            var left = now.Linked.OffUnanswered(now.Who).Intersect(switches).Count();
            return left == switches.Count ? Standing.Asked
                : left == 0 && switches.All(each => now.Linked.IsOff(now.Who, each)) ? Standing.Refused(new LoggedAs(AuditMethod.OutOfScope, "the person keeps this off in this agent's Scope"))
                : new Standing(StandsAs.AskedOtherwise);
        }
    }

    private static string CooldownOf(AskingAgent asker) => $"switches\0{asker.Key}";

    private sealed record AskingSwitches(IReadOnlyList<ScopeKind> Switches, Task<ApprovalAnswer> Answered, Task<OpenQuestion> Left, LateAsk Late);
}
