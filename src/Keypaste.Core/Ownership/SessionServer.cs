using Keypaste.Core.Activity;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.Home;
using Keypaste.Core.Online;
using Keypaste.Core.Settings;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;

namespace Keypaste.Core.Ownership;

/// <summary>How one owner answers agents for one unlock: everything an owner supplies, such as the desktop's prompt and log.</summary>
public sealed record SessionServerOptions
{
    /// <summary>The vault served.</summary>
    public required VaultIdentity Vault { get; init; }

    /// <summary>The unlock this serves.</summary>
    public required SessionLifetime Lifetime { get; init; }

    /// <summary>The owner's live lifetime now, which a request must belong to.</summary>
    public required Func<SessionLifetime?> CurrentLifetime { get; init; }

    /// <summary>The vault while a lifetime is live, otherwise null.</summary>
    public required Func<SessionLifetime, Vault?> UnlockedFor { get; init; }

    /// <summary>Where a person is asked.</summary>
    public required IApprovalChannel Channel { get; init; }

    /// <summary>How many requests wait for a person, and for how long.</summary>
    public ApprovalLimits Limits { get; init; } = ApprovalLimits.Default;

    /// <summary>The prompt queue this owner shares with the other vaults' owners asking the same person, or null for one of its own (THREATS.md T-11).</summary>
    public PromptTurns? Turns { get; init; }

    /// <summary>The line this process's requests to a locked vault wait in, where a request waits for the vault's reload too; null is one of this vault's own.</summary>
    public WaitingToUnlock? Line { get; init; }

    /// <summary>
    /// The audit keys of the other vaults this process holds unlocked, which write to the same audit log, so a
    /// compaction can check what their owners signed and sealed: fresh copies, which it zeroes once done; none by default.
    /// </summary>
    public Func<IReadOnlyList<AuditCheckpointKey>> OtherCheckpointKeys { get; init; } = () => [];

    /// <summary>The rules every agent's request is decided by, this vault's file under the keypaste home.</summary>
    public required IAgentRules Rules { get; init; }

    /// <summary>The runs of agents this process knows of, which outlive an unlock.</summary>
    public AgentRuns Runs { get; init; } = AgentRuns.OfThisProcess;

    /// <summary>Opens the audit log the owner records each request it answers in, or returns null when it cannot, which refuses the request before anybody is asked.</summary>
    public required Func<AuditLog?> Audit { get; init; }

    /// <summary>Where that audit log is, which the owner compacts without opening it, or null to compact nothing.</summary>
    public string? AuditPath { get; init; }

    /// <summary>How many days the person keeps the agent log for, as <c>app.toml</c> says, read each time the owner compacts it.</summary>
    public Func<int> KeepLogDays { get; init; } = () => AuditRetention.DefaultDays;

    /// <summary>How many days before it expires a card says a key does, as Settings reminds of it, read as each card is made.</summary>
    public Func<int> ExpiryReminderDays { get; init; } = () => AppSettings.DefaultExpiryReminderDays;

    /// <summary>Whether Offline mode is on, read at each check of a pairing, since an extension told to look for an update asks its browser's store.</summary>
    public Func<bool> IsOffline { get; init; } = () => false;

    /// <summary>What <c>keypaste lock</c> runs, or null to refuse it.</summary>
    public Action? LockNow { get; init; }

    /// <summary>Where the owner says what it decided, or null.</summary>
    public Action<string>? Narrate { get; init; }

    /// <summary>What time it is.</summary>
    public TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>
    /// Runs a terminal's edit, or a browser's pairing the person confirmed, on the vault of the lifetime it was asked under and
    /// saves it under the owner's claim, or null to refuse every edit and pairing. Whatever it does not save, it takes back out of
    /// the open vault before another write can start, so nothing a later save writes was refused or failed.
    /// </summary>
    public Func<SessionLifetime, Func<Vault, bool>, AgentSave>? WriteEdit { get; init; }

    /// <summary><see cref="WriteEdit"/>, telling on the same thread once the save has ended, where the owner does more before it answers; null where it does nothing more.</summary>
    public Func<SessionLifetime, Func<Vault, bool>, Action, AgentSave>? WriteTelling { get; init; }

    /// <summary>
    /// This computer's browser pairings as this owner process serves them, or null for an owner that pairs no browsers;
    /// pairing also needs <see cref="WriteEdit"/>.
    /// </summary>
    public OwnerPairings? BrowserPairings { get; init; }

    /// <summary>Told when a pairing or a trust the person made or removed was not kept, or null.</summary>
    public Action? PairingNotKept { get; init; }

    /// <summary>Told of each terminal's edit once it is saved, or null.</summary>
    public Action<EditDone>? Edited { get; init; }

    /// <summary>Told how each save the person allowed for an agent ended, on the thread that made it, or null; it must not throw.</summary>
    public Action<SaveEnd>? SaveEnded { get; init; }

    /// <summary>Makes the share service a terminal's <c>share</c> and <c>share revoke</c> go through, saving through the save it is given; null when this owner makes and ends no share links.</summary>
    public Func<Func<Action<Vault>, string?>, ShareService>? Shares { get; init; }

    /// <summary>Told of an exception no rule expected while a request was decided, or null (<see cref="SessionAuthority.Unexpected"/>).</summary>
    public Action<Exception>? Unexpected { get; init; }
}

/// <summary>
/// The gate, the handler, the authority and the listener one owner answers agents with for
/// one unlock, built once so no owner can assemble them differently.
/// </summary>
/// <remarks>
/// The authority is built before the vault's endpoint is bound, so the app answers its own Runs on its
/// launch endpoint even when the vault's cannot be bound.
/// </remarks>
public sealed class SessionServer : IDisposable
{
    private readonly ApprovalGate _gate;
    private readonly AuditSigning _signing;
    private readonly AuditCompactions _compactions;
    private ApproverListener? _listener;
    private bool _disposed;

    private SessionServer(
        SessionAuthority authority,
        ApprovalGate gate,
        AuditSigning signing,
        AuditCompactions compactions)
    {
        Authority = authority;
        _gate = gate;
        _signing = signing;
        _compactions = compactions;
    }

    /// <summary>What answers each request.</summary>
    public SessionAuthority Authority { get; }

    /// <summary>Where the person is asked, which also keeps the questions nobody answered (<see cref="ApprovalGate.Open"/>).</summary>
    public ApprovalGate Gate => _gate;

    /// <summary>What the check of the audit log at unlock against the vault's last verified checkpoint found, or null while it runs.</summary>
    public AuditAnchorCheck? AuditAnchorCheck => _signing.AnchorCheck;

    /// <summary>Lets the vault's next save keep the log in use as its anchor after a failed check, once the person has seen it.</summary>
    public void AcknowledgeAuditAnchor() => _signing.Acknowledge();

    /// <summary>Completes once the check at unlock has run.</summary>
    internal Task AuditAnchorChecked => _signing.Checked;

    /// <summary>What pairs a browser for this unlock, or null for an owner that pairs none.</summary>
    public SessionBrowsers? Browsers { get; private init; }

    /// <summary>Builds what answers agents for one unlock, binding no endpoint.</summary>
    /// <param name="options">How this owner differs.</param>
    /// <returns>The server, whose <see cref="Authority"/> answers before <see cref="Bind"/> binds the vault's endpoint, or if it never does.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is null.</exception>
    public static SessionServer Build(SessionServerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var lifetime = options.Lifetime;

        var gate = new ApprovalGate(options.Channel, options.Clock, options.Limits, options.Turns);

        var signing = new AuditSigning(options.Audit, () => options.UnlockedFor(lifetime), options.Vault, options.AuditPath, lifetime);
        signing.Start();
        signing.Checked.ContinueWith(
            _ =>
            {
                if (signing.AnchorCheck is { } check && AuditText.Fails(check))
                {
                    options.Narrate?.Invoke($"{AuditText.Kept(check)} Run 'keypaste log verify --checkpoints' to see what failed.");
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        try
        {
            var handler = new ApproverHandler(
                new VaultCredentialSource(() => options.UnlockedFor(lifetime), options.Clock, options.Vault),
                new VaultEntryNameLister(() => options.UnlockedFor(lifetime)),
                gate,
                options.Rules,
                options.Narrate)
            {
                ExpiryReminderDays = options.ExpiryReminderDays,
                Waiting = () => lifetime.Waiting,
                ReleasedBefore = () => options.AuditPath is { } log && AuditReader.TryRead(log, out var lines, out _, out _)
                    ? EntryActivity.Fold(lines, options.Vault.Key, lifetime.RulesWrite.KeptAccessId(options.Vault.Key))
                    : new AuditReleases(),
            };

            var editor = options.WriteEdit is { } write
                ? new SessionEditor(gate, options.UnlockedFor, write, options.Clock, options.Narrate, options.Edited)
                : null;

            var saver = options.WriteEdit is { } save
                ? new SessionSaver(gate, options.UnlockedFor, save, options.Clock, options.Narrate, options.SaveEnded)
                : null;

            var changer = options.WriteEdit is { } change
                ? new SessionItemChanger(gate, options.UnlockedFor, change, options.Clock, options.Narrate)
                : null;

            var values = options.WriteEdit is { } typed
                ? new SessionValues(gate, typed, options.Narrate)
                : null;

            var browsers = options.BrowserPairings is { } pairings && options.WriteEdit is { } pair
                ? new SessionBrowsers(options.Vault, lifetime, gate, options.UnlockedFor, pair, signing.Watched, pairings, options.Clock, options.Narrate, options.PairingNotKept) { IsOffline = options.IsOffline, WriteTelling = options.WriteTelling }
                : null;

            var authority = new SessionAuthority(
                options.Vault,
                options.CurrentLifetime,
                handler,
                signing.Watched,
                new SessionEnvironments(gate, options.UnlockedFor, options.Clock, options.Narrate),
                options.LockNow,
                options.Clock,
                editor,
                browsers,
                saver,
                changer,
                values)
            {
                Unexpected = options.Unexpected,
                Runs = options.Runs,
                Line = options.Line ?? new WaitingToUnlock(options.Clock),
                Staging = options.Turns?.Files ?? new AttachmentStaging(),
                Shares = options.Shares,
            };

            if (browsers is not null)
            {
                browsers.Removed += (_, pairing) => authority.Unbind(pairing);
            }

            RewriteEarlierForm(options, signing.Watched, lifetime.Id);

            var compactions = new AuditCompactions(options.AuditPath, () => options.UnlockedFor(lifetime), options.Vault, lifetime.Id, options.KeepLogDays, options.Clock, options.OtherCheckpointKeys);
            compactions.Start();
            return new SessionServer(authority, gate, signing, compactions) { Browsers = browsers };
        }
        catch
        {
            signing.Seal();
            gate.Dispose();
            throw;
        }
    }

    /// <summary>Rewrites, once, a sealed rules file an earlier keypaste wrote in its own form, recording it on its own line.</summary>
    /// <remarks>The log is opened only for a file that needs it, and nothing is rewritten unless it opens, so the rewrite is never left unrecorded.</remarks>
    private static void RewriteEarlierForm(SessionServerOptions options, Func<AuditLog?> audit, string session)
    {
        var recorder = new RequestRecorder(audit);

        if (!options.Rules.TryRewriteEarlierForm(() => recorder.Opens, Used, out var from, out _))
        {
            return;
        }

        recorder.Recorded(RequestRecords.AccessChange(
            AuditClient.Of(AuditActor.Keypaste, "keypaste", CoreInfo.Version, null),
            agent: null,
            string.Empty,
            AuditDecision.Granted,
            AuditMethod.RulesChanged,
            from == Upgrades.AgentRulesUpgrade.FirstFormat ? RewroteEarlierFormReason : RewroteSecondFormReason,
            session,
            options.Vault.Key));

        IReadOnlyList<EarlierAgent> Used() =>
            options.AuditPath is { } path && AuditReader.TryRead(path, out var lines, out _, out _)
                ? EarlierAgents.In(lines, options.Vault.Key, options.Lifetime.RulesWrite.KeptAccessId(options.Vault.Key))
                : [];
    }

    /// <summary>What the line for rewriting a rules file an earlier keypaste wrote says.</summary>
    internal const string RewroteEarlierFormReason =
        "keypaste wrote this vault's agent rules again in its own form, with its format version: each Block an earlier keypaste kept is a Never, what "
        + "it allowed asks, and the agents that used this vault are connected in it, seeing no more than they were set up to; the sites where a browser "
        + "filled a login and the usernames switch are left out";

    /// <summary>What the line for rewriting the rules file of keypaste 1.1.0 to 1.1.2 says.</summary>
    internal const string RewroteSecondFormReason =
        "keypaste wrote this vault's agent rules again in its own form, with its format version: each Never, Ask and limit is as it was, an Always "
        + "allow to use keys is for running commands, and no agent is confirmed yet as the tool it was set up for";

    /// <summary>Builds what answers agents for one unlock and binds its endpoint.</summary>
    /// <param name="pipeName">The vault's endpoint, as <see cref="ApproverEndpoint"/> names it.</param>
    /// <param name="options">How this owner differs.</param>
    /// <returns>The server, bound and not yet accepting; <see cref="RunAsync"/> accepts.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="IOException">The name is already taken. Nothing built is left behind.</exception>
    /// <exception cref="UnauthorizedAccessException">The name cannot be bound. Nothing built is left behind.</exception>
    public static SessionServer Listen(string pipeName, SessionServerOptions options)
    {
        ArgumentNullException.ThrowIfNull(pipeName);

        SessionServer? server = Build(options);

        try
        {
            server.Bind(pipeName);
            var bound = server;
            server = null;
            return bound;
        }
        finally
        {
            server?.Dispose();
        }
    }

    /// <summary>Binds the vault's endpoint, which <see cref="RunAsync"/> then accepts on.</summary>
    /// <param name="pipeName">The vault's endpoint, as <see cref="ApproverEndpoint"/> names it.</param>
    /// <exception cref="ArgumentNullException"><paramref name="pipeName"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The vault's endpoint is already bound.</exception>
    /// <exception cref="IOException">The name is already taken.</exception>
    /// <exception cref="UnauthorizedAccessException">The name cannot be bound.</exception>
    /// <exception cref="System.Net.Sockets.SocketException">On Linux and macOS, something at the name's socket path that cannot be replaced.</exception>
    public void Bind(string pipeName)
    {
        ArgumentNullException.ThrowIfNull(pipeName);
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_listener is not null)
        {
            throw new InvalidOperationException("the vault's endpoint is already bound");
        }

        _listener = new ApproverListener(pipeName, Authority, PipeCaller.Identify);
    }

    /// <summary>Accepts connections on the vault's endpoint until cancelled.</summary>
    /// <param name="cancellationToken">Cancelled to stop accepting.</param>
    /// <returns>A task that completes once the listener has stopped accepting.</returns>
    /// <exception cref="InvalidOperationException">The vault's endpoint is not bound.</exception>
    public Task RunAsync(CancellationToken cancellationToken) =>
        (_listener ?? throw new InvalidOperationException("the vault's endpoint is not bound")).RunAsync(cancellationToken);

    /// <summary>Releases the endpoint and the gate, once <see cref="RunAsync"/> has finished.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _listener?.Dispose();
        _compactions.Dispose();
        _signing.Seal();
        _gate.Dispose();
    }
}
