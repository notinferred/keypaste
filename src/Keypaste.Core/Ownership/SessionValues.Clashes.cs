using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Projects;
using Keypaste.Core.Requests;

namespace Keypaste.Core.Ownership;

// A variable a stage has on two items with different values: the person picks which one answers, in the run's prompt, and the pick is kept.
public sealed partial class SessionValues
{
    /// <summary>The items a clash picker lists, read from the vault: each one's place, when it changed, its field's origin, and its value.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="clash">The clash.</param>
    /// <returns>One option per holder, in the clash's order; null when a holder can no longer be read.</returns>
    public static IReadOnlyList<ClashOption>? OptionsOf(Vault vault, EnvClash clash)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(clash);

        var listing = EnvResolution.List(vault, clash.Project, clash.Stage);
        List<ClashOption> options = [];

        foreach (var holder in clash.Holders)
        {
            var name = holder.Source.Entry;
            var index = listing.Sources.ToList().FindIndex(source => source == holder.Source);

            if (index < 0)
            {
                return null;
            }

            var origin = ValueChanges.SuppliedOrigin(vault, name, holder.Source.Field);
            options.Add(new ClashOption(EntryNameSanitizer.Sanitize(name.Title).Text, PlaceOf(name), ValueChanges.ItemChanged(vault, name), origin, new RevealableValue(listing.Variables[index].Value), vault.ModifiedAt(name)));
        }

        return options;
    }

    /// <summary>
    /// Asks the person which item answers for a clashing variable and keeps the pick in the project's record, its line written before
    /// the vault is saved.
    /// </summary>
    /// <param name="prompt">The picker.</param>
    /// <param name="clash">The clash it shows.</param>
    /// <param name="cooldownKey">What a refusal holds back for a minute.</param>
    /// <param name="asker">The agent whose run waits its turn, or null.</param>
    /// <param name="lifetime">The unlock it is asked under.</param>
    /// <param name="record">Writes the pick's line, answering whether it was written.</param>
    /// <param name="cancellationToken">Withdraws the question.</param>
    /// <returns>Null once the pick is kept; otherwise how and why the run is refused.</returns>
    internal async ValueTask<(AuditMethod Method, string Reason)?> PickAsync(
        ClashPrompt prompt,
        EnvClash clash,
        string cooldownKey,
        string? asker,
        SessionLifetime lifetime,
        Func<AuditDecision, AuditMethod, string, string?, bool> record,
        CancellationToken cancellationToken)
    {
        var waiting = lifetime.Waiting;
        var said = await _gate.AskAsync(cooldownKey, prompt, cancellationToken, asker).ConfigureAwait(false);

        if (!lifetime.IsLive || waiting.IsCancellationRequested)
        {
            return lifetime.IsLive ? (AuditMethod.VaultChanged, $"{lifetime.WithdrawnBecause} before a pick was made") : (AuditMethod.VaultLocked, "the vault was locked before a pick was made");
        }

        if (said is not { Answer: ApprovalAnswer.ApprovedOnce, Pick: { } index })
        {
            var why = said.Answer switch
            {
                ApprovalAnswer.Denied => "a person did not pick which item answers for it",
                ApprovalAnswer.Cooldown => "the same request was refused a moment ago",
                ApprovalAnswer.TimedOut => "nobody answered inside the window",
                ApprovalAnswer.Busy => "another prompt was already waiting for an answer",
                ApprovalAnswer.Cancelled => "the requester gave up before anybody answered",
                ApprovalAnswer.NoChannel => "there was nowhere to ask a person to pick",
                _ => "asking a person went wrong",
            };

            record(AuditDecision.Denied, said.Answer.ToAuditMethod(), why, null);
            _narrate?.Invoke($"no pick for {clash.Key} in {clash.Project} · {clash.Stage}: {why}");
            return (said.Answer.ToAuditMethod(), $"{clash.Key} {EnvResolution.OnSeveralItems} with different values, and {why}");
        }

        if (!lifetime.TryCommitAfter(waiting))
        {
            return (AuditMethod.VaultChanged, "the vault changed before the pick was kept");
        }

        var chosen = clash.Holders[index];
        var path = TerminalEdit.PathOf(chosen.Source.Entry);
        var reason = $"a person picked {path} to answer for {clash.Key} in this stage";
        var written = LoggedWrite.Run(
            _write,
            lifetime,
            open => ProjectRecords.Pick(open, clash, index),
            () => record(AuditDecision.Granted, AuditMethod.Prompt, reason, path));

        if (written.Unrecorded)
        {
            return (AuditMethod.Failed, LoggedWrite.Unrecorded);
        }

        if (!written.Made)
        {
            return written.Applied
                ? (SessionEditor.MethodOf(written.Saved), $"the vault was not saved, so the pick was not kept: {written.Saved.Reason}")
                : (AuditMethod.VaultChanged, "the pick could not be kept: the item is no longer in the project");
        }

        _narrate?.Invoke($"{path} now answers for {clash.Key} in {clash.Project} · {clash.Stage}");
        return null;
    }

    private static string PlaceOf(EntryName name) =>
        name.GroupPath.Length == 0 ? "the vault's top" : EntryNameSanitizer.SanitizePath(name.GroupPath).Text.Replace("/", " › ", StringComparison.Ordinal);
}
