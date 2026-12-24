using System.Diagnostics.CodeAnalysis;
using Keypaste.Core.Approval;
using Keypaste.Core.Web;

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
    internal const string Agent = "claude-code";

    internal FakeSource Source { get; } = new();

    internal FakeChannel Channel { get; } = new();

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
    public string? ItemId(EntryName name) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(name.GroupPath + "/" + name.Title)))[..32];

    private static readonly EntryName[] _entries =
    [
        new EntryName("env/dev", "STRIPE_KEY"),
        new EntryName("personal", "bank"),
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

    /// <summary>The entries asked about live every time, as a protecting tag would make them.</summary>
    internal HashSet<EntryName> Protected { get; } = [];

    /// <summary>Each entry's own tags, which a <c>tag:</c> exposure reads.</summary>
    internal Dictionary<EntryName, string[]> Tagged { get; } = [];

    public bool RequiresLiveApproval(EntryName name) => Protected.Contains(name);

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

        foreach (var candidate in _entries.Concat(Added.Select(added => added.Listing.Name)))
        {
            var path = candidate.GroupPath.Length == 0
                ? candidate.Title
                : candidate.GroupPath + "/" + candidate.Title;

            if (string.Equals(path, entryArgument, StringComparison.Ordinal)
                || EntryHandle.Names(entryArgument, candidate.Uuid is null ? candidate with { Uuid = ItemId(candidate) } : candidate))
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

    public bool TryList(EntryExposure exposure, [NotNullWhen(true)] out IReadOnlyList<ListedEntry>? names, out CredentialFailure failure)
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
                .Select(entry => (Entry: entry, Reach: exposure.Reach(entry.Name, entry.Tags)))
                .Where(listed => listed.Reach != ExposureReach.None)
                .Select(listed => listed.Entry.Within(listed.Reach)),
        ];
        failure = CredentialFailure.None;
        return true;
    }

    /// <summary>When set, a search's read of the vault fails this way, as a vault that no longer matches its file does.</summary>
    internal CredentialFailure? IndexFailure { get; set; }

    /// <summary>Whether the last search was read with hosts and references shown, or null before any.</summary>
    internal bool? IndexedWithLinkedHosts { get; private set; }

    /// <summary>Both entries are on stripe.com's site, so each links to the other wherever both are exposed.</summary>
    public bool TryIndex(EntryExposure exposure, bool showsUsername, bool showsLinkedHosts, [NotNullWhen(true)] out IReadOnlyList<IndexedEntry>? index, out CredentialFailure failure)
    {
        index = null;
        IndexedWithLinkedHosts = showsLinkedHosts;

        if (Locked || IndexFailure is not null)
        {
            failure = IndexFailure ?? CredentialFailure.VaultLocked;
            return false;
        }

        IndexedEntry Indexed(EntryName name, ItemKind kind, string url, string username) =>
            new(new ListedEntry(name, ["password", "STRIPE_SECRET_KEY"], Tags(name)), kind, Origin(url), showsUsername ? username : null);

        index = AccessIndex.Admitted(
            [
                Indexed(_entries[0], ItemKind.ApiKey, "https://dashboard.stripe.com", "billing@acme.test"),
                Indexed(_entries[1], ItemKind.Login, "https://stripe.com", "me@bank.test"),
                .. Added.Select(added => added with
                {
                    Listing = added.Listing with { Tags = [.. added.Listing.Tags, .. Tags(added.Listing.Name)] },
                    Username = showsUsername ? added.Username : null,
                    References = showsLinkedHosts ? added.References : [],
                }),
            ],
            exposure);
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

    /// <summary>Runs while a request is on screen, before it is answered.</summary>
    internal Action? WhileAsking { get; set; }

    internal int Asked { get; private set; }

    internal ApprovalPrompt? LastPrompt { get; private set; }

    internal EnvReleasePrompt? LastEnvPrompt { get; private set; }

    /// <summary>The last shell's load asked about.</summary>
    internal ShellLoadPrompt? LastShellPrompt { get; private set; }

    internal RunPrompt? LastRunPrompt { get; private set; }

    /// <summary>The last linked set asked about.</summary>
    internal SetPrompt? LastSetPrompt { get; private set; }

    /// <summary>How many linked sets were asked about, of all the prompts <see cref="Asked"/> counts.</summary>
    internal int SetsAsked { get; private set; }

    public ValueTask<ApprovalAnswer> AskAsync(SetPrompt prompt, CancellationToken cancellationToken)
    {
        LastSetPrompt = prompt;
        SetsAsked++;
        return AnswerAsync(cancellationToken);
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

    public ValueTask<ApprovalAnswer> AskAsync(ApprovalPrompt prompt, CancellationToken cancellationToken)
    {
        LastPrompt = prompt;
        return AnswerAsync(cancellationToken);
    }

    /// <summary>Which candidate a picker is answered with, by its place; none unless a test says otherwise.</summary>
    internal Func<ApprovalPrompt, int?> Pick { get; set; } = _ => null;

    /// <summary>How many pickers were asked, of all the prompts <see cref="Asked"/> counts.</summary>
    internal int PickersAsked { get; private set; }

    public async ValueTask<ItemPick> AskToPickAsync(ApprovalPrompt prompt, CancellationToken cancellationToken)
    {
        LastPrompt = prompt;
        PickersAsked++;
        var answer = await AnswerAsync(cancellationToken).ConfigureAwait(false);
        return new ItemPick(answer, Pick(prompt));
    }

    /// <summary>The value a save prompt is answered with; the answer is <see cref="Answer"/>.</summary>
    internal string? SaveValue { get; set; }

    /// <summary>The last save prompt shown.</summary>
    internal SavePrompt? LastSavePrompt { get; private set; }

    public async ValueTask<SaveAnswer> AskToSaveAsync(SavePrompt prompt, CancellationToken cancellationToken)
    {
        LastSavePrompt = prompt;
        var answer = await AnswerAsync(cancellationToken).ConfigureAwait(false);
        return new SaveAnswer(answer, SaveValue);
    }

    /// <summary>How a value prompt is answered: the answer comes from <see cref="Answer"/>, then this picks the action, value and target.</summary>
    internal Func<ValuePrompt, (ValueAction Action, string? Value, int? Target)> AnswerValue { get; set; } = _ => (ValueAction.None, null, null);

    /// <summary>Every value prompt shown, in order.</summary>
    internal List<ValuePrompt> ValuePrompts { get; } = [];

    public async ValueTask<ValueAnswer> AskForValueAsync(ValuePrompt prompt, CancellationToken cancellationToken)
    {
        ValuePrompts.Add(prompt);
        var answer = await AnswerAsync(cancellationToken).ConfigureAwait(false);
        var (action, value, target) = AnswerValue(prompt);
        return new ValueAnswer(answer, action, value, target);
    }

    /// <summary>What a stage reuse offer is answered with; Deny unless a test says otherwise.</summary>
    internal StageReuseAnswer ReuseAnswer { get; set; } = new(ApprovalAnswer.Denied, StageReuseChoice.Deny);

    /// <summary>Every stage reuse offer shown, in order.</summary>
    internal List<StageReuseOffer> ReuseOffers { get; } = [];

    public ValueTask<StageReuseAnswer> AskAsync(StageReuseOffer offer, CancellationToken cancellationToken)
    {
        ReuseOffers.Add(offer);
        return ValueTask.FromResult(ReuseAnswer);
    }

    /// <summary>Every agent-supplied value shown, in order.</summary>
    internal List<SuppliedValuePrompt> SuppliedPrompts { get; } = [];

    /// <summary>How an agent-supplied value is answered: the answer comes from <see cref="Answer"/>, then this picks the target and the replace.</summary>
    internal Func<SuppliedValuePrompt, (int? Target, bool ConfirmsReplace)> AnswerSupplied { get; set; } = _ => (0, false);

    public async ValueTask<SuppliedAnswer> AskAsync(SuppliedValuePrompt prompt, CancellationToken cancellationToken)
    {
        SuppliedPrompts.Add(prompt);
        var answer = await AnswerAsync(cancellationToken).ConfigureAwait(false);
        var (target, replace) = AnswerSupplied(prompt);
        return new SuppliedAnswer(answer, target, replace);
    }

    /// <summary>Every clash picker shown, in order.</summary>
    internal List<ClashPrompt> ClashPrompts { get; } = [];

    /// <summary>How a clash picker is answered; Deny unless a test says otherwise.</summary>
    internal Func<ClashPrompt, ClashAnswer> AnswerClash { get; set; } = _ => new ClashAnswer(ApprovalAnswer.Denied, null);

    public ValueTask<ClashAnswer> AskAsync(ClashPrompt prompt, CancellationToken cancellationToken)
    {
        ClashPrompts.Add(prompt);
        return ValueTask.FromResult(AnswerClash(prompt));
    }

    /// <summary>The last change to an item asked about.</summary>
    internal ItemChangePrompt? LastChangePrompt { get; private set; }

    public ValueTask<ApprovalAnswer> AskAsync(ItemChangePrompt prompt, CancellationToken cancellationToken)
    {
        LastChangePrompt = prompt;
        return AnswerAsync(cancellationToken);
    }

    public ValueTask<ApprovalAnswer> AskAsync(ShellLoadPrompt prompt, CancellationToken cancellationToken)
    {
        LastShellPrompt = prompt;
        return AnswerAsync(cancellationToken);
    }

    /// <summary>What a folder's allow is answered with; a no unless a test says otherwise.</summary>
    internal ApprovalAnswer FolderAnswer { get; set; } = ApprovalAnswer.Denied;

    /// <summary>The folder allows asked about, in order.</summary>
    internal List<FolderAllowPrompt> FolderPrompts { get; } = [];

    public ValueTask<ApprovalAnswer> AskAsync(FolderAllowPrompt prompt, CancellationToken cancellationToken)
    {
        FolderPrompts.Add(prompt);
        return ValueTask.FromResult(FolderAnswer);
    }

    /// <summary>What sealing a changed or unsealed file again is answered with; a no unless a test says otherwise.</summary>
    internal ApprovalAnswer SealAnswer { get; set; } = ApprovalAnswer.Denied;

    /// <summary>The changed or unsealed files asked about, in order.</summary>
    internal List<FileSealPrompt> SealPrompts { get; } = [];

    public ValueTask<ApprovalAnswer> AskAsync(FileSealPrompt prompt, CancellationToken cancellationToken)
    {
        SealPrompts.Add(prompt);
        return ValueTask.FromResult(SealAnswer);
    }

    public ValueTask<ApprovalAnswer> AskAsync(EnvReleasePrompt prompt, CancellationToken cancellationToken)
    {
        LastEnvPrompt = prompt;
        return AnswerAsync(cancellationToken);
    }

    public ValueTask<ApprovalAnswer> AskAsync(RunPrompt prompt, CancellationToken cancellationToken)
    {
        LastRunPrompt = prompt;
        return AnswerAsync(cancellationToken);
    }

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
