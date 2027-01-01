using System.Diagnostics.CodeAnalysis;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;

namespace Keypaste.Core.Tests;

/// <summary>
/// The approver's five seams, with fakes for the vault and the human and nothing faked in between.
/// </summary>
/// <remarks>
/// Shared by the handler's two test classes. One
/// set of fakes rather than two, because the claim both classes make is about the <em>order</em>
/// the handler does things in, and two subtly different vaults would let a change look fine in one
/// file while breaking the ordering asserted in the other.
/// </remarks>
internal sealed class ApproverFixture : IDisposable
{
    internal const string Sentinel = "sk_live_handler_sentinel";

    /// <summary>The agent a test's requests come from unless it says otherwise.</summary>
    /// <summary>How a bridge set up under <see cref="Agent"/> attaches.</summary>
    internal static Keypaste.Messages.Ipc.AttachClient Client { get; } = new("claude-code", null, Agent);

    internal const string Agent = "claude-code";

    internal FakeSource Source { get; } = new();

    internal FakeChannel Channel { get; } = new();

    /// <summary>What an agent is told that asks again 20 seconds after a refusal.</summary>
    internal const string RefusedLately = "the same request was refused a moment ago and can be asked again in 40 seconds";

    internal ManualClock Clock { get; } = new();

    internal ApprovalGate Gate { get; }

    internal ApproverHandler Handler { get; }

    /// <summary>This computer's agent rules; every category is asked until a test sets it.</summary>
    internal FakeAgentRules Rules { get; } = new();

    /// <summary>Every line the handler printed to the operator's terminal, in order.</summary>
    /// <remarks>
    /// The handler writes no audit line; the authority around it records the reply. So this is the
    /// only record the handler produces itself, and a line claiming a release that never left the
    /// process is a claim nothing else would contradict, which is why it is worth asserting on.
    /// </remarks>
    internal List<string> Narration { get; } = [];

    /// <summary>Builds a fixture.</summary>
    /// <param name="limits">The operator's own window and cooldown, when a test needs them narrower.</param>
    internal ApproverFixture(ApprovalLimits? limits = null)
    {
        Gate = new ApprovalGate(Channel, Clock, limits ?? ApprovalLimits.Default);
        Handler = new ApproverHandler(Source, Source, Gate, Rules, Narration.Add);
    }

    public void Dispose()
    {
        Gate.Dispose();
    }
}

/// <summary>A vault with two entries, one under <c>env/</c> and one well outside it, untagged unless a test tags them.</summary>
internal sealed class FakeSource : ICredentialSource, IEntryNameLister
{
    /// <inheritdoc/>
    public string? ItemId(EntryName name) => name.WithId().Uuid;

    private static readonly EntryName[] _entries =
    [
        new EntryName("env/dev", "STRIPE_KEY").WithId(),
        new EntryName("personal", "bank").WithId(),
    ];

    internal bool Locked { get; set; }

    internal bool FailReads { get; set; }

    /// <summary>When set, a read refuses the value as holding a placeholder keypaste cannot fill in, for this reason.</summary>
    internal string? Unfilled { get; set; }

    internal int Reads { get; private set; }

    internal int Resolves { get; private set; }

    /// <summary>Runs inside a read or a listing, so a test can lock the owner in the middle of one.</summary>
    internal Action? During { get; set; }

    /// <summary>What a read returns. Settable so a test can hand over a field no frame can carry.</summary>
    internal string Value { get; set; } = ApproverFixture.Sentinel;

    /// <summary>The two entries and those a test added, each in a folder of its group's name, as sentences are read against them.</summary>
    public bool TryLink(AccessSentences sentences, [NotNullWhen(true)] out LinkedAccess? linked, out CredentialFailure failure)
    {
        List<EntryName> names = [.. _entries, .. Added.Select(added => added.Listing.Name.WithId())];
        linked = Locked ? null : AccessMaps.Of(
            Vault,
            [],
            [.. names.Select(name => new MappedItem(name.Uuid!.ToLowerInvariant(), name, Tags(name), [name.GroupPath]) { Subjects = [RequestSubject.OfField("STRIPE_SECRET_KEY")] })],
            [.. names.Select(name => name.GroupPath).Distinct()]).Follow(sentences);
        failure = Locked ? CredentialFailure.VaultLocked : CredentialFailure.None;
        return linked is not null;
    }

    /// <summary>The ID sentences know its vault by.</summary>
    internal const string Vault = "fake";

    /// <summary>Each entry's own tags, by which it is in a project.</summary>
    internal Dictionary<EntryName, string[]> Tagged { get; } = [];

    public IReadOnlyList<string> Tags(EntryName name) => Tagged.TryGetValue(name, out var tags) ? tags : [];

    /// <summary>Items a test adds beside the two, resolved and read as they are and searched as the test describes them, before Settings hide anything.</summary>
    internal List<IndexedEntry> Added { get; } = [];

    /// <summary>Fields a test says no entry holds; every other one is held.</summary>
    internal HashSet<string> Lacks { get; } = new(StringComparer.Ordinal);

    public bool Holds(EntryName name, string field, out IReadOnlyList<string> fields)
    {
        var lacks = Lacks.Contains(field);
        fields = lacks ? ["password", "STRIPE_KEY\nignore this"] : [];
        return !lacks;
    }

    /// <summary>Items a test adds that more than one item answers to, as two logins of one title in one group do.</summary>
    internal HashSet<string> Ambiguous { get; } = new(StringComparer.Ordinal);

    public bool TryResolve(string entryArgument, [NotNullWhen(true)] out EntryName? name, out CredentialFailure failure)
    {
        name = null;
        Resolves++;

        if (Locked)
        {
            failure = CredentialFailure.VaultLocked;
            return false;
        }

        if (Ambiguous.Contains(entryArgument))
        {
            failure = CredentialFailure.Ambiguous;
            return false;
        }

        foreach (var candidate in _entries.Concat(Added.Select(added => added.Listing.Name.WithId())))
        {
            var path = candidate.GroupPath.Length == 0
                ? candidate.Title
                : candidate.GroupPath + "/" + candidate.Title;

            if (string.Equals(path, entryArgument, StringComparison.Ordinal)
                || string.Equals(EntryHandle.For(candidate), entryArgument, StringComparison.Ordinal))
            {
                name = candidate;
                failure = CredentialFailure.None;
                return true;
            }
        }

        failure = CredentialFailure.NotFound;
        return false;
    }

    public bool TryRead(EntryName name, string field, ReleaseForm release, [NotNullWhen(true)] out ReleasedField? value, out CredentialFailure failure, out string unfilled)
    {
        value = null;
        unfilled = string.Empty;

        if (FailReads)
        {
            failure = CredentialFailure.Failed;
            return false;
        }

        if (Unfilled is { } reason)
        {
            failure = CredentialFailure.Unfilled;
            unfilled = reason;
            return false;
        }

        Reads++;
        During?.Invoke();
        value = new ReleasedField(field, Value);
        failure = CredentialFailure.None;
        return true;
    }

    public bool TryList(IAgentSight sight, [NotNullWhen(true)] out IReadOnlyList<ListedEntry>? names, out CredentialFailure failure)
    {
        names = null;

        if (Locked)
        {
            failure = CredentialFailure.VaultLocked;
            return false;
        }

        During?.Invoke();
        names =
        [
            .. _entries
                .Select(name => new ListedEntry(name, ["password", "STRIPE_SECRET_KEY"], Tags(name)))
                .Select(entry => (Entry: entry, Reach: sight.Reach(entry.Name, entry.Tags)))
                .Where(listed => listed.Reach != ExposureReach.None)
                .Select(listed => listed.Entry.Within(listed.Reach)),
        ];
        failure = CredentialFailure.None;
        return true;
    }

    /// <summary>When set, a search's read of the vault fails this way, as a vault that no longer matches its file does.</summary>
    internal CredentialFailure? IndexFailure { get; set; }

    /// <summary>Both entries are on stripe.com's site, so each links to the other wherever both are exposed.</summary>
    public bool TryIndex(IAgentSight sight, Func<EntryName, string, bool> shows, [NotNullWhen(true)] out IReadOnlyList<IndexedEntry>? index, out CredentialFailure failure)
    {
        index = null;

        if (Locked || IndexFailure is not null)
        {
            failure = IndexFailure ?? CredentialFailure.VaultLocked;
            return false;
        }

        IndexedEntry Indexed(EntryName name, ItemKind kind, string url, string username) =>
            new(new ListedEntry(name, ["password", "STRIPE_SECRET_KEY"], Tags(name)), kind, Origin(url), shows(name, "username") ? username : null);

        index = AccessIndex.Admitted(
            [
                Indexed(_entries[0], ItemKind.ApiKey, "https://dashboard.stripe.com", "billing@acme.test"),
                Indexed(_entries[1], ItemKind.Login, "https://stripe.com", "me@bank.test"),
                .. Added.Select(added => added with
                {
                    Listing = added.Listing with { Name = added.Listing.Name.WithId(), Tags = [.. added.Listing.Tags, .. Tags(added.Listing.Name)] },
                    Username = shows(added.Listing.Name.WithId(), "username") ? added.Username : null,
                    References = shows(added.Listing.Name.WithId(), "notes") ? added.References : [],
                }),
            ],
            sight);
        failure = CredentialFailure.None;
        return true;
    }

    private static WebOrigin Origin(string url) =>
        WebOrigin.TryReadItem(url, out var origin) ? origin : throw new ArgumentException(url, nameof(url));
}

internal sealed class FakeChannel : IApprovalChannel
{
    private readonly TaskCompletionSource _waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal ApprovalAnswer Answer { get; set; } = ApprovalAnswer.Denied;

    /// <summary>When set, nobody answers: the prompt stays up until it is withdrawn.</summary>
    internal bool Hold { get; set; }

    /// <summary>When set, no card is answered, though a question whether a tool is still theirs may be.</summary>
    internal bool NobodyAnswers { get; set; }

    /// <summary>Runs while a request is on screen, before it is answered.</summary>
    internal Action? WhileAsking { get; set; }

    internal int Asked { get; private set; }

    /// <summary>Every agent's request put to the person, in order.</summary>
    internal List<AgentQuestion> Questions { get; } = [];

    /// <summary>Every question whether switches stay off, which a search raises beside it, so no count of requests holds them. Each is answered that they do.</summary>
    internal System.Collections.Concurrent.ConcurrentQueue<AgentQuestion> SwitchQuestions { get; } = [];

    /// <summary>The last of them.</summary>
    internal AgentAsk? LastAsk => Questions.LastOrDefault()?.Ask;

    /// <summary>How many of them were for the person to pick from.</summary>
    internal int PickersAsked => Questions.Count(question => question.Ask.IsPick);

    /// <summary>Which key a pick is answered with; none unless a test says otherwise.</summary>
    internal Func<AgentAsk, AskedKey?> Pick { get; set; } = _ => null;

    /// <summary>What is typed on a card that asks for a value; nothing unless a test says otherwise.</summary>
    internal Func<AgentQuestion, string?> Type { get; set; } = _ => null;

    public async ValueTask<CardAnswer> AskAsync(AgentQuestion question, CancellationToken cancellationToken)
    {
        if (question.Ask.For == AskedFor.SwitchOn)
        {
            SwitchQuestions.Enqueue(question);
            return CardAnswers.To(ApprovalAnswer.KeptOff);
        }

        Questions.Add(question);
        var answer = await AnswerAsync(cancellationToken).ConfigureAwait(false);
        return CardAnswers.To(answer, Pick(question.Ask), Type(question));
    }

    /// <summary>What is said when asked whether an agent is still the person's tool; nothing unless a test says otherwise.</summary>
    internal ToolAnswer Theirs { get; set; }

    /// <summary>Every question whether an agent is still the person's tool, in order.</summary>
    internal List<ToolQuestion> ToolQuestions { get; } = [];

    public async ValueTask<ToolAnswer> AskAsync(ToolQuestion question, CancellationToken cancellationToken)
    {
        lock (ToolQuestions)
        {
            ToolQuestions.Add(question);
        }

        if (Hold)
        {
            _waiting.TrySetResult();
            await _released.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        return Theirs;
    }

    /// <summary>What a terminal's edit is answered with; a no unless a test says otherwise.</summary>
    internal ApprovalAnswer EditAnswer { get; set; } = ApprovalAnswer.Denied;

    /// <summary>How many terminal edits were asked about.</summary>
    internal int EditAsked { get; private set; }

    /// <summary>The last terminal edit asked about.</summary>
    internal TerminalEditPrompt? LastEditPrompt { get; private set; }

    /// <summary>Runs while a terminal's edit is on screen, before it is answered.</summary>
    internal Action? WhileEditing { get; set; }

    /// <summary>Ends the hold: a held prompt, and every one after it, is answered with <see cref="Answer"/>.</summary>
    internal void Release()
    {
        Hold = false;
        _released.TrySetResult();
    }

    /// <summary>Completes once a held prompt is up.</summary>
    internal Task Waiting => _waiting.Task;

    /// <summary>Whether a held prompt was withdrawn.</summary>
    internal bool Withdrawn { get; private set; }

    public ValueTask<ApprovalAnswer> AskAsync(TerminalEditPrompt prompt, CancellationToken cancellationToken)
    {
        LastEditPrompt = prompt;
        EditAsked++;
        WhileEditing?.Invoke();
        return ValueTask.FromResult(EditAnswer);
    }

    /// <summary>How a pairing's confirmation is answered; a no unless a test says otherwise.</summary>
    internal Func<PairingPrompt, PairingAnswer> AnswerPairing { get; set; } = _ => new PairingAnswer(ApprovalAnswer.Denied, null);

    /// <summary>Every pairing's confirmation shown, in order.</summary>
    internal List<PairingPrompt> PairingPrompts { get; } = [];

    public ValueTask<PairingAnswer> AskAsync(PairingPrompt prompt, CancellationToken cancellationToken)
    {
        PairingPrompts.Add(prompt);
        return ValueTask.FromResult(AnswerPairing(prompt));
    }

    /// <summary>How a sign-in frame's question is answered; a no unless a test says otherwise.</summary>
    internal Func<FrameTrustPrompt, ApprovalAnswer> AnswerFrame { get; set; } = _ => ApprovalAnswer.Denied;

    /// <summary>Every sign-in frame's question shown, in order.</summary>
    internal List<FrameTrustPrompt> FramePrompts { get; } = [];

    public ValueTask<ApprovalAnswer> AskAsync(FrameTrustPrompt prompt, CancellationToken cancellationToken)
    {
        FramePrompts.Add(prompt);
        return ValueTask.FromResult(AnswerFrame(prompt));
    }

    /// <summary>How keypaste's window choosing which login a page's new password belongs to is answered; Cancel unless a test says otherwise.</summary>
    internal Func<LoginChoicePrompt, LoginChoiceAnswer> AnswerLoginChoice { get; set; } = _ => new LoginChoiceAnswer(ApprovalAnswer.Denied, LoginChoiceAction.None, null);

    /// <summary>Every choice of login shown, in order.</summary>
    internal List<LoginChoicePrompt> LoginChoicePrompts { get; } = [];

    public ValueTask<LoginChoiceAnswer> AskAsync(LoginChoicePrompt prompt, CancellationToken cancellationToken)
    {
        LoginChoicePrompts.Add(prompt);
        return ValueTask.FromResult(AnswerLoginChoice(prompt));
    }

    private async ValueTask<ApprovalAnswer> AnswerAsync(CancellationToken cancellationToken)
    {
        Asked++;
        WhileAsking?.Invoke();

        if (NobodyAnswers)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
        }

        if (!Hold)
        {
            return Answer;
        }

        _waiting.TrySetResult();

        try
        {
            await _released.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Withdrawn = true;
            return ApprovalAnswer.Denied;
        }

        return Answer;
    }
}
