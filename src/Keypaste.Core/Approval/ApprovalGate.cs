using System.Collections.Concurrent;
using Keypaste.Core.Agents;
using Keypaste.Core.Requests;

namespace Keypaste.Core.Approval;

/// <summary>The request in front of a person, as a list shows it.</summary>
/// <param name="Prompt">What the person is being shown.</param>
/// <param name="Remaining">How long is left before the gate answers for them.</param>
public sealed record WaitingRequest(ApprovalPrompt Prompt, TimeSpan Remaining);

/// <summary>An agent's run in front of a person, as a list shows it.</summary>
/// <param name="Prompt">What the person is being shown.</param>
/// <param name="Remaining">How long is left before the gate answers for them.</param>
public sealed record WaitingRun(RunPrompt Prompt, TimeSpan Remaining);

/// <summary>A <c>keypaste run --session</c> request in front of a person, as a list shows it.</summary>
/// <param name="Prompt">What the person is being shown.</param>
/// <param name="Remaining">How long is left before the gate answers for them.</param>
public sealed record WaitingEnv(EnvReleasePrompt Prompt, TimeSpan Remaining);

/// <summary>A terminal's edit in front of a person, as a list shows it.</summary>
/// <param name="Prompt">What the person is being shown.</param>
/// <param name="Remaining">How long is left before the gate answers for them.</param>
public sealed record WaitingEdit(TerminalEditPrompt Prompt, TimeSpan Remaining);

/// <summary>An agent's linked set in front of a person, as a list shows it.</summary>
/// <param name="Prompt">What the person is being shown.</param>
/// <param name="Remaining">How long is left before the gate answers for them.</param>
public sealed record WaitingSet(SetPrompt Prompt, TimeSpan Remaining);

/// <summary>An agent's request to save a value in front of a person, as a list shows it.</summary>
/// <param name="Prompt">What the person is being shown.</param>
/// <param name="Remaining">How long is left before the gate answers for them.</param>
public sealed record WaitingSave(SavePrompt Prompt, TimeSpan Remaining);

/// <summary>An agent's request to change an item in front of a person, as a list shows it.</summary>
/// <param name="Prompt">What the person is being shown.</param>
/// <param name="Remaining">How long is left before the gate answers for them.</param>
public sealed record WaitingChange(ItemChangePrompt Prompt, TimeSpan Remaining);

/// <summary>
/// Puts one request in front of a human, enforces the deadline, and denies everything else.
/// </summary>
/// <remarks>
/// <para>
/// The gate exists so that no channel has to be trusted with the rules. A channel that forgets its
/// own timeout, throws, answers twice, or answers late cannot turn any of those into a release: the
/// deadline is measured here, and anything that is not a clean <see cref="ApprovalAnswer.ApprovedOnce"/>
/// arriving inside the window is a denial
/// (SECURITY.md laws 2 and 7).
/// </para>
/// <para>
/// <b>One request in front of a human at a time.</b> The MCP SDK dispatches tool calls
/// concurrently — measured, and pinned by <c>ServerToolsTests.TwoToolCalls_RunAtTheSameTime</c> —
/// so without this two agents, or one agent twice, really can race two prompts onto one screen. Every request
/// but the shell hook's waits its turn in one line, at most <see cref="WaitingRequests.MaximumInLine"/> in all and
/// <see cref="WaitingRequests.MaximumPerAsker"/> for each asker, so a looping agent cannot pile cards up; the shell
/// hook's is refused at once while a card is up (THREATS.md T-11).
/// </para>
/// <para>
/// <b>Nothing here throws for an answer it does not like.</b> Cancellation comes back as
/// <see cref="ApprovalAnswer.Cancelled"/> and a channel's exception as
/// <see cref="ApprovalAnswer.Failed"/>, because the caller has to write an audit line for every one
/// of them before it answers the agent, and an exception is the shape most likely to skip that.
/// </para>
/// </remarks>
public sealed class ApprovalGate : IDisposable
{
    /// <summary>The one cooldown every edit from a terminal shares (THREATS.md T-11).</summary>
    internal const string AskedForMore = "access";

    /// <summary>Who every terminal's edit waits in the line as, so terminals together hold at most one asker's bound.</summary>
    internal const string TerminalEdits = "terminal\0edit";

    /// <summary>Who every <c>keypaste run --session</c> waits in the line as.</summary>
    internal const string TerminalRuns = "terminal\0run";

    /// <summary>Who every paired browser waits in the line as, at its front, since a page waits on the answer.</summary>
    internal const string Browsers = "browser";

    private readonly IApprovalChannel _channel;
    private readonly TimeProvider _clock;
    private readonly PromptTurns _turns;
    private readonly ConcurrentDictionary<string, Deadline> _cooldowns = new(StringComparer.Ordinal);
    private volatile Asking? _asking;
    private bool _disposed;

    /// <summary>Builds a gate over one channel.</summary>
    /// <param name="channel">Where a human is asked.</param>
    /// <param name="clock">The clock the window and the cooldown are measured on.</param>
    /// <param name="limits">The window and the cooldown.</param>
    /// <param name="turns">The queue this gate shares with the other gates asking the same person, or null for one of its own.</param>
    /// <exception cref="ArgumentNullException">Any required argument is null.</exception>
    public ApprovalGate(IApprovalChannel channel, TimeProvider clock, ApprovalLimits limits, PromptTurns? turns = null)
    {
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(limits);

        _channel = channel;
        _clock = clock;
        Limits = limits;
        _turns = turns ?? new PromptTurns();
    }

    /// <summary>The window and cooldown in force.</summary>
    public ApprovalLimits Limits { get; }

    /// <summary>The cooldown key for one field of one entry, the same whether a credential request or a run asked for it.</summary>
    /// <param name="handle">The entry's <see cref="EntryHandle"/>.</param>
    /// <param name="field">The field.</param>
    /// <returns>The key.</returns>
    internal static string FieldKey(string handle, RequestSubject field) => $"{handle}|{field.Key}";

    /// <summary>How many requests wait for the person in the line this gate asks through, every vault's that shares it.</summary>
    public int InLine => _turns.Requests;

    /// <summary>Whether any card is up, one kept after its request ended included, which refuses a request that never waits.</summary>
    internal bool HasCard => _turns.Current is not null;

    /// <summary>The request a person is being asked about now, or null when nobody is being asked.</summary>
    public WaitingRequest? Waiting =>
        _asking is { Listed.Prompt: { } prompt } asking ? new WaitingRequest(prompt, asking.Window.Remaining(_clock)) : null;

    /// <summary>The agent's run a person is being asked about now, or null.</summary>
    public WaitingRun? WaitingRun =>
        _asking is { Listed.Run: { } run } asking ? new WaitingRun(run, asking.Window.Remaining(_clock)) : null;

    /// <summary>The <c>keypaste run --session</c> request a person is being asked about now, or null.</summary>
    public WaitingEnv? WaitingEnv =>
        _asking is { Listed.Env: { } env } asking ? new WaitingEnv(env, asking.Window.Remaining(_clock)) : null;

    /// <summary>The terminal's edit a person is being asked about now, or null.</summary>
    public WaitingEdit? WaitingEdit =>
        _asking is { Listed.Edit: { } edit } asking ? new WaitingEdit(edit, asking.Window.Remaining(_clock)) : null;

    /// <summary>The agent's linked set a person is being asked about now, or null.</summary>
    public WaitingSet? WaitingSet =>
        _asking is { Listed.Set: { } set } asking ? new WaitingSet(set, asking.Window.Remaining(_clock)) : null;

    /// <summary>The agent's request to save a value a person is being asked about now, or null.</summary>
    public WaitingSave? WaitingSave =>
        _asking is { Listed.Save: { } save } asking ? new WaitingSave(save, asking.Window.Remaining(_clock)) : null;

    /// <summary>The agent's request to change an item a person is being asked about now, or null.</summary>
    public WaitingChange? WaitingChange =>
        _asking is { Listed.Change: { } change } asking ? new WaitingChange(change, asking.Window.Remaining(_clock)) : null;

    /// <summary>Why a terminal's edit was not put to the person, and when it can be asked again.</summary>
    /// <param name="otherwise">What the person can do instead, said after "or".</param>
    /// <returns>The sentence.</returns>
    internal string CoolingDown(string otherwise)
    {
        var seconds = (int)Math.Ceiling(CooldownLeft(AskedForMore).TotalSeconds);

        return "a request from a terminal to change the vault was refused or went unanswered a moment ago, so this one was not put to the person; "
            + $"try again in {ApprovalLimits.Describe(Math.Max(seconds, 1))}, or {otherwise}";
    }

    /// <summary>Who an agent's request waits its turn as: the bridge's label, or its connection when it gives none.</summary>
    /// <param name="label">The bridge's raw label, or null.</param>
    /// <param name="connectionId">The connection the request came on.</param>
    /// <returns>The key its requests are bounded under.</returns>
    public static string Asker(string? label, string connectionId) =>
        Agents.AgentNames.IsNamed(label) ? $"agent\0{label}" : $"connection\0{connectionId}";

    /// <summary>Asks a human, and answers for them when they cannot be asked.</summary>
    /// <param name="cooldownKey">
    /// What counts as "the same request" for the purposes of the post-denial cooldown. The caller
    /// chooses it, because only the caller knows which parts of a request are its identity.
    /// </param>
    /// <param name="prompt">What the human is shown.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <param name="asker">The agent asking, from <see cref="Asker"/>, whose request waits its turn; null takes the turn now or is busy.</param>
    /// <returns>The answer, which is a denial unless <see cref="ApprovalAnswers.Releases"/> says otherwise.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="cooldownKey"/> or <paramref name="prompt"/> is null.</exception>
    public ValueTask<ApprovalAnswer> AskAsync(
        string cooldownKey,
        ApprovalPrompt prompt,
        CancellationToken cancellationToken,
        string? asker = null)
    {
        ArgumentNullException.ThrowIfNull(cooldownKey);
        ArgumentNullException.ThrowIfNull(prompt);

        return AskThroughAsync([cooldownKey], new Asked(prompt, null, null, null), token => _channel.AskAsync(prompt, token), cancellationToken, always: prompt.OffersAlways, asker: asker);
    }

    /// <summary>Asks a human to pick one of the items a credential request names and answer it, under the same window, slot and cooldown.</summary>
    /// <param name="cooldownKeys">What counts as "the same request" after a refusal, one for each item offered.</param>
    /// <param name="prompt">What the human is shown, its candidates the items.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <param name="asker">The agent asking, from <see cref="Asker"/>, whose request waits its turn; null takes the turn now or is busy.</param>
    /// <returns>
    /// The answer and the candidate picked, an allow with no pick, or with a pick that is not a candidate, read as a refusal.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="cooldownKeys"/> or <paramref name="prompt"/> is null.</exception>
    public async ValueTask<ItemPick> AskPickingAsync(
        IReadOnlyList<string> cooldownKeys,
        ApprovalPrompt prompt,
        CancellationToken cancellationToken,
        string? asker = null)
    {
        ArgumentNullException.ThrowIfNull(cooldownKeys);
        ArgumentNullException.ThrowIfNull(prompt);

        int? picked = null;

        var answer = await AskThroughAsync(
            cooldownKeys,
            new Asked(prompt, null, null, null),
            async token =>
            {
                var said = await _channel.AskToPickAsync(prompt, token).ConfigureAwait(false);
                picked = said.Picked is { } index && prompt.HasCandidate(index) ? index : null;
                return said.Answer switch
                {
                    ApprovalAnswer.ApprovedOnce or ApprovalAnswer.AlwaysAllowed when picked is null => ApprovalAnswer.Denied,
                    _ => said.Answer,
                };
            },
            cancellationToken,
            always: prompt.OffersAlways,
            asker: asker).ConfigureAwait(false);

        return new ItemPick(answer, answer is ApprovalAnswer.ApprovedOnce or ApprovalAnswer.AlwaysAllowed ? picked : null);
    }

    /// <summary>Asks a human to save a value an agent named the place of, under the same window, slot and cooldown.</summary>
    /// <param name="cooldownKey">What counts as "the same request" after a refusal.</param>
    /// <param name="prompt">What the human is shown.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <param name="asker">The agent asking, from <see cref="Asker"/>, whose request waits its turn; null takes the turn now or is busy.</param>
    /// <returns>The answer, and the value only with an allow that carries one; an allow with none is a refusal.</returns>
    public async ValueTask<SaveAnswer> AskSavingAsync(string cooldownKey, SavePrompt prompt, CancellationToken cancellationToken, string? asker = null)
    {
        ArgumentNullException.ThrowIfNull(cooldownKey);
        ArgumentNullException.ThrowIfNull(prompt);

        string? value = null;

        var answer = await AskThroughAsync(
            [cooldownKey],
            new Asked(null, null, null, null, Save: prompt),
            async token =>
            {
                var said = await _channel.AskToSaveAsync(prompt, token).ConfigureAwait(false);
                value = said.Value;
                return said.Answer == ApprovalAnswer.ApprovedOnce && value is not { Length: > 0 } ? ApprovalAnswer.Denied : said.Answer;
            },
            cancellationToken,
            asker: asker).ConfigureAwait(false);

        return new SaveAnswer(answer, answer == ApprovalAnswer.ApprovedOnce ? value : null);
    }

    /// <summary>Asks a human to type a value nobody holds, under the same window, slot and cooldown as every other question.</summary>
    /// <param name="cooldownKey">What counts as "the same request" after a refusal.</param>
    /// <param name="prompt">What the human is shown.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <param name="asker">The agent asking, from <see cref="Asker"/>, whose request waits its turn; null takes the turn now or is busy.</param>
    /// <returns>
    /// The answer, and what it carries only when it chose something the prompt offered: Use once and a save with a value, a link with
    /// a target and no value. Anything else is a refusal.
    /// </returns>
    public async ValueTask<ValueAnswer> AskForValueAsync(string cooldownKey, ValuePrompt prompt, CancellationToken cancellationToken, string? asker = null)
    {
        ArgumentNullException.ThrowIfNull(cooldownKey);
        ArgumentNullException.ThrowIfNull(prompt);

        var said = ValueAnswer.NoChannel;

        var answer = await AskThroughAsync(
            [cooldownKey],
            new Asked(null, null, null, null),
            async token =>
            {
                said = await _channel.AskForValueAsync(prompt, token).ConfigureAwait(false);
                return said.Answer == ApprovalAnswer.ApprovedOnce && !Offered(prompt, said) ? ApprovalAnswer.Denied : said.Answer;
            },
            cancellationToken,
            asker: asker).ConfigureAwait(false);

        return answer == ApprovalAnswer.ApprovedOnce ? said with { Answer = answer } : ValueAnswer.Refused(answer);

        static bool Offered(ValuePrompt prompt, ValueAnswer said) => said.Action switch
        {
            ValueAction.UseOnce => prompt.UseOnce == UseOnceOffer.Offered && said.Value is { Length: > 0 },
            ValueAction.Save => said.Value is { Length: > 0 } && said.Target is { } target && target >= 0 && target < prompt.SaveTargets.Count,
            ValueAction.Link => said.Value is null && said.Target is { } target && target >= 0 && target < prompt.LinkTargets.Count,
            ValueAction.UseExisting => said.Value is null && said.Target is { } target && target >= 0 && target < prompt.Suggestions.Count,
            _ => false,
        };
    }

    /// <summary>Asks a human to save a value an agent hands over, under the same window, slot and cooldown, and never under a rule.</summary>
    /// <param name="cooldownKey">What counts as "the same request" after a refusal.</param>
    /// <param name="prompt">What the human is shown.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <param name="asker">The agent asking, from <see cref="Asker"/>, whose request waits its turn.</param>
    /// <returns>The answer, with a target only when an allow chose one the prompt offered and confirmed any replace; anything else is a refusal.</returns>
    public async ValueTask<SuppliedAnswer> AskAsync(string cooldownKey, SuppliedValuePrompt prompt, CancellationToken cancellationToken, string? asker = null)
    {
        ArgumentNullException.ThrowIfNull(cooldownKey);
        ArgumentNullException.ThrowIfNull(prompt);

        var said = SuppliedAnswer.NoChannel;

        var answer = await AskThroughAsync(
            [cooldownKey],
            new Asked(null, null, null, null),
            async token =>
            {
                said = await _channel.AskAsync(prompt, token).ConfigureAwait(false);
                var offered = said.Target is { } target && target >= 0 && target < prompt.Targets.Count
                    && (!prompt.Targets[target].Replaces || said.ConfirmsReplace);
                return said.Answer == ApprovalAnswer.ApprovedOnce && !offered ? ApprovalAnswer.Denied : said.Answer;
            },
            cancellationToken,
            asker: asker).ConfigureAwait(false);

        // Asked every time: Allow once alone saves, so no answer can stand for a later request.
        return answer == ApprovalAnswer.ApprovedOnce ? said with { Answer = answer } : new SuppliedAnswer(answer, null, false);
    }

    /// <summary>Asks a human which item answers for a variable two items hold, under the same window, slot and cooldown.</summary>
    /// <param name="cooldownKey">What counts as "the same request" after a refusal.</param>
    /// <param name="prompt">What the human is shown.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <param name="asker">The agent asking, from <see cref="Asker"/>, whose request waits its turn; null takes the turn now or is busy.</param>
    /// <returns>The answer, with a pick only when an allow chose one of the prompt's items.</returns>
    public async ValueTask<ClashAnswer> AskAsync(string cooldownKey, ClashPrompt prompt, CancellationToken cancellationToken, string? asker = null)
    {
        ArgumentNullException.ThrowIfNull(cooldownKey);
        ArgumentNullException.ThrowIfNull(prompt);

        int? pick = null;

        var answer = await AskThroughAsync(
            [cooldownKey],
            new Asked(null, null, null, null),
            async token =>
            {
                var said = await _channel.AskAsync(prompt, token).ConfigureAwait(false);
                pick = said.Pick is { } chosen && chosen >= 0 && chosen < prompt.Options.Count ? chosen : null;
                return said.Answer == ApprovalAnswer.ApprovedOnce && pick is null ? ApprovalAnswer.Denied : said.Answer;
            },
            cancellationToken,
            asker: asker).ConfigureAwait(false);

        return answer == ApprovalAnswer.ApprovedOnce ? new ClashAnswer(answer, pick) : new ClashAnswer(answer, null);
    }

    /// <summary>Offers another stage's value, under the same window, slot and cooldown as every other question.</summary>
    /// <param name="cooldownKey">What counts as "the same request" after a refusal.</param>
    /// <param name="offer">What the human is shown.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <param name="asker">The agent asking, from <see cref="Asker"/>, whose request waits its turn; null takes the turn now or is busy.</param>
    /// <returns>The answer; a choice comes only with an allow, and a protected stage's offer is never put to anybody.</returns>
    public async ValueTask<StageReuseAnswer> AskAsync(string cooldownKey, StageReuseOffer offer, CancellationToken cancellationToken, string? asker = null)
    {
        ArgumentNullException.ThrowIfNull(cooldownKey);
        ArgumentNullException.ThrowIfNull(offer);

        if (EnvProfileNames.IsProtected(offer.Asked.Stage))
        {
            return new StageReuseAnswer(ApprovalAnswer.Denied, StageReuseChoice.Deny);
        }

        var choice = StageReuseChoice.Deny;

        var answer = await AskThroughAsync(
            [cooldownKey],
            new Asked(null, null, null, null),
            async token =>
            {
                var said = await _channel.AskAsync(offer, token).ConfigureAwait(false);
                choice = said.Choice;
                return said.Answer == ApprovalAnswer.ApprovedOnce && choice == StageReuseChoice.Deny ? ApprovalAnswer.Denied : said.Answer;
            },
            cancellationToken,
            asker: asker).ConfigureAwait(false);

        return answer == ApprovalAnswer.ApprovedOnce ? new StageReuseAnswer(answer, choice) : new StageReuseAnswer(answer, StageReuseChoice.Deny);
    }

    /// <summary>Asks a human to allow an agent's change to an item, under the same window, slot and cooldown, Allow once alone counting as yes.</summary>
    /// <param name="cooldownKey">What counts as "the same request" after a refusal: the item, whatever change is asked next.</param>
    /// <param name="prompt">What the human is shown.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <param name="asker">The agent asking, from <see cref="Asker"/>, whose request waits its turn; null takes the turn now or is busy.</param>
    /// <returns>The answer; an always is a denial, since no rule allows a change.</returns>
    public ValueTask<ApprovalAnswer> AskAsync(string cooldownKey, ItemChangePrompt prompt, CancellationToken cancellationToken, string? asker = null)
    {
        ArgumentNullException.ThrowIfNull(cooldownKey);
        ArgumentNullException.ThrowIfNull(prompt);

        return AskThroughAsync([cooldownKey], new Asked(null, null, null, null, Change: prompt), token => _channel.AskAsync(prompt, token), cancellationToken, asker: asker);
    }

    /// <summary>Asks a human about an agent's linked set, under the same window, slot and cooldown, Allow once alone counting as yes.</summary>
    /// <param name="cooldownKeys">Each field's key: a set any of them is cooling under is refused unasked, and a refusal cools all of them.</param>
    /// <param name="prompt">What the human is shown.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <param name="asker">The agent asking, from <see cref="Asker"/>, whose request waits its turn; null takes the turn now or is busy.</param>
    /// <returns>The answer, which is a denial unless <see cref="ApprovalAnswers.Releases"/> says otherwise; an always is a denial.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="cooldownKeys"/> or <paramref name="prompt"/> is null.</exception>
    public ValueTask<ApprovalAnswer> AskAsync(
        IReadOnlyList<string> cooldownKeys,
        SetPrompt prompt,
        CancellationToken cancellationToken,
        string? asker = null)
    {
        ArgumentNullException.ThrowIfNull(cooldownKeys);
        ArgumentNullException.ThrowIfNull(prompt);

        return AskThroughAsync(cooldownKeys, new Asked(null, null, null, null, Set: prompt), token => _channel.AskAsync(prompt, token), cancellationToken, asker: asker);
    }

    /// <summary>Asks a human about a project's env set, under the same window, slot and cooldown.</summary>
    /// <param name="cooldownKey">What counts as "the same request" after a refusal.</param>
    /// <param name="prompt">What the human is shown.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <returns>The answer, which is a denial unless <see cref="ApprovalAnswers.Releases"/> says otherwise, or it is <see cref="ApprovalAnswer.AlwaysAllowed"/>, which only a prompt that offered it can return.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="cooldownKey"/> or <paramref name="prompt"/> is null.</exception>
    /// <remarks>
    /// One slot for every kind, so an env prompt and an agent's prompt are never on screen together
    /// (THREATS.md T-11). <see cref="Waiting"/> lists only an agent's credential request.
    /// </remarks>
    public ValueTask<ApprovalAnswer> AskAsync(
        string cooldownKey,
        EnvReleasePrompt prompt,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cooldownKey);
        ArgumentNullException.ThrowIfNull(prompt);

        return AskThroughAsync([cooldownKey], new Asked(null, null, prompt, null), token => _channel.AskAsync(prompt, token), cancellationToken, always: prompt.RemembersApp is not null, asker: TerminalRuns);
    }

    /// <summary>Asks a human whether a shell may load a project's stage, under the same window and slot, cooling down unanswered requests too.</summary>
    /// <param name="cooldownKey">The shell and the stage it asked for: another shell asking is another request.</param>
    /// <param name="prompt">What the human is shown.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <returns>The answer, which allows nothing unless <see cref="ApprovalAnswers.Releases"/> says otherwise.</returns>
    /// <remarks>A hook asks again at each prompt the shell draws, so a question nobody answered holds the next one back as a refusal does (THREATS.md T-11), unless the owner withdrew it by a lock or a reload.</remarks>
    public ValueTask<ApprovalAnswer> AskAsync(string cooldownKey, ShellLoadPrompt prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cooldownKey);
        ArgumentNullException.ThrowIfNull(prompt);

        return AskThroughAsync([cooldownKey], new Asked(null, null, null, null), token => _channel.AskAsync(prompt, token), cancellationToken, coolUnanswered: true);
    }

    /// <summary>Asks a human whether a folder uses its file's project, under the same window and slot, cooling down unanswered requests too.</summary>
    /// <param name="cooldownKey">The folder and project asked about.</param>
    /// <param name="prompt">What the human is shown.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <returns>The answer, which allows nothing unless <see cref="ApprovalAnswers.Releases"/> says otherwise.</returns>
    public ValueTask<ApprovalAnswer> AskAsync(string cooldownKey, FolderAllowPrompt prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cooldownKey);
        ArgumentNullException.ThrowIfNull(prompt);

        return AskThroughAsync([cooldownKey], new Asked(null, null, null, null), token => _channel.AskAsync(prompt, token), cancellationToken, coolUnanswered: true);
    }

    /// <summary>Asks a human whether to seal a changed or unsealed file again, under the same window and slot, cooling down unanswered requests too.</summary>
    /// <param name="cooldownKey">The folder and the file's bytes asked about.</param>
    /// <param name="prompt">What the human is shown.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <returns>The answer, which seals nothing unless <see cref="ApprovalAnswers.Releases"/> says otherwise.</returns>
    public ValueTask<ApprovalAnswer> AskAsync(string cooldownKey, FileSealPrompt prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cooldownKey);
        ArgumentNullException.ThrowIfNull(prompt);

        return AskThroughAsync([cooldownKey], new Asked(null, null, null, null), token => _channel.AskAsync(prompt, token), cancellationToken, coolUnanswered: true);
    }

    /// <summary>Asks a human about an agent's run, under the same window, slot and cooldown.</summary>
    /// <param name="cooldownKeys">
    /// Each identity under which a refusal holds the next run back: a run cooling under any of them is
    /// refused unasked, and a refusal cools all of them.
    /// </param>
    /// <param name="prompt">What the human is shown.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <param name="asker">The agent asking, from <see cref="Asker"/>, whose request waits its turn; null takes the turn now or is busy.</param>
    /// <returns>The answer, which is a denial unless <see cref="ApprovalAnswers.Releases"/> says otherwise.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="cooldownKeys"/> or <paramref name="prompt"/> is null.</exception>
    public ValueTask<ApprovalAnswer> AskAsync(
        IReadOnlyList<string> cooldownKeys,
        RunPrompt prompt,
        CancellationToken cancellationToken,
        string? asker = null)
    {
        ArgumentNullException.ThrowIfNull(cooldownKeys);
        ArgumentNullException.ThrowIfNull(prompt);

        return AskThroughAsync(cooldownKeys, new Asked(null, prompt, null, null), token => _channel.AskAsync(prompt, token), cancellationToken, asker: asker);
    }

    /// <summary>Asks a human to allow a terminal's edit, under the same window and slot, cooling down unanswered requests too.</summary>
    /// <param name="cooldownKeys">Each identity under which a refusal holds the next edit back.</param>
    /// <param name="prompt">What the human is shown.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <returns>The answer, which allows nothing unless <see cref="ApprovalAnswers.Releases"/> says otherwise.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="cooldownKeys"/> or <paramref name="prompt"/> is null.</exception>
    /// <remarks>Any program can type a terminal command, so an edit nobody answered holds the next one back as a refusal does (THREATS.md T-11), unless the owner withdrew it by a lock or a reload.</remarks>
    public ValueTask<ApprovalAnswer> AskAsync(
        IReadOnlyList<string> cooldownKeys,
        TerminalEditPrompt prompt,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cooldownKeys);
        ArgumentNullException.ThrowIfNull(prompt);

        return AskThroughAsync(cooldownKeys, new Asked(null, null, null, prompt), token => _channel.AskAsync(prompt, token), cancellationToken, coolUnanswered: true, asker: TerminalEdits);
    }

    /// <summary>Asks a human to pair a browser whose code they compare, under the same window and slot as every other question.</summary>
    /// <param name="prompt">What the human is shown.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <returns>The answer, and the name the human gave the pairing only when it allows it.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="prompt"/> is null.</exception>
    /// <remarks>
    /// No cooldown here: <see cref="Ownership.OwnerPairings"/> holds every request to pair back after a refusal, whichever
    /// browser it claims, since any program can claim any of them.
    /// </remarks>
    public async ValueTask<PairingAnswer> AskAsync(PairingPrompt prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        string? name = null;
        var answer = await AskThroughAsync(
            [],
            new Asked(null, null, null, null),
            async token =>
            {
                var said = await _channel.AskAsync(prompt, token).ConfigureAwait(false);
                name = said.Name;
                return said.Answer;
            },
            cancellationToken,
            asker: Browsers,
            front: true).ConfigureAwait(false);

        return answer == ApprovalAnswer.ApprovedOnce && name is not null && prompt.NameProblem(name) is null
            ? new PairingAnswer(answer, name)
            : new PairingAnswer(answer == ApprovalAnswer.ApprovedOnce ? ApprovalAnswer.Denied : answer, null);
    }

    /// <summary>Asks a human which saved login a page's new password belongs to, under the same window and slot as every other question.</summary>
    /// <param name="prompt">What the human is shown.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <returns>The answer, naming a login only when it is one the prompt offered.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="prompt"/> is null.</exception>
    /// <remarks>No cooldown here: <see cref="Ownership.OwnerPairings"/> limits a pairing's proposals in rate (THREATS.md T-68).</remarks>
    public async ValueTask<LoginChoiceAnswer> AskAsync(LoginChoicePrompt prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        var chosen = LoginChoiceAnswer.NoChannel;
        var answer = await AskThroughAsync(
            [],
            new Asked(null, null, null, null),
            async token =>
            {
                chosen = await _channel.AskAsync(prompt, token).ConfigureAwait(false);
                return chosen.Answer;
            },
            cancellationToken,
            asker: Browsers,
            front: true).ConfigureAwait(false);

        var offered = chosen.Action switch
        {
            LoginChoiceAction.Update => prompt.Logins.Any(login => string.Equals(login.Uuid, chosen.Uuid, StringComparison.OrdinalIgnoreCase)),
            LoginChoiceAction.SaveNew => true,
            _ => false,
        };

        return answer == ApprovalAnswer.ApprovedOnce && offered
            ? chosen with { Answer = answer }
            : new LoginChoiceAnswer(answer == ApprovalAnswer.ApprovedOnce ? ApprovalAnswer.Denied : answer, LoginChoiceAction.None, null);
    }

    /// <summary>Asks a human whether a paired browser may be offered a sign-in frame's own logins in another site's page, under the same window and slot as every other question.</summary>
    /// <param name="prompt">What the human is shown.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <returns>The answer; only <see cref="ApprovalAnswer.ApprovedOnce"/> trusts the frame.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="prompt"/> is null.</exception>
    /// <remarks>A refusal, or no answer, holds the same question back as an agent's request is, so a page cannot keep it in front of the person (THREATS.md T-11).</remarks>
    public ValueTask<ApprovalAnswer> AskAsync(FrameTrustPrompt prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        return AskThroughAsync(
            [$"browser-frame\n{prompt.Pairing}\n{prompt.Top}\n{prompt.Frame}"],
            new Asked(null, null, null, null),
            token => _channel.AskAsync(prompt, token),
            cancellationToken,
            coolUnanswered: true,
            asker: Browsers,
            front: true);
    }

    private async ValueTask<ApprovalAnswer> AskThroughAsync(
        IReadOnlyList<string> cooldownKeys,
        Asked listed,
        Func<CancellationToken, ValueTask<ApprovalAnswer>> ask,
        CancellationToken cancellationToken,
        bool coolUnanswered = false,
        bool always = false,
        string? asker = null,
        bool front = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (cancellationToken.IsCancellationRequested)
        {
            return ApprovalAnswer.Cancelled;
        }

        if (cooldownKeys.Any(InCooldown))
        {
            return ApprovalAnswer.Cooldown;
        }

        // Every request but one that never waits joins the one line, up to its bounds; one that never waits takes the turn now or is busy.
        if (_turns.Join(asker, front) is not { } entry)
        {
            return ApprovalAnswer.Busy;
        }

        try
        {
            try
            {
                await _turns.TurnAsync(entry, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return ApprovalAnswer.Cancelled;
            }

            // Asked again once its turn comes, since a person may have refused the same request while it waited.
            if (cooldownKeys.Any(InCooldown))
            {
                return ApprovalAnswer.Cooldown;
            }

            // The window starts on its turn, when its card is first shown, never while it waits.
            var deadline = Deadline.Starting(_clock, Limits.Window);
            _asking = new Asking(listed, deadline, entry);

            var answer = await AskOnceAsync(token => PromptTurns.AskingAbout(entry, () => ask(token)), deadline, cancellationToken).ConfigureAwait(false);

            if (!always && answer is ApprovalAnswer.AlwaysAllowed)
            {
                answer = ApprovalAnswer.Denied;
            }

            // One the owner withdrew, by a lock or a reload, went unanswered by nobody's choice, so it holds nothing back.
            if (answer == ApprovalAnswer.Denied
                || (coolUnanswered && (answer == ApprovalAnswer.TimedOut || (answer == ApprovalAnswer.Cancelled && !Withdrawals.ByOwner))))
            {
                foreach (var cooldownKey in cooldownKeys)
                {
                    CoolDown(cooldownKey);
                }
            }

            return answer;
        }
        finally
        {
            if (_asking is { } asking && ReferenceEquals(asking.Entry, entry))
            {
                _asking = null;
            }

            _turns.Finish(entry);
        }
    }

    private async ValueTask<ApprovalAnswer> AskOnceAsync(
        Func<CancellationToken, ValueTask<ApprovalAnswer>> ask,
        Deadline deadline,
        CancellationToken cancellationToken)
    {
        using var withdraw = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        // The window opens before the person is asked, so time spent putting the prompt up counts
        // against it rather than starting a fresh window once the prompt is showing.
        var window = Task.Delay(Limits.Window, _clock, withdraw.Token);

        Task<ApprovalAnswer> asking;

        try
        {
            // Separately from SettleAsync, because a channel can throw before it ever returns a
            // task — a missing dialog binary is exactly that shape — and an exception thrown
            // synchronously here would leave the gate entirely rather than becoming a denial.
            asking = ask(withdraw.Token).AsTask();
        }
        catch (OperationCanceledException)
        {
            await withdraw.CancelAsync().ConfigureAwait(false);
            return ApprovalAnswer.Cancelled;
        }
        catch (Exception)
        {
            await withdraw.CancelAsync().ConfigureAwait(false);
            return ApprovalAnswer.Failed;
        }

        var first = await Task.WhenAny(asking, window).ConfigureAwait(false);

        // Withdraw either way. When the channel answered first this only stops the window's timer;
        // when the window closed first it takes the prompt off the screen, and the gate then waits
        // for the channel to acknowledge — returning while a dialog is still up is how a human
        // approves a request nobody is waiting for any more.
        await withdraw.CancelAsync().ConfigureAwait(false);

        var settled = await SettleAsync(asking, cancellationToken).ConfigureAwait(false);

        // Both rules here rather than per branch, so no future branch can miss one. A yes after the
        // window closed is a no; a yes for an abandoned request is a no, because it would seed a
        // release the agent's own retry then gets without a human seeing the second request.
        if (cancellationToken.IsCancellationRequested)
        {
            return ApprovalAnswer.Cancelled;
        }

        if (first != asking)
        {
            return ApprovalAnswer.TimedOut;
        }

        // The window's timer stops while the machine sleeps, so the deadline is read on both clocks too; a late no stays a no.
        return (settled is ApprovalAnswer.ApprovedOnce or ApprovalAnswer.AlwaysAllowed) && deadline.HasExpired(_clock)
            ? ApprovalAnswer.TimedOut
            : settled;
    }

    private static async ValueTask<ApprovalAnswer> SettleAsync(
        Task<ApprovalAnswer> asking,
        CancellationToken cancellationToken)
    {
        try
        {
            return await asking.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return cancellationToken.IsCancellationRequested
                ? ApprovalAnswer.Cancelled
                : ApprovalAnswer.TimedOut;
        }
        catch (Exception)
        {
            // A channel spawns processes and reads terminals. Anything it can throw has to become
            // a denial here rather than an exception out of a tool call (SECURITY.md law 7).
            return ApprovalAnswer.Failed;
        }
    }

    /// <summary>Whether the same request was refused recently enough that asking again is refused.</summary>
    /// <param name="cooldownKey">What counts as "the same request".</param>
    /// <returns><see langword="true"/> if a refusal is still in force.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="cooldownKey"/> is null.</exception>
    /// <remarks>
    /// Public so the approver can consult it before releasing under a rule, so a person's explicit no
    /// outranks an Allow and a rule never resurrects it. <see cref="AskAsync(string, ApprovalPrompt, CancellationToken, string)"/> keeps its own check, so removing this one narrows nothing.
    /// </remarks>
    public bool IsInCooldown(string cooldownKey)
    {
        ArgumentNullException.ThrowIfNull(cooldownKey);

        return InCooldown(cooldownKey);
    }

    /// <summary>Holds the same request back as a person's refusal does, for one that was authorized and that keypaste then refused because asking again ends the same way.</summary>
    /// <param name="cooldownKey">What counts as "the same request".</param>
    internal void CoolDown(string cooldownKey) => _cooldowns[cooldownKey] = Deadline.Starting(_clock, Limits.DenialCooldown);

    /// <summary>Ends every refusal whose key a rule change answers, so its request is decided again by the new rule.</summary>
    /// <param name="answered">Which keys the change answers.</param>
    internal void ClearCooldowns(Func<string, bool> answered)
    {
        foreach (var key in _cooldowns.Keys.Where(answered))
        {
            _cooldowns.TryRemove(key, out _);
        }
    }

    /// <summary>How long a refusal under this key still holds the same request back, or nothing when none does.</summary>
    /// <param name="cooldownKey">What counts as "the same request".</param>
    /// <returns>The time left, measured as <see cref="IsInCooldown"/> measures it.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="cooldownKey"/> is null.</exception>
    public TimeSpan CooldownLeft(string cooldownKey)
    {
        ArgumentNullException.ThrowIfNull(cooldownKey);

        return _cooldowns.TryGetValue(cooldownKey, out var refusal) ? refusal.Standing(_clock) : TimeSpan.Zero;
    }

    /// <summary>
    /// Whether a refusal still stands, on whichever clock has run <em>least</em>.
    /// </summary>
    /// <remarks>
    /// The opposite of the rule a prompt's window uses, and deliberately. A window closes on whichever
    /// clock ran furthest, because both kinds of clock error should cost at most another prompt. A
    /// cooldown is a person's "no", so the failure to avoid is ending it early: a wall clock nudged
    /// forward, or a machine that suspended, must not become a way to ask the same question again.
    /// <see cref="Deadline"/> holds both readings so each side can pick its own direction.
    /// </remarks>
    private bool InCooldown(string cooldownKey)
    {
        if (!_cooldowns.TryGetValue(cooldownKey, out var refusal))
        {
            return false;
        }

        if (refusal.StillInForce(_clock))
        {
            return true;
        }

        _cooldowns.TryRemove(cooldownKey, out _);
        return false;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

    }

    private sealed record Asking(Asked Listed, Deadline Window, PromptTurns.Entry Entry);

    private readonly record struct Asked(ApprovalPrompt? Prompt, RunPrompt? Run, EnvReleasePrompt? Env, TerminalEditPrompt? Edit, SetPrompt? Set = null, SavePrompt? Save = null, ItemChangePrompt? Change = null);
}
