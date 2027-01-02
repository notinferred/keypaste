using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.HardwareKeys;
using Keypaste.Core.Home;
using Keypaste.Core.Online;
using Keypaste.Core.Ownership;
using Keypaste.Core.Projects;
using Keypaste.Core.Settings;
using Keypaste.Core.SiteIcons;

namespace Keypaste.Desktop.Session;

/// <summary>
/// Holds the unlocked vault for as long as somebody is using the app, and drops it when they stop.
/// </summary>
/// <remarks>
/// <para>
/// <b><see cref="Unlocked"/> is null while locked</b>, the shape
/// <see cref="Core.Approval.VaultCredentialSource"/> and
/// <see cref="Core.Approval.IEntryNameLister"/> take: a <c>Func&lt;Vault?&gt;</c> whose
/// null means locked.
/// </para>
/// <para>
/// <b>It holds the vault's claim while unlocked</b>, taken before the password is spent, so a vault
/// another keypaste process holds is refused by name and never opened, and it mints a fresh
/// <see cref="SessionId"/> for every unlock.
/// </para>
/// <para>
/// <b>Every lock ends the unlock's <see cref="SessionLifetime"/> first</b>, before the vault is
/// disposed, whatever the reason: manual, idle, the computer's sleep or screen lock, an access change, a replaced vault or
/// shutdown. That one transition is what withdraws requests an agent has waiting
///; a reload withdraws them too, keeping the lifetime.
/// </para>
/// <para>
/// <b>Another program's save is merged through the owner serving the unlock</b>. Every write, reload,
/// access change and merge holds one edit gate, so an edit made during a merge waits and then applies by name to the
/// merged copy, and a save refused because the file changed merges at once. A lock never waits for that gate.
/// </para>
/// <para>
/// <b>It names no Avalonia type, and must not.</b> Everything below is testable with a
/// <see cref="TimeProvider"/> and no application, no window and no display — which is where the
/// security assertions live (docs/development.md requires tests on the secret path). A dispatcher timer would have been fewer lines and
/// would have made the whole idle policy untestable.
/// </para>
/// </remarks>
internal sealed class AppVaultSession : IDisposable, IIdleWatched, IWatchedVault
{
    /// <summary>The shipped default, and what any unreadable setting falls back to.</summary>
    internal static readonly TimeSpan DefaultIdleTimeout = TimeSpan.FromMinutes(30);

    /// <summary>The shortest idle timeout the settings screen will accept.</summary>
    internal static readonly TimeSpan MinimumIdleTimeout = TimeSpan.FromMinutes(1);

    /// <summary>
    /// The longest idle timeout the settings screen will accept.
    /// </summary>
    /// <remarks>
    /// There is deliberately no "never". It would be the one setting that quietly turns off idle
    /// locking, and a vault left open all night is the threat idle
    /// locking answers. Eight hours is long enough to cover a working day without being an
    /// off switch wearing a number.
    /// </remarks>
    internal static readonly TimeSpan MaximumIdleTimeout = TimeSpan.FromHours(8);

    /// <summary>How long before locking the user is warned.</summary>
    internal static readonly TimeSpan WarningWindow = TimeSpan.FromSeconds(30);

    /// <summary>How often a vault another process held at a refused unlock is tried again, until it is free.</summary>
    internal static readonly TimeSpan HolderCheck = TimeSpan.FromSeconds(3);

    private readonly Lock _gate = new();
    private readonly Lock _editGate = new();
    private readonly Lock _claiming = new();
    private readonly Lock _unsavedGate = new();
    private readonly List<EntryName> _unsaved = [];
    private readonly HashSet<EntryName> _unsavedNames = [];
    private readonly TimeProvider _clock;
    private readonly string _home;
    private Core.Audit.AuditAnchor? _auditAnchorAtUnlock;

    private Vault? _vault;
    private VaultReads? _reads;
    private HardwareKey? _hardwareKey;
    private HardwareKey? _waitingKey;
    private VaultClaim? _claim;
    private VaultClaim? _restoring;
    private AskedUnlock? _asked;
    private SessionLifetime? _lifetime;
    private SavedSiteIcons? _siteIcons;
    private OwnerMerge? _ownerMerge;
    private MergeResult? _refusal;
    private VaultLeftBehind? _leftBehind;
    private UnlockUpgrade _upgrade;
    private bool _unflushed;
    private ITimer? _timer;
    private ITimer? _holderWatch;
    private string? _heldPath;
    private DateTimeOffset _activityWall;
    private long _activityStamp;
    private TimeSpan _idleTimeout;
    private bool _warned;
    private bool _disposed;
    private Task _lockFinished = Task.CompletedTask;
    private VaultReads? _finishingReads;
    private VaultClaim? _finishingClaim;
    private bool _finishingUses;
    private bool _usesNotSaved;
    private VaultLockReason? _lockUnsaid;
    private DroppedEdit? _lockedVault;

    /// <param name="keyDerivation">What vaults are created with and called weak against.</param>
    /// <param name="clock">The clock idleness is measured on.</param>
    /// <param name="idleTimeout">How long the app may sit untouched, or null for the default.</param>
    /// <param name="home">keypaste's home, where the vault's claim is kept; null resolves it as the app does.</param>
    /// <param name="hardwareKeys">What reaches hardware keys, or null where none can be reached.</param>
    /// <param name="quickUnlock">What a quick unlock asks, Windows Hello or Touch ID, or null where the app offers none.</param>
    internal AppVaultSession(
        KeyDerivationPolicy keyDerivation,
        TimeProvider clock,
        TimeSpan? idleTimeout = null,
        string? home = null,
        IChallengeResponseDevice? hardwareKeys = null,
        IQuickUnlockKeys? quickUnlock = null)
    {
        ArgumentNullException.ThrowIfNull(keyDerivation);
        ArgumentNullException.ThrowIfNull(clock);

        KeyDerivation = keyDerivation;
        _clock = clock;
        _idleTimeout = Clamp(idleTimeout ?? DefaultIdleTimeout);
        _home = home ?? KeypasteHome.Resolve(Environment.GetEnvironmentVariable(KeypasteHome.EnvironmentVariable));
        Internet = InternetAccess.ForHome(_home);
        HardwareKeys = hardwareKeys;
        QuickUnlock = quickUnlock is null ? null : new QuickUnlockCopies(quickUnlock);
        Changes = new VaultChanges(ReadOnlyNow);
    }

    /// <summary>The way to the internet a terminal's share takes through this session: the app's own, or one that reads this home's settings.</summary>
    internal InternetAccess Internet { get; init; }

    /// <summary>Whether a crash report was kept of the last upgrade that answered <see cref="UnlockOutcome.UpgradeStopped"/>.</summary>
    internal bool IsUpgradeReported { get; private set; }

    /// <summary>Whether that upgrade is known to have stopped before it wrote the file.</summary>
    internal bool IsUpgradeFileUnchanged { get; private set; }

    /// <summary>What vaults are created with and called weak against.</summary>
    internal KeyDerivationPolicy KeyDerivation { get; }

    /// <summary>What reaches hardware keys, or null where none can be reached.</summary>
    internal IChallengeResponseDevice? HardwareKeys { get; }

    /// <summary>The copies a quick unlock opens a locked vault from, or null where the app offers none.</summary>
    internal QuickUnlockCopies? QuickUnlock { get; }

    /// <summary>What a refused quick unlock came to, when <see cref="TryResume"/> answered <see cref="UnlockOutcome.QuickUnlockRefused"/>.</summary>
    internal QuickUnlockOutcome? LastQuickUnlock { get; private set; }

    /// <summary>Opens a vault under a claim with a password, keyfile and hardware key, as <see cref="Vault.Open(VaultClaim, string, ReadOnlySpan{char}, string?, HardwareKey?)"/> does.</summary>
    internal delegate Vault VaultOpener(VaultClaim claim, string path, ReadOnlySpan<char> password, string? keyfilePath, HardwareKey? hardwareKey);

    /// <summary>What opens the vault again under its new factors after an access change; <see cref="Vault.Open(VaultClaim, string, ReadOnlySpan{char}, string?, HardwareKey?)"/> unless a test gives another.</summary>
    internal VaultOpener ReopenAfterAccessChange { get; init; } = Vault.Open;

    /// <summary>Whether a lock for <paramref name="reason"/> leaves the vault's quick unlock copy, so it can be resumed without its password.</summary>
    /// <remarks>
    /// A person's own locks and the idle lock do, and none leaves a copy still being made. A lock another program asked for, a vault replaced, a key that
    /// changed and quitting force the full unlock.
    /// </remarks>
    internal static bool AllowsQuickResume(VaultLockReason reason) =>
        reason is VaultLockReason.Idle or VaultLockReason.Manual or VaultLockReason.Closed or VaultLockReason.Slept or VaultLockReason.ScreenLocked;

    /// <summary>Raised with <see langword="true"/> when a hardware key this session asked waits to be touched, and <see langword="false"/> when it stops.</summary>
    /// <remarks>Raised on whichever thread asked or answered, which may be the UI thread pumping a save.</remarks>
    internal event EventHandler<bool>? WaitingForTouch;

    /// <summary>Why the last unlock was refused as <see cref="UnlockOutcome.HardwareKeyFailed"/>.</summary>
    internal HardwareKeyException? LastHardwareKeyFailure { get; private set; }

    /// <summary>The hardware key slot the open vault uses, or null when it uses none or is locked.</summary>
    internal int? HardwareKeySlot
    {
        get
        {
            lock (_gate)
            {
                return _vault is null ? null : _hardwareKey?.Slot;
            }
        }
    }

    /// <summary>A factor answered by <paramref name="slot"/> of the connected key, whose touch this session reports.</summary>
    /// <exception cref="InvalidOperationException">This session reaches no hardware keys.</exception>
    internal HardwareKey NewHardwareKey(int slot)
    {
        var key = new HardwareKey(
            HardwareKeys ?? throw new InvalidOperationException("This session reaches no hardware keys."), slot);
        key.WaitingForTouch += OnWaitingForTouch;
        return key;
    }

    /// <summary>Stops waiting for whichever hardware key is waiting to be touched, so what asked it fails and writes nothing.</summary>
    internal void CancelHardwareKeyWait()
    {
        HardwareKey? waiting;
        lock (_gate)
        {
            waiting = _waitingKey;
        }

        waiting?.CancelWait();
    }

    private void OnWaitingForTouch(object? sender, bool waiting)
    {
        lock (_gate)
        {
            if (waiting)
            {
                _waitingKey = sender as HardwareKey;
            }
            else if (ReferenceEquals(_waitingKey, sender))
            {
                _waitingKey = null;
            }
        }

        WaitingForTouch?.Invoke(this, waiting);
    }

    /// <summary>Raised once the vault is closed to new reads, after it has been disposed unless a read borrowed it, then within <see cref="VaultReads.FinishWithin"/>.</summary>
    internal event EventHandler<VaultLockReason>? Locked;

    /// <summary>Raised after a vault has been opened or created, with its session in place.</summary>
    internal event EventHandler? Opened;

    /// <summary>
    /// Raised when the open vault changes, naming what the change touched, before the change is saved.
    /// </summary>
    /// <remarks>
    /// Forwarded from whichever vault is open, so what agents were given from an entry is withdrawn
    /// when it changes, and everything when the vault's access does.
    /// </remarks>
    internal event EventHandler<VaultEdit>? Edited;

    /// <summary>Raised after the open vault has been saved, forwarded from whichever vault is open.</summary>
    /// <remarks>Subscribing here rather than to a vault keeps working after an access change replaces it.</remarks>
    internal event EventHandler? Saved;

    /// <summary>Raised once the types a person set are recorded in this computer's rules, which are written only after the save <see cref="Saved"/> tells of.</summary>
    internal event EventHandler? TypesConfirmed;

    /// <summary>
    /// Merges another program's save for the owner serving one unlock, as <see cref="SessionAuthority.Merge(Vault, Func{Vault, bool}, string)"/>
    /// does: withdrawing, merging and saving, recording a saved merge and handing the merged copy to <c>swap</c>.
    /// </summary>
    internal delegate VaultMergeSave OwnerMerge(Vault open, Func<Vault, bool> swap);

    /// <summary>Raised after each merge of another program's save, on the thread that merged, once the merged copy is in place; a lock the merge calls for follows it.</summary>
    internal event EventHandler<MergeResult>? Merged;

    /// <summary>Whether another program's save is merged here, through an owner serving this unlock; otherwise it is only refused, until a reload.</summary>
    internal bool Merges
    {
        get
        {
            lock (_gate)
            {
                return _vault is not null && _ownerMerge is not null;
            }
        }
    }

    /// <summary>Has <paramref name="merge"/> merge another program's save for <paramref name="lifetime"/>'s unlock, until it ends; null stops it.</summary>
    /// <param name="lifetime">The unlock the owner serves; a lifetime no longer current is ignored.</param>
    /// <param name="merge">The owner's merge.</param>
    internal void MergeThrough(SessionLifetime lifetime, OwnerMerge? merge)
    {
        ArgumentNullException.ThrowIfNull(lifetime);

        lock (_gate)
        {
            if (ReferenceEquals(lifetime, _lifetime))
            {
                _ownerMerge = merge;
            }
        }
    }

    /// <summary>Puts what is open over the file that was offered to be replaced, keeping that file as a backup, and over no other.</summary>
    /// <param name="offered">The refusal of the file keypaste read and could not open, or null when there was no file.</param>
    /// <returns>Why it did not, or null.</returns>
    internal string? SaveOpenCopyOverFile(MergeResult? offered)
    {
        var merging = Merging.None;

        try
        {
            lock (_editGate)
            {
                return SaveOver(offered, out merging);
            }
        }
        finally
        {
            Finish(merging);
        }
    }

    private string? SaveOver(MergeResult? offered, out Merging merging)
    {
        merging = Merging.None;

        if (Unlocked is not { } vault)
        {
            return "The vault is locked.";
        }

        if (offered is null)
        {
            if (File.Exists(vault.Path))
            {
                return Resources.Strings.SaveOverChangedFile;
            }
        }
        else
        {
            if (SourceSnapshot.Digest(vault.Path) is not { } now)
            {
                return File.Exists(vault.Path) ? Resources.Strings.SaveOverUnreadFile : Resources.Strings.SaveOverChangedFile;
            }

            if (!offered.OffersSaveOver)
            {
                return Resources.Strings.SaveOverLeftTheFile;
            }

            if (!Same(offered.FileDigest, now))
            {
                return Resources.Strings.SaveOverChangedFile;
            }

            // What could not be opened once, as with no memory left, may open now.
            merging = MergeNow(again: true);

            if (merging.Result is not { CanBeSavedOver: true } again)
            {
                return merging.Result switch
                {
                    _ when Unlocked is null => "The vault is locked.",
                    { Outcome: VaultMergeSaveOutcome.Locked } => "The vault is locked.",
                    { Outcome: VaultMergeSaveOutcome.Unreadable } => Resources.Strings.SaveOverUnreadFile,
                    { Outcome: VaultMergeSaveOutcome.ChangedAgain } => Resources.Strings.SaveOverChangedFile,
                    { Refused: true } => Resources.Strings.SaveOverLeftTheFile,
                    _ => Resources.Strings.SaveOverReadableFile,
                };
            }

            if (!Same(again.FileDigest, offered.FileDigest))
            {
                return Resources.Strings.SaveOverChangedFile;
            }
        }

        try
        {
            vault.SaveOverwriting(offered?.FileDigest);

            lock (_gate)
            {
                ForgetRefusal();
            }

            return null;
        }
        catch (VaultChangedOnDiskException)
        {
            return Resources.Strings.SaveOverChangedFile;
        }
        catch (Exception ex) when (ex is ObjectDisposedException || (ex is VaultException && vault.IsClosed))
        {
            return "The vault is locked.";
        }
        catch (Exception ex) when (ex is VaultException or IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }

    TimeProvider IWatchedVault.Clock => _clock;

    Vault? IWatchedVault.Open => Unlocked;

    /// <summary>The sync tools' conflicted copies its file watch finds beside the unlocked vault.</summary>
    internal ConflictedCopies ConflictedCopies { get; } = new();

    ConflictedCopies IWatchedVault.ConflictedCopies => ConflictedCopies;

    bool IWatchedVault.MergesAnotherSave => (MergeRefusal() is not { } refusal || (refusal.FileDigest is not null && TriesAgain(refusal))) && Merges;

    void IWatchedVault.MergeAnotherSave() => Merge();

    event EventHandler? IWatchedVault.Opened
    {
        add => Opened += value;
        remove => Opened -= value;
    }

    event EventHandler? IWatchedVault.Locked
    {
        add => LockedForWatch += value;
        remove => LockedForWatch -= value;
    }

    private event EventHandler? LockedForWatch;

    /// <summary>The last merge's refusal, while the file still holds the bytes it refused, or one saying the file can't be read once that has lasted; null otherwise.</summary>
    /// <remarks>Hashes the file, as the status line's comparison does. The watch and the poll merge again only once this is null or <see cref="TriesAgain"/>.</remarks>
    internal MergeResult? MergeRefusal()
    {
        string? path;
        MergeResult? refusal;

        lock (_gate)
        {
            path = _vault?.Path;
            refusal = _refusal;
        }

        if (path is null)
        {
            return null;
        }

        var digest = SourceSnapshot.Digest(path);

        lock (_gate)
        {
            _unreadSince = digest is null ? _unreadSince ?? _clock.GetUtcNow() : null;

            return _unreadSince is { } since ? (HasLasted(since) ? Unread(path, since) : null)
                : refusal is not null && Same(refusal.FileDigest, digest) ? Seen(refusal)
                : null;
        }
    }

    // Since when the file could not be read, each time it was looked at; null while it can be.
    private DateTimeOffset? _unreadSince;

    private static MergeResult Unread(string path, DateTimeOffset since) =>
        new(VaultMergeSaveOutcome.Unreadable, $"Could not read '{path}'.", null, [], false, since) { WasNotRead = true };

    /// <summary>A refusal as it stands now that the file was seen to hold the same bytes again.</summary>
    private MergeResult Seen(MergeResult refusal) => refusal with { IsSettled = HasLasted(refusal.Since) };

    /// <summary>keypaste's home, where the vault's claim is kept.</summary>
    internal string Home => _home;

    /// <summary>The log checkpoint read at unlock, if any, so later saves cannot move the comparison point.</summary>
    internal Core.Audit.AuditAnchor? AuditAnchorAtUnlock => _auditAnchorAtUnlock;

    /// <summary>What is set for agents about one item, read once for all a screen says of it.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="item">The item's UUID as hex, or null for one that has none.</param>
    /// <returns>It, for that item alone.</returns>
    internal ItemAccess ReadItemAccess(Vault vault, string? item) =>
        new(vault, Identity, item, RulesOf(vault).TryRead(out var rules, out _) ? rules : null, Clock);

    /// <summary>This computer's agent rules for the open vault, read only; the defaults when none can be read, since agents are then refused every value.</summary>
    /// <param name="vault">The open vault, whose record seals them.</param>
    /// <returns>The rules.</returns>
    internal Core.Agents.AgentRules ReadAgentRules(Vault vault) =>
        RulesOf(vault).TryRead(out var rules, out _) ? rules : Core.Agents.AgentRules.Defaults;

    /// <summary>What is set for agents in the open vault, read against its items; null when keypaste can't say which vault it is.</summary>
    /// <param name="vault">The open vault.</param>
    /// <returns>It.</returns>
    internal Access.LinkedAccess? ReadAccess(Vault vault) =>
        Identity is { } identity ? Access.LinkedAccess.Read(vault, identity, ReadAgentRules(vault).Sentences) : null;

    /// <summary>The items agents may do more with once they are out of environments.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="leaving">Each item and the tags it loses.</param>
    /// <returns>Those items.</returns>
    internal IReadOnlyList<EntryName> LooserOnceOut(Vault vault, IReadOnlyList<ProjectTagged> leaving) =>
        leaving.Count > 0 && ReadAccess(vault) is { } access
            ? [.. leaving.Where(item => Access.AgentGain.IsByLeaving(access, vault, item, Clock.GetUtcNow())).Select(item => item.Entry)]
            : [];

    private Core.Agents.IAgentRules RulesOf(Vault vault) =>
        CurrentUnlock is { } unlock ? RulesOf(vault, unlock.Identity, unlock.Lifetime.RulesWrite) : Core.Agents.IAgentRules.Defaults;

    private Core.Agents.SealedAgentRules RulesOf(Vault vault, VaultIdentity identity, Core.Agents.RulesWrite writing) =>
        new(
            Core.Agents.AgentRulesFile.For(_home, identity),
            () => vault,
            writing,
            _ => new Core.Agents.AgentSave(Core.Agents.AgentSaveOutcome.Refused, "reading only"),
            Core.Agents.AgentRulesFile.Shared(_home));

    /// <summary>
    /// Records, under the seal of this computer's agent rules, the type the person set in this app for each of an item's fields, so a looser
    /// type another program or a synced copy writes there later keeps the stricter rule until the person confirms it here.
    /// </summary>
    /// <param name="name">The item, as saved.</param>
    /// <param name="typed">Each field's name and the type the person gave it.</param>
    /// <param name="lifetime">The unlock that accepted the edit, when a queued save must remain bound to it.</param>
    /// <returns>Null once every type is recorded, nothing to record included; otherwise what the person is told, naming no value.</returns>
    internal string? ConfirmTypes(EntryName name, IReadOnlyList<(string Field, FieldType Type)> typed, SessionLifetime? lifetime = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(typed);

        if (typed.Count == 0)
        {
            return null;
        }

        using var read = Read();

        if (read.Vault is not { } vault || (lifetime is not null && !ReferenceEquals(UnlockedFor(lifetime), vault))
            || CurrentUnlock is not { } unlock || vault.EntryUuid(name) is not { } item)
        {
            return TypesUnrecorded("the vault locked or the item moved");
        }

        var rules = new Core.Agents.SealedAgentRules(
            Core.Agents.AgentRulesFile.For(_home, unlock.Identity),
            () => vault,
            unlock.Lifetime.RulesWrite,
            edit => SessionHost.Saved(lifetime is null ? Write(edit, changed => changed) : WriteFor(lifetime, edit, changed => changed, lockApart: false)),
            Core.Agents.AgentRulesFile.Shared(_home));

        if (!rules.TryRecord(held => typed.Aggregate(held, (each, field) => each.Confirming(new Access.ConfirmedType(item, field.Field, field.Type))), out var problem))
        {
            return TypesUnrecorded(problem);
        }

        TypesConfirmed?.Invoke(this, EventArgs.Empty);
        return null;
    }

    /// <summary>What the person is told when the types they set could not be recorded on this computer.</summary>
    private static string TypesUnrecorded(string why) =>
        $"Saved, but keypaste could not record the field types on this computer ({why}). Until it can, agents get those fields as their stricter earlier types; set the types again to retry.";

    /// <summary>Records in the home's audit log a kind change that moved fields from one fixed type to another.</summary>
    /// <param name="name">The item.</param>
    /// <param name="to">The kind it now has.</param>
    /// <param name="moves">The fields it moved.</param>
    /// <param name="confirmed">Whether the person confirmed a prompt naming the moves agents' rules release more freely.</param>
    /// <returns>Whether the line was written.</returns>
    internal bool RecordKindChange(EntryName name, ItemKind to, IReadOnlyList<Core.Agents.TypeMove> moves, bool confirmed)
    {
        using var log = Core.Audit.AuditLog.TryOpen(KeypasteHome.AuditPath(_home), _clock, out var opened, out _) ? opened : null;

        return log is not null && log.TryAppend(
            RequestRecords.KindChange(Core.Audit.AuditClient.Of(Core.Audit.AuditActor.Person, SessionHost.Surface, CoreInfo.Version, null), name, to, moves, confirmed, Lifetime?.Id, Identity?.Key),
            out _);
    }

    /// <summary>Records in the home's audit log the person's pick, in Projects, of the item that answers for a clashing variable; never a value.</summary>
    /// <param name="clash">The clash.</param>
    /// <param name="holder">The index of the holder picked.</param>
    /// <returns>Whether the line was written.</returns>
    internal bool RecordPick(EnvClash clash, int holder)
    {
        ArgumentNullException.ThrowIfNull(clash);

        using var log = Core.Audit.AuditLog.TryOpen(KeypasteHome.AuditPath(_home), _clock, out var opened, out _) ? opened : null;

        return log is not null && log.TryAppend(
            RequestRecords.Pick(Core.Audit.AuditClient.Of(Core.Audit.AuditActor.Person, SessionHost.Surface, CoreInfo.Version, null), clash, holder, RequestRecords.Projects, Lifetime?.Id, Identity?.Key),
            out _);
    }

    /// <summary>
    /// The items the open vault changed since it was opened or last saved, which a reload discards: names
    /// only, in the order they were first changed, and none for a change that named no item.
    /// </summary>
    internal IReadOnlyList<EntryName> Unsaved
    {
        get
        {
            lock (_unsavedGate)
            {
                return [.. _unsaved];
            }
        }
    }

    /// <summary>Whether the open vault changed an item since it was opened or last saved, without copying <see cref="Unsaved"/>.</summary>
    internal bool HasUnsaved
    {
        get
        {
            lock (_unsavedGate)
            {
                return _unsaved.Count > 0;
            }
        }
    }

    /// <summary>The project folders whose <c>.env</c> this unlock's vault keeps up to date, or null while locked. The answer ends with the unlock.</summary>
    internal Core.Projects.KeptEnvFiles? EnvFiles()
    {
        return Identity is { } identity && LifetimeNow() is { } lifetime
            ? new Core.Projects.KeptEnvFiles(
                _home, identity, () => UnlockedFor(lifetime), SavesFolders(lifetime), Append, new Core.Processes.SystemProcessRunner(), _clock,
                Core.Audit.AuditClient.Of(Core.Audit.AuditActor.Person, SessionHost.Surface, CoreInfo.Version, null), lifetime.Id)
            : null;

        bool Append(Core.Audit.AuditRecord record)
        {
            using var log = Core.Audit.AuditLog.TryOpen(KeypasteHome.AuditPath(_home), _clock, out var opened, out _) ? opened : null;
            return log is not null && log.TryAppend(record, out _);
        }
    }

    private Func<Func<Vault, bool>, Core.Agents.AgentSave> SavesFolders(SessionLifetime lifetime) =>
        edit => SessionHost.Saved(WriteFor(lifetime, edit, changed => changed, lockApart: false, DroppedEdit.Nothing));

    /// <summary>The open vault's identity, or <see langword="null"/> when locked.</summary>
    internal VaultIdentity? Identity
    {
        get
        {
            lock (_gate)
            {
                return _claim?.Vault;
            }
        }
    }

    /// <summary>The open vault's identity and its unlock, or <see langword="null"/> when locked.</summary>
    internal (VaultIdentity Identity, SessionLifetime Lifetime)? CurrentUnlock
    {
        get
        {
            lock (_gate)
            {
                return _claim is { } claim && _lifetime is { } lifetime ? (claim.Vault, lifetime) : null;
            }
        }
    }

    /// <summary>This process as the vault's claim names it, or <see langword="null"/> when locked.</summary>
    internal VaultOwner? Owner
    {
        get
        {
            lock (_gate)
            {
                return _claim?.Owner;
            }
        }
    }

    /// <summary>This unlock's session identifier, or <see langword="null"/> when locked.</summary>
    internal string? SessionId
    {
        get
        {
            lock (_gate)
            {
                return _lifetime?.Id;
            }
        }
    }

    /// <summary>
    /// This unlock's lifetime as agents may be answered under it, or <see langword="null"/> when
    /// locked or past its idle deadline.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Reading this is not activity.</b> Agents are answered through it, and their
    /// traffic cannot extend the idle deadline, so it never marks activity.
    /// </para>
    /// <para>
    /// <b>A deadline that has passed is honoured here, not only by the timer.</b> A machine that
    /// slept past it wakes with the timer still pending, and an agent's request can arrive before
    /// anybody activates the window. The request is refused and the lock is taken on the thread pool,
    /// never on the caller's thread, which may be the listener the lock stops.
    /// </para>
    /// </remarks>
    internal SessionLifetime? Lifetime
    {
        get
        {
            lock (_gate)
            {
                if (_vault is null)
                {
                    return null;
                }

                if (Idle() < _idleTimeout)
                {
                    return _lifetime;
                }
            }

            ThreadPool.QueueUserWorkItem(_ => Reevaluate());
            return null;
        }
    }

    /// <summary>The open vault, while <paramref name="lifetime"/> is still the current one.</summary>
    /// <param name="lifetime">The lifetime a request belongs to.</param>
    /// <returns>The vault, or <see langword="null"/> once that lifetime has ended.</returns>
    /// <remarks>So a request begun under one unlock can never read the vault a later unlock opened.</remarks>
    internal Vault? UnlockedFor(SessionLifetime lifetime)
    {
        lock (_gate)
        {
            return ReferenceEquals(lifetime, _lifetime) && lifetime.IsLive ? _vault : null;
        }
    }

    /// <summary>Why the last unlock or create was refused as <see cref="UnlockOutcome.HeldElsewhere"/>, until that vault is free again.</summary>
    internal string? HeldElsewhere { get; private set; }

    /// <summary>The process that held the vault when the last unlock or create was refused, when it named itself, until that vault is free again.</summary>
    /// <remarks>The vault's claim is tried every <see cref="HolderCheck"/> meanwhile, since a holder from the command line names no endpoint to ask.</remarks>
    internal VaultOwner? HeldBy { get; private set; }

    /// <summary>Raised, on the clock's thread, once the vault <see cref="HeldBy"/> named a holder for is free again and both are cleared.</summary>
    internal event EventHandler? HolderLeft;

    /// <summary>Raised once per idle period, <see cref="WarningWindow"/> before locking.</summary>
    internal event EventHandler<TimeSpan>? LockingSoon;

    /// <summary>The open vault, or <see langword="null"/> when locked, to test or hand on; reading it takes <see cref="Read"/>.</summary>
    /// <remarks>A lock or a merge on another thread can close it at any moment.</remarks>
    internal Vault? Unlocked
    {
        get
        {
            lock (_gate)
            {
                return _vault;
            }
        }
    }

    /// <summary>
    /// Whether the open vault can be changed, and the commands that change it. The file is asked at the unlock, at the file watch's poll and
    /// after a write that says something else, since it can be marked and unmarked while the vault is open.
    /// </summary>
    internal VaultChanges Changes { get; }

    private string? ReadOnlyNow() => Unlocked is not { WriteBlock: { } block } ? null : block switch
    {
        VaultWriteBlock.Upgrade => Resources.Strings.ReadOnlyUntilUpgraded,
        VaultWriteBlock.Locked => Resources.Strings.ReadOnlyTheVaultFileIsLocked,
        VaultWriteBlock.Folder => Resources.Strings.ReadOnlyTheVaultFolderCantBeWritten,
        VaultWriteBlock.Disk => Resources.Strings.ReadOnlyTheVaultDiskCantBeWritten,
        _ => Resources.Strings.ReadOnlyTheVaultFileCantBeWritten,
    };

    // When the person last changed each item in this app's pane this run, by the item's UUID; the vault keeps no actor, so this is what says "by you".
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTimeOffset> _personChanged = new(StringComparer.Ordinal);

    /// <summary>Notes that the person just changed an item in the pane, so its Changed row can say "by you" while this run lasts.</summary>
    /// <param name="uuid">The item's UUID as hex.</param>
    /// <param name="at">When, or null for now.</param>
    internal void NotePersonChanged(string uuid, DateTimeOffset? at = null) => _personChanged[uuid] = at ?? _clock.GetUtcNow();

    /// <summary>Whether the person's own change in this run is the item's last, made within two seconds of <paramref name="modified"/>.</summary>
    /// <param name="uuid">The item's UUID as hex.</param>
    /// <param name="modified">When the item last changed.</param>
    internal bool PersonChanged(string uuid, DateTimeOffset modified) =>
        _personChanged.TryGetValue(uuid, out var at) && (modified - at).Duration() <= TimeSpan.FromSeconds(2);

    // When the person deleted each item in Trash in this app this run; the vault keeps no actor for a delete either.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<RecycledEntryId, DateTimeOffset> _personDeleted = new();

    /// <summary>Notes that the person just deleted an item, so Trash can say "by you" while this run lasts.</summary>
    /// <param name="id">The item's identity in Trash.</param>
    /// <param name="at">When, or null for now.</param>
    internal void NotePersonDeleted(RecycledEntryId id, DateTimeOffset? at = null) => _personDeleted[id] = at ?? _clock.GetUtcNow();

    /// <summary>Whether the person's own delete in this run is the one made at <paramref name="deleted"/>, within two seconds.</summary>
    internal bool PersonDeleted(RecycledEntryId id, DateTimeOffset deleted) =>
        _personDeleted.TryGetValue(id, out var at) && (deleted - at).Duration() <= TimeSpan.FromSeconds(2);

    /// <summary>Borrows the open vault for one read, which keeps that copy open until it is disposed.</summary>
    /// <returns>The read, whose <see cref="VaultRead.Vault"/> is null when locked.</returns>
    /// <remarks>
    /// A lock or a merge refuses new reads of the copy at once, new reads borrowing the merged copy, and closes it when the
    /// reads already under way are disposed, or after <see cref="VaultReads.FinishWithin"/>, when a read still going sees it
    /// closed. Neither waits for a read, so a read may call back into the session, lock it or write through it.
    /// </remarks>
    internal VaultRead Read()
    {
        lock (_gate)
        {
            return _reads?.Borrow() ?? VaultRead.Locked;
        }
    }

    private VaultRead ReadUnder(SessionLifetime? lifetime)
    {
        lock (_gate)
        {
            return lifetime is not null && ReferenceEquals(lifetime, _lifetime) ? Read() : VaultRead.Locked;
        }
    }

    /// <summary>Whether the open vault lost a version a saved edit replaced, a save that merged another program's change included.</summary>
    /// <param name="replaced">What the edit replaced, or null when it never ran.</param>
    /// <returns>True when one is lost; false while locked, when nobody is told.</returns>
    internal bool HasLost(ReplacedVersions? replaced) => replaced is not null && Read(replaced.AreLostFrom, locked: false);

    /// <summary>Reads the open vault once, borrowing it as <see cref="Read()"/> does.</summary>
    /// <typeparam name="T">What the read answers.</typeparam>
    /// <param name="read">The read, whose answer must not keep the vault or read it later.</param>
    /// <param name="locked">The answer while locked, and where a lock closed the copy before the read was done with it.</param>
    /// <returns>What <paramref name="read"/> answered, or <paramref name="locked"/>.</returns>
    internal T Read<T>(Func<Vault, T> read, T locked) => Answer(Read(), read, locked);

    /// <summary>Reads as <see cref="Read{T}"/> does, but only the vault <paramref name="lifetime"/> unlocked, never one opened since.</summary>
    /// <typeparam name="T">What the read answers.</typeparam>
    /// <param name="lifetime">The unlock the read belongs to.</param>
    /// <param name="read">The read, whose answer must not keep the vault or read it later.</param>
    /// <param name="locked">The answer once that unlock has ended.</param>
    /// <returns>What <paramref name="read"/> answered, or <paramref name="locked"/>.</returns>
    internal T ReadFor<T>(SessionLifetime? lifetime, Func<Vault, T> read, T locked) => Answer(ReadUnder(lifetime), read, locked);

    private static T Answer<T>(VaultRead borrowed, Func<Vault, T> read, T locked)
    {
        ArgumentNullException.ThrowIfNull(read);

        using (borrowed)
        {
            if (borrowed.Vault is not { } vault)
            {
                return locked;
            }

            try
            {
                return read(vault);
            }
            catch (Exception e) when (e is ObjectDisposedException or VaultException && vault.IsClosed)
            {
                return locked;
            }
        }
    }

    /// <summary>The file the open vault came from, or <see langword="null"/> when locked.</summary>
    internal string? VaultPath
    {
        get
        {
            lock (_gate)
            {
                return _vault?.Path;
            }
        }
    }

    internal bool IsUnlocked => Unlocked is not null;

    /// <summary>Counts the person's own copy of one of an item's values in the open vault, for the next save, or the lock's, to write.</summary>
    /// <param name="name">The item.</param>
    /// <returns>Whether it was counted; false when locked or the item is gone.</returns>
    internal bool CountUse(EntryName name)
    {
        var at = _clock.GetUtcNow();
        EntryName used;

        try
        {
            if (Unlocked is not { } vault || !vault.CountUse(name, at))
            {
                return false;
            }

            // Rows know an item by its UUID.
            used = name.Uuid is null ? name with { Uuid = vault.EntryUuid(name) } : name;
        }
        catch (Exception ex) when (ex is VaultException or ObjectDisposedException)
        {
            // Gone with a lock or a rename since the copy: a use is not worth an error.
            return false;
        }

        Used?.Invoke(this, new PersonUsed(used, at));
        return true;
    }

    /// <summary>Raised once <see cref="CountUse"/> has counted a copy, so lists rank the item by it without reading the vault again.</summary>
    internal event EventHandler<PersonUsed>? Used;

    /// <summary>How long a lock keeps the vault's key for the change being saved and the uses still to save, and an unlock or a quit waits for them.</summary>
    internal TimeSpan LockSaveWait { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Whether an unlock went on without the last lock's save of uses, which was still writing, once; the shell says so.</summary>
    internal bool TakeUsesNotSaved()
    {
        lock (_gate)
        {
            var not = _usesNotSaved;
            _usesNotSaved = false;
            return not;
        }
    }

    /// <summary>Completes once the last lock has saved or given up what it left to save, dropped that vault's key and given back its claim.</summary>
    internal Task LockFinished
    {
        get
        {
            lock (_gate)
            {
                return _lockFinished;
            }
        }
    }

    /// <summary>
    /// Raised, on the thread the change ended on, once a change the window asked for was lost to a lock, naming what it was about and never
    /// a value, since the screen that asked for it has closed. A connection's change is refused in its reply instead.
    /// </summary>
    internal event EventHandler<DroppedEdit>? NotSavedAtLock;

    /// <summary>The clock idleness is measured on, for anything else that must expire by it.</summary>
    internal TimeProvider Clock => _clock;

    /// <summary>How long the app may sit untouched before it locks.</summary>
    /// <remarks>Setting it re-arms immediately, so a change in Settings takes effect at once.</remarks>
    internal TimeSpan IdleTimeout
    {
        get
        {
            lock (_gate)
            {
                return _idleTimeout;
            }
        }

        set
        {
            lock (_gate)
            {
                _idleTimeout = Clamp(value);
                _warned = false;
                Rearm();
            }
        }
    }

    /// <summary>Clamps a timeout into the range the app will honour.</summary>
    /// <remarks>
    /// Out of range clamps rather than throwing, and an unreadable settings file is handled by the
    /// caller passing nothing at all. Both roads lead to a number that locks; neither leads to a
    /// vault that stays open because a file was malformed (docs/security-model.md law 7).
    /// </remarks>
    internal static TimeSpan Clamp(TimeSpan value) =>
        value < MinimumIdleTimeout ? MinimumIdleTimeout
        : value > MaximumIdleTimeout ? MaximumIdleTimeout
        : value;

    /// <param name="path">The <c>.kdbx</c> file.</param>
    /// <param name="master">
    /// The master password. The caller owns the buffer behind it. Empty is a vault a keyfile alone
    /// opens when <paramref name="keyfilePath"/> is given, and a wrong password when it is not.
    /// </param>
    /// <param name="keyfilePath">The keyfile the vault needs as well, or <see langword="null"/>.</param>
    /// <param name="hardwareKeySlot">
    /// The slot of the hardware key the vault needs as well, or <see langword="null"/>. The key is
    /// asked now and on every save while the vault stays open.
    /// </param>
    /// <returns>What happened.</returns>
    /// <remarks>
    /// <para>
    /// <b>A span, exactly as <see cref="Vault.Open(VaultClaim, string, ReadOnlySpan{char})"/> takes.</b> The buffer stays the caller's, in
    /// a <c>using</c>, which zeroes it on every path out — including the wrong-password path, which
    /// is the one that happens most and the one people forget. Taking ownership of a
    /// <see cref="SecretBuffer"/> here instead would have been defensible, but it makes CA2000
    /// unprovable at every call site, and <c>.editorconfig</c> makes CA2000 an error precisely so
    /// that disposal is visible rather than promised in a comment.
    /// </para>
    /// <para>
    /// This blocks for as long as Argon2 takes, which is a good fraction of a second by design. The
    /// caller runs it off the UI thread; keeping it synchronous here is what lets the whole idle
    /// and unlock policy be tested without an async harness.
    /// </para>
    /// </remarks>
    /// <param name="asksBeforeUpgrade">Whether a vault that needs its first upgrade is left locked, as <see cref="UnlockOutcome.NeedsUpgrade"/>, for the person to be asked; otherwise it is upgraded.</param>
    /// <param name="asked"><see cref="LocksSoFar"/> as the person asked, for a caller that hands this to another thread; a lock since then refuses it.</param>
    /// <param name="keeping">Called on this thread once the vault's key is right and Windows Hello or Touch ID is about to ask to keep it (<see cref="AskToKeep"/>), with a task that completes if the unlock is ended before the answer; not called when nothing asks.</param>
    internal UnlockOutcome TryUnlock(
        string path, ReadOnlySpan<char> master, string? keyfilePath = null, int? hardwareKeySlot = null, bool asksBeforeUpgrade = true, long? asked = null, Action<Task>? keeping = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        var locks = asked ?? LocksSoFar;
        var attempt = new object();
        _opening[attempt] = VaultIdentity.Of(_home, path);

        try
        {
            return Unlock(path, master, keyfilePath, hardwareKeySlot, asksBeforeUpgrade, locks, keeping);
        }
        finally
        {
            _opening.TryRemove(attempt, out _);
            ReleaseRestoring();
        }
    }

    private UnlockOutcome Unlock(string path, ReadOnlySpan<char> master, string? keyfilePath, int? hardwareKeySlot, bool asksBeforeUpgrade, long locks, Action<Task>? keeping)
    {
        LastHardwareKeyFailure = null;

        if (!File.Exists(path))
        {
            return UnlockOutcome.NotFound;
        }

        // Answered before the password is used, so a file that was never a vault is reported as
        // that rather than as a wrong password. The header is twelve unencrypted bytes.
        try
        {
            _ = KdbxHeader.Read(path);
        }
        catch (VaultException)
        {
            return UnlockOutcome.NotAKdbx;
        }

        // A keyfile that is not there is said before the password is spent on it.
        if (keyfilePath is not null && !VaultKeyfile.Inspect(keyfilePath).Accepted)
        {
            return UnlockOutcome.KeyfileUnusable;
        }

        if (hardwareKeySlot is not null && HardwareKeys is null)
        {
            LastHardwareKeyFailure = new HardwareKeyException(
                HardwareKeyFailure.Unavailable, "This build of keypaste can't reach hardware keys.");
            return UnlockOutcome.HardwareKeyFailed;
        }

        // Ownership passes to Adopt, or back through Release on every refusal after this.
#pragma warning disable CA2000
        if (!TryClaim(path, out var claim))
#pragma warning restore CA2000
        {
            return UnlockOutcome.HeldElsewhere;
        }

        // Owned by the vault's session from Adopt on, and disposed here on every refusal.
#pragma warning disable CA2000
        var hardwareKey = hardwareKeySlot is { } slot ? NewHardwareKey(slot) : null;
#pragma warning restore CA2000
        return Open(path, master, keyfilePath, hardwareKey, claim, asksBeforeUpgrade, locks, keeping);
    }

    private UnlockOutcome Open(string path, ReadOnlySpan<char> master, string? keyfilePath, HardwareKey? hardwareKey, VaultClaim claim, bool asksBeforeUpgrade, long locks, Action<Task>? keeping)
    {
        Vault opened;

        try
        {
            // The vault's ownership transfers to this session, and every route out of it — Lock,
            // Dispose, and a second TryUnlock replacing it — disposes it. CA2000 cannot see a
            // lifetime that leaves the method.
#pragma warning disable CA2000
            opened = Vault.Open(claim, path, master, keyfilePath, hardwareKey, _clock);
#pragma warning restore CA2000
        }
        catch (VaultException ex)
        {
            return Refused(ex, hardwareKey, claim);
        }
        catch (ArgumentException) when (!claim.IsHeld)
        {
            return ClaimGone(hardwareKey);
        }

        return UpgradeFirst(opened, claim, hardwareKey, asksBeforeUpgrade, locks, out var upgraded)
            ?? AskToKeep(opened, claim, hardwareKey, locks, keeping, out var kept)
            ?? Adopt(opened, claim, hardwareKey, locks, upgraded, kept);
    }

    /// <summary>
    /// Before a vault its password opened is anyone's, has Windows Hello or Touch ID ask the person to keep its key parts sealed, so a lock
    /// that allows it can be resumed without the password. Null when the vault may be adopted, which is whatever the person answered.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The session stays locked meanwhile and raises nothing, so the vault opens once, for the window, agents, terminals and browsers
    /// together, and a request waiting for the unlock is not decided while the system's prompt has the person's attention (THREATS T-44).
    /// Nothing is asked, and it opens at once, unless the person turned the quick unlock on for this vault here and the computer can ask.
    /// </para>
    /// <para>
    /// Blocks while the person answers, holding no lock of the session's, so any lock ends the wait at once: it wipes the parts and the
    /// opened vault itself (<see cref="EndAsked"/>), and the answer then opens and keeps nothing.
    /// </para>
    /// </remarks>
    private UnlockOutcome? AskToKeep(Vault opened, VaultClaim claim, HardwareKey? hardwareKey, long locks, Action<Task>? keeping, out bool kept)
    {
        kept = false;

        if (QuickUnlock is not { } copies || !QuickUnlockIsOn(opened.Path))
        {
            return null;
        }

        var asked = new AskedUnlock(opened, claim, hardwareKey, opened.ExportKeyParts());
        long generation;

        lock (_gate)
        {
            // Adopt refuses it for the lock.
            if (_disposed || locks != _locks)
            {
                asked.Parts.Dispose();
                return null;
            }

            EndAsked(keeps: true, claim);
            _asked = asked;
            generation = copies.Generation(claim.Vault);

            // The idle lock counts from here, as over an open vault, so a prompt nobody answers doesn't hold the key all night.
            _warned = false;
            MarkActivity();
            Rearm();
        }

        try
        {
            kept = copies.Keep(claim.Vault, asked.Parts, generation, () => keeping?.Invoke(asked.Ended.Task)) == QuickUnlockOutcome.Done;
        }
        catch
        {
            lock (_gate)
            {
                // A lock may have ended this one, and a newer unlock be asking.
                if (ReferenceEquals(_asked, asked))
                {
                    EndAsked(keeps: true);
                }
            }

            throw;
        }
        finally
        {
            asked.Parts.Dispose();
        }

        lock (_gate)
        {
            if (!ReferenceEquals(_asked, asked))
            {
                return UnlockOutcome.LockedMeanwhile;
            }

            asked.Answered = true;
            return null;
        }
    }

    /// <summary>Ends an unlock Windows Hello or Touch ID still asks about: its parts, vault and hardware key are wiped now, and its answer opens and keeps nothing. Call under the lock.</summary>
    /// <param name="keeps">Whether the copy an earlier unlock kept stays, as <see cref="AllowsQuickResume"/> says for a lock.</param>
    /// <param name="next">A claim an unlock taking its place goes on with, or null.</param>
    private void EndAsked(bool keeps, VaultClaim? next = null)
    {
        if (_asked is not { } asked)
        {
            return;
        }

        _asked = null;

        // Before the parts are wiped, so a copy being made of them is never stored.
        if (keeps)
        {
            QuickUnlock?.Refuse(asked.Claim.Vault);
        }
        else
        {
            ForgetQuickUnlock(asked.Claim.Vault);
        }

        // Once answered it is being adopted, and Adopt wipes what it refuses.
        if (asked.Answered)
        {
            return;
        }

        asked.Parts.Dispose();
        asked.Vault.Dispose();
        asked.HardwareKey?.Dispose();
        asked.Ended.SetResult();

        if (!ReferenceEquals(asked.Claim, next) && !ReferenceEquals(asked.Claim, _claim))
        {
            asked.Claim.Dispose();
        }
    }

    /// <summary>A vault its password opened that isn't the session's yet, because Windows Hello or Touch ID is asking to keep it.</summary>
    private sealed record AskedUnlock(Vault Vault, VaultClaim Claim, HardwareKey? HardwareKey, VaultKeyParts Parts)
    {
        /// <summary>Whether the person has answered, so the vault is on its way to <see cref="Adopt"/>.</summary>
        internal bool Answered { get; set; }

        /// <summary>Completes when the unlock is ended before the answer, on a thread of its waiter's, since it is ended under the session's lock.</summary>
        internal TaskCompletionSource Ended { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>The vault each unlock under way is opening, from the call until it returns, so <see cref="Holds"/> sees it before it is open.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<object, VaultIdentity> _opening = new();

    /// <summary>Whether this session holds the vault at <paramref name="path"/>, open or being unlocked.</summary>
    internal bool Holds(string path)
    {
        lock (_gate)
        {
            return _opening.Values.Any(vault => vault.Names(path)) || _claim?.Names(path) == true || _asked?.Claim.Names(path) == true;
        }
    }

    /// <summary>Whether a lock would close anything: the open vault, or one whose unlock waits for Windows Hello or Touch ID (<see cref="AskToKeep"/>).</summary>
    internal bool CanLock
    {
        get
        {
            lock (_gate)
            {
                return _vault is not null || _asked is not null;
            }
        }
    }

    /// <summary>Gives back what an open that threw took, and says why it was refused.</summary>
    private UnlockOutcome Refused(VaultException ex, HardwareKey? hardwareKey, VaultClaim claim)
    {
        hardwareKey?.Dispose();
        Release(claim);

        switch (ex)
        {
            case InvalidMasterPasswordException:
                return UnlockOutcome.WrongPassword;
            case Core.Upgrades.VaultFormatTooNewException:
                return UnlockOutcome.NewerFormat;
            case Core.Upgrades.VaultFormatDamagedException:
                return UnlockOutcome.DamagedFormat;
            case UnreadableKeyfileException:
                return UnlockOutcome.KeyfileUnusable;
            case HardwareKeyException failed:
                LastHardwareKeyFailure = failed;
                return UnlockOutcome.HardwareKeyFailed;
            default:
                return UnlockOutcome.Failed;
        }
    }

    /// <summary>Refuses an open that shared the claim of an unlock still asking (<see cref="AskToKeep"/>), which a lock ended and gave the claim back.</summary>
    private static UnlockOutcome ClaimGone(HardwareKey? hardwareKey)
    {
        hardwareKey?.Dispose();
        return UnlockOutcome.LockedMeanwhile;
    }

    /// <summary>Whether the vault at <paramref name="path"/> has a quick unlock copy and its quick unlock is on, so <see cref="TryResume"/> can open it.</summary>
    internal bool CanResume(string? path) =>
        QuickUnlock is { } copies && !string.IsNullOrEmpty(path) && copies.Has(VaultIdentity.Of(_home, path)) && QuickUnlockIsOn(path);

    /// <summary>Opens a locked vault again from its quick unlock copy, once the person answers Windows Hello or Touch ID.</summary>
    /// <param name="path">The <c>.kdbx</c> file.</param>
    /// <returns>What happened; <see cref="LastQuickUnlock"/> says why for <see cref="UnlockOutcome.QuickUnlockRefused"/>.</returns>
    /// <remarks>
    /// <para>
    /// The vault's claim is taken first, as an unlock takes it before the password is read, so a vault another process
    /// holds is refused without asking anything and keeps its copy.
    /// </para>
    /// <para>
    /// The key is rebuilt from the copy's parts and the file opened as a password unlock opens it: the key derivation
    /// runs again, a hardware key is asked and touched again (T-37), and a file another program saved is simply read.
    /// Parts that no longer open the file, because its key was changed, drop the copy. Blocks while the person answers.
    /// </para>
    /// </remarks>
    /// <param name="asksBeforeUpgrade">Whether a vault that needs its first upgrade is left locked, as <see cref="UnlockOutcome.NeedsUpgrade"/>, for the person to be asked.</param>
    /// <param name="asked"><see cref="LocksSoFar"/> as the person asked, for a caller that hands this to another thread; a lock since then refuses it.</param>
    internal UnlockOutcome TryResume(string path, bool asksBeforeUpgrade = true, long? asked = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        var locks = asked ?? LocksSoFar;
        var attempt = new object();
        _opening[attempt] = VaultIdentity.Of(_home, path);

        try
        {
            return Resume(path, asksBeforeUpgrade, locks);
        }
        finally
        {
            _opening.TryRemove(attempt, out _);
        }
    }

    private UnlockOutcome Resume(string path, bool asksBeforeUpgrade, long locks)
    {
        LastHardwareKeyFailure = null;
        LastQuickUnlock = null;

        if (!File.Exists(path))
        {
            return UnlockOutcome.NotFound;
        }

        if (!KdbxHeader.IsVaultFile(path))
        {
            return UnlockOutcome.NotAKdbx;
        }

        if (QuickUnlock is not { } copies || !CanResume(path))
        {
            LastQuickUnlock = QuickUnlockOutcome.None;
            return UnlockOutcome.QuickUnlockRefused;
        }

        // Ownership passes to Adopt, or back through Release on every refusal after this.
#pragma warning disable CA2000
        if (!TryClaim(path, out var claim))
#pragma warning restore CA2000
        {
            return UnlockOutcome.HeldElsewhere;
        }

        var vault = claim.Vault;

        var opening = copies.Open(vault, out var kept);

        if (opening != QuickUnlockOutcome.Done || kept is null)
        {
            kept?.Dispose();
            Release(claim);
            LastQuickUnlock = opening;

            // A lock that forces the full unlock dropped the copy while the person was asked.
            return opening == QuickUnlockOutcome.Unreadable && LocksSoFar != locks ? UnlockOutcome.LockedMeanwhile : UnlockOutcome.QuickUnlockRefused;
        }

        using var parts = kept;

        if (parts.HardwareKeySlot is not null && HardwareKeys is null)
        {
            Release(claim);
            LastHardwareKeyFailure = new HardwareKeyException(
                HardwareKeyFailure.Unavailable, "This build of keypaste can't reach hardware keys.");
            return UnlockOutcome.HardwareKeyFailed;
        }

        // Owned by the vault's session from Adopt on, and disposed by Refused otherwise.
#pragma warning disable CA2000
        var hardwareKey = parts.HardwareKeySlot is { } slot ? NewHardwareKey(slot) : null;
        Vault opened;

        try
        {
            opened = Vault.Open(claim, path, parts, hardwareKey);
        }
        catch (VaultException ex)
        {
            if (Refused(ex, hardwareKey, claim) is not UnlockOutcome.WrongPassword and var outcome)
            {
                return outcome;
            }

            copies.Forget(vault);
            return UnlockOutcome.KeyChanged;
        }
        catch (ArgumentException) when (!claim.IsHeld)
        {
            return ClaimGone(hardwareKey);
        }
#pragma warning restore CA2000

        return UpgradeFirst(opened, claim, hardwareKey, asksBeforeUpgrade, locks, out var upgraded) ?? Adopt(opened, claim, hardwareKey, locks, upgraded);
    }

    /// <summary>
    /// Asks the person through Windows Hello or Touch ID to keep the open vault's key parts sealed, as Settings turns it on and as
    /// <see cref="AskToKeep"/> does before a vault opens, and saves that it is on for this vault here once they are kept.
    /// </summary>
    /// <returns>
    /// What came of it; <see cref="QuickUnlockOutcome.Unavailable"/> where the app offers no quick unlock, and
    /// <see cref="QuickUnlockOutcome.Failed"/>, with nothing kept, where the choice can't be saved.
    /// </returns>
    /// <remarks>
    /// Blocks while the person answers, so it runs off the UI thread. A lock that forces the full unlock while the person
    /// is being asked leaves nothing kept, because the vault is forgotten after its parts were read.
    /// </remarks>
    internal QuickUnlockOutcome TurnOnQuickUnlock()
    {
        if (QuickUnlock is not { } copies)
        {
            return QuickUnlockOutcome.Unavailable;
        }

        Vault? vault;
        VaultIdentity? identity;
        long generation;

        lock (_gate)
        {
            vault = _vault;
            identity = _claim?.Vault;
            generation = identity is null ? 0 : copies.Generation(identity);
        }

        if (vault is null || identity is null)
        {
            return QuickUnlockOutcome.None;
        }

        VaultKeyParts parts;

        try
        {
            parts = vault.ExportKeyParts();
        }
        catch (Exception e) when (e is ObjectDisposedException or VaultException)
        {
            return QuickUnlockOutcome.None;
        }

        QuickUnlockOutcome outcome;

        using (parts)
        {
            outcome = copies.Keep(identity, parts, generation);
        }

        if (outcome == QuickUnlockOutcome.Done)
        {
            if (!SaveQuickUnlock(vault.Path, on: true))
            {
                copies.Forget(identity);
                return QuickUnlockOutcome.Failed;
            }

            QuickUnlockChanged?.Invoke(this, EventArgs.Empty);
        }

        return outcome;
    }

    /// <summary>Raised, on the thread that made the change, once the person turns quick unlock on or off for the open vault.</summary>
    internal event EventHandler? QuickUnlockChanged;

    /// <summary>Whether the person has turned quick unlock neither on nor off for the open vault on this computer; false where the settings can't be read.</summary>
    internal bool HasNoQuickUnlockChoice => VaultPath is { } path && TryReadQuickUnlock(path, out var choice) && choice is null;

    /// <summary>Whether quick unlock is on for the open vault on this computer, whether or not a copy is kept now.</summary>
    internal bool UsesQuickUnlock => QuickUnlock is not null && VaultPath is { } path && QuickUnlockIsOn(path);

    /// <summary>Whether the person turned Windows Hello or Touch ID on for the vault at <paramref name="path"/> on this computer. A setting that can't be read is off.</summary>
    private bool QuickUnlockIsOn(string path) => TryReadQuickUnlock(path, out var choice) && choice == true;

    private bool TryReadQuickUnlock(string path, out bool? choice)
    {
        var read = AppSettings.TryLoad(KeypasteHome.SettingsPath(_home), out var settings);
        choice = read ? settings.QuickUnlockChoiceFor(VaultIdentity.Of(_home, path)) : null;
        return read;
    }

    /// <summary>
    /// Drops the open vault's quick unlock copy, so only its full unlock opens it after a lock, and saves the choice, so a later
    /// password unlock asks nothing and it isn't suggested again.
    /// </summary>
    /// <returns>Whether the choice was saved. The copy is gone either way.</returns>
    internal bool StopQuickUnlock()
    {
        VaultIdentity? identity;
        string? path;

        lock (_gate)
        {
            identity = _claim?.Vault;
            path = _vault?.Path;
        }

        ForgetQuickUnlock(identity);
        var saved = path is not null && SaveQuickUnlock(path, on: false);
        QuickUnlockChanged?.Invoke(this, EventArgs.Empty);
        return saved;
    }

    private bool SaveQuickUnlock(string path, bool on)
    {
        var settingsPath = KeypasteHome.SettingsPath(_home);
        var vault = VaultIdentity.Of(_home, path);
        using var turn = AppSettings.Writing.EnterScope();

        return AppSettings.TryLoad(settingsPath, out var settings)
            && (settings.QuickUnlockChoiceFor(vault) == on || AppSettings.Save(settingsPath, settings.WithQuickUnlock(vault, on)));
    }

    /// <summary>Drops the quick unlock copy of <paramref name="vault"/>, so only its full unlock opens it next.</summary>
    private void ForgetQuickUnlock(VaultIdentity? vault)
    {
        if (vault is not null)
        {
            QuickUnlock?.Forget(vault);
        }
    }

    /// <summary>
    /// Puts a checked backup in the vault's place under this session's claim on the vault, which the next unlock takes up.
    /// </summary>
    /// <param name="validated">What <see cref="VaultBackups.Inspect"/> returned for the backup.</param>
    /// <returns>Which copy was restored, and what became of the file it replaced.</returns>
    /// <exception cref="VaultRestoreException">Another process holds the vault, so nothing was replaced; or as <see cref="VaultBackups.Restore(VaultClaim, VaultBackupSummary)"/> throws.</exception>
    /// <remarks>Taken before the file is replaced, so no other keypaste process holds the vault while it changes or slips in before the unlock.</remarks>
    internal VaultRestoreReport RestoreBackup(VaultBackupSummary validated)
    {
        ArgumentNullException.ThrowIfNull(validated);

        // Kept for the next unlock, or given back through Release when the restore fails.
#pragma warning disable CA2000
        if (!TryClaim(validated.VaultPath, out var claim))
#pragma warning restore CA2000
        {
            var refusal = HeldElsewhere ?? "another keypaste process has this vault open.";
            throw new VaultRestoreException(char.ToUpperInvariant(refusal[0]) + refusal[1..]);
        }

        // An unlock still asking opened the file this replaces.
        lock (_gate)
        {
            EndAsked(keeps: true, claim);
        }

        VaultRestoreReport report;

        try
        {
            report = VaultBackups.Restore(claim, validated);
        }
        catch
        {
            Release(claim);
            throw;
        }

        lock (_gate)
        {
            if (!ReferenceEquals(claim, _claim))
            {
                _restoring?.Dispose();
                _restoring = claim;
            }
        }

        return report;
    }

    /// <summary>Gives back a restore's claim no unlock took up.</summary>
    private void ReleaseRestoring()
    {
        VaultClaim? restoring;

        lock (_gate)
        {
            restoring = _restoring;
            _restoring = null;
        }

        restoring?.Dispose();
    }

    /// <summary>Takes the claim on a vault, or reuses the one this session already holds on it or a restore kept for it.</summary>
    private bool TryClaim(string path, [NotNullWhen(true)] out VaultClaim? claim)
    {
        SaveUsesBeforeReplacing();
        var abandoned = WaitForLockToFinish();
        WaitForLockElsewhere(path);

        lock (_gate)
        {
            var held = _claim is { } own && own.Names(path) ? own
                : _asked is { } asked && asked.Claim.Names(path) ? asked.Claim
                : _restoring is { } restored && restored.Names(path) ? restored
                : abandoned is { } kept && kept.Names(path) ? kept
                : null;

            if (abandoned is not null && !ReferenceEquals(held, abandoned))
            {
                abandoned.Dispose();
            }

            if (held is not null)
            {
                if (ReferenceEquals(held, _restoring))
                {
                    _restoring = null;
                }

                claim = held;
                HeldElsewhere = null;
                HeldBy = null;
                WatchHolder(null);
                return true;
            }
        }

        bool taken;
        string? refusal;
        VaultOwner? holder;

        // Never beside the holder check's own brief claim, which would refuse this unlock in this process's name.
        lock (_claiming)
        {
            // Ownership passes to Adopt, or back through Release on every refusal after this.
#pragma warning disable CA2000
            taken = VaultClaim.TryAcquire(_home, path, OwnerKind.DesktopApp, out claim, out refusal, out holder);
#pragma warning restore CA2000
        }

        lock (_gate)
        {
            HeldElsewhere = refusal;
            HeldBy = holder;
            WatchHolder(holder is null ? null : path);
        }

        return taken;
    }

    /// <summary>Tries the claim on <paramref name="path"/> every <see cref="HolderCheck"/> until it is free, or stops trying when null. Call under the lock.</summary>
    private void WatchHolder(string? path)
    {
        _holderWatch?.Dispose();
        _holderWatch = null;
        _heldPath = path;

        if (path is not null && !_disposed)
        {
            _holderWatch = _clock.CreateTimer(_ => CheckHolder(path), null, HolderCheck, HolderCheck);
        }
    }

    /// <summary>
    /// Waits, at most <see cref="LockSaveWait"/>, for what the last lock is still saving, which holds that vault's claim. A copy still open
    /// then is closed before this unlock reads the file, so its save replaces nothing any more, and its claim is returned for this unlock to
    /// reuse or give back: a stalled save never holds up an unlock.
    /// </summary>
    private VaultClaim? WaitForLockToFinish()
    {
        Task finished;
        VaultReads? reads;

        lock (_gate)
        {
            finished = _lockFinished;
            reads = _finishingReads;
        }

        if (finished.Wait(LockSaveWait))
        {
            return null;
        }

        reads?.Close();

        lock (_finishingEverywhere)
        {
            _finishingEverywhere.RemoveAll(each => ReferenceEquals(each.Finished, finished));
        }

        lock (_gate)
        {
            var claim = _finishingClaim;
            _finishingClaim = null;
            _usesNotSaved = _finishingUses;
            return claim;
        }
    }

    // The vault each session's last lock is still saving, so another session's unlock of it waits rather than being refused as held.
    private static readonly List<(VaultClaim Claim, Task Finished)> _finishingEverywhere = [];

    /// <summary>Waits, at most <see cref="LockSaveWait"/>, for what another session's lock of the vault at <paramref name="path"/> is still saving.</summary>
    private void WaitForLockElsewhere(string path)
    {
        Task[] finishing;

        lock (_finishingEverywhere)
        {
            finishing = [.. _finishingEverywhere.Where(each => each.Claim.Names(path)).Select(each => each.Finished)];
        }

        Task.WaitAll(finishing, LockSaveWait);
    }

    /// <summary>Saves the open vault's pending uses before an unlock replaces it, when that save is safe, as a lock does; otherwise they are dropped with it.</summary>
    private void SaveUsesBeforeReplacing()
    {
        // A locked session replaces nothing, and its last lock may still be saving under the edit gate.
        if (!IsUnlocked)
        {
            return;
        }

        lock (_editGate)
        {
            Vault? vault;
            HardwareKey? hardwareKey;
            SessionLifetime? lifetime;

            lock (_gate)
            {
                vault = _vault;
                hardwareKey = _hardwareKey;
                lifetime = _lifetime;
            }

            if (vault is not null && hardwareKey is null && lifetime is not null)
            {
                TrySaveUses(vault);
            }
        }
    }

    /// <summary>Writes the types a detached vault saw, dropping them on any refusal or failure, as its uses are.</summary>
    private static void TryRecordSeen(Core.Agents.AgentRulesFile file, Vault vault, SessionLifetime ended)
    {
        try
        {
            _ = Core.Agents.SealedAgentRules.TryRecordSeenAtClose(file, vault, ended.RulesWrite, out _);
        }
        catch (Exception ex) when (ex is VaultException or IOException or UnauthorizedAccessException or InvalidOperationException or ObjectDisposedException)
        {
            // Seen again at the next unlock.
        }
    }

    /// <summary>Saves the key a vault's website icons wait for when no other save carried it; on any refusal or failure they are asked for again.</summary>
    private static void TrySaveIconsKey(SavedSiteIcons? siteIcons, Vault vault)
    {
        try
        {
            siteIcons?.SaveKey(vault);
        }
        catch (Exception ex) when (ex is VaultException or IOException or UnauthorizedAccessException or InvalidOperationException or ObjectDisposedException)
        {
            // Wanted again at the next lock.
        }
    }

    /// <summary>Saves a vault's pending uses if that is all the save would change, dropping them on any refusal or failure.</summary>
    /// <remarks>A save that would need a merge, or that fails, drops the uses rather than ask: they are a convenience, and the file stays as it was.</remarks>
    private static void TrySaveUses(Vault vault)
    {
        try
        {
            vault.SaveUses();
        }
        catch (Exception ex) when (ex is VaultException or IOException or UnauthorizedAccessException or InvalidOperationException or ObjectDisposedException)
        {
            // Dropped.
        }
    }

    /// <summary>Takes and at once gives back the claim on a vault another process held, and clears who held it once that works.</summary>
    private void CheckHolder(string path)
    {
        lock (_claiming)
        {
            if (!VaultClaim.TryAcquire(_home, path, OwnerKind.DesktopApp, out var probe, out _, out _))
            {
                return;
            }

            probe.Dispose();
        }

        lock (_gate)
        {
            if (!string.Equals(_heldPath, path, StringComparison.Ordinal))
            {
                return;
            }

            WatchHolder(null);
            HeldElsewhere = null;
            HeldBy = null;
        }

        HolderLeft?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Gives back a claim an unlock took and did not use.</summary>
    private void Release(VaultClaim claim)
    {
        lock (_gate)
        {
            if (ReferenceEquals(claim, _claim) || ReferenceEquals(claim, _asked?.Claim))
            {
                return;
            }
        }

        claim.Dispose();
    }

    /// <summary>
    /// Upgrades a vault just opened, before anything reads it, or leaves it locked: unasked before its first upgrade when
    /// <paramref name="asksBeforeUpgrade"/>, or when the upgrade fails or can't be saved. Null when it may be adopted.
    /// </summary>
    /// <remarks>One refused after a lock arrived since <paramref name="locks"/> was read is refused for the lock, so the form asks nothing after it.</remarks>
    private UnlockOutcome? UpgradeFirst(Vault opened, VaultClaim claim, HardwareKey? hardwareKey, bool asksBeforeUpgrade, long locks, out Core.Upgrades.VaultUpgradeReport? upgraded)
    {
        upgraded = null;
        UnlockOutcome? refused = null;

        try
        {
            // The first upgrade of a vault is the person's to start: the unlock form asks, and opens it again once they say Upgrade now. A
            // read-only file is not upgraded, so nothing is asked and it opens to read.
            if (asksBeforeUpgrade && opened.WriteBlock is null && Core.Upgrades.VaultUpgrade.AsksFirst(opened))
            {
                refused = UnlockOutcome.NeedsUpgrade;
            }
            else
            {
                upgraded = Core.Upgrades.VaultUpgrade.Run(opened);
            }
        }
        catch (VaultChangedOnDiskException)
        {
            refused = UnlockOutcome.UpgradeFileChanged;
        }
        catch (Core.Upgrades.VaultUpgradeException ex)
        {
            refused = UnlockOutcome.UpgradeStopped;
            IsUpgradeFileUnchanged = ex.IsFileUnchanged;
            IsUpgradeReported = ex.IsReported;
        }
        catch (Exception ex) when (ex is VaultException or IOException or UnauthorizedAccessException)
        {
            refused = UnlockOutcome.UpgradeFailed;
        }

        if (refused is not null)
        {
            opened.Dispose();
            hardwareKey?.Dispose();
            Release(claim);
        }

        return refused is not null && LocksSoFar != locks ? UnlockOutcome.LockedMeanwhile : refused;
    }

    /// <summary>
    /// Takes ownership of an open vault and starts its idle countdown, unless a lock arrived since <paramref name="locks"/> was read.
    /// </summary>
    /// <remarks>
    /// Shared by unlocking and creating so there is one place a vault becomes <c>_vault</c>, and one
    /// place that disposes whatever it replaced. Two of these would be two chances to leak a vault
    /// that is still holding a master key. Replacing the vault it is opening again leaves the copy <paramref name="kept"/> says this unlock just made.
    /// </remarks>
    private UnlockOutcome Adopt(Vault opened, VaultClaim claim, HardwareKey? hardwareKey, long locks, Core.Upgrades.VaultUpgradeReport? upgraded = null, bool kept = false)
    {
        ProjectUpkeep.Attach(opened);

        Core.Agents.RulesWrite writing = new();
        writing.Reopened(opened);
        var rules = RulesOf(opened, claim.Vault, writing);
        var (rulesReset, keepsBlocks) = rules.PendingReset();

        // Reads this computer's field type records and sees every field once, so each path decides a field by the stricter of its types.
        _ = rules.TryRead(out _, out _);
        var siteIcons = SavedSiteIcons.Open(_home, claim.Vault, opened);
        VaultLockReason? replaced = null;
        SessionLifetime? ended = null;
        Vault? previous = null;
        VaultReads? previousReads = null;
        HardwareKey? previousKey = null;
        var adopted = false;
        var lockedMeanwhile = false;

        lock (_gate)
        {
            lockedMeanwhile = locks != _locks;

            if (_disposed || lockedMeanwhile)
            {
                opened.Dispose();

                if (!ReferenceEquals(claim, _claim))
                {
                    claim.Dispose();
                }
            }
            else
            {
                adopted = true;

                if (ReferenceEquals(_asked?.Vault, opened))
                {
                    _asked = null;
                }
                else
                {
                    EndAsked(keeps: true, claim);
                }

                if (_vault is not null)
                {
                    ended = _lifetime;
                    previous = _vault;
                    previousReads = _reads;
                    replaced = VaultLockReason.Replaced;

                    if (!kept || !claim.Names(previous.Path))
                    {
                        ForgetQuickUnlock(_claim?.Vault);
                    }
                }

                if (!ReferenceEquals(claim, _claim))
                {
                    _claim?.Dispose();
                }

                if (previous is not null)
                {
                    previous.Edited -= OnVaultEdited;
                    previous.Saved -= OnVaultSaved;
                }

                ForgetUnsaved();
                _auditAnchorAtUnlock = Core.Audit.AuditAnchor.Read(opened, _home);
                opened.Edited += OnVaultEdited;
                opened.Saved += OnVaultSaved;
                _vault = opened;
                _reads = new VaultReads(opened);
                previousKey = _hardwareKey;
                _hardwareKey = hardwareKey;
                _claim = claim;
                _lifetime = new SessionLifetime { RulesWrite = writing };
                _siteIcons = siteIcons;
                _ownerMerge = null;
                _upgrade = new UnlockUpgrade(upgraded, rulesReset, keepsBlocks);
                ForgetRefusal();
                _warned = false;
                MarkActivity();
                Rearm();
            }
        }

        if (!adopted)
        {
            hardwareKey?.Dispose();
            return lockedMeanwhile ? UnlockOutcome.LockedMeanwhile : UnlockOutcome.Failed;
        }

        Retire(ended, previousReads, previousKey);

        if (replaced is { } reason)
        {
            Locked?.Invoke(this, reason);
            LockedForWatch?.Invoke(this, EventArgs.Empty);
        }

        Changes.Look();
        Opened?.Invoke(this, EventArgs.Empty);

        return UnlockOutcome.Opened;
    }

    /// <summary>
    /// Creates a new vault and, if it was made, opens this session on it.
    /// </summary>
    /// <param name="path">Where the vault goes.</param>
    /// <param name="password">The new master password. The caller owns the buffer behind it.</param>
    /// <param name="confirmation">The same password, typed again.</param>
    /// <param name="keyfilePath">An existing keyfile the vault will need as well, or <see langword="null"/>.</param>
    /// <param name="hardwareKeySlot">The YubiKey slot the vault will need as well, or <see langword="null"/>; the first save asks it.</param>
    /// <returns>
    /// What <see cref="VaultCreation"/> decided, or <see cref="VaultCreationOutcome.Failed"/> with
    /// <see cref="LastHardwareKeyFailure"/> saying why when the YubiKey did not answer. A vault made while a lock arrived is
    /// <see cref="VaultCreationOutcome.Created"/> and stays locked.
    /// </returns>
    /// <remarks>
    /// <para>
    /// The rules are not repeated here. Every refusal — an occupied path, an empty password, a
    /// confirmation that does not match — is <see cref="VaultCreation"/>'s answer, which is the same
    /// answer <c>keypaste init</c> gets (the one-core rule in docs/ARCHITECTURE.md).
    /// </para>
    /// <para>
    /// <b>The created vault is adopted rather than reopened.</b> <see cref="Vault.Save"/> stamps the
    /// file it just wrote, so the vault handed back already detects an outside change and the
    /// refuse-a-stale-save protection is live from the first moment. Reopening would derive Argon2 a
    /// second time to arrive at the same state. A YubiKey's slot becomes this session's with it, as
    /// an unlock's does.
    /// </para>
    /// </remarks>
    /// <param name="asked"><see cref="LocksSoFar"/> as the person asked, for a caller that hands this to another thread; a lock since then leaves the new vault locked.</param>
    internal VaultCreationOutcome TryCreate(
        string path,
        ReadOnlySpan<char> password,
        ReadOnlySpan<char> confirmation,
        string? keyfilePath = null,
        int? hardwareKeySlot = null,
        long? asked = null)
    {
        ArgumentNullException.ThrowIfNull(path);

        var locks = asked ?? LocksSoFar;
        LastHardwareKeyFailure = null;

        if (hardwareKeySlot is not null && HardwareKeys is null)
        {
            LastHardwareKeyFailure = new HardwareKeyException(
                HardwareKeyFailure.Unavailable, "This build of keypaste can't reach hardware keys.");
            return VaultCreationOutcome.Failed;
        }

        // Ownership passes to Adopt, or back through Release on every refusal after this.
#pragma warning disable CA2000
        if (!TryClaim(path, out var claim))
#pragma warning restore CA2000
        {
            return VaultCreationOutcome.Failed;
        }

        // The vault's ownership transfers to this session, and
        // every route out of it — Lock, Dispose, and a later unlock replacing it — disposes it.
        // Adopt disposes it itself, and the key with it, if this session is already gone.
#pragma warning disable CA2000
        var hardwareKey = hardwareKeySlot is { } slot ? NewHardwareKey(slot) : null;
        VaultCreationOutcome outcome;
        Vault? created;

        try
        {
            outcome = VaultCreation.TryCreate(claim, path, password, confirmation, keyfilePath, hardwareKey, KeyDerivation, out created, out _);
        }
        catch (HardwareKeyException failed)
        {
            hardwareKey?.Dispose();
            Release(claim);
            LastHardwareKeyFailure = failed;
            return VaultCreationOutcome.Failed;
        }
#pragma warning restore CA2000

        if (outcome != VaultCreationOutcome.Created || created is null)
        {
            hardwareKey?.Dispose();
            Release(claim);
            return outcome;
        }

        return Adopt(created, claim, hardwareKey, locks) is UnlockOutcome.Opened or UnlockOutcome.LockedMeanwhile
            ? VaultCreationOutcome.Created
            : VaultCreationOutcome.Failed;
    }

    /// <summary>
    /// Changes what unlocks the open vault, and carries on with it open under the new factors.
    /// </summary>
    /// <param name="current">The current master password, checked against the file on disk first.</param>
    /// <param name="change">What to change.</param>
    /// <param name="newPassword">The new master password, read only when the change sets one.</param>
    /// <param name="confirmation">The same password, typed again.</param>
    /// <returns>What happened.</returns>
    /// <exception cref="VaultException">
    /// The vault changed on disk, or the backup, the check of the new bytes or the write failed. The
    /// vault is as it was, unless it is a <see cref="VaultAccessUnconfirmedException"/>.
    /// </exception>
    /// <remarks>
    /// <para>
    /// <b>The current password is asked for although the vault is open</b>, so a person who walks up
    /// to an unlocked app cannot re-key the vault out from under its owner. It is checked by opening
    /// the file from disk with it and the session's keyfile, before anything is written.
    /// </para>
    /// <para>
    /// A vault whose access changed refuses every later write until it is reopened, so the
    /// session opens it again under the new factors and swaps it in without reporting a lock: the
    /// person stays where they were, as in KeePassXC. If that reopen fails the session locks instead,
    /// with <see cref="VaultLockReason.AccessChanged"/>.
    /// </para>
    /// <para>
    /// A hardware key the change attaches, from <see cref="NewHardwareKey"/>, becomes this session's
    /// with the reopened vault and is disposed on every other outcome. The key's answer to the save
    /// is reused by the checks and the reopen, so it is touched once.
    /// </para>
    /// </remarks>
    internal AccessChangeResult ChangeAccess(
        ReadOnlySpan<char> current,
        VaultAccessChange change,
        ReadOnlySpan<char> newPassword,
        ReadOnlySpan<char> confirmation)
    {
        ArgumentNullException.ThrowIfNull(change);

        var attached = change.HardwareKeyChange == AccessHardwareKeyChange.Attach ? change.HardwareKey : null;
        var adopted = false;
        var lockNow = false;
        var identity = Identity;
        var lifetime = LifetimeNow();
        var siteIcons = OpenSiteIcons();

        try
        {
            lock (_editGate)
            {
                if (!TryAttach(attached, lifetime))
                {
                    SayNotSaved(lifetime, about: null);
                    return new AccessChangeResult(AccessChangeOutcome.Locked);
                }

                var changed = Rekey(current, change, newPassword, confirmation, attached, lifetime, identity, out adopted, out lockNow);

                if (changed.Outcome == AccessChangeOutcome.Locked)
                {
                    SayNotSaved(lifetime, about: null);
                }

                if (changed.Outcome is AccessChangeOutcome.Changed or AccessChangeOutcome.ChangedAndLocked)
                {
                    siteIcons?.KeyChanged();
                }

                return changed;
            }
        }
        catch (VaultAccessUnconfirmedException)
        {
            // The change was written, so the parts a quick unlock kept are the old key's.
            ForgetQuickUnlock(identity);
            siteIcons?.KeyChanged();
            throw;
        }
        catch (VaultException) when (lifetime is { IsLive: false })
        {
            SayNotSaved(lifetime, about: null);
            return new AccessChangeResult(AccessChangeOutcome.Locked);
        }
        finally
        {
            if (!adopted)
            {
                attached?.Dispose();
            }

            // Outside the edit gate: a lock stops what answers agents, which may be waiting for that gate to write.
            if (lockNow)
            {
                LockOnly(lifetime!, VaultLockReason.AccessChanged);
            }
        }
    }

    // The key an access change is adding, which the session's own key slot holds only once the change is in place.
    private HardwareKey? _attaching;

    /// <summary>Notes the key an access change under <paramref name="lifetime"/> asks, so a lock stops it asking; false once that unlock has ended.</summary>
    private bool TryAttach(HardwareKey? attached, SessionLifetime? lifetime)
    {
        lock (_gate)
        {
            if (lifetime is null || !ReferenceEquals(_lifetime, lifetime))
            {
                return false;
            }

            _attaching = attached;
            return true;
        }
    }

    private AccessChangeResult Rekey(
        ReadOnlySpan<char> current,
        VaultAccessChange change,
        ReadOnlySpan<char> newPassword,
        ReadOnlySpan<char> confirmation,
        HardwareKey? attached,
        SessionLifetime? lifetime,
        VaultIdentity? identity,
        out bool adopted,
        out bool lockNow)
    {
        adopted = false;
        lockNow = false;

        if (lifetime is null || UnlockedFor(lifetime) is not { } vault)
        {
            return new AccessChangeResult(AccessChangeOutcome.Locked);
        }

        var keyfile = vault.KeyfilePath;
        var hardwareKey = vault.HardwareKey;

        try
        {
            using var check = Vault.OpenReadOnly(vault.Path, current, keyfile, hardwareKey);
        }
        catch (InvalidMasterPasswordException)
        {
            return new AccessChangeResult(AccessChangeOutcome.WrongCurrentSecret);
        }

        var result = vault.ChangeAccess(change, newPassword, confirmation);

        if (result.Outcome != VaultAccessOutcome.Changed)
        {
            return new AccessChangeResult(AccessChangeOutcome.Refused, result);
        }

        // The vault asked about, since a lock may have closed it meanwhile.
        ForgetQuickUnlock(identity);

        var keyfileAfter = change.Keyfile switch
        {
            AccessKeyfileChange.Attach => Path.GetFullPath(change.KeyfilePath!),
            AccessKeyfileChange.Remove => null,
            _ => keyfile,
        };

        var hardwareKeyAfter = change.HardwareKeyChange switch
        {
            AccessHardwareKeyChange.Attach => attached,
            AccessHardwareKeyChange.Remove => null,
            _ => hardwareKey,
        };

        VaultClaim? claim;

        lock (_gate)
        {
            claim = _claim;
        }

        if (claim is null)
        {
            lockNow = true;
            return new AccessChangeResult(AccessChangeOutcome.ChangedAndLocked, result);
        }

        Vault reopened;
        try
        {
            // Owned by the session once swapped in; Swap disposes it when it is not.
#pragma warning disable CA2000
            reopened = ReopenAfterAccessChange(claim, vault.Path, change.SetPassword ? newPassword : current, keyfileAfter, hardwareKeyAfter);
#pragma warning restore CA2000
        }
        catch (VaultException)
        {
            lockNow = true;
            return new AccessChangeResult(AccessChangeOutcome.ChangedAndLocked, result);
        }

        if (!Swap(vault, reopened, hardwareKeyAfter))
        {
            return new AccessChangeResult(AccessChangeOutcome.ChangedAndLocked, result);
        }

        adopted = attached is not null;
        return new AccessChangeResult(AccessChangeOutcome.Changed, result);
    }

    /// <summary>Runs one edit against the open vault and saves it, unless the edit changed nothing.</summary>
    /// <typeparam name="T">What the edit returns.</typeparam>
    /// <param name="edit">The edit, given the open vault; what it returns comes back as <see cref="WriteResult{T}.Value"/>.</param>
    /// <param name="changed">Whether what <paramref name="edit"/> returned is a change to save; false for a refusal or a no-op.</param>
    /// <returns>What happened. Only an exception that is not a <see cref="VaultException"/> leaves this, and nothing is saved then.</returns>
    /// <remarks>
    /// <para>
    /// A save refused because another program saved the file merges that save with the open vault, which holds the
    /// edit, and is answered as saved once the merged copy is. An edit no save could write, because the save failed, the
    /// merge was refused or core refused the edit halfway, is taken back out of the open vault, so no later save writes
    /// it and the person can simply ask again.
    /// </para>
    /// <para>
    /// Under the edit gate and outside <c>_gate</c>, because a save can wait for a hardware key's touch or behind
    /// another save in this process. <see cref="Lock(VaultLockReason)"/> cancels the touch, so that save writes nothing and
    /// is answered as locked; a save behind another still finishes, unless <see cref="LockSaveWait"/> passes first.
    /// </para>
    /// </remarks>
    /// <param name="about">What the notice after a lock names when the lock loses this change; the vault when null.</param>
    internal WriteResult<T> Write<T>(Func<Vault, T> edit, Func<T, bool> changed, DroppedEdit? about = null) =>
        WriteUnder(LifetimeNow(), edit, changed, about);

    /// <summary>Runs the window's edit under the unlock it was asked in, or answers it as locked when none was open.</summary>
    private WriteResult<T> WriteUnder<T>(SessionLifetime? lifetime, Func<Vault, T> edit, Func<T, bool> changed, DroppedEdit? about) =>
        lifetime is null ? new WriteResult<T>(WriteOutcome.Locked) : WriteFor(lifetime, edit, changed, lockApart: false, about);

    /// <summary>Runs one edit and its save as <see cref="Write{T}(Func{Vault, T}, Func{T, bool}, DroppedEdit)"/> does, on the thread pool, with <see cref="IsWriting"/> set from the call until it returns.</summary>
    /// <remarks>A save can derive the vault's key, as with a hardware key or a new password, which takes a second or more at a strong setting, so the window's own writes come here and the window keeps answering.</remarks>
    /// <typeparam name="T">What the edit returns.</typeparam>
    /// <param name="edit">The edit, given the open vault; it runs off the caller's thread, so it reads nothing the window owns.</param>
    /// <param name="changed">Whether what <paramref name="edit"/> returned is a change to save.</param>
    /// <param name="about">What the notice after a lock names when the lock loses this change; the vault when null.</param>
    /// <returns>What happened.</returns>
    /// <remarks>
    /// Writes started here run one at a time in the order they were started, so a later change never lands before an earlier one. Each belongs
    /// to the unlock it was asked in: one still waiting when the vault locks is refused, never run on a later unlock's vault. One asked while
    /// the vault is locked is answered at once, so the window knows as it asks that the change is still its own to report.
    /// </remarks>
    internal Task<WriteResult<T>> WriteAsync<T>(Func<Vault, T> edit, Func<T, bool> changed, DroppedEdit? about = null) =>
        WriteForAsync(LifetimeNow(), edit, changed, about);

    /// <summary>Writes as <see cref="WriteAsync{T}"/> does, but only to the vault <paramref name="lifetime"/> unlocked, never to one opened since.</summary>
    /// <typeparam name="T">What the edit returns.</typeparam>
    /// <param name="lifetime">The unlock the change was made under.</param>
    /// <param name="edit">The edit, given the open vault.</param>
    /// <param name="changed">Whether what <paramref name="edit"/> returned is a change to save.</param>
    /// <param name="about">What the notice after a lock names when the lock loses this change; the vault when null.</param>
    /// <param name="ahead">Reads what the window shows next, as <see cref="WritingAsync{T}"/> has it, of the vault as the write left it; not run unless it was saved, nor once that unlock has ended.</param>
    /// <param name="ended">Told what happened as the write ends, as <see cref="WritingAsync{T}"/> tells it.</param>
    /// <returns>What happened.</returns>
    internal async Task<WriteResult<T>> WriteForAsync<T>(SessionLifetime? lifetime, Func<Vault, T> edit, Func<T, bool> changed, DroppedEdit? about = null, Action<Vault>? ahead = null, Action<WriteResult<T>>? ended = null)
    {
        if (lifetime is null || UnlockedFor(lifetime) is null)
        {
            return new WriteResult<T>(WriteOutcome.Locked);
        }

        var saved = false;

        return await WritingAsync(
            () =>
            {
                var written = WriteAndLook(lifetime, edit, changed, lockApart: false);
                saved = written.Outcome == WriteOutcome.Saved;
                return written;
            },
            ahead is null ? null : () => _ = saved && ReadFor(lifetime, vault => { ahead(vault); return true; }, false),
            written =>
            {
                // Asked as the window learns of it, since a lock between the save's end and now found the window still waiting for the save to say.
                SayIfNotSaved(written.Outcome, lifetime, about);
                ended?.Invoke(written);
            }).ConfigureAwait(true);
    }

    /// <summary>
    /// Writes as <see cref="WriteAsync{T}"/> does, and a lock that comes first makes the write itself as it finishes, before the key goes: for a value that has
    /// left the vault already and would be lost.
    /// </summary>
    /// <typeparam name="T">What the edit returns.</typeparam>
    /// <param name="edit">The edit, given the open vault or the copy a lock finishes with; it runs once.</param>
    /// <param name="changed">Whether what <paramref name="edit"/> returned is a change to save.</param>
    /// <param name="lost">What the notice after a lock says when the write is lost even so, from why it was; the vault when null.</param>
    /// <returns>What happened. With no vault open it has ended as this returns, and nothing says so but the answer.</returns>
    internal async Task<WriteResult<T>> WriteThroughLockAsync<T>(Func<Vault, T> edit, Func<T, bool> changed, Func<WriteResult<T>, DroppedEdit?>? lost = null)
    {
        SessionLifetime lifetime;
        OwedWrite<T> owed;

        lock (_gate)
        {
            if (_lifetime is not { } now || _vault is null)
            {
                return new WriteResult<T>(WriteOutcome.Locked);
            }

            lifetime = now;
            _owed.Add(owed = new OwedWrite<T>(now, edit, changed));
        }

        var written = await WritingAsync(() =>
        {
            var inTurn = false;
            var result = WriteAndLook(
                lifetime,
                vault =>
                {
                    inTurn = true;
                    return owed.Make(vault);
                },
                changed,
                lockApart: false);

            lock (_gate)
            {
                if (_owed.Remove(owed) || inTurn)
                {
                    return result;
                }
            }

            // The lock took it, and always ends it.
            return owed.AtLock.GetAwaiter().GetResult();
        }).ConfigureAwait(true);

        SayIfNotSaved(written.Outcome, lifetime, lost?.Invoke(written));
        return written;
    }

    // What a lock finishes before it lets go of its copy. Under _gate.
    private readonly List<OwedWrite> _owed = [];

    /// <summary>A write a lock makes itself where its turn had not come. It is made under the edit gate, so only once.</summary>
    private abstract class OwedWrite(SessionLifetime unlock)
    {
        /// <summary>The unlock it was asked under, whose vault alone it may reach.</summary>
        internal SessionLifetime Unlock => unlock;

        /// <summary>Whether it was made, in its turn or by the lock.</summary>
        internal bool IsMade { get; private protected set; }

        /// <summary>Makes it on the copy a lock finishes with, and says whether that changed anything.</summary>
        internal abstract bool MakeAtLock(Vault vault);

        internal abstract void End(bool saved, VaultException? why = null);
    }

    private sealed class OwedWrite<T>(SessionLifetime unlock, Func<Vault, T> edit, Func<T, bool> changed) : OwedWrite(unlock)
    {
        private readonly TaskCompletionSource<WriteResult<T>> _atLock = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private T? _value;
        private bool _changed;

        internal Task<WriteResult<T>> AtLock => _atLock.Task;

        internal T Make(Vault vault)
        {
            IsMade = true;
            return edit(vault);
        }

        internal override bool MakeAtLock(Vault vault)
        {
            var value = Make(vault);
            _value = value;
            return _changed = changed(value);
        }

        internal override void End(bool saved, VaultException? why = null) =>
            _atLock.TrySetResult(new WriteResult<T>(!saved ? WriteOutcome.Locked : _changed ? WriteOutcome.Saved : WriteOutcome.NothingToSave, _value) { Refusal = why });
    }

    /// <summary>Makes the writes a lock found waiting for their turn, on the copy it finishes with, and saves them once. One that throws takes only itself back.</summary>
    private void FinishOwed(Vault vault, IReadOnlyList<OwedWrite> owed)
    {
        lock (_editGate)
        {
            List<OwedWrite> waiting = [.. owed.Where(write => !write.IsMade)];
            VaultException? why = null;
            var saved = false;

            try
            {
                VaultCheckpoint? before = null;
                var changed = false;

                foreach (var write in waiting.ToArray())
                {
                    var held = vault.Checkpoint();
                    before ??= held;

                    try
                    {
                        changed |= write.MakeAtLock(vault);
                    }
                    catch (Exception ex) when (IsRefusalAtLock(ex))
                    {
                        waiting.Remove(write);
                        write.End(saved: false, WhyAtLock(ex, vault));
                        vault.Restore(held);
                    }
                }

                try
                {
                    if (changed)
                    {
                        vault.Save();
                    }

                    saved = true;
                }
                finally
                {
                    // No later save of the lock's writes what is told as lost.
                    if (!saved && before is not null)
                    {
                        vault.Restore(before);
                    }
                }
            }
            catch (Exception ex) when (IsRefusalAtLock(ex))
            {
                why = WhyAtLock(ex, vault);
            }
            finally
            {
                waiting.ForEach(write => write.End(saved, why));
            }
        }
    }

    private static bool IsRefusalAtLock(Exception ex) => ex is VaultException or IOException or UnauthorizedAccessException or InvalidOperationException or ObjectDisposedException;

    // A copy closed by the lock's own limit refuses for that alone.
    private static VaultException? WhyAtLock(Exception ex, Vault vault) => vault.IsClosed ? null : ex as VaultException;

    /// <summary>
    /// Runs <paramref name="work"/>, which saves through <see cref="Write{T}(Func{Vault, T}, Func{T, bool}, DroppedEdit)"/> one or more times,
    /// as <see cref="WriteAsync{T}"/> runs one write: on the thread pool, after the writes started before it, with <see cref="IsWriting"/> set until it returns.
    /// </summary>
    /// <typeparam name="T">What the work returns.</typeparam>
    /// <param name="work">The work, which reads nothing the window owns.</param>
    /// <param name="ahead">Reads what its asker shows next, as <see cref="ReadAfterWrite"/> has it, or null. It may fail or be left out, so the asker reads what it lacks itself.</param>
    /// <param name="ended">Told what the work returned as it ends, before the readings after it, which its asker may leave running; null for none.</param>
    /// <returns>What the work returned, once the readings after it ended.</returns>
    internal async Task<T> WritingAsync<T>(Func<T> work, Action? ahead = null, Action<T>? ended = null)
    {
        Task<T> queued;
        Task read;

        lock (_writingEverywhere)
        {
            _writingEverywhere[this] = _writingEverywhere.GetValueOrDefault(this) + 1;
        }

        BeginWrite();

        lock (_writeQueue)
        {
            queued = _queuedWrites.ContinueWith(_ => work(), CancellationToken.None, TaskContinuationOptions.DenyChildAttach, TaskScheduler.Default);

            read = queued.ContinueWith(
                written =>
                {
                    try
                    {
                        ReadAfterWrite(written.IsCompletedSuccessfully ? ahead : null);
                    }
                    finally
                    {
                        lock (_writingEverywhere)
                        {
                            if (--_writingEverywhere[this] == 0)
                            {
                                _writingEverywhere.Remove(this);
                            }
                        }
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.DenyChildAttach,
                TaskScheduler.Default);

            // Not the write itself, whose result can hold a secret and would stay after a lock, until another write.
            _queuedWrites = queued.ContinueWith(static _ => { }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously | TaskContinuationOptions.DenyChildAttach, TaskScheduler.Default);
        }

        Interlocked.Increment(ref _writesInFlight);
        WritingChanged?.Invoke(this, EventArgs.Empty);
        T result;

        try
        {
            // Always later, never at once, since a write that ended already would be over before its asker could show it as running.
            result = await queued.ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.ForceYielding);
        }
        finally
        {
            Interlocked.Decrement(ref _writesInFlight);
            WritingChanged?.Invoke(this, EventArgs.Empty);
        }

        ended?.Invoke(result);
        await read.ConfigureAwait(true);
        return result;
    }

    private readonly Lock _readingGate = new();

    // Under _readingGate: the writes begun whose readings are still to come, the readings running, and whether anything was saved since the last of them began.
    private int _unreadWrites;
    private int _readings;
    private bool _savedUnread;

    private void BeginWrite()
    {
        lock (_readingGate)
        {
            _unreadWrites++;
        }
    }

    /// <summary>
    /// Has the screens read, on the thread that made a write and with the write over, what they show next, so the window never stands still
    /// for a reading of the whole vault. The last of several writes reads for them all.
    /// </summary>
    /// <param name="ahead">What the write's own asker reads, or null.</param>
    private void ReadAfterWrite(Action? ahead)
    {
        if (ahead is not null)
        {
            Apart(ahead);
        }

        bool saved;

        lock (_readingGate)
        {
            if (--_unreadWrites > 0)
            {
                return;
            }

            _readings++;
            (saved, _savedUnread) = (_savedUnread, false);
        }

        foreach (var screen in (WriteEnded?.GetInvocationList() ?? []).Cast<EventHandler<bool>>())
        {
            Apart(() => screen(this, saved));
        }

        lock (_readingGate)
        {
            _readings--;
        }

        ReadingsEnded?.Invoke(this, EventArgs.Empty);
    }

    // One screen's failure leaves the others their readings, and the window reads what it lacks.
#pragma warning disable CA1031
    private void Apart(Action reading)
    {
        try
        {
            reading();
        }
        catch (Exception failure)
        {
            Unexpected?.Invoke(failure, CrashSites.ReadingSite);
        }
    }
#pragma warning restore CA1031

    /// <summary>Keeps a report of an exception no reading after a write should throw, at the site it names, or null.</summary>
    internal Action<Exception, string>? Unexpected { get; init; }

    /// <summary>Whether a write is being made or the screens still read what it left, so what they show is not yet to be read again.</summary>
    internal bool IsReadingDue
    {
        get
        {
            lock (_readingGate)
            {
                return _unreadWrites + _readings > 0;
            }
        }
    }

    /// <summary>Called as the window is about to take what a write read, so a test can have another land there.</summary>
    internal Action? BeforeTaking { get; set; }

    /// <summary>Raised on the thread that made a write, the window's or one from outside, once it is over and no other follows it, with whether anything was saved: each screen reads here what it shows next.</summary>
    internal event EventHandler<bool>? WriteEnded;

    /// <summary>Raised there once every screen has read.</summary>
    internal event EventHandler? ReadingsEnded;

    private int _writesInFlight;

    private readonly Lock _writeQueue = new();

    // The last write WriteAsync queued, which the next one follows.
    private Task _queuedWrites = Task.CompletedTask;

    /// <summary>Whether a write <see cref="WriteAsync{T}"/> started is still being made and saved.</summary>
    internal bool IsWriting => Volatile.Read(ref _writesInFlight) > 0;

    // Each session with a write still running on the thread pool, and how many.
    private static readonly Dictionary<AppVaultSession, int> _writingEverywhere = [];

    /// <summary>
    /// The vaults of the sessions not yet disposed whose write <see cref="WriteAsync{T}"/> started is still being made and saved, until its
    /// work and the readings after it end on the thread pool; a disposed session's write no longer belongs to anyone waiting for Saved.
    /// </summary>
    internal static IReadOnlyList<string> WritingVaults
    {
        get
        {
            AppVaultSession[] writing;

            lock (_writingEverywhere)
            {
                writing = [.. _writingEverywhere.Keys];
            }

            // Read outside the lock, since VaultPath takes the session's own gate, which a write may hold while it starts another.
            return [.. writing.Where(session => !Volatile.Read(ref session._disposed)).Select(session => session.VaultPath ?? "(no vault)")];
        }
    }

    /// <summary>Raised on the caller's thread as a <see cref="WriteAsync{T}"/> starts and as it ends.</summary>
    internal event EventHandler? WritingChanged;

    /// <summary>Runs one edit against the vault <paramref name="lifetime"/> unlocked and saves it, as <see cref="Write{T}(Func{Vault, T}, Func{T, bool}, DroppedEdit)"/> does.</summary>
    /// <typeparam name="T">What the edit returns.</typeparam>
    /// <param name="lifetime">The unlock the edit was asked under; once it has ended the edit is refused as locked, never run on a later unlock's vault.</param>
    /// <param name="edit">The edit, given the open vault.</param>
    /// <param name="changed">Whether what <paramref name="edit"/> returned is a change to save.</param>
    /// <param name="lockApart">A connection needs a separate lock thread because stopping the endpoint waits for the connection to end.</param>
    /// <param name="about">What the notice after a lock names when the lock loses the window's change; the vault when null.</param>
    /// <returns>What happened.</returns>
    internal WriteResult<T> WriteFor<T>(SessionLifetime lifetime, Func<Vault, T> edit, Func<T, bool> changed, bool lockApart = true, DroppedEdit? about = null)
    {
        ArgumentNullException.ThrowIfNull(lifetime);

        var written = WriteAndLook(lifetime, edit, changed, lockApart);

        if (!lockApart)
        {
            SayIfNotSaved(written.Outcome, lifetime, about);
        }

        return written;
    }

    /// <summary>Raised, on the thread that wrote it, once a change asked for outside the window, by a browser, an agent or a terminal, is saved and before the screens read it.</summary>
    internal event EventHandler? WrittenFromOutside;

    /// <summary>Writes a change asked for outside the window, as <see cref="WriteFor{T}"/> does for a connection, and tells the window once it is saved.</summary>
    /// <param name="lifetime">The unlock the change was asked under.</param>
    /// <param name="edit">The change, answering whether it changed anything.</param>
    /// <param name="ended">Told once the save has ended, before the screens read what it left.</param>
    /// <returns>What happened, once they have.</returns>
    internal WriteResult<bool> WriteFromOutside(SessionLifetime lifetime, Func<Vault, bool> edit, Action? ended = null)
    {
        BeginWrite();

        try
        {
            var written = WriteFor(lifetime, edit, changed => changed);

            if (written.Outcome == WriteOutcome.Saved)
            {
                WrittenFromOutside?.Invoke(this, EventArgs.Empty);
            }

            ended?.Invoke();
            return written;
        }
        finally
        {
            ReadAfterWrite(null);
        }
    }

    private WriteResult<T> WriteAndLook<T>(SessionLifetime lifetime, Func<Vault, T> edit, Func<T, bool> changed, bool lockApart)
    {
        var written = WriteMerging(lifetime, edit, changed, lockApart);
        LookAfter(written.Outcome);
        return written;
    }

    private void SayIfNotSaved(WriteOutcome written, SessionLifetime lifetime, DroppedEdit? about)
    {
        if (written is not (WriteOutcome.Saved or WriteOutcome.NothingToSave))
        {
            SayNotSaved(lifetime, about);
        }
    }

    // A save that failed, or landed while the screens say it can't, knows more than the last look at the file.
    private void LookAfter(WriteOutcome written)
    {
        if (written == WriteOutcome.Failed || (written == WriteOutcome.Saved && !Changes.Allowed))
        {
            Changes.Look();
        }
    }

    /// <summary>Tells the person, once <paramref name="lifetime"/> has ended, that the lock lost a change asked under it.</summary>
    /// <param name="lifetime">The unlock the change was asked under.</param>
    /// <param name="about">What the notice names; the vault when null.</param>
    internal void SayNotSaved(SessionLifetime? lifetime, DroppedEdit? about)
    {
        // By the vault, which a lock detaches before it ends the lifetime: a write is refused from then on.
        if (lifetime is not null && UnlockedFor(lifetime) is null && !ReferenceEquals(about, DroppedEdit.Nothing) && (about ?? _lockedVault) is { } lost)
        {
            NotSavedAtLock?.Invoke(this, lost);
        }
    }

    /// <summary>The lifetime of the vault open now, whatever its idle deadline, or null when locked.</summary>
    private SessionLifetime? LifetimeNow()
    {
        lock (_gate)
        {
            return _lifetime;
        }
    }

    /// <summary>
    /// Runs an edit that saves for itself, through the save <see cref="Write{T}(Func{Vault, T}, Func{T, bool}, DroppedEdit)"/> makes,
    /// so it can take itself back out of the open vault when that save fails, as an export's import does.
    /// </summary>
    /// <typeparam name="T">What the edit returns.</typeparam>
    /// <param name="edit">The edit, given the open vault and the save to call once it has changed it.</param>
    /// <param name="about">What the notice after a lock names when the lock loses this change; the vault when null.</param>
    /// <returns>
    /// <see cref="WriteOutcome.Saved"/> once the edit returned; otherwise what stopped it, with nothing left unwritten,
    /// since the edit took its change back before throwing. A save refused because another program saved the file
    /// merges that save, without the edit, and says so in <see cref="WriteResult{T}.Merged"/>.
    /// </returns>
    internal WriteResult<T> WriteWhole<T>(Func<Vault, Action<Vault>, T> edit, DroppedEdit? about = null) =>
        WriteWholeUnder(LifetimeNow(), edit, about);

    /// <summary>Runs <see cref="WriteWhole{T}"/> as <see cref="WriteAsync{T}"/> runs one write, under the unlock it was asked in.</summary>
    /// <typeparam name="T">What the edit returns.</typeparam>
    /// <param name="edit">The edit, given the open vault and the save to call once it has changed it.</param>
    /// <param name="about">What the notice after a lock names when the lock loses this change; the vault when null.</param>
    /// <returns>What <see cref="WriteWhole{T}"/> returned.</returns>
    internal Task<WriteResult<T>> WriteWholeAsync<T>(Func<Vault, Action<Vault>, T> edit, DroppedEdit? about = null)
    {
        var lifetime = LifetimeNow();
        return WritingAsync(() => WriteWholeUnder(lifetime, edit, about));
    }

    private WriteResult<T> WriteWholeUnder<T>(SessionLifetime? lifetime, Func<Vault, Action<Vault>, T> edit, DroppedEdit? about)
    {
        ArgumentNullException.ThrowIfNull(edit);

        if (lifetime is null)
        {
            return new WriteResult<T>(WriteOutcome.Locked);
        }

        WriteResult<T> written;
        var merging = Merging.None;

        lock (_editGate)
        {
            written = WriteWholeNow(lifetime, edit);

            if (written.Outcome == WriteOutcome.ChangedOnDisk)
            {
                merging = MergeNow(again: true);
                written = SayingWhy(merging, written);

                if (!lifetime.IsLive)
                {
                    written = new WriteResult<T>(WriteOutcome.Locked);
                }
            }
        }

        Finish(merging);
        LookAfter(written.Outcome);

        if (written.Outcome != WriteOutcome.Saved)
        {
            SayNotSaved(lifetime, about);
        }

        return merging.Result is { Merged: true } ? written with { Merged = true } : written;
    }

    private WriteResult<T> WriteWholeNow<T>(SessionLifetime lifetime, Func<Vault, Action<Vault>, T> edit)
    {
        if (UnlockedFor(lifetime) is not { } opened)
        {
            return new WriteResult<T>(WriteOutcome.Locked);
        }

        try
        {
            return new WriteResult<T>(WriteOutcome.Saved, edit(opened, vault => vault.Save()));
        }
        catch (VaultChangedOnDiskException)
        {
            return new WriteResult<T>(WriteOutcome.ChangedOnDisk);
        }
        catch (Exception e) when (LostToTheLock(e, lifetime, opened))
        {
            return new WriteResult<T>(WriteOutcome.Locked);
        }
        catch (VaultException e)
        {
            return new WriteResult<T>(WriteOutcome.Failed, Reason: e.Message) { Refusal = e };
        }
    }

    /// <summary>
    /// Whether a change failed because the vault locked: the hardware key's touch was no longer waited for, or the copy it was saving, or
    /// waiting to save, was closed when the lock's wait ran out. Any other failure keeps its own reason.
    /// </summary>
    private static bool LostToTheLock(Exception failure, SessionLifetime lifetime, Vault vault) =>
        !lifetime.IsLive
        && failure switch
        {
            ObjectDisposedException => true,
            HardwareKeyException { Failure: HardwareKeyFailure.Cancelled } => true,
            VaultException => vault.IsClosed,
            _ => false,
        };

    /// <summary>Writes under the edit gate, and merges another program's save when it refused the save, answering a merged edit as saved.</summary>
    private WriteResult<T> WriteMerging<T>(SessionLifetime lifetime, Func<Vault, T> edit, Func<T, bool> changed, bool lockApart)
    {
        ArgumentNullException.ThrowIfNull(edit);
        ArgumentNullException.ThrowIfNull(changed);

        WriteResult<T> written;
        var merging = Merging.None;
        bool edited;

        lock (_editGate)
        {
            (Vault Vault, VaultCheckpoint Checkpoint, IReadOnlyList<EntryName> Unsaved)? before = null;
            var kept = false;

            try
            {
                written = WriteTo(
                    lifetime,
                    vault =>
                    {
                        before = (vault, vault.Checkpoint(), Unsaved);
                        return edit(vault);
                    },
                    changed,
                    out edited);

                if (written.Outcome == WriteOutcome.ChangedOnDisk)
                {
                    merging = MergeNow(again: true);
                    written = SayingWhy(merging, written);

                    if (!merging.Wrote && !lifetime.IsLive)
                    {
                        written = written with { Outcome = WriteOutcome.Locked };
                    }
                }

                kept = written.Outcome == WriteOutcome.Saved || merging.Wrote
                    || (written.Outcome == WriteOutcome.NothingToSave && before is { } same && !same.Vault.HasChangedSince(same.Checkpoint));
            }
            finally
            {
                // Under the gate still, so no other save can write the edit first; an exception of any kind leaves with nothing of it in the vault.
                if (!kept && before is { } held)
                {
                    TakeBack(held.Vault, held.Checkpoint, held.Unsaved);
                }
            }
        }

        Finish(merging, lockApart);

        if (!merging.Wrote)
        {
            return written;
        }

        // Every change to saved searches is saved as it is made, so one the merge left out is this edit.
        if (edited && merging.Result?.Report is { UnkeptSmartGroups.Count: > 0 })
        {
            return written with { Outcome = WriteOutcome.Failed, Reason = SmartGroups.CannotRead, Merged = true };
        }

        // The open vault held the edit, so the merged copy's save wrote it; an edit that never changed the vault was not written.
        return edited
            ? written with { Outcome = WriteOutcome.Saved }
            : written with { Merged = true };
    }

    /// <summary>What a write refused for another program's save came to: failed, saying why, where this keypaste can't read that save's format, since reloading it can't help; otherwise whether the window offers Reload.</summary>
    private WriteResult<T> SayingWhy<T>(Merging merging, WriteResult<T> written) =>
        merging.Result is { CantBeRead: { } why }
            ? written with { Outcome = WriteOutcome.Failed, Reason = $"{Resources.Strings.NotSaved}. {why}", FileCantBeRead = true }
            : written with { OffersReload = OffersReload };

    /// <summary>Whether the window offers Reload for another program's save: one whose merge was refused and whose format can be read, or any where nothing merges.</summary>
    internal bool OffersReload => !Merges || MergeRefusal() is { CantBeRead: null };

    /// <summary>Puts the open vault, and what it holds unsaved, back as they were before an edit that did not end saved.</summary>
    private void TakeBack(Vault vault, VaultCheckpoint checkpoint, IReadOnlyList<EntryName> unsaved)
    {
        // A lock has forgotten them already, and another vault may be open since.
        if (ReferenceEquals(Unlocked, vault))
        {
            lock (_unsavedGate)
            {
                ForgetUnsaved();
                _unsaved.AddRange(unsaved);
                _unsavedNames.UnionWith(unsaved);
            }
        }

        try
        {
            vault.Restore(checkpoint);
        }
        catch (ObjectDisposedException)
        {
            // Locked meanwhile: the copy holding the edit is gone, and nothing wrote it.
        }
    }

    private WriteResult<T> WriteTo<T>(SessionLifetime lifetime, Func<Vault, T> edit, Func<T, bool> changed, out bool edited)
    {
        edited = false;

        if (UnlockedFor(lifetime) is not { } vault)
        {
            return new WriteResult<T>(WriteOutcome.Locked);
        }

        T? value = default;

        try
        {
            value = edit(vault);

            if (!changed(value))
            {
                return new WriteResult<T>(WriteOutcome.NothingToSave, value);
            }

            edited = true;
            vault.Save();
            return new WriteResult<T>(WriteOutcome.Saved, value);
        }
        catch (VaultChangedOnDiskException e)
        {
            return new WriteResult<T>(WriteOutcome.ChangedOnDisk, value) { Refusal = e };
        }
        catch (Exception e) when (LostToTheLock(e, lifetime, vault))
        {
            return new WriteResult<T>(WriteOutcome.Locked, value) { Refusal = e as HardwareKeyException };
        }
        catch (VaultException e)
        {
            return new WriteResult<T>(WriteOutcome.Failed, value, e.Message) { Refusal = e };
        }
    }

    /// <summary>Puts what the vault's file holds now in place of the open copy, keeping the session.</summary>
    /// <returns>What happened.</returns>
    /// <remarks>
    /// <para>
    /// For a person told that another program saved the vault. The file is opened with the
    /// key this unlock holds, so nothing is asked again except a hardware key's touch. The lifetime
    /// stays, so connected agents are not cut off, and what they have waiting is withdrawn, as after an
    /// access change, with every request still waiting on a person, as a lock withdraws them,
    /// so an agent asks again. A change the open copy holds that no save wrote is discarded; nothing
    /// is merged. The app offers it only once a merge was refused.
    /// </para>
    /// <para>
    /// When the key no longer opens the file, another program changed what unlocks it, and the
    /// session locks with <see cref="VaultLockReason.ReloadRefused"/>.
    /// </para>
    /// </remarks>
    internal ReloadResult Reload()
    {
        ReloadResult result;
        SessionLifetime? keyRefused;

        lock (_editGate)
        {
            result = ReloadNow(out keyRefused);
        }

        // Outside the edit gate, as every lock this session asks for itself.
        if (keyRefused is not null)
        {
            LockOnly(keyRefused, VaultLockReason.ReloadRefused);
        }

        return result;
    }

    /// <param name="keyRefused">The unlock whose key no longer opens the file, which then locks; otherwise null.</param>
    private ReloadResult ReloadNow(out SessionLifetime? keyRefused)
    {
        keyRefused = null;
        Vault? vault;
        HardwareKey? hardwareKey;
        SessionLifetime? lifetime;

        lock (_gate)
        {
            vault = _vault;
            hardwareKey = _hardwareKey;
            lifetime = _lifetime;
        }

        if (vault is null)
        {
            return new ReloadResult(ReloadOutcome.Locked);
        }

        // A reload discards the open copy, so its pending uses are saved first where that is safe, as at a lock.
        if (hardwareKey is null && lifetime is not null)
        {
            TrySaveUses(vault);
        }

        Vault reloaded;
        try
        {
            // Owned by the session once swapped in; Swap disposes it when it is not.
#pragma warning disable CA2000
            reloaded = vault.Reload();
#pragma warning restore CA2000
        }
        catch (InvalidMasterPasswordException)
        {
            keyRefused = lifetime;
            return new ReloadResult(ReloadOutcome.Locked);
        }
        catch (Core.Upgrades.VaultFormatException e)
        {
            return new ReloadResult(ReloadOutcome.Failed, (e is Core.Upgrades.VaultFormatTooNewException, e.IsAnotherVault) switch
            {
                (true, false) => Resources.Strings.SavedByANewerKeypaste,
                (true, true) => Resources.Strings.AnotherVaultByANewerKeypaste,
                (false, false) => Resources.Strings.SavedWithADamagedMark,
                (false, true) => Resources.Strings.AnotherVaultWithADamagedMark,
            });
        }
        catch (VaultException e)
        {
            return new ReloadResult(ReloadOutcome.Failed, e.Message);
        }
        catch (ObjectDisposedException)
        {
            return new ReloadResult(ReloadOutcome.Locked);
        }

        // Before the swap, so no prompt a person answers afterwards releases a value from the copy
        // that replaces it.
        lifetime?.Withdraw();
        Edited?.Invoke(this, VaultEdit.Everything);

        // Read before the swap, after which a lock can close the copy.
        var (leftBehind, unflushed) = (reloaded.TakeLeftBehind(), reloaded.TakeUnflushedSave());

        if (!Swap(vault, reloaded, hardwareKey))
        {
            return new ReloadResult(ReloadOutcome.Locked);
        }

        lock (_gate)
        {
            if (ReferenceEquals(_vault, reloaded))
            {
                _leftBehind = leftBehind ?? _leftBehind;
                _unflushed = unflushed;
            }
        }

        return new ReloadResult(ReloadOutcome.Reloaded);
    }

    /// <summary>Merges another program's save with the open vault, as the folder watch's settle and the poll ask.</summary>
    /// <returns>
    /// What became of it, or the standing refusal when the file still holds the bytes the last merge refused, which is not
    /// tried again until it changes; null when nothing serving this unlock merges, it is locked, or the file holds
    /// what the open vault last read or wrote.
    /// </returns>
    /// <remarks>
    /// Blocks for a key derivation, and a hardware key's touch, so the shell runs it on a thread of its own. It waits for a
    /// write, reload or access change in progress, and an edit made meanwhile waits for it and applies to the merged copy.
    /// </remarks>
    internal MergeResult? Merge()
    {
        Merging merging;

        lock (_editGate)
        {
            merging = MergeNow(again: false);
        }

        Finish(merging);
        return merging.Result;
    }

    /// <summary>
    /// Merges a sync tool's conflicted copy into the vault's file and saves that, in its turn among the writes and under the edit gate as every
    /// save is, so a lock finishes it, or closes its copies at the limit.
    /// </summary>
    /// <param name="path">The conflicted copy.</param>
    /// <returns>What <see cref="Vault.MergeConflictedCopy"/> returned, or <see cref="VaultMergeSaveOutcome.Locked"/>.</returns>
    internal Task<VaultMergeSave> MergeConflictedCopyAsync(string path)
    {
        var lifetime = LifetimeNow();
        var about = DroppedEdit.Merge(Identity, Path.GetFileName(path));
        return WritingAsync(() =>
        {
            var merged = MergeConflictedCopy(lifetime, path);

            if (merged.Outcome == VaultMergeSaveOutcome.Locked)
            {
                SayNotSaved(lifetime, about);
            }

            return merged;
        });
    }

    private VaultMergeSave MergeConflictedCopy(SessionLifetime? lifetime, string path)
    {
        VaultMergeSave Locked() => new(VaultMergeSaveOutcome.Locked, _lockedDuringMerge);

        lock (_editGate)
        {
            if (lifetime is null || UnlockedFor(lifetime) is not { } opened)
            {
                return Locked();
            }

            try
            {
                var merged = opened.MergeConflictedCopy(path, save: true);
                // Closing the vault under the merge ends its key's touch and its save as failures of their own.
                return merged.Outcome is VaultMergeSaveOutcome.HardwareKeyUnanswered or VaultMergeSaveOutcome.Unreadable && !lifetime.IsLive ? Locked() : merged;
            }
            catch (Exception e) when (LostToTheLock(e, lifetime, opened))
            {
                return Locked();
            }
        }
    }

    /// <summary>Merges through the owner serving this unlock. Called under the edit gate.</summary>
    /// <param name="again">Whether to merge a file whose bytes the last merge refused, as a refused save does.</param>
    private Merging MergeNow(bool again)
    {
        Vault? vault;
        HardwareKey? hardwareKey;
        OwnerMerge? merge;
        SessionLifetime? lifetime;

        lock (_gate)
        {
            vault = _vault;
            hardwareKey = _hardwareKey;
            merge = _ownerMerge;
            lifetime = _lifetime;
        }

        if (vault is null || merge is null)
        {
            return Merging.None;
        }

        var digest = SourceSnapshot.Digest(vault.Path);

        lock (_gate)
        {
            if (!again && _refusal is { } standing && Same(standing.FileDigest, digest) && !TriesAgain(standing))
            {
                return new Merging(Seen(standing), Attempted: false, KeyRefused: false, Wrote: false);
            }
        }

        // A merge withdraws every prompt before it reads the file, so one asked twice for one save must find nothing to do.
        try
        {
            if (vault.SaveState().Status is not (VaultSaveStatus.ChangedOnDisk or VaultSaveStatus.Unreadable))
            {
                return Merging.None;
            }
        }
        catch (ObjectDisposedException)
        {
            return Merging.None;
        }

        // A file that can't be read now has nothing to merge, and a merge would withdraw what agents wait for.
        if (digest is null)
        {
            return new Merging(
                Unread(vault.Path, _clock.GetUtcNow()),
                Attempted: false,
                KeyRefused: false,
                Wrote: false);
        }

        var carried = Unsaved;
        VaultMergeSave merged;

        try
        {
            merged = merge(vault, copy => Swap(vault, copy, hardwareKey));
        }
        catch (VaultException e)
        {
            merged = new VaultMergeSave(VaultMergeSaveOutcome.SaveFailed, e.Message);
        }
        catch (ObjectDisposedException)
        {
            merged = new VaultMergeSave(VaultMergeSaveOutcome.Locked, _lockedDuringMerge);
        }

        if (lifetime is { IsLive: false } && merged.Report is null)
        {
            merged = new VaultMergeSave(VaultMergeSaveOutcome.Locked, _lockedDuringMerge);
        }

        var result = new MergeResult(
            merged.Outcome,
            merged.Reason,
            merged.Report,
            merged.Outcome == VaultMergeSaveOutcome.Saved ? carried : [],
            merged.Recorded,
            _clock.GetUtcNow())
        {
            LeftBehind = merged.LeftBehind,
            Unflushed = merged.Unflushed,
            FileDigest = merged.FileDigest ?? digest,
            CanBeSavedOver = merged.CanBeSavedOver,
            WasNotRead = merged is { Outcome: VaultMergeSaveOutcome.Unreadable, FileDigest: null },
        };

        lock (_gate)
        {
            if (result.Refused && ReferenceEquals(_vault, vault))
            {
                // The same bytes refused again were first seen when they were first refused.
                result = Seen(Same(_refusal?.FileDigest, result.FileDigest) ? result with { Since = _refusal!.Since } : result);
                _refusal = result;
            }
            else if (result.Outcome == VaultMergeSaveOutcome.Unchanged)
            {
                ForgetRefusal();
            }
        }

        // A lock during the merged copy's save leaves the file with both sides, though that copy is in place nowhere.
        var wrote = result.Merged || merged is { Outcome: VaultMergeSaveOutcome.Locked, Report.TookFromOpenCopy: true };
        return new Merging(result, Attempted: true, KeyRefused: merged.Outcome == VaultMergeSaveOutcome.KeyRefused, wrote);
    }

    private const string _lockedDuringMerge = "The vault was locked during the merge.";

    /// <summary>Says what a merge came to, then locks when the unlock's key no longer opens the file. Called outside the edit gate.</summary>
    /// <param name="merging">What the merge came to.</param>
    /// <param name="lockApart">Whether to lock on a thread of its own and return at once, for a caller the lock waits for.</param>
    private void Finish(Merging merging, bool lockApart = false)
    {
        if (merging is { Attempted: true, Result: { } result })
        {
            Merged?.Invoke(this, result);
        }

        if (!merging.KeyRefused)
        {
            return;
        }

        if (lockApart)
        {
            _ = LockAsync(VaultLockReason.ReloadRefused);
        }
        else
        {
            Lock(VaultLockReason.ReloadRefused);
        }
    }

    /// <summary>Forgets a merge's refusal, once another copy is in place or the file holds what the open copy does. Call under <c>_gate</c>.</summary>
    private void ForgetRefusal()
    {
        _refusal = null;
        _unreadSince = null;
    }

    // Long enough for a sync program to finish writing or let go, and for a file held again and again to cost agents few withdrawn requests.
    private static readonly TimeSpan _settles = TimeSpan.FromSeconds(30);

    private bool HasLasted(DateTimeOffset since) => _clock.GetUtcNow() - since >= _settles;

    /// <summary>Whether a refusal no longer keeps the same bytes from being merged, as when they could not be read the last time and some time has passed.</summary>
    private bool TriesAgain(MergeResult refusal) => refusal.WasNotRead && HasLasted(refusal.At);

    private static bool Same(byte[]? one, byte[]? other) =>
        one is not null && other is not null && CryptographicOperations.FixedTimeEquals(one, other);

    /// <summary>What a merge under the edit gate came to, for <see cref="Finish"/> to say and act on outside it.</summary>
    /// <param name="Result">What became of the merge, or null when none ran.</param>
    /// <param name="Attempted">Whether it merged now, rather than answering with the standing refusal.</param>
    /// <param name="KeyRefused">Whether the unlock's key no longer opens the file.</param>
    /// <param name="Wrote">Whether the open copy's changes are in the file or in the copy now in place.</param>
    private readonly record struct Merging(MergeResult? Result, bool Attempted, bool KeyRefused, bool Wrote)
    {
        internal static Merging None => default;
    }

    /// <summary>The website icons saved for the open vault, or null while it is locked.</summary>
    private SavedSiteIcons? OpenSiteIcons() => Volatile.Read(ref _siteIcons);

    /// <summary>What the open vault has saved for a website's icons, or null when it has nothing or is locked.</summary>
    internal SavedSiteIcon? FindSiteIcon(string site) => OpenSiteIcons()?.Find(site);

    /// <summary>Keeps a website's answer for the next write, when the vault is open and an item of it has the website. Reads the vault, so never on the UI thread.</summary>
    internal void KeepSiteIcon(string site, SavedSiteIcon icon) => WithSiteIcons((icons, vault) => icons.Keep(vault, site, icon));

    /// <summary>Writes the website icons kept since the last write, once the vault holds a key for them. Never on the UI thread.</summary>
    internal void WriteSiteIcons() => WithSiteIcons((icons, vault) => icons.Write(vault));

    /// <summary>Deletes the website icons saved for the open vault and saves none again, as it is forgotten.</summary>
    internal void ForgetSiteIcons() => OpenSiteIcons()?.Forget();

    // Both taken at once, so what one vault's items say is never kept for the vault this session opens next.
    private void WithSiteIcons(Action<SavedSiteIcons, Vault> act)
    {
        VaultRead read;
        SavedSiteIcons? icons;

        lock (_gate)
        {
            read = Read();
            icons = _siteIcons;
        }

        using var borrowed = read;

        if (borrowed.Vault is not { } vault || icons is null)
        {
            return;
        }

        try
        {
            act(icons, vault);
        }
        catch (Exception ex) when (ex is VaultException or ObjectDisposedException)
        {
            // The vault closed while it was read: they are asked for again.
        }
    }

    /// <summary>Puts <paramref name="reopened"/> in the place of <paramref name="expected"/>, keeping the idle countdown, and closes <paramref name="expected"/> once the reads under way finish.</summary>
    /// <returns>False, having disposed <paramref name="reopened"/>, when the session locked or moved on meanwhile.</returns>
    private bool Swap(Vault expected, Vault reopened, HardwareKey? hardwareKey)
    {
        HardwareKey? replaced;
        VaultReads? letGo;

        lock (_gate)
        {
            if (_disposed || !ReferenceEquals(_vault, expected))
            {
                reopened.Dispose();
                return false;
            }

            _vault.Edited -= OnVaultEdited;
            _vault.Saved -= OnVaultSaved;
            ForgetUnsaved();
            ForgetRefusal();
            reopened.Edited += OnVaultEdited;
            reopened.Saved += OnVaultSaved;
            _vault = reopened;
            _lifetime!.RulesWrite.Reopened(reopened);
            letGo = _reads;
            _reads = new VaultReads(reopened);
            replaced = _hardwareKey;
            _hardwareKey = hardwareKey;
            _siteIcons?.GoWithSavesOf(reopened);
        }

        OpenSiteIcons()?.ItemsChanged();

        // Outside the gate: the last read to return closes the replaced copy, so new reads borrow the merged one at once.
        letGo?.LetGo(_clock);

        if (!ReferenceEquals(replaced, hardwareKey))
        {
            replaced?.Dispose();
        }

        return true;
    }

    private void OnVaultEdited(object? sender, VaultEdit edit)
    {
        lock (_unsavedGate)
        {
            foreach (var name in edit.Entries)
            {
                if (_unsavedNames.Add(name))
                {
                    _unsaved.Add(name);
                }
            }
        }

        OpenSiteIcons()?.ItemsChanged();
        Edited?.Invoke(this, edit);
    }

    private void OnVaultSaved(object? sender, EventArgs e)
    {
        lock (_readingGate)
        {
            _savedUnread = true;
        }

        if ((sender as Vault)?.TakeLeftBehind() is { } leftBehind)
        {
            lock (_gate)
            {
                _leftBehind = leftBehind;
            }
        }

        if (sender is Vault saved)
        {
            lock (_gate)
            {
                _unflushed = saved.TakeUnflushedSave();
            }
        }

        ForgetUnsaved();
        Saved?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>What this unlock's upgrade did, the first time it is asked after it; nothing when it made none.</summary>
    internal UnlockUpgrade TakeUpgrade()
    {
        lock (_gate)
        {
            var upgrade = _upgrade;
            _upgrade = default;
            return upgrade;
        }
    }

    /// <summary>What a save could not carry over from the file it replaced, the first time it is asked after that save (<see cref="Vault.TakeLeftBehind"/>).</summary>
    internal VaultLeftBehind? TakeLeftBehind()
    {
        lock (_gate)
        {
            var leftBehind = _leftBehind;
            _leftBehind = null;
            return leftBehind;
        }
    }

    /// <summary>Whether the last save replaced the file without the system flushing its folder, the first time it is asked after that save.</summary>
    internal bool TakeUnflushedSave()
    {
        lock (_gate)
        {
            var unflushed = _unflushed;
            _unflushed = false;
            return unflushed;
        }
    }

    /// <summary>Forgets what the vault changed, once a save wrote it or another vault took its place.</summary>
    private void ForgetUnsaved()
    {
        lock (_unsavedGate)
        {
            _unsaved.Clear();
            _unsavedNames.Clear();
        }
    }

    /// <summary>Records that a person did something.</summary>
    /// <remarks>
    /// Two clock reads and two field writes. It is called from a tunnelling input handler on the
    /// window, so it happens on every keystroke and every click, and anything more expensive here
    /// would be paid for thousands of times an hour. The timer is coarse precisely so that this
    /// can be cheap: it re-arms when it fires, not when activity happens.
    /// <para>
    /// <b>A touch past the deadline locks.</b> Input can reach the window before its activation
    /// re-check on a machine waking past the timeout; reviving the session then would undo exactly
    /// the lock <see cref="Reevaluate"/> exists to deliver.
    /// </para>
    /// </remarks>
    public void Touch()
    {
        lock (_gate)
        {
            if (_vault is null && _asked is null)
            {
                return;
            }

            if (Idle() < _idleTimeout)
            {
                _warned = false;
                MarkActivity();
                return;
            }
        }

        Lock(VaultLockReason.Idle);
    }

    /// <summary>
    /// Re-checks the deadline now, instead of waiting for the timer.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A timer alone cannot survive suspend, and this is the hole it leaves.</b> Timers are
    /// scheduled against the monotonic clock, and on a machine whose monotonic clock stops while it
    /// sleeps, a laptop shut for eight hours wakes with the timer still waiting for the four
    /// minutes it had left. Consulting the wall clock inside the tick does not help, because the
    /// tick is exactly what did not happen. Something outside has to ask.
    /// </para>
    /// <para>
    /// The window calls this when it is activated and when the session resumes, which is the first
    /// moment a person could see anything anyway — so an unattended sleeping machine wakes locked
    /// rather than locking a few seconds after somebody is already looking at it.
    /// </para>
    /// </remarks>
    public void Reevaluate() => Tick();

    /// <summary>Locks the vault. Doing it twice is not an error.</summary>
    /// <remarks>
    /// Every lock follows one rule. The vault closes at once for the window, agents, the terminal and the browser (<see cref="CloseNow"/>);
    /// only then does anything wait. The change being saved finishes on the copy nobody reaches any more, as do a generated value still to keep and the uses still to save, and
    /// the key is dropped after them, or after <see cref="LockSaveWait"/> (<see cref="FinishLock"/>). A change still waiting for its turn is
    /// refused, but for those. This returns once the endpoint has stopped, which a connection's own save can hold up, and when quitting once all of it has ended.
    /// </remarks>
    internal void Lock(VaultLockReason reason)
    {
        CloseNow(reason);
        SayLocked();
        StopServing();

        if (reason == VaultLockReason.Shutdown && !LockFinished.Wait(LockSaveWait))
        {
            // Left to end with the process: a closed copy's save replaces nothing.
            _finishingReads?.Close();
        }
    }

    /// <summary>Locks the vault <paramref name="lifetime"/> unlocked, as <see cref="Lock"/> does, and leaves a later unlock open.</summary>
    private void LockOnly(SessionLifetime lifetime, VaultLockReason reason)
    {
        if (CloseNow(reason, lifetime))
        {
            SayLocked();
            StopServing();
        }
    }

    /// <summary>
    /// The first step of every lock: detaches the vault and ends its lifetime, so nothing reads it, is served from it or changes it from here on,
    /// and starts what the lock left to finish. It waits for nothing, so vaults locked together all close before any of them waits.
    /// </summary>
    /// <param name="reason">Why it locks.</param>
    /// <param name="only">The one unlock to end, which nothing is done for once it has ended; null for whichever is open or under way.</param>
    /// <returns>Whether a vault was open and is closed now, for <see cref="SayLocked"/> to say.</returns>
    internal bool CloseNow(VaultLockReason reason, SessionLifetime? only = null)
    {
        SessionLifetime? ended;
        Vault? vault;
        VaultReads? reads;
        HardwareKey? hardwareKey;
        HardwareKey? attaching;
        HardwareKey? waiting;
        VaultClaim? claim;
        SavedSiteIcons? siteIcons;
        OwedWrite[] owed;
        TaskCompletionSource finished = new(TaskCreationOptions.RunContinuationsAsynchronously);

        lock (_gate)
        {
            if (only is not null && !ReferenceEquals(_lifetime, only))
            {
                return false;
            }

            waiting = _waitingKey;
            attaching = _attaching;
            _attaching = null;
            _locks++;
            ended = _lifetime;
            _lifetime = null;
            _ownerMerge = null;
            ForgetRefusal();
            vault = _vault;
            _vault = null;
            reads = _reads;
            _reads = null;
            _keyDropped = reads?.Closed ?? _keyDropped;
            hardwareKey = _hardwareKey;
            _hardwareKey = null;
            claim = _claim;
            _claim = null;
            siteIcons = _siteIcons;
            _siteIcons = null;
            owed = [.. _owed.Where(write => ReferenceEquals(write.Unlock, ended))];

            // One asked of a vault this one took the place of has nothing left to reach.
            foreach (var stranded in _owed.Except(owed))
            {
                stranded.End(saved: false);
            }

            _owed.Clear();

            if (vault is not null)
            {
                vault.Edited -= OnVaultEdited;
                vault.Saved -= OnVaultSaved;
            }

            ForgetUnsaved();
            _timer?.Dispose();
            _timer = null;

            // Under the gate, after the vault is detached, so a keep that read its parts before this stores nothing.
            if (!AllowsQuickResume(reason))
            {
                ForgetQuickUnlock(claim?.Vault);

                foreach (var opening in _opening.Values)
                {
                    ForgetQuickUnlock(opening);
                }
            }

            EndAsked(AllowsQuickResume(reason));
            _restoring?.Dispose();
            _restoring = null;
            _warned = false;

            if (vault is not null && reads is not null && claim is not null)
            {
                _lockUnsaid = reason;
                _lockedVault = DroppedEdit.Of(claim.Vault, Path.GetFileNameWithoutExtension(vault.Path));
                _lockFinished = finished.Task;
                _finishingReads = reads;
                _finishingClaim = claim;
                _finishingUses = false;

                // Counted from the lock itself, whatever the steps after it wait for.
                reads.CloseWithin(LockSaveWait, _clock, hardwareKey);

                lock (_finishingEverywhere)
                {
                    _finishingEverywhere.Add((claim, finished.Task));
                }
            }
        }

        // Ended first with its cause, so what lasted until the lock says whether keypaste quit.
        ended?.End(quitting: reason == VaultLockReason.Shutdown);
        ended?.Dispose();

        // A save waiting for a touch fails and writes nothing, rather than asking for one after the lock.
        waiting?.CancelWait();
        hardwareKey?.StopAsking();
        attaching?.StopAsking();

        if (vault is null || reads is null || claim is null || ended is null)
        {
            return false;
        }

        // Whoever changes the vault holds the edit gate until its save has ended, so a free gate means none is being saved.
        var saving = !_editGate.TryEnter();

        if (!saving)
        {
            _editGate.Exit();
        }

        void Finish() => FinishLock(ended, vault, reads, claim, siteIcons, owed, savesUses: hardwareKey is null, finished);

        if (saving || owed.Length > 0 || siteIcons is { HasUnwritten: true } || (hardwareKey is null && (vault.UsesPending || Core.Agents.SealedAgentRules.HoldsSeenTypes(vault))))
        {
            _ = OnItsOwnThread(Finish);
        }
        else
        {
            Finish();
        }

        return true;
    }

    /// <summary>Says once that the vault <see cref="CloseNow"/> closed has locked.</summary>
    internal void SayLocked()
    {
        VaultLockReason? said;

        lock (_gate)
        {
            said = _lockUnsaid;
            _lockUnsaid = null;
        }

        if (said is { } reason)
        {
            Changes.Look();
            Locked?.Invoke(this, reason);
            LockedForWatch?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Stops the endpoint of a vault that has closed, waiting for the connections still being answered to end.</summary>
    internal void StopServing() => EndpointEnds?.Invoke(this, EventArgs.Empty);

    /// <summary>Raised last of a lock, so the wait for a connection's save holds up neither the window nor another vault.</summary>
    internal event EventHandler? EndpointEnds;

    /// <summary>
    /// The last step of every lock: waits for the change being saved, makes the writes it owes (<see cref="WriteThroughLockAsync{T}"/>), saves the uses and the types seen, writes the website icons, then lets go of the copy, so its key is
    /// dropped once the reads under way end, and gives back the claim, unless an unlock took it meanwhile.
    /// </summary>
    /// <remarks>
    /// No one is there to answer at a lock, so any refusal drops the uses (<see cref="TrySaveUses"/>), and a vault whose save would ask a hardware
    /// key's touch drops them too. Whatever is still running when <see cref="LockSaveWait"/> has passed finds its copy closed and writes nothing.
    /// </remarks>
    private void FinishLock(SessionLifetime ended, Vault vault, VaultReads reads, VaultClaim claim, SavedSiteIcons? siteIcons, IReadOnlyList<OwedWrite> owed, bool savesUses, TaskCompletionSource finished)
    {
        try
        {
            // Waits for the change being saved.
            FinishOwed(vault, owed);

            if (savesUses)
            {
                var uses = vault.UsesPending;

                lock (_gate)
                {
                    _finishingUses = uses && ReferenceEquals(_finishingReads, reads);
                }

                // The types first, whose save carries the uses and the icons' key with it, so a lock saves once; a crash before it loses them, and the next unlock sees again.
                if (!vault.IsClosed && Core.Agents.SealedAgentRules.HoldsSeenTypes(vault))
                {
                    TryRecordSeen(Core.Agents.AgentRulesFile.For(_home, claim.Vault), vault, ended);
                }

                TrySaveUses(vault);
                TrySaveIconsKey(siteIcons, vault);
            }

            siteIcons?.Write(vault);
        }
        finally
        {
            reads.LetGo(_clock);
            siteIcons?.LetGo();

            lock (_gate)
            {
                // Kept only to close the copy if this lock ran past its limit; held longer, what the vault held would stay in memory.
                if (ReferenceEquals(_finishingReads, reads))
                {
                    _finishingReads = null;
                }

                if (ReferenceEquals(_finishingClaim, claim))
                {
                    _finishingClaim = null;
                    claim.Dispose();
                }
            }

            lock (_finishingEverywhere)
            {
                _finishingEverywhere.Remove((claim, finished.Task));
            }

            finished.SetResult();
        }
    }

    private long _locks;

    /// <summary>How many locks this session has had, whether or not a vault was open, so an unlock under way sees one that arrived meanwhile.</summary>
    internal long LocksSoFar
    {
        get
        {
            lock (_gate)
            {
                return _locks;
            }
        }
    }

    private Task _keyDropped = Task.CompletedTask;

    /// <summary>Completes once the vault the last lock closed holds its key no more: what it left to save has ended and so have the reads under way, or <see cref="LockSaveWait"/> has passed.</summary>
    internal Task KeyDropped
    {
        get
        {
            lock (_gate)
            {
                return _keyDropped;
            }
        }
    }

    /// <summary>Locks as <see cref="Lock(VaultLockReason)"/> does, on a thread of its own, for a person's lock asked on the UI thread.</summary>
    /// <param name="reason">Why.</param>
    /// <returns>Completes once that lock has returned, so its endpoint has stopped while the window kept painting.</returns>
    internal Task LockAsync(VaultLockReason reason) => OnItsOwnThread(() => Lock(reason));

    /// <summary>Runs <paramref name="work"/> on a thread of its own, which starts at once however busy the thread pool is.</summary>
    /// <param name="work">What to run.</param>
    /// <returns>Completes when <paramref name="work"/> has.</returns>
    /// <remarks>
    /// Not the pool's: a lock waits for the pool to deliver what agents are owed, and must not first wait for it to start.
    /// Not a task's either: an exception ends the process, as one on the UI thread did, so a lock started and not awaited never fails unseen.
    /// </remarks>
    internal static Task OnItsOwnThread(Action work)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            work();
            done.SetResult();
        })
        { IsBackground = true };

        thread.Start();
        return done.Task;
    }

    /// <summary>Ends a replaced vault's lifetime, then lets go of the copy it was answered from, closed once the reads under way finish, and disposes the hardware key's last answer.</summary>
    /// <remarks>
    /// In that order, so nothing waiting on the lifetime can be released from the vault as it goes, and outside <c>_gate</c>, because ending
    /// a lifetime runs the cancellations of everything waiting on it.
    /// </remarks>
    private void Retire(SessionLifetime? lifetime, VaultReads? reads, HardwareKey? hardwareKey)
    {
        lifetime?.Dispose();
        reads?.LetGo(_clock);
        hardwareKey?.Dispose();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            WatchHolder(null);
        }

        Lock(VaultLockReason.Shutdown);
        QuickUnlock?.Dispose();
    }

    private void MarkActivity()
    {
        _activityWall = _clock.GetUtcNow();
        _activityStamp = _clock.GetTimestamp();
    }

    /// <summary>
    /// How long the app has been idle, according to whichever clock says longer.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Both clocks, and the longer answer wins.</b> Monotonic time does not advance across
    /// suspend on every platform, so a laptop that slept for eight hours could wake with a
    /// monotonic elapsed of seconds — and an unattended sleeping laptop is exactly the threat this
    /// feature exists for. Wall-clock time covers that, but it can be moved backwards by an NTP
    /// correction or by hand, which would push the deadline away. Taking the larger of the two
    /// closes both holes and costs four lines.
    /// </para>
    /// </remarks>
    private TimeSpan Idle()
    {
        var wall = _clock.GetUtcNow() - _activityWall;
        var monotonic = _clock.GetElapsedTime(_activityStamp);

        var longer = wall > monotonic ? wall : monotonic;
        return longer < TimeSpan.Zero ? TimeSpan.Zero : longer;
    }

    /// <summary>Arms one shot at the next moment worth waking for. Call under the lock.</summary>
    private void Rearm()
    {
        _timer?.Dispose();
        _timer = null;

        if (_vault is null && _asked is null)
        {
            return;
        }

        var idle = Idle();
        var untilLock = _idleTimeout - idle;
        var untilWarning = _idleTimeout - WarningWindow - idle;

        var next = !_warned && untilWarning > TimeSpan.Zero ? untilWarning : untilLock;

        if (next < TimeSpan.Zero)
        {
            next = TimeSpan.Zero;
        }

        _timer = _clock.CreateTimer(_ => Tick(), null, next, Timeout.InfiniteTimeSpan);
    }

    private void Tick()
    {
        var lockNow = false;
        TimeSpan? warn = null;

        lock (_gate)
        {
            if (_vault is null && _asked is null)
            {
                return;
            }

            var idle = Idle();

            if (idle >= _idleTimeout)
            {
                lockNow = true;
            }
            else
            {
                if (!_warned && idle >= _idleTimeout - WarningWindow)
                {
                    _warned = true;
                    warn = _vault is null ? null : _idleTimeout - idle;
                }

                Rearm();
            }
        }

        if (lockNow)
        {
            Lock(VaultLockReason.Idle);
            return;
        }

        if (warn is { } remaining)
        {
            LockingSoon?.Invoke(this, remaining);
        }
    }
}

/// <summary>A person's copy of one of an item's values, counted as use.</summary>
/// <param name="Item">The item.</param>
/// <param name="At">When.</param>
internal sealed record PersonUsed(EntryName Item, DateTimeOffset At);
