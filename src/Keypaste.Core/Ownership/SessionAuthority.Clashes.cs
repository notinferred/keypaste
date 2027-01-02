using System.Collections.Concurrent;
using System.Globalization;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Messages.Requests;

namespace Keypaste.Core.Ownership;

// A run whose set has a variable on two items with different values: the person picks which one the run uses.
public sealed partial class SessionAuthority
{
    private readonly ConcurrentDictionary<string, RunPicks> _runPicks = new(StringComparer.Ordinal);

    /// <summary>What the person picked for one run, kept while its agent repeats it, so no repeat shows the pick again.</summary>
    private sealed class RunPicks(SessionLifetime lifetime, Deadline until)
    {
        private volatile (EnvClash Clash, EnvHolder Holder)[] _picks = [];

        /// <summary>The reason of the run that was made with these picks, or null while none was.</summary>
        internal string? MadeFor { get; set; }

        internal bool IsFor(SessionLifetime asked, TimeProvider clock) => ReferenceEquals(lifetime, asked) && !until.HasExpired(clock);

        internal void Add(EnvClash clash, EnvHolder holder) => _picks = [.. _picks, (clash, holder)];

        // The very items the person picked between, so one that joined since is asked about.
        internal EnvHolder? For(EnvClash clash) =>
            Array.Find(_picks, pick => (pick.Clash.Project, pick.Clash.Stage, pick.Clash.Key) == (clash.Project, clash.Stage, clash.Key) && pick.Clash.Holders.SequenceEqual(clash.Holders)).Holder;
    }

    private static string? RunOf(LateAsk? late) => late is null ? null : $"{late.Window}\0{late.Request}";

    private RunPicks PicksOf(SessionLifetime lifetime)
    {
        foreach (var (run, picks) in _runPicks)
        {
            if (!picks.IsFor(lifetime, _clock))
            {
                _runPicks.TryRemove(KeyValuePair.Create(run, picks));
            }
        }

        RunPicks fresh = new(lifetime, Deadline.Starting(_clock, _environments?.Gate.Limits.KeptFor ?? TimeSpan.Zero));

        // A run made with them was for its own reason, so another reason is another pick.
        return LateAsk.Current is { } late && RunOf(late) is { } asked
            ? _runPicks.AddOrUpdate(asked, fresh, (_, kept) => kept.MadeFor is { } made && made != late.Asked ? fresh : kept)
            : fresh;
    }

    // A repeat of a run the person decided, or has yet to, finds its picks. One that needed no card of its own asks anew.
    private void EndPicks(RunReply run)
    {
        if (RunOf(LateAsk.Current) is not { } asked)
        {
            return;
        }

        if (run.Method is not (AuditMethod.TimedOut or AuditMethod.VaultChanged or AuditMethod.Prompt or AuditMethod.Cooldown or AuditMethod.Repeated))
        {
            _runPicks.TryRemove(asked, out _);
        }
        else if (run.Set.Outcome == EnvOutcome.Resolved && _runPicks.TryGetValue(asked, out var picks))
        {
            picks.MadeFor = LateAsk.Current!.Asked;
        }
    }

    private static string NameOf(EnvClash clash) => KpReferences.For(clash.Project, clash.Stage, clash.Key);

    private static string PickOf(EnvClash clash, EnvHolder holder) =>
        AccessSentence.PickOf(NameOf(clash), clash.Holders.Select(each => each.Item), $"{holder.Item}#{holder.Source.Field}");

    // The holder an allow an earlier version kept with its pick goes on settling, as long as it still decides that very item.
    private EnvHolder? AlwaysPicked(AgentAccess access, EnvClash clash, AskedPlace? place) =>
        clash.Holders.Where(holder => DecideHolder(access, holder.Source, place) is { Rule: AccessRule.Allow, Said: AccessSentence said } && said.Picks.Contains(PickOf(clash, holder), StringComparer.Ordinal)).ToList() is [var one] ? one : null;

    private DecidedRule DecideHolder(AgentAccess access, EnvSource source, AskedPlace? place) =>
        RequestSubject.Parse(source.Field) is { IsAttachment: true } file ? _inner.Decide(access, AskedFor.Command, source.HeldBy, file, place) : _inner.DecideVariable(access, AskedFor.Command, source.HeldBy, source.Field, place);

    /// <summary>
    /// Asks the person, for each variable a set has on two items with different values, which item answers for it, one at a time, its line
    /// written before it counts. Their pick settles it for this run alone.
    /// </summary>
    /// <param name="clashes">What the set has on more than one item.</param>
    /// <param name="picks">Gains what they pick.</param>
    /// <param name="request">The agent's run.</param>
    /// <param name="access">What decides.</param>
    /// <param name="use">What a refusal holds back.</param>
    /// <param name="client">Who a line names as asking.</param>
    /// <param name="lifetime">The unlock asked under.</param>
    /// <param name="environments">Where the person is asked.</param>
    /// <param name="cancellationToken">Withdraws the questions.</param>
    /// <returns>Null once every variable is picked; otherwise how and why the set is refused.</returns>
    private async ValueTask<(ApprovalAnswer Answer, AuditMethod Method, string Reason)?> AskClashesAsync(
        IReadOnlyList<EnvClash> clashes,
        RunPicks picks,
        RunRequest request,
        AgentAccess access,
        string use,
        AuditClient client,
        SessionLifetime lifetime,
        SessionEnvironments environments,
        CancellationToken cancellationToken)
    {
        if (clashes.Count > SessionValues.MaximumAskedPerRequest)
        {
            var named = string.Join(", ", clashes.Select(clash => clash.Key).Distinct(StringComparer.Ordinal));
            return (ApprovalAnswer.NoChannel, AuditMethod.InvalidRequest, string.Create(
                CultureInfo.InvariantCulture,
                $"{clashes.Count} variables are each on more than one item with different values, more than the {SessionValues.MaximumAskedPerRequest} keypaste asks about at once: {named}"));
        }

        foreach (var clash in clashes.DistinctBy(clash => (clash.Project, clash.Stage, clash.Key)))
        {
            AuditPlace where = new(clash.Project, clash.Stage);

            var place = access.Linked.PlaceNamed(clash.Project, clash.Stage);
            List<AskedKey> keys = [.. clash.Holders.Select(holder => holder.Source).Select(source =>
                _inner.KeysOf(access, source.HeldBy, RequestSubject.Parse(source.Field), DecideHolder(access, source, place), place, clash.Key)[0])];
            var question = _inner.Question(access, AskedFor.Pick, keys, new Approval.Requester(request.ClientName, request.ClientLabel, request.Reason)) with
            {
                // A pick is always the person's; one fewer to pick from, or none, is for the run to be judged anew.
                Standing = _inner.StandingOf(access, now => clash.Holders.Any(holder =>
                        !now.Permits(holder.Source.HeldBy, _inner.Tags(holder.Source.HeldBy), RequestSubject.Parse(holder.Source.Field).Name, place) || DecideHolder(now, holder.Source, place).Rule == AccessRule.Block)
                    ? new(StandsAs.AskedOtherwise)
                    : Standing.Asked),
                CanGoThrough = false,
                DecidedBy = AgentQuestion.SettingsOf(clash.Holders.Select(holder => DecideHolder(access, holder.Source, place))),
            };
            var waiting = lifetime.Waiting;
            var said = await environments.Gate.AskAsync(use, question, cancellationToken).ConfigureAwait(false);

            if (!lifetime.IsLive || waiting.IsCancellationRequested)
            {
                return lifetime.IsLive ? (said.Answer, AuditMethod.VaultChanged, $"{lifetime.WithdrawnBecause} before a pick was made") : (said.Answer, AuditMethod.VaultLocked, "the vault was locked before a pick was made");
            }

            if (said.Answer == ApprovalAnswer.SettingsChanged)
            {
                return (said.Answer, AuditMethod.Failed, string.Empty);
            }

            bool Record(AuditDecision decision, AuditMethod method, string reason, string? item) =>
                _recorder.Recorded(RequestRecords.Pick(client, where, clash.Key, decision, method, reason, item, lifetime.Id, _vault.Key));

            if (said is not { Allows: true, Picked: { } picked } || clash.Holders.FirstOrDefault(holder => holder.Source.Item == picked.Item && RequestSubject.Parse(holder.Source.Field) == picked.Field) is not { } chosen)
            {
                var why = said.Answer == ApprovalAnswer.Cooldown ? environments.Gate.RefusedLately(use) : NotPicked(said.Answer);
                Record(AuditDecision.Denied, said.Answer.ToAuditMethod(), why, null);
                environments.Narrate?.Invoke($"no pick for {clash.Key} in {clash.Project} · {clash.Stage}: {why}");
                return (said.Answer, said.Answer.ToAuditMethod(), $"{clash.Key} {EnvResolution.OnSeveralItems} with different values, and {why}");
            }

            var path = TerminalEdit.PathOf(chosen.Source.Entry);

            if (!Record(AuditDecision.Granted, AuditMethod.Prompt, $"a person picked {path} to answer for {clash.Key} in this run", path))
            {
                return (said.Answer, AuditMethod.Failed, LoggedWrite.Unrecorded);
            }

            picks.Add(clash, chosen);
            environments.Narrate?.Invoke($"{path} answers for {clash.Key} in {clash.Project} · {clash.Stage}");
        }

        return null;
    }

    private static string NotPicked(ApprovalAnswer answer) => answer switch
    {
        ApprovalAnswer.Denied => "a person did not pick which item answers for it",
        ApprovalAnswer.TimedOut => "nobody answered inside the window",
        ApprovalAnswer.Busy => "another prompt was already waiting for an answer",
        ApprovalAnswer.Cancelled => ApprovalAnswers.StoppedWaiting,
        ApprovalAnswer.NoChannel => "there was nowhere to ask a person to pick",
        ApprovalAnswer.Repeated => ApprovalAnswers.UsedAlready,
        _ => "asking a person went wrong",
    };
}
