using System.Collections.Immutable;
using System.Diagnostics;
using Keypaste.Core.Approval;
using Keypaste.Core.AutoType;
using Keypaste.Core.HardwareKeys;
using Keypaste.Core.Home;
using Keypaste.Core.Import;
using Keypaste.Core.Internal;
using Keypaste.Core.Ownership;
using Keypaste.Core.Recommendations;
using Keypaste.Core.Totp;
using Keypaste.Core.Upgrades;
using Keypaste.Infrastructure;

namespace Keypaste.Core;

/// <summary>A KDBX4 vault: create it, add entries, save it, reopen it.</summary>
/// <remarks>
/// Master passwords are spans rather than <c>SecureString</c>, which does not encrypt on Linux or
/// macOS. The span is copied into a UTF-8 buffer, used, and zeroed in a <c>finally</c>; the caller
/// owns the lifetime of whatever backs it.
/// </remarks>
public sealed class Vault : IDisposable
{
    private readonly KeePassInterop _interop;
    private readonly VaultClaim? _claim;
    private readonly Lock _state = new();
    private byte[]? _stamp;
    private DateTimeOffset? _savedAt;
    private bool _pending;
    private long _changes;
    private long _usesCounted;
    private long _usesSaved;
    private bool _writing;
    private bool _disposed;
    private readonly List<Vault> _merging = [];
    private bool _backedUp;
    private bool _rekeyed;
    private VaultBackup? _lastKept;
    private bool _holdsForeignData;
    private bool _isOldFormat;
    private VaultLeftBehind? _leftBehind;
    private bool _unflushed;
    private FileRead? _lastRead;
    private bool _keyDerivationChanged;
    private bool _upgradesFormat;
    private readonly bool _asksBeforeUpgrade;
    private Func<Vault, bool>? _beforeEachSave;
    private ImmutableArray<Action<VaultUpkeep>> _onOpen = [];
    private ImmutableArray<Action<VaultUpkeep>> _beforeEachWrite = [];

    /// <summary>The key this unlock's base digests content with, zeroed on disposal.</summary>
    private readonly byte[] _baseKey = RandomNumberGenerator.GetBytes(32);

    /// <summary>The field types this computer knows this vault's fields by, which every path that reads a field's type decides by.</summary>
    internal TypeLedger Types { get; }

    /// <summary>The ID the agent rules get to know this vault by where they don't yet, one for the whole unlock, so what is asked and what is then kept name the same vault.</summary>
    internal string NewAccessId { get; }

    /// <summary>Looks at every live field's type once, so this computer records each it has not seen (<see cref="TypeLedger"/>).</summary>
    internal void SeeEveryType()
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _interop.SeeEveryType();
        }
    }

    /// <summary>
    /// What keeps this vault's file as it is, or null while keypaste may save it: asked of the file each time, since it can be marked and
    /// unmarked while the vault is open, and otherwise whether an upgrade made in memory waits for the next unlock.
    /// </summary>
    public VaultWriteBlock? WriteBlock => VaultWriteBlocks.Of(Path) ?? (AwaitsUpgrade ? VaultWriteBlock.Upgrade : null);

    /// <summary>
    /// Whether this vault opened from a read-only file and its first upgrade, which a person agrees to before it is written, was made in
    /// memory alone. It is read as an upgraded vault is; nothing saves it until it is unlocked again.
    /// </summary>
    public bool AwaitsUpgrade => _upgradeWaits;

    // Read without the lock, which a save holds, since a screen asks it while it draws.
    private volatile bool _upgradeWaits;

    /// <summary>
    /// Counts what opening the vault converted as read from its file rather than as a change to save, since it follows from the file alone
    /// and the file stays as it is; the next save writes it.
    /// </summary>
    /// <param name="asksFirst">Whether it is a first upgrade, which waits for the person's word.</param>
    internal void KeepConversionInMemory(bool asksFirst)
    {
        lock (_state)
        {
            _pending = false;
            _base = _interop.TakeBase(_baseKey);
            _upgradeWaits = asksFirst;
        }
    }

    /// <summary><see cref="KeepConversionInMemory"/> for a fresh copy of <paramref name="open"/>'s read-only file, or of one whose first upgrade <paramref name="open"/>'s person was not asked about.</summary>
    private void KeepConversionAs(Vault open)
    {
        if (_pending && (VaultWriteBlocks.Of(Path) is not null || (_asksBeforeUpgrade && open.AwaitsUpgrade)))
        {
            KeepConversionInMemory(_asksBeforeUpgrade);
        }
    }

    /// <exception cref="VaultNotSavedException">Something keeps the file as it is.</exception>
    private void ThrowIfReadOnly()
    {
        if (WriteBlock is { } block)
        {
            throw new VaultNotSavedException(block);
        }
    }

    /// <summary>How long a reading of every item holds the vault before it lets another reader in.</summary>
    private static readonly TimeSpan _turn = TimeSpan.FromMilliseconds(5);

    /// <summary>How long it then leaves the vault free, since a reader that waits has to wake before it can take it.</summary>
    private static readonly TimeSpan _pause = TimeSpan.FromMilliseconds(0.25);

    /// <summary>The most items it reads in that time.</summary>
    internal const int ItemsPerTurn = 256;

    // How often a save had features write their own records, which is no change of the vault, but may be under a reading in turns.
    private long _upkeeps;

    /// <summary>Called between two turns of a reading, with the vault free, so a test can use or change it there.</summary>
    internal Action? BetweenTurns { get; set; }

    /// <summary>Called as a reading has taken the vault, so a test can have another reader wait for it.</summary>
    internal Action? BeforeTurns { get; set; }

    /// <summary>Makes several readings of one state of the vault, with no change between them.</summary>
    /// <typeparam name="T">What is read.</typeparam>
    /// <param name="read">The readings.</param>
    /// <returns>What was read.</returns>
    internal T AtOnce<T>(Func<T> read)
    {
        lock (_state)
        {
            return read();
        }
    }

    /// <summary>Reads every item without keeping the window, or anyone else, from the vault for as long as a large one takes: in turns, and from the start again when the vault changed between two.</summary>
    /// <typeparam name="T">What is read.</typeparam>
    /// <param name="read">The reading, which asks before each item whether to go on.</param>
    /// <returns>What was read, all of one state of the vault.</returns>
    /// <remarks>A vault that changes each time is read in one hold the third time, so the reading always ends.</remarks>
    private T InTurns<T>(Func<Func<bool>, T> read)
    {
        lock (_state)
        {
            for (var attempt = 1; ; attempt++)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);

                var (at, began, items, shared, changed) = ((_changes, _upkeeps), Stopwatch.GetTimestamp(), 0, false, false);

                BeforeTurns?.Invoke();

                try
                {
                    var found = read(attempt < 3 ? GoesOn : () => true);

                    if (!changed)
                    {
                        return found;
                    }
                }
                catch (InvalidOperationException e) when (shared && e is not ObjectDisposedException)
                {
                    // An edit refused halfway changed a group under the reading, and counts only once it is taken back.
                }

                bool GoesOn()
                {
                    if (changed || (++items < ItemsPerTurn && Stopwatch.GetElapsedTime(began) < _turn))
                    {
                        return !changed;
                    }

                    shared = true;
                    _state.Exit();

                    try
                    {
                        BetweenTurns?.Invoke();
                        var free = Stopwatch.GetTimestamp();

                        do
                        {
                            Thread.Yield();
                        }
                        while (Stopwatch.GetElapsedTime(free) < _pause);
                    }
                    finally
                    {
                        _state.Enter();
                    }

                    ObjectDisposedException.ThrowIf(_disposed, this);
                    (began, items, changed) = (Stopwatch.GetTimestamp(), 0, (_changes, _upkeeps) != at);
                    return !changed;
                }
            }
        }
    }

    /// <inheritdoc cref="KeePassInterop.WholeReads"/>
    internal (int Items, int Secrets, int Projects) WholeReads
    {
        get
        {
            lock (_state)
            {
                return _interop.WholeReads;
            }
        }
    }

    /// <inheritdoc cref="KeePassInterop.KeyReads"/>
    internal int KeyReads => _interop.KeyReads;

    /// <inheritdoc cref="KeePassInterop.MarkLookups"/>
    internal int MarkLookups => _interop.MarkLookups;

    /// <inheritdoc cref="KeePassInterop.SettledItems"/>
    internal int SettledItems => _interop.SettledItems;

    /// <inheritdoc cref="KeePassInterop.HashHandOvers"/>
    internal int HashHandOvers => _interop.HashHandOvers;

    /// <summary>What this vault keeps of the file as it last read or wrote it, for a merge's lineage.</summary>
    private KeePassInterop.MergeBase _base;

    /// <param name="interop">What the vault was read into.</param>
    /// <param name="path">The vault's file.</param>
    /// <param name="stamp">The digest of the file as it was read, or null for a vault not yet written.</param>
    /// <param name="claim">This process's claim on the file, or null for a vault that never saves.</param>
    /// <param name="clock">What the vault reads the time from (<see cref="Clock"/>).</param>
    /// <param name="copyOf">The open vault this is a fresh copy of, to reload or merge, whose upkeep it takes and runs as it opens; null for an open of its own.</param>
    /// <exception cref="VaultFormatException">A newer keypaste wrote the file, or its format mark is damaged; <paramref name="interop"/> is disposed.</exception>
    private Vault(KeePassInterop interop, string path, byte[]? stamp, VaultClaim? claim, TimeProvider clock, Vault? copyOf = null)
    {
        if (interop.FormatRefusal(isAnotherVault: copyOf?.Holds(interop) == false) is { } refused)
        {
            interop.Dispose();
            throw refused;
        }

        _interop = interop;
        _interop.Clock = clock;
        Types = copyOf?.Types ?? new TypeLedger();
        NewAccessId = copyOf?.NewAccessId ?? Access.AccessStatement.NewId();
        _interop.Effective = Types.Effective;
        _interop.Ledger = Types;
        _claim = claim;
        Path = path;
        _stamp = stamp;
        _savedAt = _stamp is null ? null : WrittenAt(path);
        _base = interop.TakeBase(_baseKey);
        _holdsForeignData = interop.ReadForeignData;
        _isOldFormat = interop.ReadOldFormat;

        if (copyOf is not null)
        {
            // A copy this vault opens to reload or merge its file holds what another program saved there, which may be what an earlier
            // keypaste wrote: the one that may save is converted as the unlock converted this one, before its upkeep reads it.
            try
            {
                _asksBeforeUpgrade = Upgrades.VaultUpgrade.AsksFirst(this);

                if (claim is not null && interop.ConvertShapes() is { Changed: true } converted)
                {
                    _pending = true;
                    _changes++;
                    _upgradesFormat = converted.FormatUpgraded;
                }

                lock (copyOf._state)
                {
                    _onOpen = copyOf._onOpen;
                    _beforeEachWrite = copyOf._beforeEachWrite;
                }

                foreach (var upkeep in _onOpen)
                {
                    upkeep(new VaultUpkeep(interop));
                }
            }
            catch
            {
                // No caller holds this copy yet, so nothing else would close it and its key.
                interop.Dispose();
                throw;
            }
        }
    }

    private bool Holds(KeePassInterop file)
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return file.IsSameVaultAs(_interop);
        }
    }

    /// <summary>
    /// What this vault reads the time from: every time it stamps on what it holds and on its backups, the deletion records, the waits
    /// between save attempts, and what its upkeep judges by (<see cref="VaultUpkeep.Now"/>). The system's clock unless a test opens with its own.
    /// </summary>
    /// <remarks>A copy this vault opens of its file, to reload or merge, reads the same clock.</remarks>
    internal TimeProvider Clock
    {
        get => _interop.Clock;
        set => _interop.Clock = value;
    }

    /// <summary>The path of the file backing this vault.</summary>
    public string Path { get; }

    /// <summary>
    /// Whether the file this unlock opened carries a lower save count than the copy of the vault this computer's keypaste last
    /// opened or saved, as another program restoring a backup, a sync tool bringing back an earlier version or someone
    /// replacing the file leaves it. Said once: the open remembers the file's count.
    /// </summary>
    /// <remarks>False for a vault without the count, which keypaste's first save starts, and for an open naming no home.</remarks>
    public bool IsOlderCopy { get; private init; }

    /// <summary>What a person is told when <see cref="IsOlderCopy"/> holds, before what their surface says to do.</summary>
    public const string OlderCopyText =
        "This vault's file is older than the copy this computer last opened. Another program restoring a backup, " +
        "a sync tool bringing back an earlier version or someone replacing the file can do this.";

    /// <summary>
    /// What a save of this vault could not carry over from the file it replaced, the first time it is asked: data another program or a
    /// newer KeePass format wrote there, which keypaste can't keep, or the file's format older than KDBX 4; null after that and while no
    /// save has left anything behind.
    /// </summary>
    /// <remarks>The save that leaves it behind keeps a copy of the file whatever the backup floor says.</remarks>
    public VaultLeftBehind? TakeLeftBehind()
    {
        lock (_state)
        {
            var leftBehind = _leftBehind;
            _leftBehind = null;
            return leftBehind;
        }
    }

    /// <summary>Whether this vault's last save, if this was not asked since, replaced the file without the system flushing its folder to the disk.</summary>
    public bool TakeUnflushedSave()
    {
        lock (_state)
        {
            var unflushed = _unflushed;
            _unflushed = false;
            return unflushed;
        }
    }

    /// <summary>What a person is told when <see cref="TakeUnflushedSave"/> or a restore says its folder was not flushed.</summary>
    public const string UnflushedText =
        "The change is saved, but the system couldn't flush the vault's folder to the disk, so until it does, " +
        "a power cut could bring back the file as it was before.";

    /// <summary>The save count of the file as this vault last read or wrote it, or after a merge the larger of both copies'; null when no keypaste save has counted it.</summary>
    internal long? SaveCount => _interop.SaveCount;

    /// <summary>The format version the vault holds now (<see cref="VaultFormat"/>), 0 for none.</summary>
    internal int FormatVersion
    {
        get
        {
            lock (_state)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return _interop.FormatVersion ?? 0;
            }
        }
    }

    /// <summary>Whether the vault holds a shape only an earlier format wrote, which this build reads only after <see cref="ConvertToCurrentFormat"/>.</summary>
    internal bool HoldsEarlierShapes()
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _interop.HoldsEarlierShapes();
        }
    }

    /// <summary>Whether a keypaste of the current format saved the vault, also where another app's merge kept a copy's older format version.</summary>
    internal bool WasUpgraded()
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _interop.FormatVersion == VaultFormat.Current || _interop.HoldsEnvRecords();
        }
    }

    /// <summary>
    /// Converts what an earlier format or another program wrote into the current shape, in memory under the lock, as one change for the
    /// next save, and writes the current format version: retired type tokens renamed, untyped fields typed, home items split with the
    /// project records, import records and references that named their variables following them. The save that first writes the version
    /// keeps a copy of the file from before it apart from rotation.
    /// </summary>
    /// <returns>What changed.</returns>
    internal VaultShapeChanges ConvertToCurrentFormat()
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var changes = _interop.ConvertShapes();
            var earlier = changes.FormatUpgraded;

            if (changes.Changed)
            {
                _pending = true;
                _changes++;
                _upgradesFormat |= earlier;
            }

            return changes;
        }
    }

    /// <summary>
    /// Every change of an old <c>.env</c> item since the upgrade that waits for the person: the value in use, the <c>.env</c> item's, and when
    /// each was set. keypaste never uses one by itself.
    /// </summary>
    /// <returns>The differences, by project, stage and variable.</returns>
    public IReadOnlyList<EnvDifference> EnvDifferences()
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _interop.ReadEnvDifferences();
        }
    }

    /// <summary>How many changes of old <c>.env</c> items wait for the person (<see cref="EnvDifferences"/>).</summary>
    public int EnvDifferenceCount => EnvDifferences().Count;

    /// <summary>Uses what the old <c>.env</c> item holds: its value goes on the variable's own item, or a variable it lost goes to the Trash. Call <see cref="Save"/> to persist it.</summary>
    /// <param name="difference">One of <see cref="EnvDifferences"/>.</param>
    /// <returns>Whether it still waited for an answer.</returns>
    public bool TakeEnvDifference(EnvDifference difference) => Answer(difference, take: true);

    /// <summary>Keeps the variable as it is, and doesn't list that value of the <c>.env</c> item again. Call <see cref="Save"/> to persist it.</summary>
    /// <param name="difference">One of <see cref="EnvDifferences"/>.</param>
    /// <returns>Whether it still waited for an answer.</returns>
    public bool LeaveEnvDifference(EnvDifference difference) => Answer(difference, take: false);

    /// <summary>Takes every difference (<see cref="TakeEnvDifference"/>) but those of a variable listed more than once, which the person picks between.</summary>
    /// <returns>How many it took.</returns>
    public int TakeAllEnvDifferences() =>
        EnvDifferences().GroupBy(difference => (difference.Home, difference.Key)).Where(same => same.Count() == 1).Count(same => TakeEnvDifference(same.Single()));

    private bool Answer(EnvDifference difference, bool take)
    {
        ArgumentNullException.ThrowIfNull(difference);

        return Change(() => _interop.AnswerEnvDifference(difference, take), answered => answered ? VaultEdit.Of(difference.Item) : null);
    }

    /// <summary>Converts a copy nothing saves, as the vault it merges into was, so both hold the same items and IDs, but for the <c>.env</c> items both have, which are read once merged; what it held then is still what it had when it was opened.</summary>
    /// <param name="into">The vault it merges into.</param>
    private void ConvertUnsaved(Vault into)
    {
        lock (_state)
        {
            _interop.ConvertShapes(into._interop);
            _base = _interop.TakeBase(_baseKey);
        }
    }

    /// <summary>The copy of the file the last save kept before replacing it, or null when it kept none.</summary>
    internal VaultBackup? LastKept
    {
        get
        {
            lock (_state)
            {
                return _lastKept;
            }
        }
    }

    /// <summary>Whether saves write through a temporary file. A test seam; nothing else reads it.</summary>
    internal bool UsesFileTransactions => _interop.UsesFileTransactions;

    /// <summary>KeePassLib's unsaved-changes flag. A test seam; keypaste does not maintain it.</summary>
    internal bool Modified
    {
        get => _interop.Modified;
        set => _interop.Modified = value;
    }

    /// <summary>
    /// What the last save that took a backup did, or null while no save on this vault has replaced
    /// anything. A later save suppressed by the floor or by this unlock's own backup leaves it as
    /// it was, because what it reports — where the copies are kept — has not changed.
    /// </summary>
    /// <remarks>
    /// Exists so one caller can say, once, that keypaste has started keeping copies beside somebody's
    /// vault. A directory of encrypted vaults appearing next to their file without a word is the
    /// kind of discovery that risks a user's trust.
    /// </remarks>
    public VaultBackupReport? LastBackup { get; private set; }

    /// <summary>Raised after a change to this open vault, naming the entries it touched.</summary>
    /// <remarks>
    /// Raised on the thread that made the change, before the method making it returns and so before
    /// any save of it, so whatever was released from those entries is withdrawn first.
    /// </remarks>
    public event EventHandler<VaultEdit>? Edited;

    /// <summary>Raised after a save has written the file, outside the state lock.</summary>
    public event EventHandler? Saved;

    /// <summary>
    /// An edit of keypaste's own records that each save of this vault, and of a copy merged from it, makes before it writes, so a
    /// record keypaste needs is written by a save already being made rather than by a save of its own.
    /// </summary>
    internal Func<Vault, bool>? BeforeEachSave
    {
        get => Volatile.Read(ref _beforeEachSave);
        set => Volatile.Write(ref _beforeEachSave, value);
    }

    /// <summary>Adds an edit to <see cref="BeforeEachSave"/>, beside any others and once however often it is added.</summary>
    internal void AddBeforeEachSave(Func<Vault, bool> edit)
    {
        Func<Vault, bool>? current;
        Func<Vault, bool> combined;

        do
        {
            current = Volatile.Read(ref _beforeEachSave);

            if (current?.GetInvocationList().Contains(edit) == true)
            {
                return;
            }

            combined = (Func<Vault, bool>)Delegate.Combine(current, edit);
        }
        while (!ReferenceEquals(Interlocked.CompareExchange(ref _beforeEachSave, combined, current), current));
    }

    /// <summary>
    /// Adds a feature's upkeep of its records to each open of this vault: run now, once however often it is added, and as each copy this
    /// vault opens of its file, to reload or merge, opens.
    /// </summary>
    /// <remarks>The feature attaches it from where it is composed, straight after the open, so the vault names no feature above it.</remarks>
    internal void AddOnOpen(Action<VaultUpkeep> upkeep)
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_onOpen.Contains(upkeep))
            {
                return;
            }

            _onOpen = _onOpen.Add(upkeep);
            upkeep(new VaultUpkeep(_interop));
        }
    }

    /// <summary>
    /// Adds a feature's upkeep of its records to each save of this vault and of each copy it opens: run under the vault's lock as the
    /// save starts writing, so what it changes is in the bytes the save writes, and once however often it is added.
    /// </summary>
    /// <remarks>Unlike <see cref="AddBeforeEachSave"/>, which edits as a person's change does, this raises no <see cref="Edited"/>.</remarks>
    internal void AddBeforeEachWrite(Action<VaultUpkeep> upkeep)
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (!_beforeEachWrite.Contains(upkeep))
            {
                _beforeEachWrite = _beforeEachWrite.Add(upkeep);
            }
        }
    }

    /// <summary>Takes an edit <see cref="AddBeforeEachSave"/> added back out, leaving the others.</summary>
    internal void RemoveBeforeEachSave(Func<Vault, bool> edit)
    {
        Func<Vault, bool>? current;
        Func<Vault, bool>? remaining;

        do
        {
            current = Volatile.Read(ref _beforeEachSave);
            remaining = (Func<Vault, bool>?)Delegate.Remove(current, edit);
        }
        while (!ReferenceEquals(Interlocked.CompareExchange(ref _beforeEachSave, remaining, current), current));
    }

    /// <summary>Whether the file holds what this vault holds, and when it was last written.</summary>
    /// <returns>
    /// <see cref="VaultSaveStatus.ChangedOnDisk"/> when something else wrote it, whether or not a change
    /// made here is waiting too; <see cref="VaultSaveStatus.Unsaved"/> while a change is not saved, a
    /// save is writing or nothing was ever read from the file; <see cref="VaultSaveStatus.Unreadable"/>
    /// when the file cannot be read; otherwise <see cref="VaultSaveStatus.Saved"/>.
    /// </returns>
    /// <remarks>Hashes the whole file, as <see cref="ReadSaved(out IReadOnlyList{VaultEntry}?)"/> does, so a caller polls <see cref="QuickSaveState"/> instead.</remarks>
    public VaultSaveState SaveState() => SaveState(unlessUnchanged: false);

    /// <summary>
    /// <see cref="SaveState()"/>, reading the whole file only when its size or last-write time differs from when this vault last read
    /// it, so a poll neither rereads a large vault nor downloads a cloud-only file that has not changed.
    /// </summary>
    /// <remarks>A write that keeps both the size and the time is seen only by the next <see cref="SaveState()"/>.</remarks>
    public VaultSaveState QuickSaveState() => SaveState(unlessUnchanged: true);

    private VaultSaveState SaveState(bool unlessUnchanged)
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var status = Compare(unlessUnchanged) switch
            {
                SavedRead.Current => VaultSaveStatus.Saved,
                SavedRead.Unsaved => VaultSaveStatus.Unsaved,
                SavedRead.ChangedOnDisk => VaultSaveStatus.ChangedOnDisk,
                _ => VaultSaveStatus.Unreadable,
            };

            return new VaultSaveState(status, _savedAt, Unwritten: status == VaultSaveStatus.ChangedOnDisk && _pending);
        }
    }

    /// <summary>Whether this vault holds what its file holds. Called under <see cref="_state"/>.</summary>
    /// <remarks>
    /// The file is compared while a change is pending too, so another program's save is reported over
    /// a change of this vault's that no save has written, or one was refused for. Only while
    /// this vault is writing is a different file its own save in progress.
    /// </remarks>
    private SavedRead Compare(bool unlessUnchanged = false)
    {
        if (_writing || _stamp is not { } stamp)
        {
            return SavedRead.Unsaved;
        }

        var facts = FileFacts();
        bool matches;

        if (unlessUnchanged && facts is { } seen && _lastRead is { } last && ReferenceEquals(last.Stamp, stamp) && last.Facts == seen)
        {
            matches = last.Matches;
        }
        else
        {
            if (SourceSnapshot.Digest(Path) is not { } current)
            {
                return SavedRead.Unreadable;
            }

            matches = CryptographicOperations.FixedTimeEquals(stamp, current);
            _lastRead = facts is { } read ? new FileRead(stamp, read, matches) : null;
        }

        if (!matches)
        {
            return SavedRead.ChangedOnDisk;
        }

        return _pending ? SavedRead.Unsaved : SavedRead.Current;
    }

    /// <summary>Whether another program's save to the file waits to be taken in here, whatever change of this vault's waits too.</summary>
    /// <returns>Null while a save here is writing or the file cannot be read, when it cannot be told.</returns>
    /// <remarks>Reads the whole file only when <see cref="QuickSaveState"/> would, so a wait may poll it.</remarks>
    internal bool? AwaitsReload()
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return Compare(unlessUnchanged: true) switch
            {
                SavedRead.ChangedOnDisk => true,
                SavedRead.Current => false,
                SavedRead.Unsaved when !_writing && _stamp is not null => false,
                _ => null,
            };
        }
    }

    /// <summary>The size and last-write time of the file <see cref="Path"/> names, through a link; null when they cannot be read.</summary>
    private (long Length, DateTime WrittenAt)? FileFacts()
    {
        try
        {
            var file = new FileInfo(VaultFiles.WriteTarget(Path));
            return file.Exists ? (file.Length, file.LastWriteTimeUtc) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>What a whole read of the file found against <paramref name="Stamp"/>, and the size and time the file had before that read.</summary>
    private sealed record FileRead(byte[] Stamp, (long Length, DateTime WrittenAt) Facts, bool Matches);

    /// <summary>
    /// Opens what the file holds now with the factors this vault was opened with, and saves what opening it converted, as an unlock does,
    /// since a vault that differs from its file releases nothing.
    /// </summary>
    /// <returns>A new vault over <see cref="Path"/>. This one is left as it was, for the caller to dispose.</returns>
    /// <exception cref="InvalidMasterPasswordException">Those factors no longer open the file: another program changed them.</exception>
    /// <exception cref="HardwareKeyException">The hardware key did not answer.</exception>
    /// <exception cref="VaultException">The file could not be read or opened, or this vault's access was changed.</exception>
    /// <remarks>
    /// For a person reloading after another program saved, as KeePassXC reloads. The key is
    /// the one this vault already holds, so no password is asked again; a hardware key is, because
    /// its answer depends on the file. The digest is taken before the file is read, so a write landing
    /// between the two leaves the new vault changed on disk rather than stamped over what it missed. A conversion that could not be saved,
    /// as in a file nothing may write, or that is the first upgrade, which a person is asked about before it is written, stays unsaved in the copy.
    /// </remarks>
    public Vault Reload()
    {
        KeePassInterop.KeyCopy key;

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ThrowIfRekeyed();
            key = _interop.CopyKey();
        }

        var stamp = SourceSnapshot.Digest(Path) ?? throw new VaultException($"Could not read '{Path}'.");
        var reloaded = new Vault(KeePassInterop.Reopen(Path, key), Path, stamp, _claim, Clock, copyOf: this) { BeforeEachSave = BeforeEachSave };

        reloaded.KeepConversionAs(this);

        if (reloaded is { _pending: true, _asksBeforeUpgrade: false })
        {
            using var saving = Merging(reloaded);

            // A test holds this save as it holds the open copy's.
            reloaded._interop.WhileWriting = _interop.WhileWriting;

            try
            {
                reloaded.Save();
            }
            catch (Exception ex) when (ex is VaultException or ObjectDisposedException)
            {
                // The person still gets the file's contents; the copy says it is unsaved, and its next save writes the conversion.
            }
        }

        return reloaded;
    }

    /// <summary>Merges this open copy into <paramref name="file"/>, a fresh open of the file another program saved, leaving this copy as it was.</summary>
    /// <param name="file">
    /// The file's copy, opened with this vault's key, which becomes the merged copy: unsaved when the merge took anything from this one,
    /// and saved under the stale-write check against the file it was opened from.
    /// </param>
    /// <param name="report">What the merge did, by name and never by value, when it merged.</param>
    /// <param name="forked">Whether this is a conflicted copy, a second file whose own base says nothing of what <paramref name="file"/> had seen.</param>
    /// <returns>Whether it merged, or why not; a refusal changes neither copy.</returns>
    /// <exception cref="ArgumentException"><paramref name="file"/> is this vault.</exception>
    /// <remarks>Lineage comes from the base this vault took of its file when it opened it and at each save since.</remarks>
    internal VaultMergeOutcome MergeInto(Vault file, out VaultMergeReport? report, bool forked = false)
    {
        ArgumentNullException.ThrowIfNull(file);

        if (ReferenceEquals(file, this))
        {
            throw new ArgumentException("A vault merges into another open of its file.", nameof(file));
        }

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ThrowIfRekeyed();

            lock (file._state)
            {
                ObjectDisposedException.ThrowIf(file._disposed, file);
                file.ThrowIfRekeyed();

                var outcome = file._interop.MergeFrom(_interop, _base, out report, forked);

                // What the merge brought back from a copy an earlier keypaste saved is converted too.
                var converted = outcome == VaultMergeOutcome.Merged && file._interop.ConvertShapes().Changed;

                // Then what the merged records and links leave to be joined or asked, before a save writes over the signs of it.
                var settled = outcome == VaultMergeOutcome.Merged && file._interop.SettleProjects();

                if (report is { TookFromOpenCopy: true } || converted || settled)
                {
                    file._pending = true;
                    file._changes++;
                }

                // The merged copy holds this one's uses too, so those no save wrote are still to be written.
                if (outcome == VaultMergeOutcome.Merged && _usesCounted != _usesSaved)
                {
                    file._usesCounted++;
                }

                return outcome;
            }
        }
    }

    /// <summary>
    /// Merges a sync tool's conflicted copy of this vault into its file, and with <paramref name="save"/> saves that and moves the
    /// copy in with the vault's backups. This open copy is left alone and takes the result as another program's save.
    /// </summary>
    /// <param name="copyPath">The conflicted copy, opened with this unlock's key.</param>
    /// <param name="save">False only to say what merging would do.</param>
    /// <returns>What the merge took from the copy, or why there is no merge.</returns>
    /// <exception cref="ObjectDisposedException">This vault was closed, which closes the copies it was merging; the file is as it was.</exception>
    public VaultMergeSave MergeConflictedCopy(string copyPath, bool save)
    {
        ArgumentNullException.ThrowIfNull(copyPath);
        KeePassInterop.KeyCopy key;

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ThrowIfRekeyed();
            key = _interop.CopyKey();
        }

        if (save)
        {
            ThrowUnlessHeld();

            if (WriteBlock is { } block)
            {
                return new VaultMergeSave(VaultMergeSaveOutcome.SaveFailed, VaultWriteBlocks.Why(block));
            }
        }

        try
        {
            using var copy = Reread(copyPath, key, claim: null, copyOf: this);
            using var copyOpen = Merging(copy);
            using var file = Reread(Path, key, _claim, copyOf: this);
            using var fileOpen = Merging(file);
            copy.ConvertUnsaved(file);

            if (!SmartGroups.CanMerge(copy._interop.ReadRootData(SmartGroups.CustomDataKey), file._interop.ReadRootData(SmartGroups.CustomDataKey)))
            {
                return new VaultMergeSave(VaultMergeSaveOutcome.SavedSearchesUnread, "The copy and the vault keep different saved searches, and this keypaste can't read those of one. Update keypaste, then merge the copy.");
            }

            // A test holds this save as it holds the open copy's.
            file._interop.WhileWriting = _interop.WhileWriting;
            var merged = copy.MergeInto(file, out var report, forked: true);

            if (merged != VaultMergeOutcome.Merged)
            {
                return new VaultMergeSave(
                    merged == VaultMergeOutcome.AnotherVault ? VaultMergeSaveOutcome.AnotherVault : VaultMergeSaveOutcome.DuplicateUuids,
                    $"'{copyPath}' could not be merged with this vault.");
            }

            if (!save)
            {
                return new VaultMergeSave(VaultMergeSaveOutcome.Unchanged, string.Empty) { Report = report };
            }

            if (report!.TookFromOpenCopy)
            {
                file.Commit(file.IsAnotherFile, null, KeePassInterop.SaveAttempts, backUp: true, applyFloor: false);
            }

            VaultBackups.Archive(Path, copyPath);
            return new VaultMergeSave(VaultMergeSaveOutcome.Saved, string.Empty) { Report = report, LeftBehind = file.TakeLeftBehind(), Unflushed = file.TakeUnflushedSave() };
        }
        catch (InvalidMasterPasswordException ex)
        {
            return new VaultMergeSave(VaultMergeSaveOutcome.KeyRefused, ex.Message);
        }
        catch (HardwareKeyException ex)
        {
            return new VaultMergeSave(VaultMergeSaveOutcome.HardwareKeyUnanswered, ex.Message);
        }
        catch (VaultChangedOnDiskException ex)
        {
            return new VaultMergeSave(VaultMergeSaveOutcome.ChangedAgain, ex.Message);
        }
        catch (Upgrades.VaultUpgradeException ex)
        {
            return new VaultMergeSave(VaultMergeSaveOutcome.NotConverted, ex.Message);
        }
        catch (Upgrades.VaultFormatException ex)
        {
            return NotRead(ex);
        }
        catch (VaultException ex) when (ex.Unopened != UnopenedFile.NotSaid)
        {
            return NotOpened(ex);
        }
        catch (Exception ex) when (ex is VaultException or IOException or UnauthorizedAccessException)
        {
            return new VaultMergeSave(VaultMergeSaveOutcome.Unreadable, ex.Message);
        }
    }

    private static VaultMergeSave NotRead(Upgrades.VaultFormatException refused) =>
        new(
            refused.IsAnotherVault ? VaultMergeSaveOutcome.AnotherVault
                : refused is Upgrades.VaultFormatTooNewException ? VaultMergeSaveOutcome.FormatTooNew
                : VaultMergeSaveOutcome.FormatDamaged,
            refused.Message);

    /// <summary>What is told of a file whose bytes were read and did not open, and whether it may be saved over, which only shown damage allows.</summary>
    internal static VaultMergeSave NotOpened(VaultException refused) => refused.Unopened switch
    {
        UnopenedFile.Damaged => new(VaultMergeSaveOutcome.Unreadable, refused.Message) { CanBeSavedOver = true },
        UnopenedFile.NeedsMoreMemory => new(VaultMergeSaveOutcome.NotEnoughMemory, refused.Message),
        _ => new(VaultMergeSaveOutcome.CannotBeOpened, refused.Message),
    };

    private static Vault Reread(string path, KeePassInterop.KeyCopy key, VaultClaim? claim, Vault copyOf)
    {
        var bytes = VaultFiles.ReadAllBytes(path);

        if (KdbxHeader.Of(bytes) is not { FormatMajorVersion: >= 4 })
        {
            throw new VaultException($"'{path}' is not a KeePass database keypaste can merge.");
        }

        return new Vault(KeePassInterop.Reopen(path, bytes, key), path, SHA256.HashData(bytes), claim, copyOf.Clock, copyOf);
    }

    /// <summary>How many times one detection of another program's save starts its merge again for a save that landed before the merged copy's.</summary>
    internal const int MergeAttempts = 3;

    /// <summary>Merges another program's save of this vault's file with this open copy and saves the result, leaving this copy as it was.</summary>
    /// <returns>
    /// The merged copy and what the merge did, saved over the file unless it took nothing from this copy and opening the file converted nothing <see cref="Reload"/> would save; or why there is none,
    /// the file and this copy then as they were.
    /// </returns>
    /// <exception cref="VaultException">This vault has never been saved, or its access was changed, so it is opened again instead.</exception>
    /// <remarks>
    /// <para>
    /// The caller holds its edit gate across this call, so no edit of this copy is left out of the merge, and puts the merged copy
    /// in this one's place in the same session. The file's bytes are read once per attempt, digested and parsed with this unlock's
    /// key, a hardware key asked again since its answer depends on the file, so the copy merged is the one the save's stale-write
    /// check holds the file to.
    /// </para>
    /// <para>
    /// The merged copy's save keeps the file it replaces whatever the backup floor says. A save landing before it discards the
    /// merged copy and starts again from the file's new bytes, at most <see cref="MergeAttempts"/> times.
    /// </para>
    /// </remarks>
    public VaultMergeSave MergeAnotherSave() => MergeAnotherSave(waitBetweenAttempts: null);

    /// <summary><see cref="MergeAnotherSave()"/>, with <see cref="SaveWaiting"/>'s seams on each merged copy's save.</summary>
    /// <param name="waitBetweenAttempts">Called instead of sleeping between a merged copy's save attempts.</param>
    /// <param name="duringAttempt">Called inside each of a merged copy's save attempts, before it writes.</param>
    internal VaultMergeSave MergeAnotherSave(Action<int>? waitBetweenAttempts, Action<int>? duringAttempt = null)
    {
        KeePassInterop.KeyCopy key;
        byte[] stamp;

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ThrowIfRekeyed();
            stamp = _stamp ?? throw new VaultException("This vault has not been saved yet, so there is no file to merge.");
            key = _interop.CopyKey();
        }

        byte[]? lastRead = null;

        for (var attempt = 1; attempt <= MergeAttempts; attempt++)
        {
            byte[] bytes;

            try
            {
                bytes = VaultFiles.ReadAllBytes(Path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                return new VaultMergeSave(VaultMergeSaveOutcome.Unreadable, $"Could not read '{Path}': {ex.Message}");
            }

            var digest = SHA256.HashData(bytes);
            lastRead = digest;

            if (CryptographicOperations.FixedTimeEquals(digest, stamp))
            {
                return new VaultMergeSave(VaultMergeSaveOutcome.Unchanged, "The vault file holds what keypaste last read or wrote.");
            }

            // From the bytes, since a parsed copy keeps no format version.
            if (KdbxHeader.Of(bytes) is not { } header)
            {
                var none = new VaultException($"'{Path}' is not a KeePass database.") { Unopened = KdbxHeader.IsShownDamaged(bytes) ? UnopenedFile.Damaged : UnopenedFile.NotUnderstood };
                return NotOpened(none) with { FileDigest = digest };
            }

            if (header.FormatMajorVersion < 4)
            {
                var said = $"'{Path}' was saved as KDBX {header.FormatMajorVersion}.{header.FormatMinorVersion}, which keypaste does not merge; save it as KDBX 4 in KeePassXC.";
                return new VaultMergeSave(VaultMergeSaveOutcome.BelowKdbx4, said) { FileDigest = digest };
            }

            Vault file;

            try
            {
                // Disposed below unless it leaves as the result's copy, a lifetime CA2000 cannot follow.
#pragma warning disable CA2000
                file = new Vault(KeePassInterop.Reopen(Path, bytes, key), Path, digest, _claim, Clock, copyOf: this);
#pragma warning restore CA2000
            }
            catch (InvalidMasterPasswordException ex)
            {
                return new VaultMergeSave(VaultMergeSaveOutcome.KeyRefused, ex.Message) { FileDigest = digest };
            }
            catch (HardwareKeyException ex)
            {
                return new VaultMergeSave(VaultMergeSaveOutcome.HardwareKeyUnanswered, ex.Message) { FileDigest = digest };
            }
            catch (Upgrades.VaultUpgradeException ex)
            {
                return new VaultMergeSave(VaultMergeSaveOutcome.NotConverted, ex.Message) { FileDigest = digest };
            }
            catch (Upgrades.VaultFormatException ex)
            {
                return NotRead(ex) with { FileDigest = digest, CanBeSavedOver = ex is { IsAnotherVault: false } and Upgrades.VaultFormatDamagedException };
            }
            catch (VaultException ex)
            {
                return NotOpened(ex) with { FileDigest = digest };
            }

            var handedOver = false;
            file.BeforeEachSave = BeforeEachSave;
            var merging = Merging(file);

            try
            {
                file.KeepConversionAs(this);

                // An upgrade made in memory alone is nothing of a person's to carry over.
                VaultMergeReport? report = new(TookFromOpenCopy: false, [], [], []);
                var merged = AwaitsUpgrade ? VaultMergeOutcome.Merged : MergeInto(file, out report);

                if (merged != VaultMergeOutcome.Merged)
                {
                    return merged == VaultMergeOutcome.AnotherVault
                        ? new VaultMergeSave(VaultMergeSaveOutcome.AnotherVault, $"'{Path}' now holds another vault, so keypaste did not merge it.") { FileDigest = digest }
                        : new VaultMergeSave(VaultMergeSaveOutcome.DuplicateUuids, "A copy of the vault holds two objects under one UUID, so keypaste did not merge it.") { FileDigest = digest };
                }

                // What opening the file converted is saved too, since a copy that differs from its file releases nothing, but a first upgrade only with something from the open copy, whose person agreed to it.
                if (!report!.TookFromOpenCopy && (!file._pending || file._asksBeforeUpgrade))
                {
                    handedOver = true;
                    return new VaultMergeSave(VaultMergeSaveOutcome.Updated, string.Empty) { Copy = file, Report = report };
                }

                file.Commit(
                    file.IsAnotherFile, waitBetweenAttempts, KeePassInterop.SaveAttempts, duringAttempt, backUp: true, applyFloor: false);

                handedOver = true;
                var outcome = report.TookFromOpenCopy ? VaultMergeSaveOutcome.Saved : VaultMergeSaveOutcome.Updated;
                return new VaultMergeSave(outcome, string.Empty) { Copy = file, Report = report, Kept = file._lastKept, LeftBehind = file.TakeLeftBehind(), Unflushed = file.TakeUnflushedSave() };
            }
            catch (VaultChangedOnDiskException)
            {
                // Another save landed after the bytes were read: merge again with what it wrote.
            }
            catch (HardwareKeyException ex)
            {
                return new VaultMergeSave(VaultMergeSaveOutcome.HardwareKeyUnanswered, ex.Message) { FileDigest = digest };
            }
            catch (Upgrades.VaultUpgradeException ex)
            {
                return new VaultMergeSave(VaultMergeSaveOutcome.NotConverted, ex.Message) { FileDigest = digest };
            }
            catch (VaultException ex)
            {
                return new VaultMergeSave(VaultMergeSaveOutcome.SaveFailed, (ex as VaultNotSavedException)?.Why ?? ex.Message) { FileDigest = digest };
            }
            finally
            {
                merging.Dispose();

                if (!handedOver)
                {
                    file.Dispose();
                }
            }
        }

        return new VaultMergeSave(
            VaultMergeSaveOutcome.ChangedAgain,
            $"Another program saved '{Path}' again each time keypaste merged it, so keypaste waits for its next save.")
        {
            FileDigest = lastRead,
        };
    }

    /// <summary>Notes a copy being merged or saved in this vault's place, which holds the key too, so closing this vault closes it.</summary>
    /// <returns>Forgets it again once disposed.</returns>
    private MergedCopy Merging(Vault copy)
    {
        lock (_state)
        {
            if (_disposed)
            {
                copy.Dispose();
            }
            else
            {
                _merging.Add(copy);
            }
        }

        return new MergedCopy(this, copy);
    }

    private readonly struct MergedCopy(Vault of, Vault copy) : IDisposable
    {
        public void Dispose()
        {
            lock (of._state)
            {
                of._merging.Remove(copy);
            }
        }
    }

    /// <summary>When the entry with this name was created and last modified, and when it expires.</summary>
    /// <param name="name">The entry.</param>
    /// <returns>Its times, or null when no entry answers to that name.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public EntryTimes? ReadTimes(EntryName name)
    {
        ArgumentNullException.ThrowIfNull(name);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.ReadTimes(name);
        }
    }

    /// <summary>The KDBX UUID of the entry called <paramref name="name"/>, as hex, or
    /// <see langword="null"/> if none has that name.</summary>
    /// <remarks>For showing where an entry sits in the file, as KeePassXC knows it.</remarks>
    public string? EntryUuid(EntryName name)
    {
        ArgumentNullException.ThrowIfNull(name);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.EntryUuid(name);
        }
    }

    /// <summary>Whether more than one live entry answers to this name, which a <c>kp://</c> reference to it would then find refused.</summary>
    /// <param name="name">The name, whatever UUID it carries.</param>
    /// <returns>Whether the name is shared.</returns>
    public bool NameIsShared(EntryName name)
    {
        ArgumentNullException.ThrowIfNull(name);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.NameIsShared(name);
        }
    }

    /// <summary>The name a live item has now, found by the KDBX UUID a check such as Recommendations' carries.</summary>
    /// <param name="entryUuid">The UUID as hex, as <see cref="EntryUuid"/> writes it.</param>
    /// <returns>The item's name now, a rename since the check having changed it, addressing that item alone; null when no item outside the recycle bin and keypaste's own groups has that UUID, or when two do, which a UUID then cannot tell apart.</returns>
    public EntryName? EntryNameOf(string entryUuid)
    {
        ArgumentNullException.ThrowIfNull(entryUuid);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.EntryNameOf(entryUuid);
        }
    }

    /// <summary>How many deleted-object tombstones the vault carries.</summary>
    /// <remarks>
    /// A test seam, for the reason <see cref="EntryUuid"/> gives. A test has to be able to say
    /// that recycling writes no tombstone and purging writes one, and no keypaste surface prints
    /// them. The compatibility gate asks KeePassXC the same question about the saved file.
    /// </remarks>
    internal int TombstoneCount => _interop.TombstoneCount;

    /// <summary>Turns this vault's recycle bin on or off.</summary>
    /// <remarks>
    /// A test seam, and the only writer of this setting in keypaste: KeePassXC owns it, and
    /// <see cref="RecyclesDeletedEntries"/> only reads it. What a vault whose owner turned the bin
    /// off does on a delete still has to be assertable without a KeePassXC installation.
    /// </remarks>
    internal void SetRecyclesDeletedEntries(bool recycles) =>
        Change(() => _interop.SetRecyclesDeletedEntries(recycles));

    /// <summary>Creates a new, empty vault protected by <paramref name="masterPassword"/>. Nothing
    /// is written to disk until <see cref="Save"/>.</summary>
    /// <param name="claim">This process's claim on <paramref name="path"/>, which every save of the vault needs.</param>
    /// <param name="path">Where the vault goes.</param>
    /// <param name="masterPassword">The master password.</param>
    /// <exception cref="ArgumentException"><paramref name="claim"/> names another vault or was released.</exception>
    public static Vault Create(VaultClaim claim, string path, ReadOnlySpan<char> masterPassword) =>
        Create(claim, path, masterPassword, KeyDerivationPolicy.Production);

    /// <summary><see cref="Create(VaultClaim, string, ReadOnlySpan{char})"/>, deriving its key at <paramref name="policy"/>'s standard.</summary>
    internal static Vault Create(VaultClaim claim, string path, ReadOnlySpan<char> masterPassword, KeyDerivationPolicy policy, TimeProvider? clock = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(policy);
        CheckClaim(claim, path);

        // No stamp: there is no file yet, and a Create aimed at an occupied path is a caller
        // saying "make a new vault here" rather than a stale copy of one. `VaultCreation` is what
        // refuses to overwrite, for both front ends, and it does so before reaching this.
        clock ??= TimeProvider.System;
        return new Vault(
            WithUtf8Password(masterPassword, utf8 => KeePassInterop.Create(path, utf8, policy, clock)),
            path,
            stamp: null,
            claim,
            clock);
    }

    /// <summary>Creates a new vault protected by a password and a keyfile.</summary>
    /// <remarks>
    /// <para>
    /// <b>Internal on purpose.</b> This applies none of the rules about which keyfiles keypaste will
    /// attach. The public ways to make such a vault are <see cref="VaultCreation"/>, which applies them
    /// before calling this, and <see cref="ChangeAccess(VaultAccessChange, ReadOnlySpan{char}, ReadOnlySpan{char})"/>.
    /// </para>
    /// <para>
    /// It is also for fixtures. A test that needs a keyfile-protected vault must build it
    /// through the writer under test rather than beside it, for the reason
    /// <c>make-compat-fixture.sh</c> drives the shipped binary. The compatibility gate has
    /// the stronger version of the same fixture: there, KeePassXC makes them.
    /// </para>
    /// </remarks>
    internal static Vault CreateWith(
        VaultClaim claim, string path, ReadOnlySpan<char> masterPassword, KeyDerivationPolicy policy, string? keyfilePath, HardwareKey? hardwareKey = null, TimeProvider? clock = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(policy);
        CheckClaim(claim, path);

        clock ??= TimeProvider.System;
        return new Vault(
            WithUtf8Password(masterPassword, utf8 => KeePassInterop.Create(path, utf8, policy, clock, keyfilePath, hardwareKey)),
            path,
            stamp: null,
            claim,
            clock);
    }

    /// <summary>Opens an existing vault for writing under this process's claim on it.</summary>
    /// <param name="claim">This process's claim on <paramref name="path"/>, which every save of the vault needs.</param>
    /// <param name="path">The vault file.</param>
    /// <param name="masterPassword">The master password.</param>
    /// <exception cref="ArgumentException"><paramref name="claim"/> names another vault or was released.</exception>
    public static Vault Open(VaultClaim claim, string path, ReadOnlySpan<char> masterPassword) =>
        Open(claim, path, masterPassword, keyfilePath: null);

    /// <summary>Opens an existing vault for writing, optionally protected by a keyfile as well.</summary>
    /// <param name="claim">This process's claim on <paramref name="path"/>, which every save of the vault needs.</param>
    /// <param name="path">The vault file.</param>
    /// <param name="masterPassword">
    /// The master password. Empty is a passwordless vault when <paramref name="keyfilePath"/> is
    /// given, and a wrong password when it is not; see <c>KeePassInterop.BuildKey</c>.
    /// </param>
    /// <param name="keyfilePath">
    /// The keyfile, or <see langword="null"/> for a vault that has none. Inspect it with
    /// <see cref="VaultKeyfile.Inspect"/> first if the caller wants to say why a file is unusable;
    /// an unreadable one reaching here is an <see cref="InvalidMasterPasswordException"/> like any
    /// other factor that does not open the vault.
    /// </param>
    /// <exception cref="ArgumentException"><paramref name="claim"/> names another vault or was released.</exception>
    public static Vault Open(VaultClaim claim, string path, ReadOnlySpan<char> masterPassword, string? keyfilePath) =>
        Open(claim, path, masterPassword, keyfilePath, hardwareKey: null);

    /// <summary>Opens an existing vault for writing that may also need a hardware key.</summary>
    /// <param name="claim">This process's claim on <paramref name="path"/>, which every save of the vault needs.</param>
    /// <param name="path">The vault file.</param>
    /// <param name="masterPassword">
    /// The master password. Empty is no password when a keyfile or hardware key is given, as it is
    /// in KeePassXC.
    /// </param>
    /// <param name="keyfilePath">The keyfile, or <see langword="null"/> for a vault that has none.</param>
    /// <param name="hardwareKey">
    /// The hardware key's slot, or <see langword="null"/> for a vault that needs none. It is asked
    /// now, and again on every save of the returned vault, which keeps using it; the caller disposes
    /// it after the vault.
    /// </param>
    /// <exception cref="ArgumentException"><paramref name="claim"/> names another vault or was released.</exception>
    /// <exception cref="InvalidMasterPasswordException">The factors do not open the vault, which is also what a wrong hardware key or slot gives.</exception>
    /// <exception cref="HardwareKeyException">The hardware key did not answer, so nothing was opened.</exception>
    public static Vault Open(VaultClaim claim, string path, ReadOnlySpan<char> masterPassword, string? keyfilePath, HardwareKey? hardwareKey) =>
        Open(claim, path, masterPassword, keyfilePath, hardwareKey, TimeProvider.System);

    /// <summary><see cref="Open(VaultClaim, string, ReadOnlySpan{char})"/>, reading the time from <paramref name="clock"/> (<see cref="Clock"/>) from the open on.</summary>
    internal static Vault Open(VaultClaim claim, string path, ReadOnlySpan<char> masterPassword, TimeProvider clock) =>
        Open(claim, path, masterPassword, keyfilePath: null, hardwareKey: null, clock);

    /// <summary><see cref="Open(VaultClaim, string, ReadOnlySpan{char}, string?, HardwareKey?)"/>, reading the time from <paramref name="clock"/> (<see cref="Clock"/>) from the open on.</summary>
    /// <param name="claim">This process's claim on <paramref name="path"/>, which every save of the vault needs.</param>
    /// <param name="path">The vault file.</param>
    /// <param name="masterPassword">The master password, as the overload without a clock takes it.</param>
    /// <param name="keyfilePath">The keyfile, or <see langword="null"/> for a vault that has none.</param>
    /// <param name="hardwareKey">The hardware key's slot, or <see langword="null"/> for a vault that needs none.</param>
    /// <param name="clock">What every time the vault stamps is read from.</param>
    /// <exception cref="ArgumentException"><paramref name="claim"/> names another vault or was released.</exception>
    /// <exception cref="InvalidMasterPasswordException">The factors do not open the vault, which is also what a wrong hardware key or slot gives.</exception>
    /// <exception cref="HardwareKeyException">The hardware key did not answer, so nothing was opened.</exception>
    public static Vault Open(VaultClaim claim, string path, ReadOnlySpan<char> masterPassword, string? keyfilePath, HardwareKey? hardwareKey, TimeProvider clock)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(clock);
        CheckClaim(claim, path);
        return OpenWith(claim, claim.ReadSeenSaveCount(), path, masterPassword, keyfilePath, hardwareKey, clock);
    }

    /// <summary>
    /// Opens an existing vault to read, which never saves, so it needs no claim. What another program brought back is checked in memory as an
    /// open that saves would check it (<see cref="Upgrades.VaultUpgrade.CheckInMemory"/>), so both give the same values.
    /// </summary>
    /// <param name="path">The vault file.</param>
    /// <param name="masterPassword">The master password, as <see cref="Open(VaultClaim, string, ReadOnlySpan{char}, string?, HardwareKey?)"/> takes it.</param>
    /// <param name="keyfilePath">The keyfile, or <see langword="null"/> for a vault that has none.</param>
    /// <param name="hardwareKey">The hardware key, or <see langword="null"/> for a vault that needs none.</param>
    /// <param name="home">
    /// keypaste's home, when this open unlocks the vault for a person, so <see cref="IsOlderCopy"/> compares the file with the copy that home last opened or saved;
    /// null for a file opened only to check or read it, such as a backup.
    /// </param>
    /// <exception cref="InvalidMasterPasswordException">The factors do not open the vault.</exception>
    /// <exception cref="HardwareKeyException">The hardware key did not answer, so nothing was opened.</exception>
    public static Vault OpenReadOnly(
        string path, ReadOnlySpan<char> masterPassword, string? keyfilePath = null, HardwareKey? hardwareKey = null, string? home = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var seen = home is null ? null : SeenSaveCount.Read(home, VaultIdentity.Of(home, path));
        var vault = OpenWith(claim: null, seen, path, masterPassword, keyfilePath, hardwareKey, TimeProvider.System);

        try
        {
            Upgrades.VaultUpgrade.CheckInMemory(vault);
            return vault;
        }
        catch
        {
            vault.Dispose();
            throw;
        }
    }

    private static Vault OpenWith(
        VaultClaim? claim, SeenSaveCount? seen, string path, ReadOnlySpan<char> masterPassword, string? keyfilePath, HardwareKey? hardwareKey, TimeProvider clock)
    {
        if (keyfilePath is not null && VaultKeyfile.Inspect(keyfilePath).Outcome == KeyfileOutcome.XmlUnreadable)
        {
            throw new UnreadableKeyfileException(keyfilePath);
        }

        // Digested before the key derivation, as Reload does, so a save landing while the key is derived
        // leaves this vault changed on disk rather than stamped with what it never read.
        var stamp = SourceSnapshot.Digest(path);
        var interop = WithUtf8Password(masterPassword, utf8 => KeePassInterop.Open(path, utf8, keyfilePath, hardwareKey));
        return Opened(interop, path, stamp ?? SourceSnapshot.Digest(path), claim, seen, clock);
    }

    /// <summary>The vault just opened, compared with the copy of it this home last opened or saved when there is a home to ask.</summary>
    private static Vault Opened(KeePassInterop interop, string path, byte[]? stamp, VaultClaim? claim, SeenSaveCount? seen, TimeProvider clock) =>
        new(interop, path, stamp, claim, clock) { IsOlderCopy = seen?.IsOlder(interop.SaveCount) ?? false };

    /// <summary>Opens an existing vault for writing with the parts of the key another open of it exported, as the desktop's quick unlock does.</summary>
    /// <param name="claim">This process's claim on <paramref name="path"/>, which every save of the vault needs.</param>
    /// <param name="path">The vault file.</param>
    /// <param name="parts">The parts, which stay the caller's; no keyfile is read.</param>
    /// <param name="hardwareKey">
    /// The hardware key in the slot <paramref name="parts"/> names, asked now and on every save of the returned vault,
    /// or <see langword="null"/> when they name none.
    /// </param>
    /// <exception cref="ArgumentException">
    /// <paramref name="claim"/> names another vault or was released, or <paramref name="hardwareKey"/> is not in the slot <paramref name="parts"/> names.
    /// </exception>
    /// <exception cref="InvalidMasterPasswordException">The parts no longer open the vault: its key was changed.</exception>
    /// <exception cref="HardwareKeyException">The hardware key did not answer, so nothing was opened.</exception>
    public static Vault Open(VaultClaim claim, string path, VaultKeyParts parts, HardwareKey? hardwareKey)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(parts);
        CheckClaim(claim, path);

        if (hardwareKey?.Slot != parts.HardwareKeySlot)
        {
            throw new ArgumentException("The hardware key is not in the slot the key's parts name.", nameof(hardwareKey));
        }

        var seen = claim.ReadSeenSaveCount();
        var stamp = SourceSnapshot.Digest(path);
        var interop = KeePassInterop.Open(path, parts, hardwareKey);
        return Opened(interop, path, stamp ?? SourceSnapshot.Digest(path), claim, seen, TimeProvider.System);
    }

    private static void CheckClaim(VaultClaim claim, string path)
    {
        ArgumentNullException.ThrowIfNull(claim);
        claim.CheckHolds(path, nameof(claim));
    }

    /// <summary>The parts this vault's key is made of, for <see cref="Open(VaultClaim, string, VaultKeyParts, HardwareKey?)"/>.</summary>
    /// <returns>A copy, which the caller disposes, zeroing it.</returns>
    /// <exception cref="VaultException">This vault's access was changed, so its key is no longer the one it opened with.</exception>
    public VaultKeyParts ExportKeyParts()
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ThrowIfRekeyed();
            return _interop.ExportKeyParts();
        }
    }

    /// <summary>Adds an entry, creating any groups <see cref="VaultEntry.GroupPath"/> names that do
    /// not exist yet, keeping its <see cref="VaultEntry.Kind"/>. Call <see cref="Save"/> to persist it.</summary>
    /// <remarks>
    /// Checks no name, so it writes what KeePassXC could, keypaste's own records included. A person's new
    /// entry goes through <see cref="CreateEntry(VaultEntry, IReadOnlyList{FieldWrite}, IReadOnlyList{string})"/>
    /// or <see cref="CreateEntryAtPath"/>, which refuse what <see cref="IsCreatable"/> refuses.
    /// </remarks>
    public void AddEntry(VaultEntry entry)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(entry);

        Change(() => _interop.AddEntry(entry), VaultEdit.Of(EntryName.Of(entry)));
    }

    /// <summary>Whether keypaste creates an entry with this name for a person: a title <see cref="VaultNameRules"/> accepts, outside keypaste's own groups.</summary>
    /// <param name="name">The new entry's name.</param>
    /// <param name="error">Why it is refused, as a sentence, or empty.</param>
    /// <returns><see langword="true"/> when the name may be created.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is null.</exception>
    public static bool IsCreatable(EntryName name, out string error)
    {
        ArgumentNullException.ThrowIfNull(name);

        if (!VaultNameRules.IsValidTitle(name.Title, out error))
        {
            error = Refused(error).Message;
            return false;
        }

        if (ReservedGroups.IsReserved(name.GroupPath))
        {
            error = "keypaste keeps that group for itself. Choose another.";
            return false;
        }

        return true;
    }

    /// <summary>
    /// Creates an entry where a typed path puts it, creating any group the path names that does not
    /// exist yet, with no custom field or tag. Call <see cref="Save"/> to persist it.
    /// </summary>
    /// <param name="entry">The entry's standard fields and the group it goes in.</param>
    /// <remarks>
    /// The name is refused as <see cref="IsCreatable"/> refuses it, and so is a name an entry in that group
    /// already has. A path another entry already answers to is allowed, as KeePassXC allows it, and from
    /// then on <see cref="Find(string)"/> refuses that path until one is renamed.
    /// </remarks>
    /// <exception cref="VaultException">The name is refused, or an entry already has it. Nothing is changed.</exception>
    public void CreateEntryAtPath(VaultEntry entry)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(entry);

        var name = EntryName.Of(entry);

        if (!IsCreatable(name, out string error))
        {
            throw new VaultException(error);
        }

        Change(
            () =>
            {
                if (_interop.FindEntry(name) is not null)
                {
                    throw new VaultException($"'{entry.Title}' is already in that group. Choose another title.");
                }

                _interop.AddEntry(entry);
            },
            VaultEdit.Of(name));
    }

    /// <summary>
    /// Creates an entry in an existing group with its custom fields and tags, in one change and with
    /// no history item. Call <see cref="Save"/> to persist it.
    /// </summary>
    /// <param name="entry">The entry's standard fields and the group it goes in, which must exist.</param>
    /// <param name="fields">Its custom fields, each named once and holding a value; a field is protected unless its write says otherwise. When any carries a type, each type and this order are stored.</param>
    /// <param name="tags">Its tags, each named once.</param>
    /// <remarks>
    /// Every check runs before anything is written: the name by <see cref="IsCreatable"/>, the field
    /// names by <see cref="FieldNameRules"/> and the tags by <see cref="TagRules"/>. The entry's own name
    /// may not be taken in its group, and neither may the path it joins to.
    /// </remarks>
    /// <exception cref="VaultException">Any of those is refused, or the group does not exist or names more than one. Nothing is changed.</exception>
    public void CreateEntry(VaultEntry entry, IReadOnlyList<FieldWrite> fields, IReadOnlyList<string> tags) =>
        CreateEntry(entry, fields, tags, totp: null);

    /// <summary>
    /// Creates an entry as <see cref="CreateEntry(VaultEntry, IReadOnlyList{FieldWrite}, IReadOnlyList{string})"/> does,
    /// with its TOTP kept as <see cref="SetTotp"/> keeps one, in the same change.
    /// </summary>
    /// <param name="entry">The entry's standard fields and the group it goes in, which must exist.</param>
    /// <param name="fields">Its custom fields, each named once and holding a value.</param>
    /// <param name="tags">Its tags, each named once.</param>
    /// <param name="totp">An <c>otpauth://totp/</c> URI or a base32 setup key, or null for none.</param>
    /// <param name="addressFollows">Whether a Database item's DATABASE_URL is written from its fields or kept as its text; null to say nothing.</param>
    /// <exception cref="VaultException">Anything the other overload refuses, or <see cref="TotpSpec"/> refuses the setup, naming no value. Nothing is changed.</exception>
    public void CreateEntry(VaultEntry entry, IReadOnlyList<FieldWrite> fields, IReadOnlyList<string> tags, string? totp, bool? addressFollows = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(tags);

        if (!IsCreatable(EntryName.Of(entry), out string error))
        {
            throw new VaultException(error);
        }

        CheckNew(fields, tags);

        IReadOnlyList<FieldWrite> written = totp is null
            ? fields
            : [.. fields, new FieldWrite(CredentialFields.OtpField, TotpSetup.Compose(totp, entry.Title, out var refusal) ?? throw new VaultException(refusal!), Protect: true)];

        Change(() => _interop.CreateEntry(entry, written, tags, addressFollows: addressFollows), VaultEdit.Of(EntryName.Of(entry)));
    }

    /// <summary>
    /// Creates a variable's own item, <see cref="EnvStore.NewItemFor"/>'s name in <c>env/&lt;project&gt;</c>, titled with the variable's name,
    /// holding its value in a field of that name and tagged into its stage, in one change with no history item and creating its group when
    /// missing. Call <see cref="Save"/> to persist it.
    /// </summary>
    /// <param name="name">The item's name.</param>
    /// <param name="tag">The stage's member tag.</param>
    /// <param name="field">The variable's field, typed.</param>
    /// <exception cref="VaultException">The field's name or the tag is refused, or the item's name is taken. Nothing is changed.</exception>
    internal void CreateVariableItem(EntryName name, string tag, FieldWrite field)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(tag);
        ArgumentNullException.ThrowIfNull(field);

        CheckNew([field], [tag]);
        Change(
            () => _interop.CreateEntry(new VaultEntry { GroupPath = name.GroupPath, Title = name.Title }, [field], [tag], createGroup: true),
            VaultEdit.Of(name));
    }

    /// <summary>Creates an empty item of a project's own, which keeps its title's name, or its stage, with no value. Call <see cref="Save"/> to persist it.</summary>
    /// <param name="name">The item's name.</param>
    /// <param name="tag">The stage's member tag.</param>
    /// <exception cref="VaultException">The tag is refused, or the item's name is taken. Nothing is changed.</exception>
    internal void CreateVariableItem(EntryName name, string tag)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(tag);

        CheckNew([], [tag]);
        Change(
            () => _interop.CreateEntry(new VaultEntry { GroupPath = name.GroupPath, Title = name.Title }, [], [tag], createGroup: true),
            VaultEdit.Of(name));
    }

    /// <summary>Refuses a new entry's fields and tags before anything is written.</summary>
    private static void CheckNew(IReadOnlyList<FieldWrite> fields, IReadOnlyList<string> tags)
    {
        string error;
        HashSet<string> named = new(StringComparer.Ordinal);

        foreach (FieldWrite write in fields)
        {
            if (!FieldNameRules.IsWritable(write.Name, out error))
            {
                throw Refused(error);
            }

            if (!named.Add(write.Name))
            {
                throw new VaultException($"'{write.Name}' is named twice.");
            }

            if (write.Value is null)
            {
                throw new VaultException($"'{write.Name}' has no value.");
            }
        }

        HashSet<string> tagged = new(StringComparer.Ordinal);

        foreach (string tag in tags)
        {
            if (!TagRules.IsValid(tag, out error))
            {
                throw Refused(error);
            }

            if (!tagged.Add(tag))
            {
                throw new VaultException($"The tag '{tag}' is named twice.");
            }
        }
    }

    /// <summary>Overwrites the fields of the entry at <paramref name="entry"/>'s
    /// <see cref="VaultEntry.Path"/>. Call <see cref="Save"/> to persist it.</summary>
    /// <remarks>
    /// The name identifies the entry, so this cannot rename one, and the entry is edited in place
    /// rather than replaced — its UUID, timestamps, attachments and any custom KeePassXC fields
    /// survive. The previous values are kept as a KeePass history item, so overwriting a secret does
    /// not erase the old one; only <see cref="RemoveEntry(EntryName)"/> does.
    /// </remarks>
    /// <returns><see langword="true"/> if an entry was updated.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public bool UpdateEntry(VaultEntry entry)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(entry);

        return UpdateEntry(EntryName.Of(entry), entry);
    }

    /// <summary>Overwrites the fields of the item a name addresses, which a screen's name reaches by its UUID.</summary>
    /// <param name="name">The item.</param>
    /// <param name="values">Its new fields, the title and the group among them unchanged.</param>
    /// <returns><see langword="true"/> if an entry was updated.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public bool UpdateEntry(EntryName name, VaultEntry values)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(values);

        return Change(() => _interop.UpdateEntry(name, values) > 0, updated => updated ? VaultEdit.Of(name) : null);
    }

    /// <summary>Replaces one item's password as <see cref="UpdateEntry(EntryName, VaultEntry)"/> does, leaving its other fields unread.</summary>
    /// <param name="name">The item.</param>
    /// <param name="password">The new password.</param>
    /// <returns><see langword="true"/> if an entry was updated.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name, or the file can't hold the password. Nothing is changed.</exception>
    internal bool SetPassword(EntryName name, string password)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return Change(() => _interop.SetPassword(name, password) > 0, updated => updated ? VaultEdit.Of(name) : null);
    }

    /// <summary>Each group's own name from the top of the vault down to the one entry with this name, which a joined path cannot tell apart from a name holding a <c>/</c>.</summary>
    /// <param name="name">The entry.</param>
    /// <returns>The names, empty for No folder, or null when the vault holds no such entry.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public IReadOnlyList<string>? GroupNamesOf(EntryName name)
    {
        ArgumentNullException.ThrowIfNull(name);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.GroupNamesOf(name);
        }
    }

    /// <summary>The custom fields of the one entry with this name, by name, protection and stored type, never by value.</summary>
    /// <param name="name">The entry.</param>
    /// <returns>
    /// Its custom fields in the item's order, those its stored order names first and the rest after them in ordinal order of
    /// name, so an item with no stored order reads in ordinal order; or null when no entry answers to that name.
    /// </returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public IReadOnlyList<EntryField>? Fields(EntryName name)
    {
        ArgumentNullException.ThrowIfNull(name);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.ReadFields(name);
        }
    }

    /// <summary>The own notes of the one entry with this name as a field, which says whether they start hidden (<see cref="FieldDisplay.StartsHidden"/>) and never holds them.</summary>
    /// <param name="name">The entry.</param>
    /// <returns>The field, a <see cref="FieldType.Note"/> named <c>Notes</c>; or null when no entry answers to that name.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public EntryField? NotesField(EntryName name)
    {
        ArgumentNullException.ThrowIfNull(name);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.ReadNotesField(name);
        }
    }

    /// <summary>
    /// Hides one of an entry's notes on screen, or shows it again, as one edit with one history revision. What an agent, a command, a browser,
    /// an export or a share gets does not change. Call <see cref="Save"/> to persist it.
    /// </summary>
    /// <param name="name">The entry.</param>
    /// <param name="field">The custom field's name, or <c>Notes</c> for the entry's own.</param>
    /// <param name="hidden">Whether to hide it.</param>
    /// <returns><see langword="true"/> if the note was found and changed.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name. Nothing is changed.</exception>
    public bool SetNoteHidden(EntryName name, string field, bool hidden)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentException.ThrowIfNullOrEmpty(field);

        return Change(() => _interop.SetNoteHidden(name, field, hidden) > 0, changed => changed ? VaultEdit.Of(name) : null);
    }

    /// <summary>The type that decides one custom field of the one entry with this name, read without reading a typed field's value.</summary>
    /// <param name="name">The entry.</param>
    /// <param name="field">The custom field's name, matched exactly.</param>
    /// <returns>Its type by <see cref="FieldTypes.OfCustom"/>: <see cref="FieldType.Secret"/> for a field with no type whose value proves no stricter one, and for no such field.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public FieldType TypeOfCustom(EntryName name, string field)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(field);

        var held = Fields(name)?.FirstOrDefault(custom => string.Equals(custom.Name, field, StringComparison.Ordinal));
        return Types.Effective(EntryUuid(name), field, FieldTypes.OfCustom(field, KindAndExpiry(name)?.Kind ?? ItemKind.None, held is null ? null : ReadTypeOrShape(name, field), held?.IsProtected ?? true));
    }

    /// <summary>The strictest type among the item's own fields a value's placeholders fill in, since what leaves then holds them; null when it fills in none.</summary>
    /// <param name="name">The entry.</param>
    /// <param name="field">The field as a request names it: <c>username</c>, <c>url</c>, <c>notes</c> or a custom field's name.</param>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal FieldType? FilledType(EntryName name, string field) =>
        FilledFields(name, field) is { Count: > 0 } filled ? filled.Select(each => each.Type).Aggregate(FieldTypes.Stricter) : null;

    /// <summary>The item's own fields a value's placeholders fill in, by the names a request gives them, each with its type.</summary>
    /// <param name="name">The entry.</param>
    /// <param name="field">The field as a request names it.</param>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal IReadOnlyList<(string Field, FieldType Type)> FilledFields(EntryName name, string field)
    {
        IReadOnlySet<string> read;

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var stored = field switch { "username" => "UserName", "password" => "Password", "url" => "URL", "notes" => "Notes", _ => field };

            if (_interop.ReadHeldField(name, stored) is not { } value || !value.HoldsPlaceholder() || _interop.ReadPlaceholderFields(name) is not { } fields)
            {
                return [];
            }

            read = KeePassPlaceholders.Reads(value.Text(), () => fields, stored);
        }

        return
        [
            .. read.Select(filled => (
                KeePassPlaceholders.Requested(filled),
                FieldTypes.OfStandard(filled) ?? (string.Equals(filled, "Title", StringComparison.Ordinal) ? FieldType.Text : TypeOfCustom(name, filled)))),
        ];
    }

    private FieldType? ReadTypeOrShape(EntryName name, string field)
    {
        lock (_state)
        {
            return _interop.ReadTypeOrShape(name, field);
        }
    }

    /// <summary>Whether a Database item's DATABASE_URL is written from its fields (<see langword="true"/>) or kept as its text; null where the item doesn't say, or another app changed it since.</summary>
    /// <param name="name">The item.</param>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public bool? AddressFollowsFields(EntryName name)
    {
        ArgumentNullException.ThrowIfNull(name);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.AddressFollowsFields(name);
        }
    }

    /// <summary>
    /// What a value put in this field does to a Database item's address, which is written from it, even where the field was empty: it changes the
    /// one the item gives, or joins the one it gets at the person's next save where nothing is said of its address yet.
    /// </summary>
    /// <param name="name">The item.</param>
    /// <param name="field">The field, a custom one's name or <c>password</c>.</param>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal AddressChange AddressChangedBy(EntryName name, string field) =>
        !DatabaseEngines.ConnectionFields.Contains(field) || KindAndExpiry(name)?.Kind != ItemKind.Database ? AddressChange.None
        : AddressFollowsFields(name) switch { true => AddressChange.Changes, false => AddressChange.None, null => AddressChange.Joins };

    /// <summary>Checks for an empty field without reading its value, even when it is protected.</summary>
    /// <param name="name">The entry.</param>
    /// <param name="field">The KeePass field name, standard or custom, matched exactly.</param>
    /// <returns>False for a missing entry or custom field. A standard field omitted from the file is empty.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public bool IsFieldEmpty(EntryName name, string field)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(field);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.IsFieldEmpty(name, field);
        }
    }

    /// <summary>One custom field's value.</summary>
    /// <param name="name">The entry.</param>
    /// <param name="field">The field's name, matched exactly.</param>
    /// <returns>The value, or null when there is no such entry or no such field.</returns>
    /// <remarks>Any custom field is readable, including one keypaste will not write (<see cref="EntryField.IsReadOnly"/>).</remarks>
    /// <exception cref="ArgumentException"><paramref name="field"/> is a standard field, which <see cref="Find(EntryName)"/> reads.</exception>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public string? ReadField(EntryName name, string field)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(field);

        if (FieldNameRules.IsStandard(field))
        {
            throw new ArgumentException($"'{field}' is a standard field, not a custom one.", nameof(field));
        }

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.ReadCustomField(name, field);
        }
    }

    /// <summary>
    /// The item's TOTP, read in KeePassXC's order from its <c>TOTP Settings</c> and <c>TOTP Seed</c>, its <c>otp</c> field or KeePass 2's
    /// <c>TimeOtp-*</c> fields, and otherwise from its first field typed <see cref="FieldType.OneTimeCode"/>.
    /// </summary>
    /// <param name="name">The entry.</param>
    /// <param name="refusal">Why the item's TOTP cannot be computed, naming a field and never a value; null otherwise.</param>
    /// <returns>
    /// The spec, which the caller disposes; null when there is no such entry, it has no TOTP, or
    /// <paramref name="refusal"/> says why it cannot be computed.
    /// </returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public TotpSpec? ReadTotp(EntryName name, out string? refusal)
    {
        ArgumentNullException.ThrowIfNull(name);

        refusal = null;

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var spec = _interop.ReadCustomFields(name, CredentialFields.IsSourceField) is { } fields
                ? TotpSpec.Read(fields, out refusal)
                : null;

            if (spec is not null || refusal is not null)
            {
                return spec;
            }

            // An item that keeps its one-time code in a field typed One-time code, under any name, gives that field's, unless this computer knows it as a stricter type.
            var uuid = _interop.EntryUuid(name);
            return _interop.ReadFields(name)?.FirstOrDefault(field => field.Type == FieldType.OneTimeCode && !CredentialFields.IsSourceField(field.Name)
                    && Types.Effective(uuid, field.Name, FieldType.OneTimeCode) == FieldType.OneTimeCode) is { } typed
                ? ReadFieldTotp(name, typed.Name, out refusal)
                : null;
        }
    }

    /// <summary>The TOTP one custom field holds, as a field typed <see cref="FieldType.OneTimeCode"/> keeps it: an <c>otpauth://totp/</c> URI, or a bare base32 key read as SHA-1, 6 digits every 30 seconds.</summary>
    /// <param name="name">The entry.</param>
    /// <param name="field">The field's name, matched exactly.</param>
    /// <param name="refusal">Why the field gives no TOTP, naming the field and never its value; null otherwise.</param>
    /// <returns>The spec, which the caller disposes; null when there is no such entry, or <paramref name="refusal"/> says why there is none.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public TotpSpec? ReadFieldTotp(EntryName name, string field, out string? refusal)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(field);

        refusal = null;

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_interop.ReadCustomFields(name, held => string.Equals(held, field, StringComparison.Ordinal)) is not { } fields)
            {
                return null;
            }

            if (!fields.TryGetValue(field, out var value))
            {
                refusal = $"This item has no field {EntryNameSanitizer.Sanitize(field).Text}.";
                return null;
            }

            return TotpSpec.FromField(value, field, out refusal);
        }
    }

    /// <summary>
    /// What an Auto-Type of one item into a window with this title would type, resolved whole from the vault as it is
    /// now: the sequence KeePass's and KeePassXC's settings choose for the title, every field it names filled in as
    /// placeholders fill a value, or why it types nothing.
    /// </summary>
    /// <param name="name">The item.</param>
    /// <param name="windowTitle">The title of the window it would type into, as the platform reports it.</param>
    /// <param name="clock">The clock, for whether the item has expired.</param>
    /// <returns>
    /// The plan, which the caller disposes when typing ends; null when no item answers to that name or the item is
    /// in one of keypaste's own groups, which Auto-Type never offers. A recycled item answers to no name.
    /// </returns>
    /// <remarks>Nothing is typed here; only the person, in the unlocked app, types a plan.</remarks>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public AutoTypePlan? PlanAutoType(EntryName name, string windowTitle, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(windowTitle);
        ArgumentNullException.ThrowIfNull(clock);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (ReservedGroups.IsReserved(name.GroupPath) || _interop.ReadAutoType(name) is not { } settings)
            {
                return null;
            }

            var now = clock.GetUtcNow();
            var item = new AutoTypeItem(
                field => _interop.HasField(name, field),
                field => _interop.ReadStoredField(name, field),
                value => Filled(value, () => _interop.ReadPlaceholderFields(name, follow: true))!,
                (out string? refusal) =>
                {
                    refusal = null;
                    return _interop.ReadCustomFields(name, CredentialFields.IsSourceField) is { } fields ? TotpSpec.Read(fields, out refusal) : null;
                },
                field => FieldTypes.OfStandard(field) ?? (string.Equals(field, "Title", StringComparison.Ordinal) ? FieldType.Text : TypeOfCustom(name, field)),
                field => _interop.FollowReference(name, AutoTypePlan.Requested(field)) is { } followed ? Through(followed, now) : null);

            return AutoTypePlan.Resolve(settings, windowTitle, now, item, WindowPattern.Timeout);
        }
    }

    /// <summary>Whether the item may have a TOTP: a field one is read from holds anything, judged by length so no value is read.</summary>
    /// <param name="name">The entry.</param>
    /// <returns><see langword="true"/> when it may, though <see cref="ReadTotp"/> may still refuse it; <see langword="false"/> when no entry answers to that name.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public bool MayHoldTotp(EntryName name)
    {
        ArgumentNullException.ThrowIfNull(name);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.MayHoldTotp(name);
        }
    }

    /// <summary>
    /// Sets the item's TOTP as KeePassXC 2.8 sets one: a protected <c>otp</c> field holding an <c>otpauth://totp/</c>
    /// URI, in place of any <c>otp</c>, <c>TOTP Seed</c> and <c>TOTP Settings</c> it had, as one edit with one history
    /// revision. Call <see cref="Save"/> to persist it.
    /// </summary>
    /// <param name="name">The entry.</param>
    /// <param name="setup">An <c>otpauth://totp/</c> URI, kept as given, or a base32 setup key, kept as SHA-1, 6 digits every 30 seconds (<see cref="TotpSetup"/>).</param>
    /// <returns><see langword="true"/> if the entry was found and written.</returns>
    /// <remarks>
    /// This is the one way keypaste writes <c>otp</c>; <see cref="FieldNameRules"/> still refuses it as a custom field.
    /// KeePass 2's <c>TimeOtp-*</c> fields are left as KeePassXC leaves them; <c>otp</c> is read before them.
    /// </remarks>
    /// <exception cref="VaultException">
    /// <see cref="TotpSpec"/> refuses the setup, naming no value, or more than one entry answers to that name. Nothing is changed.
    /// </exception>
    public bool SetTotp(EntryName name, string setup)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(setup);

        var uri = TotpSetup.Compose(setup, name.Title, out var refusal) ?? throw new VaultException(refusal!);

        return Change(() => _interop.SetTotp(name, uri) > 0, written => written ? VaultEdit.Of(name) : null);
    }

    /// <summary>
    /// Removes the item's TOTP as KeePassXC 2.8 removes one: its <c>otp</c>, <c>TOTP Seed</c> and <c>TOTP Settings</c>,
    /// as one edit with one history revision that keeps them. Call <see cref="Save"/> to persist it.
    /// </summary>
    /// <param name="name">The entry.</param>
    /// <returns><see langword="true"/> if the entry had one of those fields and they were removed; KeePass 2's <c>TimeOtp-*</c> fields are left.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public bool RemoveTotp(EntryName name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(name);

        return Change(() => _interop.SetTotp(name, uri: null) > 0, removed => removed ? VaultEdit.Of(name) : null);
    }

    /// <summary>
    /// Changes what the item is for, keeping the kind in its custom data and drawing it as the standard KeePass icon it sets, unless the
    /// item has a custom icon, which is kept; one edit with one history revision. Its fields are untouched. Call <see cref="Save"/> to persist it.
    /// </summary>
    /// <param name="name">The entry.</param>
    /// <param name="kind">The kind to keep; not <see cref="ItemKind.None"/>.</param>
    /// <returns><see langword="true"/> if the entry was found and its kind changed.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name. Nothing is changed.</exception>
    public bool SetKind(EntryName name, ItemKind kind)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentOutOfRangeException.ThrowIfEqual(kind, ItemKind.None);

        return Change(() => _interop.SetKind(name, kind) > 0, changed => changed ? VaultEdit.Of(name) : null);
    }

    /// <summary>What the one entry with this name is left out of by its own marks.</summary>
    /// <param name="name">The entry.</param>
    /// <returns>Its marks, or null when no entry answers to that name.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public ItemExclusions? ReadExclusions(EntryName name)
    {
        ArgumentNullException.ThrowIfNull(name);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.ReadExclusions(name);
        }
    }

    /// <summary>
    /// Leaves an entry out of Security's password checks, or puts it back, as one edit with one history revision; KDBX 4.1's
    /// <c>QualityCheck</c>, which KeePassXC reads as leaving it out of its reports. Call <see cref="Save"/> to persist it.
    /// </summary>
    /// <param name="name">The entry.</param>
    /// <param name="leftOut">Whether to leave it out.</param>
    /// <returns><see langword="true"/> if the entry was found and changed.</returns>
    /// <remarks>An entry left out makes the file KDBX 4.1, which KeePassXC reads from 2.7.0.</remarks>
    /// <exception cref="VaultException">More than one entry answers to that name. Nothing is changed.</exception>
    public bool SetLeftOutOfChecks(EntryName name, bool leftOut)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(name);

        return Change(() => _interop.SetLeftOutOfChecks(name, leftOut) > 0, changed => changed ? VaultEdit.Of(name) : null);
    }

    /// <summary>
    /// Hides an entry from browser fill, or offers it again, as one edit with one history revision; KeePassXC's
    /// <c>BrowserHideEntry</c>, which its browser extension reads too. Call <see cref="Save"/> to persist it.
    /// </summary>
    /// <param name="name">The entry.</param>
    /// <param name="hidden">Whether to hide it.</param>
    /// <returns><see langword="true"/> if the entry was found and changed.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name. Nothing is changed.</exception>
    public bool SetHiddenFromBrowsers(EntryName name, bool hidden)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(name);

        return Change(() => _interop.SetHiddenFromBrowsers(name, hidden) > 0, changed => changed ? VaultEdit.Of(name) : null);
    }

    /// <summary>Fills in the KeePass placeholders a value of one item holds from that item's own fields, as this vault holds it now, saved or not.</summary>
    /// <param name="name">The item the value belongs to.</param>
    /// <param name="value">The value as the vault holds it.</param>
    /// <returns>
    /// The value as it leaves keypaste, or why it cannot leave; null when it holds a placeholder and no item
    /// answers to that name. A value holding none comes back as it is, any escape made braces, and nothing is read.
    /// </returns>
    /// <remarks>What is shown or edited stays the stored text; only what leaves is filled in.</remarks>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public PlaceholderFill? FillPlaceholders(EntryName name, string value) => FillValue(name, value, draftField: null);

    /// <summary>What one custom field gives as it leaves keypaste: <see cref="FillPlaceholders(EntryName, string)"/> of its stored text, which for a DATABASE_URL that follows the item's fields is the address written from them.</summary>
    /// <param name="name">The item.</param>
    /// <param name="field">The custom field's name, matched exactly.</param>
    /// <returns>The value, or why it cannot leave; null when there is no such item or field.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public PlaceholderFill? FillField(EntryName name, string field) => ReadField(name, field) is { } value ? FillValue(name, value, draftField: null, field) : null;

    /// <summary>A Database item's connection as its fields hold it, filled in, and the address written from it.</summary>
    /// <param name="name">The item.</param>
    /// <returns>The connection, or null where a field can't leave, and the address or why there is none; null when there is no such item.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public (DatabaseConnection? Connection, PlaceholderFill Address)? FillDatabase(EntryName name)
    {
        ArgumentNullException.ThrowIfNull(name);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.ReadPlaceholderFields(name, follow: true, null) is { } fields ? KeePassPlaceholders.Database(fields) : null;
        }
    }

    /// <summary>Fills a draft for Copy from the open item, refusing any path back to the field being edited.</summary>
    /// <param name="name">The saved item.</param>
    /// <param name="field">The field's name in the saved item, such as <c>Password</c> or <c>API_KEY</c>.</param>
    /// <param name="value">The whole draft, before filling in placeholders.</param>
    /// <returns>The filled value, a refusal or null if a referenced item could not be read.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public PlaceholderFill? FillDraftPlaceholders(EntryName name, string field, string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(field);
        return FillValue(name, value, field);
    }

    private PlaceholderFill? FillValue(EntryName name, string value, string? draftField, string? field = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(value);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            // The person's own copy, open or terminal read: a placeholder may fill in a reference's source.
            return Filled(value, () => _interop.ReadPlaceholderFields(name, follow: true, draftField), draftField, field);
        }
    }

    /// <summary><see cref="FillPlaceholders(EntryName, string)"/> for the password of one of the item's revisions, from that revision's own fields.</summary>
    /// <param name="name">The item the revision belongs to.</param>
    /// <param name="revision">The revision's position in <see cref="ReadHistory"/>'s order.</param>
    /// <param name="password">The revision's password, as a reading that named this position gave it.</param>
    /// <returns>
    /// The password as it leaves keypaste, or why it cannot leave; null when the item has no revision at that
    /// position or the one there no longer holds that password, judged under the lock its fields are read under,
    /// so an edit saved since the reading cannot fill it in from another revision's fields.
    /// </returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public PlaceholderFill? FillPlaceholders(EntryName name, int revision, string password)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(password);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.RevisionHoldsPassword(name, revision, password)
                ? Filled(password, () => _interop.ReadPlaceholderFields(name, revision))
                : null;
        }
    }

    /// <summary>Sets one or several custom fields of one entry as a single edit. Call <see cref="Save"/> to persist it.</summary>
    /// <param name="name">The entry.</param>
    /// <param name="writes">The fields to write, each named once.</param>
    /// <returns><see langword="true"/> if the entry was found and written.</returns>
    /// <remarks>
    /// The whole set makes one history revision, as KeePassXC's own edit does, and the edit names the
    /// entry. A new field is protected unless its write says otherwise; an existing one keeps
    /// its flag unless its write names one. Standard fields and the entry's other data are untouched.
    /// </remarks>
    /// <exception cref="VaultException">
    /// A name is not writable (<see cref="FieldNameRules.IsWritable"/>), two writes share a name, a
    /// write keeps the value of a field the entry does not have, or more than one entry answers to
    /// that name. Nothing is changed.
    /// </exception>
    public bool SetFields(EntryName name, IReadOnlyList<FieldWrite> writes)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(writes);

        if (writes.Count == 0)
        {
            throw new VaultException("No field was named.");
        }

        HashSet<string> named = new(StringComparer.Ordinal);

        foreach (FieldWrite write in writes)
        {
            if (!FieldNameRules.IsWritable(write.Name, out string error))
            {
                throw Refused(error);
            }

            if (!named.Add(write.Name))
            {
                throw new VaultException($"'{write.Name}' is named twice.");
            }
        }

        return Change(() => _interop.SetFields(name, writes) > 0, written => written ? VaultEdit.Of(name) : null);
    }

    /// <summary>Adds one custom field the entry does not have yet, as <see cref="SetFields"/> writes one. Call <see cref="Save"/> to persist it.</summary>
    /// <param name="name">The entry.</param>
    /// <param name="write">The new field.</param>
    /// <returns><see langword="true"/> if the entry was found and written.</returns>
    /// <remarks>Adding refuses a name the entry already has, where <see cref="SetFields"/> replaces its value: they are different acts a person asks for.</remarks>
    /// <exception cref="VaultException">The entry already has that field, or <see cref="SetFields"/> refuses the write. Nothing is changed.</exception>
    public bool AddField(EntryName name, FieldWrite write)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(write);

        if (Fields(name) is { } current && current.Any(field => string.Equals(field.Name, write.Name, StringComparison.Ordinal)))
        {
            throw new VaultException($"This item already has {EntryNameSanitizer.Sanitize(write.Name).Text}. Replace its value instead.");
        }

        return SetFields(name, [write]);
    }

    /// <summary>Whether an edit of this item now would leave what it holds today in its history, so a person can be told before a value goes for good.</summary>
    /// <param name="name">The item.</param>
    /// <returns>False when the vault's history limits would drop that revision at once, or the item is not there.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public bool KeepsNextRevision(EntryName name)
    {
        ArgumentNullException.ThrowIfNull(name);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _interop.KeepsNextRevision(name);
        }
    }

    /// <summary>An item's version as it is now, or null when the item is not there.</summary>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal HeldVersion? VersionOf(EntryName name, byte[] key)
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _interop.VersionOf(name, key);
        }
    }

    /// <summary>Whether the item is there and has that version neither as it is nor in its history.</summary>
    internal bool Lacks(HeldVersion version, byte[] key)
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _interop.Lacks(version, key);
        }
    }

    /// <summary>Whether the item is that version now.</summary>
    internal bool IsCurrent(HeldVersion version, byte[] key)
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _interop.IsCurrent(version, key);
        }
    }

    /// <summary>Where the item's history has that version, by <see cref="EntryRevision.Index"/>, or null when it doesn't.</summary>
    internal int? RevisionOf(HeldVersion version, byte[] key)
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _interop.RevisionOf(version, key);
        }
    }

    /// <summary>Removes one custom field as an edit with one history revision. Call <see cref="Save"/> to persist it.</summary>
    /// <param name="name">The entry.</param>
    /// <param name="field">The field's name, matched exactly.</param>
    /// <returns><see langword="true"/> if the field was there and was removed.</returns>
    /// <exception cref="VaultException">The name is not writable, or more than one entry answers to that name. Nothing is changed.</exception>
    public bool RemoveField(EntryName name, string field)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(field);

        if (!FieldNameRules.IsWritable(field, out string error))
        {
            throw Refused(error);
        }

        return Change(
            () =>
            {
                var item = _interop.EntryUuid(name);
                var removed = _interop.RemoveField(name, field) > 0;

                if (removed && item is not null)
                {
                    Projects.ProjectRecords.FollowFieldEdits(_interop.ReadProjectRecords(), item, [(field, null)], _interop.WriteProjectRecord);
                }

                return removed;
            },
            removed => removed ? VaultEdit.Of(name) : null);
    }

    /// <summary>Writes one edit of an item, its title, standard fields, custom fields and tags, as one revision. Call <see cref="Save"/> to persist it.</summary>
    /// <param name="name">The item.</param>
    /// <param name="edit">What changes.</param>
    /// <returns>What happened, and the item's name after it.</returns>
    /// <remarks>
    /// <para>
    /// The whole edit, a new title among it, is one history revision, as KeePassXC's own edit is, so restoring that
    /// revision undoes all of it. Every check happens before the one change, so a refusal leaves the open vault as it was.
    /// </para>
    /// <para>
    /// A field's names are refused as <see cref="SetFields"/> refuses them, a name a TOTP is read from is not renamed, and a
    /// new or renamed field may not take another's name in any case. The title is refused as <see cref="Relocate"/> refuses
    /// it, and each standard field keeps the protection flag it has.
    /// </para>
    /// </remarks>
    /// <exception cref="VaultException">
    /// A field name or a tag is refused, a field the edit names is no longer on the item, or more than one entry answers
    /// to that name. Nothing is changed.
    /// </exception>
    public ItemEditResult EditItem(EntryName name, ItemEdit edit)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(edit);

        RefuseFieldEdits(edit.Fields);

        foreach (string tag in edit.AddedTags)
        {
            if (!TagRules.IsValid(tag, out string error))
            {
                throw Refused(error);
            }
        }

        return Change(
            () =>
            {
                var item = _interop.EntryUuid(name);
                var result = _interop.EditItem(name, edit);
                List<(string From, string? To)> fields = [.. edit.Fields
                    .Where(field => field.From is { } from && !string.Equals(from, field.To, StringComparison.Ordinal))
                    .Select(field => (field.From!, field.To))];

                if (result.Outcome == ItemEditOutcome.Edited && item is not null && fields.Count > 0)
                {
                    Projects.ProjectRecords.FollowFieldEdits(_interop.ReadProjectRecords(), item, fields, _interop.WriteProjectRecord);
                    _interop.FollowMarks((result.Name ?? name) with { Uuid = item }, [.. fields.Where(field => field.To is not null).Select(field => (field.From, field.To!))]);
                }

                return result;
            },
            result => result.Outcome == ItemEditOutcome.Edited ? VaultEdit.Of(name, result.Name) : null);
    }

    private static void RefuseFieldEdits(IReadOnlyList<FieldEdit> fields)
    {
        HashSet<string> from = new(StringComparer.Ordinal);
        HashSet<string> to = new(StringComparer.Ordinal);

        foreach (FieldEdit field in fields)
        {
            if (field.From is null && field.To is null)
            {
                throw new VaultException("A field change names no field.");
            }

            foreach (string? named in (string?[])[field.From, field.To])
            {
                if (named is not null && !FieldNameRules.IsWritable(named, out string error))
                {
                    throw Refused(error);
                }
            }

            if (field.From is { } old && field.To is { } renamed && !string.Equals(old, renamed, StringComparison.Ordinal)
                && (CredentialFields.IsSourceField(old) || CredentialFields.IsSourceField(renamed)))
            {
                var shown = EntryNameSanitizer.Sanitize(CredentialFields.IsSourceField(old) ? old : renamed).Text;
                throw new VaultException($"{shown} is a field an item's one-time code is read from, and keypaste does not rename one.");
            }

            if ((field.From is not null && !from.Add(field.From)) || (field.To is not null && !to.Add(field.To)))
            {
                throw new VaultException($"'{field.To ?? field.From}' is named twice.");
            }
        }
    }

    /// <summary>The item's attachments by name and size, never by content.</summary>
    /// <param name="name">The entry.</param>
    /// <returns>Its attachments in ordinal order of name, or null when no entry answers to that name.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public IReadOnlyList<EntryAttachment>? Attachments(EntryName name)
    {
        ArgumentNullException.ThrowIfNull(name);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.ReadAttachments(name);
        }
    }

    /// <summary>Attaches content under a name the item has no attachment by, as an edit with one history revision. Call <see cref="Save"/> to persist it.</summary>
    /// <param name="name">The entry.</param>
    /// <param name="attachment">The new attachment's name, which <see cref="VaultNameRules.IsValidAttachmentName"/> must accept.</param>
    /// <param name="content">What it holds, read from its position to its end, at most <see cref="EntryAttachment.MaximumSize"/> bytes.</param>
    /// <param name="keptInHistory">Whether the item's history keeps the item as it was, false when the vault's history limits drop that revision.</param>
    /// <returns><see langword="true"/> if the entry was found and the attachment added.</returns>
    /// <remarks>
    /// The content is read into one buffer that is zeroed once KeePassLib holds its own copy, encrypted in memory, and reaches
    /// disk only inside the vault. The edit names the entry; its other attachments are kept as they are.
    /// </remarks>
    /// <exception cref="VaultException">
    /// The name is refused, the item already has an attachment by that name, the content is larger than the cap, or more
    /// than one entry answers to that name. Nothing is changed.
    /// </exception>
    /// <exception cref="IOException">The content could not be read. Nothing is changed.</exception>
    public bool AddAttachment(EntryName name, string attachment, Stream content, out bool keptInHistory)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(attachment);
        ArgumentNullException.ThrowIfNull(content);

        if (!VaultNameRules.IsValidAttachmentName(attachment, out string error))
        {
            throw Refused(error);
        }

        return Attach(name, attachment, content, replacing: false, out keptInHistory);
    }

    /// <summary>Creates an item holding one attachment and nothing else, in one change with no history item. Call <see cref="Save"/> to persist it.</summary>
    /// <param name="name">The new item, created where its path puts it, with any group it names that does not exist yet.</param>
    /// <param name="attachment">The attachment's name, which <see cref="VaultNameRules.IsValidAttachmentName"/> must accept.</param>
    /// <param name="content">What it holds, read from its position to its end, at most <see cref="EntryAttachment.MaximumSize"/> bytes.</param>
    /// <exception cref="VaultException">
    /// The item's name is refused as <see cref="IsCreatable"/> refuses it or an item in that group has it, the attachment's name is refused, or
    /// the content is larger than the cap. Nothing is changed.
    /// </exception>
    /// <exception cref="IOException">The content could not be read. Nothing is changed.</exception>
    public void CreateEntryWithAttachment(EntryName name, string attachment, Stream content)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(attachment);
        ArgumentNullException.ThrowIfNull(content);

        if (!IsCreatable(name, out string error) || !VaultNameRules.IsValidAttachmentName(attachment, out error))
        {
            throw new VaultException(error);
        }

        _ = Attach(name, attachment, content, replacing: false, out _, creating: true);
    }

    /// <summary>Replaces what one attachment holds, keeping its name, as <see cref="AddAttachment"/> adds one. Call <see cref="Save"/> to persist it.</summary>
    /// <param name="name">The entry.</param>
    /// <param name="attachment">The attachment's name, matched exactly.</param>
    /// <param name="content">What it holds now, read from its position to its end, at most <see cref="EntryAttachment.MaximumSize"/> bytes.</param>
    /// <param name="keptInHistory">Whether the item's history keeps the item as it was, what the attachment held included.</param>
    /// <returns><see langword="true"/> if the entry was found and had that attachment.</returns>
    /// <exception cref="VaultException">The content is larger than the cap, or more than one entry answers to that name. Nothing is changed.</exception>
    /// <exception cref="IOException">The content could not be read. Nothing is changed.</exception>
    public bool ReplaceAttachment(EntryName name, string attachment, Stream content, out bool keptInHistory)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(attachment);
        ArgumentNullException.ThrowIfNull(content);

        return Attach(name, attachment, content, replacing: true, out keptInHistory);
    }

    /// <summary>Removes one attachment as an edit with one history revision. Call <see cref="Save"/> to persist it.</summary>
    /// <param name="name">The entry.</param>
    /// <param name="attachment">The attachment's name, matched exactly.</param>
    /// <param name="keptInHistory">Whether the item's history keeps the item as it was, the attachment included.</param>
    /// <returns><see langword="true"/> if the entry was found and had that attachment.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name. Nothing is changed.</exception>
    public bool RemoveAttachment(EntryName name, string attachment, out bool keptInHistory)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(attachment);

        bool kept = false;
        bool removed = Change(() => _interop.RemoveAttachment(name, attachment, out kept) > 0, done => done ? VaultEdit.Of(name) : null);
        keptInHistory = kept;
        return removed;
    }

    /// <summary>One attachment's bytes as this vault holds it, for a release a person or a rule allowed; null when the item holds none of that name.</summary>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal byte[]? ReadAttachment(EntryName name, string attachment)
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _interop.ReadAttachment(name, attachment);
        }
    }

    /// <summary>Writes one attachment's bytes once to a new file where the person chose, readable by its owner alone outside Windows.</summary>
    /// <param name="name">The entry.</param>
    /// <param name="attachment">The attachment's name, matched exactly.</param>
    /// <param name="destination">Where it goes. Its directory must exist, and nothing may be at the path.</param>
    /// <param name="failure">What the filesystem said, when the outcome is <see cref="AttachmentSaveOutcome.Failed"/>; empty otherwise.</param>
    /// <returns>What happened.</returns>
    /// <remarks>
    /// docs/security-model.md law 4's exception for an attachment the person asks keypaste to save, written as
    /// <see cref="VaultKeyfile.Create"/> writes a key file: staged beside the path and moved into place without replacing
    /// anything, so a file that arrives meanwhile is kept and the stage is deleted. The bytes are this vault's as it holds
    /// them, saved or not, and the copy they are read into is zeroed.
    /// </remarks>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public AttachmentSaveOutcome SaveAttachment(EntryName name, string attachment, string destination, out string failure)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(attachment);
        ArgumentException.ThrowIfNullOrEmpty(destination);

        failure = string.Empty;
        var full = System.IO.Path.GetFullPath(destination);

        if (File.Exists(full) || Directory.Exists(full))
        {
            return AttachmentSaveOutcome.PathAlreadyExists;
        }

        byte[]? content;

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            content = _interop.ReadAttachment(name, attachment);
        }

        if (content is null)
        {
            return AttachmentSaveOutcome.NotFound;
        }

        try
        {
            using var staged = AtomicFile.Stage(full, content, AtomicFile.OwnerOnly);
            staged.CommitWithoutReplacing();
            return AttachmentSaveOutcome.Saved;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (File.Exists(full) || Directory.Exists(full))
            {
                return AttachmentSaveOutcome.PathAlreadyExists;
            }

            failure = ex.Message;
            return AttachmentSaveOutcome.Failed;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(content);
        }
    }

    /// <summary>Writes a Certificate field's value once to a new file where the person chose, as <see cref="SaveAttachment"/> writes an attachment.</summary>
    /// <param name="name">The entry.</param>
    /// <param name="field">The custom field's name, matched exactly; it must be typed <see cref="FieldType.Certificate"/>.</param>
    /// <param name="destination">Where it goes. Its directory must exist, and nothing may be at the path.</param>
    /// <param name="failure">What the filesystem said, when the outcome is <see cref="CertificateSaveOutcome.Failed"/>; empty otherwise.</param>
    /// <returns>What happened; <see cref="CertificateSaveOutcome.NotFound"/> for a field of any other type, so no secret is written this way.</returns>
    /// <remarks>
    /// Only its certificates are written, each as its own PEM block: a private key pasted into the same field as a bundle, or anything else
    /// beside them, never reaches the disk (docs/security-model.md law 4); a certificate's own key belongs in a Private key field.
    /// </remarks>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public CertificateSaveOutcome SaveCertificate(EntryName name, string field, string destination, out string failure)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(field);
        ArgumentException.ThrowIfNullOrEmpty(destination);

        failure = string.Empty;
        var full = System.IO.Path.GetFullPath(destination);

        if (File.Exists(full) || Directory.Exists(full))
        {
            return CertificateSaveOutcome.PathAlreadyExists;
        }

        string? value;

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            value = _interop.ReadFields(name)?.Any(each => each.Name == field && each.Type == FieldType.Certificate) == true ? _interop.ReadCustomField(name, field) : null;
        }

        // The certificates alone: a bundle's private key, or anything else pasted beside them, stays in the vault.
        if (FieldFacts.CertificatesOnly(value) is not { } certificates)
        {
            return CertificateSaveOutcome.NotFound;
        }

        try
        {
            using var staged = AtomicFile.Stage(full, Encoding.UTF8.GetBytes(certificates), AtomicFile.OwnerOnly);
            staged.CommitWithoutReplacing();
            return CertificateSaveOutcome.Saved;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (File.Exists(full) || Directory.Exists(full))
            {
                return CertificateSaveOutcome.PathAlreadyExists;
            }

            failure = ex.Message;
            return CertificateSaveOutcome.Failed;
        }
    }

    /// <summary>The names of the item's other fields whose value holds a <c>{S:…}</c> naming this one, which a rename would leave naming nothing.</summary>
    /// <param name="name">The entry.</param>
    /// <param name="field">The field's name, matched exactly.</param>
    /// <returns>The fields' names in ordinal order, or null when no entry answers to that name.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal IReadOnlyList<string>? FieldsNaming(EntryName name, string field)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(field);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.FieldsNaming(name, field);
        }
    }

    /// <summary>
    /// For each variable of the item, or of one of its revisions, whose value holds a KeePass placeholder, what fills in
    /// from the item when it leaves or the first placeholder that refuses it, by keyword and never by value.
    /// </summary>
    /// <param name="name">The entry.</param>
    /// <param name="revision">A position in <see cref="ReadHistory"/>'s order to judge that revision's variables, or null for the item's own.</param>
    /// <returns>Each such variable in ordinal order of name, or null when there is no such entry or revision.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal IReadOnlyList<KeyValuePair<string, PlantedPlaceholders>>? PlaceholdersHeld(EntryName name, int? revision = null)
    {
        ArgumentNullException.ThrowIfNull(name);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.ReadPlantedPlaceholders(name, revision, EnvConvention.IsEnvNamedField);
        }
    }

    /// <summary>Moves keys found in notes into protected fields. Call <see cref="Save"/> to persist it.</summary>
    /// <param name="check">The check that found them, while it is still undisposed.</param>
    /// <param name="findings">The findings to move, from <paramref name="check"/>.</param>
    /// <returns>What was moved, or why nothing was.</returns>
    /// <remarks>
    /// <para>
    /// Each entry changes as one edit with one history revision: every value becomes a
    /// protected field named by its key, and exactly its line leaves the notes. A field that already
    /// holds the same value keeps its flag and is not written, and its line still leaves. The
    /// previous notes stay in the entry's history.
    /// </para>
    /// <para>
    /// The selection is all or nothing. It is refused, with nothing changed, when an entry has gone,
    /// its notes changed since the check, a field holds a different value, or its notes set a field
    /// twice.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentException">A finding came from another check.</exception>
    /// <exception cref="VaultException">More than one entry answers to an entry's name. Nothing is changed.</exception>
    public NoteKeyMove MoveNoteKeys(NoteKeyCheck check, IReadOnlyList<NoteKeyFinding> findings) => MoveNoteKeysTagging(check, findings, tag: null);

    /// <summary>Moves keys found in notes into protected fields, as <see cref="MoveNoteKeys"/> does, and puts each item they leave into one stage of a project in the same revision. Call <see cref="Save"/> to persist it.</summary>
    /// <param name="check">The check that found them, while it is still undisposed.</param>
    /// <param name="findings">The findings to move, from <paramref name="check"/>.</param>
    /// <param name="project">The project.</param>
    /// <param name="environment">The stage.</param>
    /// <returns>What was moved, or why nothing was.</returns>
    /// <remarks>The item gains the stage's project tag (<see cref="ProjectTag.TryFor"/>), so its fields become the stage's variables; one already carrying it keeps it once.</remarks>
    /// <exception cref="ArgumentException">A finding came from another check.</exception>
    /// <exception cref="VaultException">The project or stage name is refused, or more than one entry answers to an entry's name. Nothing is changed.</exception>
    public NoteKeyMove MoveNoteKeysInto(NoteKeyCheck check, IReadOnlyList<NoteKeyFinding> findings, string project, string environment)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(environment);

        if (!ProjectTag.TryFor(project, environment, out var tag, out var error))
        {
            throw Refused(error);
        }

        return MoveNoteKeysTagging(check, findings, tag);
    }

    private NoteKeyMove MoveNoteKeysTagging(NoteKeyCheck check, IReadOnlyList<NoteKeyFinding> findings, string? tag)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(check);
        ArgumentNullException.ThrowIfNull(findings);

        if (findings.Any(finding => !ReferenceEquals(finding.Check, check)))
        {
            throw new ArgumentException("Every finding must come from the check given.", nameof(findings));
        }

        return Change(
            () =>
            {
                List<NoteKeyRefusal> refusals = [];
                List<(EntryName Entry, List<FieldWrite> Writes, string Notes)> planned = [];

                foreach (var entry in findings.GroupBy(finding => (finding.EntryUuid, finding.Entry)))
                {
                    var name = entry.Key.Entry;

                    if (PlanNoteMove(check, name, [.. entry], refusals) is { } plan)
                    {
                        planned.Add((name, plan.Writes, plan.Notes));
                    }
                }

                if (refusals.Count > 0 || planned.Count == 0)
                {
                    return new NoteKeyMove(false, [], refusals);
                }

                foreach (var (entry, writes, notes) in planned)
                {
                    _interop.MoveToFields(entry, writes, notes, tag);
                }

                return new NoteKeyMove(true, [.. planned.Select(plan => plan.Entry)], []);
            },
            move => move.Moved ? VaultEdit.Of(move.Entries) : null);
    }

    /// <summary>The one entry's own tags, never its group's.</summary>
    /// <param name="name">The entry.</param>
    /// <returns>Its tags as KeePass normalizes them, or null when no entry answers to that name.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public IReadOnlyList<string>? Tags(EntryName name)
    {
        ArgumentNullException.ThrowIfNull(name);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.ReadTags(name);
        }
    }

    /// <summary>One item as the project variable of its own it is, as <see cref="ReadItems"/> judges it.</summary>
    /// <param name="name">The item.</param>
    /// <returns>The variable, or null for any other item or when no item answers to the name.</returns>
    /// <exception cref="VaultException">More than one item answers to that name.</exception>
    public VariableItem? ReadVariableItem(EntryName name)
    {
        ArgumentNullException.ThrowIfNull(name);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.ReadVariableItem(name);
        }
    }

    /// <summary>Every entry outside the recycle bin that carries a tag of its own, with those tags.</summary>
    /// <returns>Each such entry depth-first; two entries sharing a name are both listed.</returns>
    public IReadOnlyList<EntryTags> ReadTags() => InTurns(_interop.ReadTags);

    /// <summary>Adds one tag to an entry as an edit with one history revision. Call <see cref="Save"/> to persist it.</summary>
    /// <param name="name">The entry.</param>
    /// <param name="tag">The tag, matched ordinally, so <c>Prod</c> and <c>prod</c> are two tags.</param>
    /// <returns><see langword="true"/> if the entry was found and did not already carry the tag.</returns>
    /// <exception cref="VaultException">The tag is refused (<see cref="TagRules.IsValid"/>), or more than one entry answers to that name. Nothing is changed.</exception>
    public bool AddTag(EntryName name, string tag)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(tag);

        if (!TagRules.IsValid(tag, out string error))
        {
            throw Refused(error);
        }

        return Change(() => _interop.AddTag(name, tag) > 0, added => added ? VaultEdit.Of(name) : null);
    }

    /// <summary>Removes tags from an entry as one edit with one history revision. Call <see cref="Save"/> to persist it.</summary>
    /// <param name="name">The entry.</param>
    /// <param name="tags">The tags, each matched ordinally; one the entry does not carry is skipped.</param>
    /// <returns><see langword="true"/> if the entry was found and carried at least one of them.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name. Nothing is changed.</exception>
    public bool RemoveTags(EntryName name, IReadOnlyList<string> tags)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(tags);

        return Change(() => _interop.RemoveTags(name, tags) > 0, removed => removed ? VaultEdit.Of(name) : null);
    }

    /// <summary>The earlier states KeePass history keeps for the one entry with this name, newest
    /// first.</summary>
    /// <remarks>
    /// <para>
    /// Ordered by each revision's modification time, and by its position in the file where a KDBX
    /// timestamp's one-second resolution makes two of them equal.
    /// </para>
    /// <para>
    /// <b>An empty list and <see langword="null"/> are different answers.</b> Empty means the entry
    /// is there and has never been changed; null means no entry answers to that name. A caller that
    /// collapses the two — <c>?.Count ?? 0</c> — tells somebody their history is empty when their
    /// entry is gone.
    /// </para>
    /// </remarks>
    /// <returns>The revisions, or <see langword="null"/> when the vault holds no such entry.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public IReadOnlyList<EntryRevision>? ReadHistory(EntryName name)
    {
        ArgumentNullException.ThrowIfNull(name);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.ReadHistory(name);
        }
    }

    /// <summary>What a custom field held in one of an entry's revisions.</summary>
    /// <param name="name">The entry.</param>
    /// <param name="index">The revision, in <see cref="ReadHistory"/>'s order.</param>
    /// <param name="field">The field.</param>
    /// <returns>The value, or null when there is no such entry, revision or field.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public string? ReadRevisionField(EntryName name, int index, string field)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(field);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.ReadRevisionField(name, index, field);
        }
    }

    /// <summary>What was changed to make each of an item's versions, by name and never by value: the current one first, then each of <see cref="ReadHistory"/>'s in its order.</summary>
    /// <param name="name">The item.</param>
    /// <returns>The versions, or null when the vault holds no such item.</returns>
    /// <remarks>
    /// The comparison reads each pair of values, clears its copies and keeps only whether they are the same. It says nothing of who made a
    /// version, which the file doesn't hold.
    /// </remarks>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public IReadOnlyList<ItemVersion>? ReadVersions(EntryName name)
    {
        ArgumentNullException.ThrowIfNull(name);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.ReadVersions(name);
        }
    }

    /// <summary>Makes the revision at <paramref name="index"/> in <see cref="ReadHistory"/>'s order
    /// the entry's current values. Call <see cref="Save"/> to persist it.</summary>
    /// <remarks>
    /// The value it replaces becomes a history item rather than being lost,
    /// and the entry keeps its UUID, so a restore is an edit like any other: one more revision, not
    /// a new entry. The entry's modification time becomes the moment of the restore.
    /// <paramref name="index"/> is only meaningful against a reading of this same vault taken since
    /// its last change. The entry becomes the revision whole, its tags included, so a front end asks
    /// first what <see cref="ProjectTagChange.Restoring"/> says whenever the revision's project tags differ.
    /// </remarks>
    /// <returns>
    /// <see langword="true"/> if an entry was restored. Restoring nothing is not an error here; the
    /// caller decides whether it is one.
    /// </returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The entry exists and has no revision at <paramref name="index"/>. Nothing is changed.
    /// </exception>
    public bool RestoreRevision(EntryName name, int index)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(name);

        return Change(() => _interop.RestoreRevision(name, index) > 0, restored => restored ? VaultEdit.Of(name) : null);
    }

    /// <summary>One field of an item as it is now, read before and after a change for <see cref="PutBackField"/> to undo it; it holds no value.</summary>
    /// <param name="name">The item.</param>
    /// <param name="field">The field's name, such as <c>URL</c> or <c>API_KEY</c>, whether or not the item has it.</param>
    /// <returns>The field's state, or null when the vault holds no such item.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public FieldState? ReadFieldState(EntryName name, string field)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentException.ThrowIfNullOrEmpty(field);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.ReadFieldState(name, field);
        }
    }

    /// <summary>Undoes a change of one field: puts it back as the change found it, from the revision the change kept, as one edit. Call <see cref="Save"/> to persist it.</summary>
    /// <remarks>
    /// The rest of the item stays as it is now, with whatever another program saved in it since, where <see cref="RestoreRevision"/> makes the
    /// whole item what it was. The value it replaces stays in the item's history.
    /// </remarks>
    /// <param name="name">The item.</param>
    /// <param name="found">The field as it was before the change.</param>
    /// <param name="left">The field as it was after the change.</param>
    /// <returns>Whether the field was put back; false, with nothing changed, when it is no longer as the change left it or no revision still holds it as it was.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public bool PutBackField(EntryName name, FieldState found, FieldState left)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(found);
        ArgumentNullException.ThrowIfNull(left);

        return Change(
            () =>
            {
                var done = _interop.PutBackField(name, found, left) > 0;

                if (done && found.Variables.Count > 0 && _interop.EntryUuid(name) is { } item)
                {
                    Projects.ProjectRecords.FollowFieldBack(_interop.ReadProjectRecords(), item, found.Field, found.Variables, _interop.WriteProjectRecord);
                }

                return done;
            },
            done => done ? VaultEdit.Of(name) : null);
    }

    /// <inheritdoc cref="KeePassInterop.FindItems"/>
    internal KeePassInterop.ItemsFound FindItems(string project, IReadOnlySet<string> others)
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _interop.FindItems(project, others);
        }
    }

    /// <inheritdoc cref="KeePassInterop.EditedSince"/>
    internal IReadOnlyList<KeePassInterop.EditedItem> EditedSince(KeePassInterop.ItemsFound found, out EntryName? beyond)
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _interop.EditedSince(found, out beyond);
        }
    }

    /// <inheritdoc cref="KeePassInterop.Retyped"/>
    internal IReadOnlyList<KeePassInterop.EditedItem> Retyped(IReadOnlyList<KeePassInterop.EditedItem> edited)
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _interop.Retyped(edited);
        }
    }

    /// <inheritdoc cref="KeePassInterop.ChangedSince"/>
    internal KeePassInterop.EditedItem? ChangedSince(IReadOnlyList<KeePassInterop.EditedItem> edited)
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _interop.ChangedSince(edited);
        }
    }

    /// <inheritdoc cref="KeePassInterop.TakeBack"/>
    internal void TakeBack(IReadOnlyList<KeePassInterop.EditedItem> edited) =>
        Change(() => _interop.TakeBack(edited), VaultEdit.Of(edited.Select(item => item.Name)));

    /// <summary>Every entry in the vault outside keypaste's own groups, depth-first from the root group.</summary>
    /// <param name="includeReserved">Whether entries in <see cref="ReservedGroups"/> are read too, for keypaste's own record stores.</param>
    public IReadOnlyList<VaultEntry> ReadEntries(bool includeReserved = false)
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var entries = _interop.ReadEntries();

            return includeReserved ? entries : [.. entries.Where(entry => !ReservedGroups.IsReserved(entry.GroupPath))];
        }
    }

    /// <summary>The name of every entry <see cref="ReadEntries"/> returns, each with its UUID, in its order; no value is read.</summary>
    internal IReadOnlyList<EntryName> ReadNames()
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return [.. _interop.ReadNames().Where(name => !ReservedGroups.IsReserved(name.GroupPath))];
        }
    }

    /// <summary>Every item outside the recycle bin and keypaste's own groups as a list shows it, depth-first from the root group, from one reading of the vault; no password or note is read, and no custom field's value is given.</summary>
    /// <param name="seesTypes">Whether this computer also records each field's type as it goes, so a looser one written elsewhere later keeps the stricter rule. That reads the value of a field with no type to guess one.</param>
    /// <returns>The items.</returns>
    public IReadOnlyList<ListedItem> ReadItems(bool seesTypes = false) => InTurns(goesOn => _interop.ReadItems(seesTypes, goesOn));

    /// <summary>How many entries each group outside the recycle bin holds itself, by its path; groups that share a path count as one. No entry is read.</summary>
    internal IReadOnlyDictionary<string, int> CountGroups()
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.CountGroups();
        }
    }

    /// <summary>The certificate an item is the item of, or null for any other item.</summary>
    /// <remarks>An item is a certificate's when it holds one in a Certificate field, no password, and is of no kind or a note with nothing written in it. Nothing marks it as one in the file.</remarks>
    /// <param name="name">The item.</param>
    /// <returns>The certificate that expires first among its fields, and its field.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public CertificateItem? ReadCertificateItem(EntryName name)
    {
        ArgumentNullException.ThrowIfNull(name);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.ReadCertificateItem(name);
        }
    }

    /// <summary>
    /// Counts a person's own copy of one of an item's values: its last access time becomes <paramref name="at"/> and its usage count one more,
    /// with no modification time or history version, since nothing in it changed. The next save writes it; nothing is saved here.
    /// </summary>
    /// <param name="name">The item.</param>
    /// <param name="at">When the copy was made.</param>
    /// <returns>Whether there was such an item.</returns>
    /// <exception cref="VaultException">More than one item answers to that name.</exception>
    /// <remarks>Not an edit: <see cref="Edited"/> is not raised and the vault still holds what its file holds for every read that serves another process.</remarks>
    public bool CountUse(EntryName name, DateTimeOffset at)
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (!_interop.CountUse(name, at))
            {
                return false;
            }

            _usesCounted++;
            return true;
        }
    }

    /// <summary>Whether a use <see cref="CountUse"/> counted is not yet in the file.</summary>
    public bool UsesPending
    {
        get
        {
            lock (_state)
            {
                return _usesCounted != _usesSaved;
            }
        }
    }

    /// <summary>Saves the uses <see cref="CountUse"/> counted, when they are all the save would change.</summary>
    /// <returns>
    /// Whether it saved; false when no use is pending, a change no save wrote is, the file is gone from its path, or the save would
    /// convert an older format, leave out another program's data or change the key derivation, none of which a use is worth.
    /// </returns>
    /// <exception cref="VaultChangedOnDiskException">Something else wrote the file, so saving would need a merge; nothing was written.</exception>
    public bool SaveUses()
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_usesCounted == _usesSaved || _pending || _holdsForeignData || _isOldFormat || _keyDerivationChanged)
            {
                return false;
            }
        }

        // A missing file reads as unchanged, and the save would write a new one where it was. Uses are not worth a refusal on a read-only one.
        if (!File.Exists(Path) || WriteBlock is not null)
        {
            return false;
        }

        Save();
        return true;
    }

    /// <summary>
    /// Applies an edit and saves it with the uses pending, only when nothing else unsaved would go with it, as a lock's save on a thread of
    /// its own does; otherwise nothing is applied or saved.
    /// </summary>
    /// <param name="edit">The edit, such as a record of keypaste's own; it says whether it changed anything.</param>
    /// <returns>Whether it saved.</returns>
    internal bool SaveOnly(Func<Vault, bool> edit)
    {
        ArgumentNullException.ThrowIfNull(edit);

        if (WriteBlock is not null)
        {
            return false;
        }

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_pending || _holdsForeignData || _isOldFormat || _keyDerivationChanged || !File.Exists(Path))
            {
                return false;
            }

            if (!edit(this) && _usesCounted == _usesSaved)
            {
                return false;
            }
        }

        Save();
        return true;
    }

    /// <summary>The websites items outside the recycle bin and keypaste's own groups have an icon asked for (<see cref="Web.IconSite.Of"/>); no field but the web address is read.</summary>
    internal IReadOnlySet<string> ReadIconSites()
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.ReadIconSites();
        }
    }

    /// <summary>Each distinct username an entry outside the recycle bin and keypaste's own groups holds, with how many entries hold it, for a username box to suggest; no other field is read.</summary>
    public IReadOnlyDictionary<string, int> ReadUsernameUses()
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.ReadUsernameUses();
        }
    }

    /// <summary>Every entry, keypaste's own records included, but only while this vault holds exactly what its file holds.</summary>
    /// <param name="entries">The entries when the answer is <see cref="SavedRead.Current"/>, otherwise null.</param>
    /// <returns>Whether the vault matches its file, and if not, why.</returns>
    /// <remarks>
    /// <para>
    /// What another process is served from. A change made here and not yet saved, a write in
    /// progress, and a file somebody else has written since this vault last read or wrote it are each
    /// refused rather than answered from memory. The check and the read happen under the lock every
    /// change takes, so neither can see a change half made.
    /// </para>
    /// <para>
    /// The comparison is with the file's whole digest, for the reason <see cref="SourceSnapshot.Digest"/>
    /// gives. A file that cannot be read is <see cref="SavedRead.Unreadable"/>, not current.
    /// </para>
    /// </remarks>
    public SavedRead ReadSaved(out IReadOnlyList<VaultEntry>? entries) => ReadSaved(out entries, out _);

    /// <summary><see cref="ReadSaved(out IReadOnlyList{VaultEntry}?)"/>, with every group path read from the same state.</summary>
    /// <param name="entries">The entries when the answer is <see cref="SavedRead.Current"/>, otherwise null.</param>
    /// <param name="groupPaths">Every group path, keypaste's own included, under the same condition.</param>
    /// <returns>Whether the vault matches its file, and if not, why.</returns>
    public SavedRead ReadSaved(out IReadOnlyList<VaultEntry>? entries, out IReadOnlyList<string>? groupPaths)
    {
        entries = null;
        groupPaths = null;

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var read = Compare();
            if (read != SavedRead.Current)
            {
                return read;
            }

            entries = _interop.ReadEntries();
            groupPaths = _interop.ReadGroupPaths();
            return SavedRead.Current;
        }
    }

    /// <summary>
    /// <see cref="ReadEntriesIn"/>, but only while this vault holds exactly what its file holds, the file compared and the
    /// group read under one lock.
    /// </summary>
    /// <param name="groupPath">The reserved group, matched as <see cref="VaultEntry.GroupPath"/> joins it.</param>
    /// <param name="entries">Its entries in traversal order when the answer is <see cref="SavedRead.Current"/>, otherwise null.</param>
    /// <param name="tombstoned">Under the same condition, the name of each of those entries whose UUID the vault also holds a tombstone for.</param>
    /// <returns>Whether the vault matches its file, and if not, why.</returns>
    /// <exception cref="ArgumentException"><paramref name="groupPath"/> is not reserved.</exception>
    internal SavedRead ReadSavedIn(string groupPath, out IReadOnlyList<VaultEntry>? entries, out IReadOnlySet<EntryName>? tombstoned)
    {
        Reserved(groupPath);

        entries = null;
        tombstoned = null;

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var read = Compare();
            if (read != SavedRead.Current)
            {
                return read;
            }

            entries = _interop.ReadEntriesIn(groupPath, out var found);
            tombstoned = found;
            return SavedRead.Current;
        }
    }

    /// <summary>
    /// Each entry <see cref="ReadEntries"/> returns from one of keypaste's own groups, as this vault holds it now, saved or not,
    /// and the name of each of them whose UUID the vault also holds a tombstone for; no other entry's value is read.
    /// </summary>
    /// <param name="groupPath">The reserved group, matched as <see cref="VaultEntry.GroupPath"/> joins it.</param>
    /// <param name="tombstoned">The name of each entry returned whose UUID the vault also holds a tombstone for.</param>
    /// <returns>The entries in traversal order.</returns>
    /// <exception cref="ArgumentException"><paramref name="groupPath"/> is not reserved.</exception>
    /// <remarks>KeePassXC's default merge applies no deletion, so a file it merged can hold an object beside its own tombstone.</remarks>
    internal IReadOnlyList<VaultEntry> ReadEntriesIn(string groupPath, out IReadOnlySet<EntryName> tombstoned)
    {
        Reserved(groupPath);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.ReadEntriesIn(groupPath, out tombstoned);
        }
    }

    /// <summary>Every live entry as a listing names it, but only while this vault holds exactly what its file holds; no value is read.</summary>
    /// <param name="listing">The entries when the answer is <see cref="SavedRead.Current"/>, otherwise null.</param>
    /// <returns>Whether the vault matches its file, and if not, why, as <see cref="ReadSaved(out IReadOnlyList{VaultEntry}?)"/> judges it.</returns>
    public SavedRead ReadSavedListing(out IReadOnlyList<ListedEntry>? listing)
    {
        listing = null;

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var read = Compare();
            if (read != SavedRead.Current)
            {
                return read;
            }

            listing = _interop.ReadListing();
            return SavedRead.Current;
        }
    }

    /// <summary>The items each live item references, by UUID, by name or by a text that could find them, by the referencing item's own UUID; no value leaves the read.</summary>
    internal IReadOnlyDictionary<string, IReadOnlyList<string>> ReadReferences()
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _interop.ReadReferences();
        }
    }

    /// <summary>Every live entry outside keypaste's own groups as a search names it, but only while this vault holds exactly what its file holds.</summary>
    /// <param name="shows">Whether a field's value may be read into it, by the item and the field's name: a username, a host and a reference are; no other value is read.</param>
    /// <param name="index">The entries when the answer is <see cref="SavedRead.Current"/>, otherwise null.</param>
    /// <returns>Whether the vault matches its file, and if not, why, as <see cref="ReadSaved(out IReadOnlyList{VaultEntry}?)"/> judges it.</returns>
    public SavedRead ReadSavedIndex(Func<EntryName, string, bool> shows, out IReadOnlyList<IndexedEntry>? index)
    {
        ArgumentNullException.ThrowIfNull(shows);

        index = null;

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var read = Compare();
            if (read != SavedRead.Current)
            {
                return read;
            }

            index = _interop.ReadIndex(shows);
            return SavedRead.Current;
        }
    }

    /// <summary>One custom field's value, but only while this vault holds exactly what its file holds.</summary>
    /// <param name="name">The entry.</param>
    /// <param name="field">The custom field's name, matched exactly.</param>
    /// <param name="value">The value when the answer is <see cref="SavedRead.Current"/> and the field exists, otherwise null.</param>
    /// <returns>Whether the vault matches its file, and if not, why, as <see cref="ReadSaved(out IReadOnlyList{VaultEntry}?)"/> judges it.</returns>
    /// <exception cref="ArgumentException"><paramref name="field"/> is a standard field.</exception>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public SavedRead ReadSavedField(EntryName name, string field, out string? value)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(field);

        value = null;

        if (FieldNameRules.IsStandard(field))
        {
            throw new ArgumentException($"'{field}' is a standard field, not a custom one.", nameof(field));
        }

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var read = Compare();
            if (read != SavedRead.Current)
            {
                return read;
            }

            value = _interop.ReadCustomField(name, field);
            return SavedRead.Current;
        }
    }

    /// <summary>
    /// The items a request may mean, keypaste's own records included, and the one field it asks for when exactly one item matches, but only
    /// while this vault holds exactly what its file holds. The file is compared, the items found and the field read under one lock; no other item's value is read.
    /// </summary>
    /// <param name="matches">Whether the request means the item with this name, which carries its UUID.</param>
    /// <param name="field">The field as a request names it, such as <c>password</c> or a custom field's name, or null to read none.</param>
    /// <param name="items">The items when the answer is <see cref="SavedRead.Current"/>, in the vault's order, otherwise null.</param>
    /// <param name="value">The field's stored value when it was read and the item has it, otherwise null.</param>
    /// <param name="type">The type a custom field keeps when it was read, or null when it keeps none.</param>
    /// <returns>Whether the vault matches its file, and if not, why, as <see cref="ReadSaved(out IReadOnlyList{VaultEntry}?)"/> judges it.</returns>
    internal SavedRead ReadSavedRequest(Func<EntryName, bool> matches, string? field, out IReadOnlyList<EntryName>? items, out string? value, out FieldType? type)
    {
        ArgumentNullException.ThrowIfNull(matches);

        items = null;
        value = null;
        type = null;

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var read = Compare();
            if (read != SavedRead.Current)
            {
                return read;
            }

            items = [.. _interop.ReadNames().Where(matches)];

            if (field is not null && items is [var only])
            {
                value = _interop.ReadRequestedField(only, field);
                type = FieldNameRules.IsStandard(field) ? null : _interop.ReadFields(only)?.FirstOrDefault(held => string.Equals(held.Name, field, StringComparison.Ordinal))?.Type;
            }

            return SavedRead.Current;
        }
    }

    /// <summary><see cref="ReadTotp"/>, but only while this vault holds exactly what its file holds.</summary>
    /// <param name="name">The entry.</param>
    /// <param name="spec">
    /// When the answer is <see cref="SavedRead.Current"/>, the item's TOTP, which the caller disposes; null when there is no
    /// such entry, it has none, or <paramref name="refusal"/> says why it cannot be computed, and whenever the answer is not.
    /// </param>
    /// <param name="refusal">Why the item's TOTP cannot be computed, naming a field and never a value; null otherwise.</param>
    /// <returns>Whether the vault matches its file, and if not, why, as <see cref="ReadSaved(out IReadOnlyList{VaultEntry}?)"/> judges it.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal SavedRead ReadSavedTotp(EntryName name, out TotpSpec? spec, out string? refusal)
    {
        ArgumentNullException.ThrowIfNull(name);

        spec = null;
        refusal = null;

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var read = Compare();
            if (read != SavedRead.Current)
            {
                return read;
            }

            spec = _interop.ReadCustomFields(name, CredentialFields.IsSourceField) is { } fields
                ? TotpSpec.Read(fields, out refusal)
                : null;
            return SavedRead.Current;
        }
    }

    /// <summary><see cref="FillPlaceholders(EntryName, string)"/>, but only while this vault holds exactly what its file holds.</summary>
    /// <param name="name">The item the value belongs to.</param>
    /// <param name="field">The field it is stored in, or null for a value of no field.</param>
    /// <param name="value">The value as the vault holds it.</param>
    /// <param name="fill">
    /// When the answer is <see cref="SavedRead.Current"/>, the value as it leaves keypaste or why it cannot leave,
    /// or null when it holds a placeholder and no item answers to that name; otherwise null.
    /// </param>
    /// <returns>Whether the vault matches its file, and if not, why, as <see cref="ReadSaved(out IReadOnlyList{VaultEntry}?)"/> judges it.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal SavedRead ReadSavedFill(EntryName name, string? field, string value, out PlaceholderFill? fill)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(value);

        fill = null;

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var read = Compare();
            if (read != SavedRead.Current)
            {
                return read;
            }

            fill = Filled(value, () => _interop.ReadPlaceholderFields(name), field: field);
            return SavedRead.Current;
        }
    }

    /// <summary>Every live item outside keypaste's own groups a page's request for logins may match, with no password, but only while this vault holds exactly what its file holds.</summary>
    /// <param name="items">The items when the answer is <see cref="SavedRead.Current"/>, otherwise null.</param>
    /// <returns>Whether the vault matches its file, and if not, why, as <see cref="ReadSaved(out IReadOnlyList{VaultEntry}?)"/> judges it.</returns>
    internal SavedRead ReadSavedBrowserItems(out IReadOnlyList<Browser.BrowserItem>? items)
    {
        items = null;

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var read = Compare();
            if (read != SavedRead.Current)
            {
                return read;
            }

            items = _interop.ReadBrowserItems();
            return SavedRead.Current;
        }
    }

    /// <summary>A live item's username and password as they leave keypaste, each with its own item's placeholders filled in, found by UUID, but only while this vault holds exactly what its file holds.</summary>
    /// <param name="uuid">The item's UUID, as 32 hex digits.</param>
    /// <param name="login">When the answer is <see cref="SavedRead.Current"/>, the item and its two values, or null when no live item has that UUID; otherwise null.</param>
    /// <returns>Whether the vault matches its file, and if not, why, as <see cref="ReadSaved(out IReadOnlyList{VaultEntry}?)"/> judges it.</returns>
    /// <remarks>By UUID, since two logins of one title in one group, one per account, are common and a name would refuse both.</remarks>
    internal SavedRead ReadSavedLogin(string uuid, out SavedLogin? login)
    {
        ArgumentNullException.ThrowIfNull(uuid);

        login = null;

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var read = Compare();
            if (read != SavedRead.Current)
            {
                return read;
            }

            if (_interop.ReadLiveByUuid(uuid) is { } found)
            {
                var name = EntryName.Of(found.Entry) with { Uuid = found.Entry.Uuid };
                login = new SavedLogin(
                    found.Entry,
                    LoginPart(name, "username", found.Entry.Username, found.Fields),
                    LoginPart(name, "password", found.Entry.Password, found.Fields))
                {
                    Emails = found.Emails,
                };
            }

            return SavedRead.Current;
        }
    }

    /// <summary>A login's username or password as it leaves for a browser: its source's, under the source's type, when its whole value is a reference.</summary>
    private PlaceholderFill LoginPart(EntryName name, string field, string value, PlaceholderFields fields) =>
        FieldReferences.IsReference(value) && _interop.FollowReference(name, field) is { } followed
            ? Through(followed, DateTimeOffset.UtcNow)
            : Filled(value, () => fields)!;

    /// <summary><see cref="FollowReference"/>, but only while this vault holds exactly what its file holds.</summary>
    /// <param name="name">The item holding the field.</param>
    /// <param name="field">The field as a request names it: <c>username</c>, <c>password</c>, <c>url</c>, <c>notes</c> or a custom field's name.</param>
    /// <param name="followed">When the answer is <see cref="SavedRead.Current"/>, where its reference led, or null when it holds none; otherwise null.</param>
    /// <returns>Whether the vault matches its file, and if not, why, as <see cref="ReadSaved(out IReadOnlyList{VaultEntry}?)"/> judges it.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal SavedRead ReadSavedReference(EntryName name, string field, out FollowedReference? followed)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(field);

        followed = null;

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var read = Compare();
            if (read != SavedRead.Current)
            {
                return read;
            }

            followed = _interop.FollowReference(name, field);
            return SavedRead.Current;
        }
    }

    /// <summary>
    /// Where a field whose whole value is a reference leads, KeePass's <c>{REF:…@I:…}</c> or keypaste's <c>kp:///</c> item reference,
    /// followed through any references its source holds, at most <see cref="FieldReferences.MaximumDepth"/>.
    /// </summary>
    /// <param name="name">The item holding the field.</param>
    /// <param name="field">The field as a request names it: <c>title</c>, <c>username</c>, <c>password</c>, <c>url</c>, <c>notes</c> or a custom field's name.</param>
    /// <returns>The source and its field, or why it leads nowhere; null when there is no such item or field, or it holds no reference.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public FollowedReference? FollowReference(EntryName name, string field)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(field);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.FollowReference(name, field);
        }
    }

    /// <summary>What a reference gives on a path no agent rule decides, such as browser fill or auto-type (<see cref="EnvResolution.Through"/>).</summary>
    private static PlaceholderFill Through(FollowedReference followed, DateTimeOffset now) => EnvResolution.Through(followed, now);

    private static PlaceholderFill? Filled(string value, Func<PlaceholderFields?> read, string? draftField = null, string? field = null)
    {
        if (KeePassPlaceholders.HoldsPlaceholder(value))
        {
            return read() is { } fields ? KeePassPlaceholders.Fill(value, () => fields, draftField, field) : null;
        }

        // At most an escape is left to fill in, and an escape reads no field, so the item is not read.
        return KeePassPlaceholders.Fill(value, static () => throw new System.Diagnostics.UnreachableException());
    }

    /// <summary>Each entry directly in one of keypaste's own groups, with one of its string fields, but only while this vault holds exactly what its file holds.</summary>
    /// <param name="groupPath">The reserved group, matched exactly.</param>
    /// <param name="field">The field read from each entry.</param>
    /// <param name="records">The entries in traversal order when the answer is <see cref="SavedRead.Current"/>, otherwise null.</param>
    /// <returns>Whether the vault matches its file, and if not, why, as <see cref="ReadSaved(out IReadOnlyList{VaultEntry}?)"/> judges it.</returns>
    /// <exception cref="ArgumentException"><paramref name="groupPath"/> is not reserved.</exception>
    internal SavedRead ReadSavedRecords(string groupPath, string field, out IReadOnlyList<ReservedRecord>? records)
    {
        Reserved(groupPath);
        ArgumentNullException.ThrowIfNull(field);

        records = null;

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var read = Compare();
            if (read != SavedRead.Current)
            {
                return read;
            }

            records = _interop.ReadRecords(groupPath, field);
            return SavedRead.Current;
        }
    }

    /// <summary>Each entry directly in one of keypaste's own groups, with one of its string fields, as this vault holds it now, saved or not.</summary>
    /// <param name="groupPath">The reserved group, matched exactly.</param>
    /// <param name="field">The field read from each entry.</param>
    /// <returns>The entries in traversal order.</returns>
    /// <exception cref="ArgumentException"><paramref name="groupPath"/> is not reserved.</exception>
    internal IReadOnlyList<ReservedRecord> ReadRecords(string groupPath, string field)
    {
        Reserved(groupPath);
        ArgumentNullException.ThrowIfNull(field);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.ReadRecords(groupPath, field);
        }
    }

    /// <summary>Each project record (<see cref="Projects.ProjectRecords"/>) as this vault holds it now, saved or not.</summary>
    internal IReadOnlyList<StoredProjectRecord> ReadProjectRecords()
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.ReadProjectRecords();
        }
    }

    /// <summary>Writes one project record's fields and title, creating it when <paramref name="entry"/> is null. Call <see cref="Save"/> to persist it.</summary>
    /// <returns>Whether anything changed.</returns>
    internal bool WriteProjectRecord(Guid? entry, string title, IReadOnlyDictionary<string, string> fields) =>
        Change(() => _interop.WriteProjectRecord(entry, title, fields), changed => changed ? VaultEdit.Of() : null);

    /// <summary>Whether a mark shows a field of an item, once the file protects it no longer (<see cref="Projects.NotSecretKeys"/>).</summary>
    internal bool IsNotSecret(EntryName name, string field)
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.IsNotSecret(name, field);
        }
    }

    /// <summary>Whether a mark shows a field of an item now, which it never does to a private key, a one-time code, a link, a field another app protected or one that fills in a hidden field.</summary>
    internal bool ShowsAsNotSecret(EntryName name, string field) =>
        IsNotSecret(name, field) && Fields(name)?.Any(held => !held.IsProtected && string.Equals(held.Name, field, StringComparison.Ordinal)) == true
        && !(FilledType(name, field) is { } filled && FieldTypes.Strictness(filled) > 0);

    /// <summary>Whether a marked key waits for the person on this computer: it knew one of the key's values, in any environment, as a stricter type.</summary>
    /// <param name="rules">What this computer recorded.</param>
    /// <param name="name">An item holding the key.</param>
    /// <param name="key">The key.</param>
    internal bool MarkWaits(Agents.AgentRules rules, EntryName name, string key)
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.ShownAlongside(name, key).Any(shown => rules.WaitsFor(shown.Item, key, shown.Type));
        }
    }

    /// <summary>What each item is to each project, as this vault holds it now, saved or not (<see cref="Projects.VaultProjectMemberships"/>).</summary>
    internal ProjectMemberships ReadMemberships()
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var items = _interop.ReadIdentifiedItems();
            return new ProjectMemberships(ProjectRecordText.Parse(_interop.ReadProjectRecords()), () => items);
        }
    }

    /// <summary>
    /// Records the person's word that an item belongs where its tags say: every project and stage they name is linked, and links the tags
    /// no longer bear out go. Call <see cref="Save"/> to persist it.
    /// </summary>
    /// <param name="name">The item.</param>
    /// <param name="projectId">Any ID of the project meant, where two share the name a tag spells; without it such a tag stays a question.</param>
    /// <returns><see langword="true"/> if anything changed.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name. Nothing is changed.</exception>
    public bool ConfirmMemberships(EntryName name, string? projectId = null)
    {
        ArgumentNullException.ThrowIfNull(name);

        return Change(() => _interop.ConfirmMemberships(name, projectId) > 0, confirmed => confirmed ? VaultEdit.Of(name) : null);
    }

    /// <summary>Links the tagged items of projects just given their ID, and writes down every membership left unclear. Call <see cref="Save"/> to persist it.</summary>
    /// <returns>Whether anything changed.</returns>
    internal bool SettleMemberships(IReadOnlySet<string>? founding = null) =>
        Change(() => _interop.SettleMemberships(founding), changed => changed ? VaultEdit.Of() : null);

    /// <summary>Marks every item's links to deleted projects and stages as left (<see cref="Projects.ProjectRecords.Delete"/>). Call <see cref="Save"/> to persist it.</summary>
    internal bool LeavePlaces(IReadOnlySet<string> deleted, string project, string? stage) =>
        Change(() => _interop.LeavePlaces(deleted, project, stage), changed => changed ? VaultEdit.Of() : null);

    /// <summary>Replaces an item's tags as a project or stage is renamed, its links following them. Call <see cref="Save"/> to persist it.</summary>
    /// <returns>Whether the item carried any of the tags.</returns>
    internal bool RenameTags(EntryName name, IReadOnlyList<(string From, string To)> renames) =>
        Change(() => _interop.RenameTags(name, renames) > 0, renamed => renamed ? VaultEdit.Of(name) : null);

    /// <summary>
    /// Sets one unprotected string field of the record with this name in one of keypaste's own groups:
    /// of the entry with the UUID its title derives, and of every other entry there with the title.
    /// Call <see cref="Save"/> to persist it.
    /// </summary>
    /// <param name="name">The record's entry, in a reserved group.</param>
    /// <param name="idOf">The UUID of the entry for a title.</param>
    /// <param name="field">The field.</param>
    /// <param name="value">What it holds.</param>
    /// <returns>Whether anything changed.</returns>
    /// <remarks>
    /// A new record is created with the title's UUID and no history item; an existing one is edited in
    /// place, keeping its history, and is moved back into the group from wherever it is.
    /// </remarks>
    /// <exception cref="ArgumentException"><paramref name="name"/> is not in a reserved group.</exception>
    internal bool WriteRecord(EntryName name, Func<string, Guid> idOf, string field, string value) =>
        WriteRecord(name, idOf, field, value, out _);

    /// <summary>Sets a record's field as <see cref="WriteRecord(EntryName, Func{string, Guid}, string, string)"/> does, and says how to take the write back.</summary>
    /// <param name="name">The record's entry, in a reserved group.</param>
    /// <param name="idOf">The UUID of the entry for a title.</param>
    /// <param name="field">The field.</param>
    /// <param name="value">What it holds.</param>
    /// <param name="undo">
    /// When anything changed, what puts the vault back as it was before the write, for a caller whose save
    /// then failed, so that no later save writes what that caller said was not made; otherwise null.
    /// </param>
    /// <returns>Whether anything changed.</returns>
    /// <exception cref="ArgumentException"><paramref name="name"/> is not in a reserved group.</exception>
    internal bool WriteRecord(EntryName name, Func<string, Guid> idOf, string field, string value, out Action? undo)
    {
        ArgumentNullException.ThrowIfNull(name);
        Reserved(name.GroupPath);
        ArgumentNullException.ThrowIfNull(idOf);
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(value);

        KeePassInterop.RecordSnapshot before;
        bool wasPending;
        bool written;
        long changes;

        // Change<T>'s steps, with what it changes taken first under the same lock.
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            before = _interop.Snapshot(name, idOf);
            wasPending = _pending;
            written = _interop.WriteRecord(name, idOf, field, value);

            if (written)
            {
                _pending = true;
                _changes++;
            }

            changes = _changes;
        }

        if (!written)
        {
            undo = null;
            return false;
        }

        Edited?.Invoke(this, VaultEdit.Of(name));
        undo = () => TakeBack(name, before, wasPending, changes);
        return true;
    }

    /// <summary>Everything an edit can change, as it is now, so a caller whose save of the edit failed can <see cref="Restore"/> it.</summary>
    /// <returns>The checkpoint, which only this vault can restore.</returns>
    public VaultCheckpoint Checkpoint()
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return new VaultCheckpoint(this, _interop.Checkpoint(), _pending, _savedAt, _keyDerivationChanged, _changes);
        }
    }

    /// <summary>Rises with every change of the vault and every save, never with a counted use: what a screen read of this vault still holds while it is the same.</summary>
    /// <remarks>Read without the vault's lock, so the window never waits for a long read elsewhere to learn that nothing changed. An edit still being made counts once it is done.</remarks>
    public long ChangeNumber => Volatile.Read(ref _changes);

    /// <summary>Whether anything in the vault changed, or was saved, since <paramref name="checkpoint"/>; a counted use is neither.</summary>
    /// <param name="checkpoint">What <see cref="Checkpoint"/> took of this vault.</param>
    /// <returns>Whether <see cref="Restore"/> would put anything back.</returns>
    public bool HasChangedSince(VaultCheckpoint checkpoint)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);

        lock (_state)
        {
            return _changes != checkpoint.Changes;
        }
    }

    /// <summary>
    /// Puts the vault back as <paramref name="checkpoint"/> found it, so no later save writes an edit whose
    /// own save failed, and says the vault matches its file again when it did then and nothing was saved since.
    /// </summary>
    /// <param name="checkpoint">What <see cref="Checkpoint"/> took before the edit.</param>
    /// <exception cref="ArgumentException">The checkpoint is another vault's.</exception>
    /// <remarks>Everything changed since the checkpoint goes, so it is taken and restored around one edit and its save.</remarks>
    public void Restore(VaultCheckpoint checkpoint)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);

        if (!ReferenceEquals(checkpoint.Vault, this))
        {
            throw new ArgumentException("the checkpoint is another vault's", nameof(checkpoint));
        }

        bool changed;

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            changed = _changes != checkpoint.Changes;
            _interop.Restore(checkpoint.Taken);
            _keyDerivationChanged = checkpoint.KeyDerivationChanged;
            _pending = checkpoint.WasPending || !Nullable.Equals(_savedAt, checkpoint.SavedAt);
            _changes++;
        }

        // An edit refused before it changed anything said nothing, so there is nothing to take back out loud.
        if (changed)
        {
            Edited?.Invoke(this, VaultEdit.Everything);
        }
    }

    /// <summary>Puts back what one record write changed, and says the vault matches its file again when nothing else changed or was saved since.</summary>
    private void TakeBack(EntryName name, KeePassInterop.RecordSnapshot before, bool wasPending, long changes)
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            _interop.Restore(before);

            // Another change, or a save that wrote this one, since: the vault no longer matches its file.
            _pending = _changes == changes ? wasPending : true;
            _changes++;
        }

        Edited?.Invoke(this, VaultEdit.Of(name));
    }

    private static void Reserved(string groupPath)
    {
        ArgumentNullException.ThrowIfNull(groupPath);

        if (!ReservedGroups.IsReserved(groupPath))
        {
            throw new ArgumentException($"'{groupPath}' is not one of keypaste's own groups.", nameof(groupPath));
        }
    }

    /// <summary><see cref="ReadSaved(out IReadOnlyList{VaultEntry}?, out IReadOnlyList{string}?)"/>, with each entry's tags and a tagged entry's variable fields.</summary>
    /// <param name="snapshot">What projects are resolved from when the answer is <see cref="SavedRead.Current"/>, otherwise null.</param>
    /// <returns>Whether the vault matches its file, and if not, why.</returns>
    internal SavedRead ReadSavedEnv(out EnvSnapshot? snapshot)
    {
        snapshot = null;

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var read = Compare();
            if (read != SavedRead.Current)
            {
                return read;
            }

            // A release reads a File variable's content; every other read takes its name and size alone.
            snapshot = new EnvSnapshot(_interop.ReadEnvEntries(fileContents: true), _interop.ReadGroupPaths()) { Records = _interop.ReadProjectRecords() };
            return SavedRead.Current;
        }
    }

    /// <summary>What projects are resolved from, as this vault holds it now, saved or not.</summary>
    /// <param name="projects">The projects to resolve, whose items alone are read; none reads every item, for what depends on the others too.</param>
    /// <remarks>The folders and records are read in the last turn, so they are of the same state as the items, or all are read again.</remarks>
    internal EnvSnapshot ReadEnvSnapshot(params IReadOnlyCollection<string> projects) =>
        InTurns(goesOn => new EnvSnapshot(_interop.ReadEnvEntries(projects: projects.Count == 0 ? null : projects, goesOn: goesOn), _interop.ReadGroupPaths()) { Records = _interop.ReadProjectRecords() });

    /// <summary>What some of a project's variables are resolved from, whose items alone are read.</summary>
    /// <param name="project">The project.</param>
    /// <param name="keys">The variables.</param>
    internal EnvSnapshot ReadEnvSnapshotOf(string project, IReadOnlyCollection<string> keys) =>
        InTurns(goesOn => new EnvSnapshot(_interop.ReadEnvEntries(projects: [project], keys: keys, goesOn: goesOn), []) { Records = _interop.ReadProjectRecords() });

    /// <summary>The names project records are matched against, with the records, as this vault holds them now; no value is read.</summary>
    internal EnvSnapshot ReadEnvNames()
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return new EnvSnapshot(_interop.ReadEnvNames(), []) { Records = _interop.ReadProjectRecords() };
        }
    }

    /// <summary>Its root group's UUID, which a copy of its file shares, every live item's place, every live folder, and what each item is to each project, read together, for finding what an access sentence names.</summary>
    /// <param name="only">The one item to read, by its UUID as hex, for what a screen says of that item alone; null for every item.</param>
    internal (string Root, IReadOnlyList<Access.MappedItem> Items, IReadOnlyDictionary<string, Access.MappedFolder> Folders, ProjectMemberships Memberships) ReadAccessPlaces(string? only = null)
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var (items, folders) = _interop.ReadAccessPlaces(only);
            return (_interop.RootGroupHex, [.. items.Select(item => item with { Types = item.Types.ToDictionary(field => field.Key, field => Types.Effective(item.Name?.Uuid, field.Key.Name, field.Value)) })], folders, ReadMemberships());
        }
    }

    /// <summary>
    /// Every entry in whose title, group path, username, URL or own tags each word of <paramref name="query"/> is found, or, for
    /// <c>tag:</c> and a name, that carries the whole tag (<see cref="SearchQuery"/>), matched and scored by <see cref="SearchMatcher"/>.
    /// </summary>
    /// <param name="query">
    /// What to look for: words split at whitespace, each compared case-insensitively. An empty or whitespace query
    /// matches every entry and reports <see cref="MatchedFields.None"/> and a score of zero for each.
    /// </param>
    /// <returns>Each entry found in the vault's order, with every field the query was in, its score and where its words lie.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="query"/> is null.</exception>
    /// <remarks>
    /// <para>
    /// <b>No value is returned, and the fields holding one are never read.</b> A result carries an
    /// <see cref="EntryName"/>, a <see cref="MatchedFields"/> and the tags matched, none of which is a
    /// value. The password and the notes are not compared at all: notes routinely hold recovery
    /// codes, connection strings and second passwords, so matching them would make a query a way to
    /// confirm a secret without ever opening the entry that holds it.
    /// </para>
    /// <para>
    /// Here rather than in a front end because it is a rule about what may be read out of a vault,
    /// which the one-core rule in docs/ARCHITECTURE.md puts in the core. A screen that did its own matching would have
    /// to hold every username it compared, and the desktop's hygiene gate exists to stop exactly
    /// that.
    /// </para>
    /// <para>
    /// A recycled entry is not found: the bin is skipped by the same traversal that skips it for
    /// <see cref="ReadEntries"/>.
    /// </para>
    /// </remarks>
    /// <param name="includeReserved">Whether entries in <see cref="ReservedGroups"/> are found too.</param>
    public IReadOnlyList<EntryMatch> Search(string query, bool includeReserved = false) => Found(query, includeReserved, shown: false);

    /// <summary>
    /// What the app's search finds: every entry <see cref="Search(string, bool)"/> finds, with the same score, then those whose remaining words
    /// are in what else their page shows unmasked: their fields' and attachments' names, and the values and notes <see cref="FieldDisplay.ShowsValue"/> says are shown.
    /// </summary>
    /// <param name="query">What to look for, as <see cref="Search(string, bool)"/> reads it.</param>
    /// <returns>Each entry found in the vault's order; a field's value is named by its field, never returned.</returns>
    /// <remarks>
    /// Apart from <see cref="Search(string, bool)"/> so the terminal, which reads the vault for whoever runs it, finds no more than names. A value that
    /// starts hidden is never read here either: that a query found one would confirm it.
    /// </remarks>
    public IReadOnlyList<EntryMatch> SearchShown(string query) => Found(query, includeReserved: false, shown: true);

    private IReadOnlyList<EntryMatch> Found(string query, bool includeReserved, bool shown)
    {
        ArgumentNullException.ThrowIfNull(query);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var matches = _interop.Search(SearchQuery.Parse(query), SearchQuery.Filters(query), Clock.GetLocalNow(), Clock.LocalTimeZone, shown ? _changes : null);

            return includeReserved ? matches : [.. matches.Where(match => !ReservedGroups.IsReserved(match.Name.GroupPath))];
        }
    }

    /// <summary>Finds the one entry with this group path and title, or <see langword="null"/>.</summary>
    /// <remarks>
    /// The unambiguous form, and the one every mutation goes through. <see cref="Find(string)"/> takes
    /// the two joined, and joining is lossy: a title <c>b/c</c> in group <c>a</c> and a title <c>c</c>
    /// in group <c>a/b</c> produce one string, so a caller holding both parts must not join them.
    /// </remarks>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public VaultEntry? Find(EntryName name)
    {
        ArgumentNullException.ThrowIfNull(name);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.FindEntry(name);
        }
    }

    /// <summary>The kind and expiry <see cref="Find(EntryName)"/> gives, without reading a value, or null for an entry not here.</summary>
    /// <param name="name">The entry.</param>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal (ItemKind Kind, DateTimeOffset? Expires)? KindAndExpiry(EntryName name)
    {
        ArgumentNullException.ThrowIfNull(name);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.ReadKindAndExpiry(name);
        }
    }

    /// <summary>Finds the one entry at <paramref name="entryPath"/>, for example
    /// <c>servers/production</c>, or <see langword="null"/>.</summary>
    /// <remarks>
    /// A path is what a person types and what an agent names, so it stays addressable, but it is
    /// not an identity: one two entries answer to is refused rather than resolved to whichever the
    /// file lists first. <see cref="Find(EntryName)"/> tells them apart.
    /// </remarks>
    /// <exception cref="VaultException">More than one entry answers to that path.</exception>
    public VaultEntry? Find(string entryPath)
    {
        ArgumentNullException.ThrowIfNull(entryPath);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return ResolveByPath(_interop.ReadEntriesAt(entryPath), entryPath);
        }
    }

    /// <summary>The names of each live entry's fields that hold something, by its UUID as hex; no value is read.</summary>
    internal IReadOnlyDictionary<string, IReadOnlyList<string>> ReadFieldNames()
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.ReadFieldNames();
        }
    }

    /// <summary>Every item outside the recycle bin and keypaste's own groups as a smart group's conditions read it, in the order <see cref="ReadEntries"/> lists them; no value is read but, when <paramref name="shown"/>, what its page shows unmasked.</summary>
    internal IReadOnlyList<SmartItem> ReadSmartItems(bool shown = false)
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.ReadSmartItems(shown ? _changes : null);
        }
    }

    /// <summary>The smart groups the vault keeps, in the order they were saved.</summary>
    /// <returns>The groups; none when the vault keeps none or keeps them in a shape this keypaste does not read.</returns>
    public IReadOnlyList<SmartGroup> ReadSmartGroups()
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return SmartGroups.Read(_interop.ReadRootData(SmartGroups.CustomDataKey));
        }
    }

    /// <summary>Replaces the smart groups the vault keeps. Call <see cref="Save"/> to persist them.</summary>
    /// <param name="groups">Every group of <see cref="ReadSmartGroups"/> the vault is to keep, in order. One this keypaste can't read stays as it is.</param>
    /// <exception cref="VaultException">A group is refused (<see cref="SmartGroups.IsValid"/>), two share an id, one is added past <see cref="SmartGroups.MaximumGroups"/>, or the vault keeps them in a shape this keypaste does not read. Nothing is changed.</exception>
    public void WriteSmartGroups(IReadOnlyList<SmartGroup> groups)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(groups);

        foreach (var group in groups)
        {
            if (!SmartGroups.IsValid(group, out var error))
            {
                throw new VaultException(error);
            }
        }

        if (groups.Select(group => group.Id).Distinct(StringComparer.Ordinal).Count() != groups.Count)
        {
            throw Refused("two smart groups share one id");
        }

        // Each group changed here is dated now, so a merge with another copy that changed it too keeps the later.
        var now = Clock.GetUtcNow();
        Change(() =>
        {
            var record = _interop.ReadRootData(SmartGroups.CustomDataKey);

            if (!SmartGroups.IsReadable(record))
            {
                throw new VaultException(SmartGroups.CannotRead);
            }

            var all = SmartGroups.ReadAll(record);
            var stored = all.Where(group => !group.IsUnread).ToDictionary(group => group.Id, StringComparer.Ordinal);

            if (groups.Count > Math.Max(SmartGroups.MaximumGroups, stored.Count))
            {
                throw Refused($"a vault keeps at most {SmartGroups.MaximumGroups} smart groups");
            }

            List<SmartGroup> written = [.. groups.Select(group => stored.TryGetValue(group.Id, out var kept)
                ? group with { Changed = kept.Equals(group) ? kept.Changed : now, Stored = kept.Stored }
                : group with { Changed = now, Stored = null })];

            foreach (var (at, unread) in all.Index().Where(group => group.Item.IsUnread))
            {
                written.Insert(Math.Min(at, written.Count), unread);
            }

            _interop.WriteRootData(SmartGroups.CustomDataKey, SmartGroups.Rewrite(written, record));
        });
    }

    /// <summary>Every group path in the vault except the root and keypaste's own groups, slash-separated.</summary>
    /// <param name="includeReserved">Whether <see cref="ReservedGroups"/> are read too.</param>
    /// <remarks>
    /// Groups holding no entries appear here and nowhere in <see cref="ReadEntries"/>, so a listing
    /// that wants to match KeePassXC's view of the same file needs both.
    /// </remarks>
    public IReadOnlyList<string> ReadGroupPaths(bool includeReserved = false)
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var groups = _interop.ReadGroupPaths();

            return includeReserved ? groups : [.. groups.Where(group => !ReservedGroups.IsReserved(group))];
        }
    }

    /// <summary>Whether a master password is one of the factors this vault opens with.</summary>
    public bool HasPassword
    {
        get
        {
            lock (_state)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);

                return _interop.KeyHasPassword;
            }
        }
    }

    /// <summary>The keyfile this vault opens with, or <see langword="null"/> when it has none.</summary>
    public string? KeyfilePath
    {
        get
        {
            lock (_state)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);

                return _interop.KeyfilePath;
            }
        }
    }

    /// <summary>The hardware key this vault opens with and asks on every save, or <see langword="null"/> when it has none.</summary>
    public HardwareKey? HardwareKey
    {
        get
        {
            lock (_state)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);

                return _interop.HardwareKey;
            }
        }
    }

    /// <summary>How this vault derives the key that opens it, as its next save writes it.</summary>
    public VaultKeyDerivation KeyDerivation
    {
        get
        {
            lock (_state)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);

                return _interop.KeyDerivation;
            }
        }
    }

    /// <summary>
    /// Gives this vault <see cref="VaultKeyDerivation.Strengthened"/> when its key derivation is weaker than keypaste's. Call
    /// <see cref="Save"/> to persist it; that save keeps the file it replaces whatever the backup floor says, since KeePass
    /// before 2.35 cannot open what it writes.
    /// </summary>
    /// <returns><see langword="true"/> if the key derivation was weaker and changed.</returns>
    public bool StrengthenKeyDerivation() => StrengthenKeyDerivation(KeyDerivationPolicy.Production);

    /// <summary><see cref="StrengthenKeyDerivation()"/>, weaker and strengthened as <paramref name="policy"/> says.</summary>
    /// <param name="policy">What the vault is weaker than and strengthened to.</param>
    /// <returns><see langword="true"/> if the key derivation was weaker and changed.</returns>
    public bool StrengthenKeyDerivation(KeyDerivationPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ObjectDisposedException.ThrowIf(_disposed, this);
        ThrowIfRekeyed();

        return Change(
            () =>
            {
                if (!policy.IsWeak(_interop.KeyDerivation))
                {
                    return false;
                }

                _interop.StrengthenKeyDerivation(policy);
                _keyDerivationChanged = true;
                return true;
            },
            changed => changed ? VaultEdit.Of() : null);
    }

    /// <summary>Whether deleting from this vault moves the entry to the recycle bin.</summary>
    /// <remarks>
    /// <para>
    /// The vault's own setting, which KeePassXC writes and a person can turn off there. keypaste
    /// honours it rather than overriding it: a vault whose owner asked for no recycle bin does not
    /// get one because keypaste would prefer the safety.
    /// </para>
    /// <para>
    /// Read this to word a confirmation truthfully before the act — "there is no undo" is right in
    /// one vault and wrong in another. <see cref="RemoveEntry(EntryName)"/> reports what actually
    /// happened, which is the answer that cannot go stale.
    /// </para>
    /// </remarks>
    public bool RecyclesDeletedEntries
    {
        get
        {
            lock (_state)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);

                return _interop.RecyclesDeletedEntries;
            }
        }
    }

    /// <summary>The root group's UUID, its 16 bytes as the file stores them, in lowercase hex, which a browser's database hash is made from.</summary>
    internal string RootGroupHex
    {
        get
        {
            lock (_state)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);

                return _interop.RootGroupHex;
            }
        }
    }

    /// <summary>Deletes the one entry with this name. Call <see cref="Save"/> to persist it.</summary>
    /// <returns>
    /// What happened to the entry. Deleting nothing is not an error here; the caller decides
    /// whether it is one.
    /// </returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    /// <remarks>
    /// Where the vault has a recycle bin this is reversible: the entry keeps its identity, its
    /// fields and its history, and <see cref="RestoreRecycled"/> puts it back.
    /// <see cref="PurgeRecycled"/> and <see cref="EmptyRecycleBin"/> are the irreversible ones,
    /// and they are separate on purpose.
    /// </remarks>
    public DeletionOutcome RemoveEntry(EntryName name) => RemoveEntry(name, out _);

    /// <summary>Deletes the one entry with this name, and says what is now in the bin. Call
    /// <see cref="Save"/> to persist it.</summary>
    /// <param name="name">The entry to delete.</param>
    /// <param name="recycled">
    /// The identity <see cref="RestoreRecycled"/> takes to put this entry back, when the outcome
    /// is <see cref="DeletionOutcome.Recycled"/>; otherwise the default.
    /// </param>
    /// <returns>
    /// What happened to the entry. Deleting nothing is not an error here; the caller decides
    /// whether it is one.
    /// </returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    /// <remarks>
    /// For a caller that offers to undo the delete it just made. The identity comes from here
    /// rather than from a reading of the bin taken afterwards, because which row a delete produced
    /// is the vault's answer and not something a screen should work out (the one-core rule in docs/ARCHITECTURE.md).
    /// The path overload has no counterpart: nothing addressing an entry by path offers an undo.
    /// </remarks>
    public DeletionOutcome RemoveEntry(EntryName name, out RecycledEntryId recycled)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(name);

        var id = default(RecycledEntryId);
        var outcome = Change(
            () => _interop.RemoveEntry(name, out id),
            removed => removed == DeletionOutcome.NothingMatched ? null : VaultEdit.Of(name));
        recycled = id;
        return outcome;
    }

    /// <summary>Deletes the entry at <paramref name="entryPath"/>. Call <see cref="Save"/> to
    /// persist it.</summary>
    /// <returns>
    /// What happened to the entry. Deleting nothing is not an error here; the caller decides
    /// whether it is one.
    /// </returns>
    /// <exception cref="VaultException">More than one entry answers to that path.</exception>
    public DeletionOutcome RemoveEntry(string entryPath)
    {
        ArgumentNullException.ThrowIfNull(entryPath);

        VaultEntry? found;
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            found = ResolveByPath(_interop.ReadEntriesAt(entryPath), entryPath);
        }

        return found is not null
            ? RemoveEntry(EntryName.Of(found), out _)
            : DeletionOutcome.NothingMatched;
    }

    /// <summary>Renames the one entry with this name. Call <see cref="Save"/> to persist it.</summary>
    /// <param name="name">The entry to rename.</param>
    /// <param name="title">What to call it.</param>
    /// <param name="renamed">
    /// The name the entry now answers to, or <see langword="null"/> when nothing was written.
    /// </param>
    /// <returns>What happened, including every reason it did not.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> or <paramref name="title"/> is null.</exception>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    /// <remarks>
    /// <para>
    /// The entry is mutated in place, so its UUID, its timestamps, its attachments, its custom
    /// string fields and its whole history survive. A rename takes no history revision of its own:
    /// it overwrites no value, and KeePass evicts the oldest revision when the list fills.
    /// </para>
    /// <para>
    /// A recycled entry is not here to rename. Putting one back is
    /// <see cref="RestoreRecycled"/>; reorganizing the bin is not something keypaste does.
    /// </para>
    /// </remarks>
    public OrganizeOutcome RenameEntry(EntryName name, string title, out EntryName? renamed)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(title);

        EntryName? result = null;
        var outcome = Change(
            () => _interop.RenameEntry(name, title, out result),
            _ => result is null ? null : VaultEdit.Of(name, result));
        renamed = result;
        return outcome;
    }

    /// <summary>Moves the one entry with this name into another group. Call <see cref="Save"/> to
    /// persist it.</summary>
    /// <param name="name">The entry to move.</param>
    /// <param name="destinationGroupPath">
    /// The group to move it into, slash-separated and excluding the root; an empty string is the
    /// root group. The group must already exist — nothing is created on the way.
    /// </param>
    /// <param name="moved">
    /// The name the entry now answers to, or <see langword="null"/> when nothing was written.
    /// </param>
    /// <returns>What happened, including every reason it did not.</returns>
    /// <exception cref="ArgumentNullException">Either argument is null.</exception>
    /// <exception cref="VaultException">More than one entry, or more than one group, answers.</exception>
    /// <remarks>
    /// The recycle bin is not a destination: a move is not a delete, and
    /// <see cref="RemoveEntry(EntryName)"/> is. Nothing records where the entry came from, so an
    /// organized vault stays KDBX 4.0 and only recycling raises it.
    /// </remarks>
    public OrganizeOutcome MoveEntry(EntryName name, string destinationGroupPath, out EntryName? moved)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(destinationGroupPath);

        EntryName? result = null;
        var outcome = Change(
            () => _interop.MoveEntry(name, destinationGroupPath, out result),
            _ => result is null ? null : VaultEdit.Of(name, result));
        moved = result;
        return outcome;
    }

    /// <summary>
    /// Renames and moves the one entry with this name in a single write. Call <see cref="Save"/> to
    /// persist it.
    /// </summary>
    /// <param name="name">The entry to change.</param>
    /// <param name="target">
    /// What it should be called and where it should live. Either half may equal the entry's
    /// current one; the group must already exist, because nothing is created on the way.
    /// </param>
    /// <param name="result">
    /// The name the entry now answers to, or <see langword="null"/> when nothing was written.
    /// </param>
    /// <returns>
    /// <see cref="OrganizeOutcome.RenamedAndMoved"/>, <see cref="OrganizeOutcome.Renamed"/> or
    /// <see cref="OrganizeOutcome.Moved"/> for what actually changed,
    /// <see cref="OrganizeOutcome.DestinationUnchanged"/> when neither half did, and every reason
    /// it did not happen otherwise.
    /// </returns>
    /// <exception cref="ArgumentNullException">Either argument is null.</exception>
    /// <exception cref="VaultException">More than one entry, or more than one group, answers.</exception>
    /// <remarks>
    /// <para>
    /// <b>Prefer this to calling <see cref="RenameEntry"/> and then <see cref="MoveEntry"/>.</b>
    /// Those two are each this one with a half held constant, and running them in sequence is not
    /// the same thing: the first can succeed and the second be refused, leaving the open vault
    /// holding a change the caller was told did not happen, which the next unrelated
    /// <see cref="Save"/> then writes out. Every check here happens before the one mutation, so a
    /// refusal leaves the vault exactly as it found it, in memory as well as on disk.
    /// </para>
    /// <para>
    /// The entry is mutated in place, so its UUID, its timestamps, its attachments, its custom
    /// string fields and its whole history survive, and nothing records where it came from, so an
    /// organized vault stays KDBX 4.0.
    /// </para>
    /// </remarks>
    public OrganizeOutcome Relocate(EntryName name, EntryName target, out EntryName? result)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(target);

        EntryName? relocated = null;
        var outcome = Change(
            () => _interop.Relocate(name, target, out relocated),
            _ => relocated is null ? null : VaultEdit.Of(name, relocated));
        result = relocated;
        return outcome;
    }

    /// <summary>Why <see cref="Relocate"/> would refuse this, or null when it would write, changing nothing.</summary>
    /// <param name="name">The entry.</param>
    /// <param name="target">Where it would go, and under what title.</param>
    /// <returns>The outcome of the refusal, <see cref="OrganizeOutcome.DestinationAmbiguous"/> where more than one entry answers to <paramref name="name"/>, which <see cref="Relocate"/> throws for; or null.</returns>
    public OrganizeOutcome? RelocationRefusal(EntryName name, EntryName target)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(target);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            try
            {
                return _interop.RelocationRefusal(name, target);
            }
            catch (VaultException)
            {
                return OrganizeOutcome.DestinationAmbiguous;
            }
        }
    }

    /// <summary>
    /// Copies the one entry with this name beside it as a new entry, in one change with no history item.
    /// Call <see cref="Save"/> to persist it.
    /// </summary>
    /// <param name="name">The entry to copy.</param>
    /// <param name="copy">The copy's name, or <see langword="null"/> when nothing was written.</param>
    /// <param name="droppedTags">The tags starting <c>env:</c> the copy did not take, or an empty list.</param>
    /// <returns>
    /// <see cref="OrganizeOutcome.Copied"/>; <see cref="OrganizeOutcome.NothingMatched"/> when no live entry
    /// outside keypaste's own groups answers to that name; <see cref="OrganizeOutcome.NameRefused"/> when the
    /// copy's title is one no vault could address.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is null.</exception>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    /// <remarks>
    /// The copy is titled <c>&lt;title&gt; (copy)</c>, or <c>(copy 2)</c> and onwards when that is taken.
    /// It keeps every field, attachment and setting, with a new identity, no history and its times
    /// set to now, and it leaves out the entry's project tags, because a project refuses two entries giving
    /// one variable; <paramref name="droppedTags"/> names them so the caller can say so.
    /// </remarks>
    public OrganizeOutcome CloneEntry(EntryName name, out EntryName? copy, out IReadOnlyList<string> droppedTags)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(name);

        copy = null;
        droppedTags = [];

        if (ReservedGroups.IsReserved(name.GroupPath))
        {
            return OrganizeOutcome.NothingMatched;
        }

        EntryName? made = null;
        IReadOnlyList<string> dropped = [];
        var outcome = Change(
            () => _interop.CloneEntry(name, out made, out dropped),
            _ => made is null ? null : VaultEdit.Of(made));
        copy = made;
        droppedTags = dropped;
        return outcome;
    }

    /// <summary>Why <see cref="CloneEntry"/> would refuse this, or null when it would write, changing nothing.</summary>
    /// <param name="name">The entry.</param>
    /// <returns>The outcome of the refusal, or null.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public OrganizeOutcome? CloneRefusal(EntryName name)
    {
        ArgumentNullException.ThrowIfNull(name);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return ReservedGroups.IsReserved(name.GroupPath) ? OrganizeOutcome.NothingMatched : _interop.CloneRefusal(name);
        }
    }

    /// <summary>Creates one empty group. Call <see cref="Save"/> to persist it.</summary>
    /// <param name="parentGroupPath">
    /// The group to create it in, slash-separated and excluding the root; an empty string is the
    /// root group. It must already exist — a path that does not is refused rather than built.
    /// </param>
    /// <param name="name">What to call the new group. One name, never a path.</param>
    /// <param name="created">
    /// The path the new group has, or an empty string when nothing was written.
    /// </param>
    /// <returns>What happened, including every reason it did not.</returns>
    /// <exception cref="ArgumentNullException">Either argument is null.</exception>
    /// <exception cref="VaultException">More than one group answers to the parent path.</exception>
    /// <remarks>
    /// A new group holds nothing, so only <see cref="ReadGroupPaths"/> can see it:
    /// <see cref="ReadEntries"/> has nothing of it to report.
    /// </remarks>
    public GroupOutcome CreateGroup(string parentGroupPath, string name, out string created)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(parentGroupPath);
        ArgumentNullException.ThrowIfNull(name);

        var path = string.Empty;
        var outcome = Change(
            () => _interop.CreateGroup(parentGroupPath, name, out path),
            made => made == GroupOutcome.Created ? VaultEdit.Of() : null);
        created = path;
        return outcome;
    }

    /// <summary>Renames one group, carrying everything under it. Call <see cref="Save"/> to
    /// persist it.</summary>
    /// <param name="groupPath">The group to rename, slash-separated and excluding the root.</param>
    /// <param name="name">What to call it. One name, never a path: this does not move the group.</param>
    /// <param name="renamedPath">
    /// The path the group now has, or an empty string when nothing was written.
    /// </param>
    /// <returns>What happened, including every reason it did not.</returns>
    /// <exception cref="ArgumentNullException">Either argument is null.</exception>
    /// <exception cref="VaultException">More than one group answers to that path.</exception>
    /// <remarks>
    /// <para>
    /// Every entry beneath the group is re-pathed by this, so every one of them is checked against
    /// the same rules a single rename or move is checked against, and a collision with any of them
    /// refuses the whole rename rather than half of it.
    /// </para>
    /// <para>
    /// The group is mutated in place and keeps its UUID, so a recycled entry that came from it can
    /// still find its way home: where an entry came from is a UUID and not a path.
    /// </para>
    /// </remarks>
    public GroupOutcome RenameGroup(string groupPath, string name, out string renamedPath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(groupPath);
        ArgumentNullException.ThrowIfNull(name);

        var path = string.Empty;
        List<EntryName> beneath = [];
        var outcome = Change(
            () =>
            {
                beneath = Beneath(groupPath);
                return _interop.RenameGroup(groupPath, name, out path);
            },
            renamed => renamed == GroupOutcome.Renamed
                ? VaultEdit.Of([.. beneath, .. beneath.Select(entry => new EntryName(path + entry.GroupPath[groupPath.Length..], entry.Title))])
                : null);
        renamedPath = path;
        return outcome;
    }

    /// <summary>Moves one group, carrying everything under it, into another parent. Call <see cref="Save"/> to
    /// persist it.</summary>
    /// <param name="groupPath">The group to move, slash-separated and excluding the root.</param>
    /// <param name="destinationParentPath">
    /// The group to move it into, slash-separated and excluding the root; an empty string is the root group.
    /// It must already exist — nothing is created on the way.
    /// </param>
    /// <param name="movedPath">The path the group now has, or an empty string when nothing was written.</param>
    /// <returns>What happened, including every reason it did not.</returns>
    /// <exception cref="ArgumentNullException">Either argument is null.</exception>
    /// <exception cref="VaultException">More than one group answers to either path.</exception>
    /// <remarks>
    /// <para>
    /// Refused for the env root and keypaste's own groups, for a destination inside keypaste's own groups,
    /// for the group itself or a group inside it, and for a name the destination already holds. Every entry
    /// beneath is re-pathed, so each is checked as <see cref="RenameGroup"/> checks them, and one collision
    /// refuses the whole move.
    /// </para>
    /// <para>
    /// The group is mutated in place and keeps its UUID, and nothing records where it came from, so an
    /// organized vault stays KDBX 4.0.
    /// </para>
    /// </remarks>
    public GroupOutcome MoveGroup(string groupPath, string destinationParentPath, out string movedPath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(groupPath);
        ArgumentNullException.ThrowIfNull(destinationParentPath);

        var path = string.Empty;
        List<EntryName> beneath = [];
        var outcome = Change(
            () =>
            {
                beneath = Beneath(groupPath);
                return _interop.MoveGroup(groupPath, destinationParentPath, out path);
            },
            moved => moved == GroupOutcome.Moved
                ? VaultEdit.Of([.. beneath, .. beneath.Select(entry => new EntryName(path + entry.GroupPath[groupPath.Length..], entry.Title))])
                : null);
        movedPath = path;
        return outcome;
    }

    /// <summary>Deletes one group and every group inside it. Call <see cref="Save"/> to persist it.</summary>
    /// <param name="groupPath">The group to delete, slash-separated and excluding the root.</param>
    /// <returns><see cref="GroupOutcome.Deleted"/>, or why nothing changed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="groupPath"/> is null.</exception>
    /// <exception cref="VaultException">More than one group answers to that path.</exception>
    public GroupOutcome DeleteGroup(string groupPath) => DeleteGroup(groupPath, out _);

    /// <summary>Deletes one group and every group inside it, and says what <see cref="RestoreDeletedGroup"/> takes to undo it. Call <see cref="Save"/> to persist it.</summary>
    /// <param name="groupPath">The group to delete, slash-separated and excluding the root.</param>
    /// <param name="deleted">What was removed, or null when nothing changed.</param>
    /// <returns><see cref="GroupOutcome.Deleted"/>, or why nothing changed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="groupPath"/> is null.</exception>
    /// <exception cref="VaultException">More than one group answers to that path.</exception>
    /// <remarks>
    /// <para>
    /// The groups are gone for good, each with the file's own deletion record, so a merge or another app does not bring
    /// them back. Each item goes loose into the recycle bin with its identity, fields and history;
    /// <see cref="RestoreRecycled"/> then puts it in the root group, since the group it was in is gone. Like
    /// recycling an entry, this writes the file as KDBX 4.1.
    /// </para>
    /// <para>
    /// Without a recycle bin only an empty group is deleted; one holding an item or a group is
    /// <see cref="GroupOutcome.NotEmpty"/>. Only a group <see cref="VaultFolders.IsFolder"/> calls a folder is deleted:
    /// keypaste's own groups, the env root and a project's group are <see cref="GroupOutcome.NameReserved"/>. A folder
    /// holding the recycle bin is <see cref="GroupOutcome.HoldsRecycleBin"/>, and the bin itself is not a group this reaches.
    /// </para>
    /// </remarks>
    public GroupOutcome DeleteGroup(string groupPath, out DeletedGroup? deleted)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(groupPath);

        List<EntryName> beneath = [];
        DeletedGroup? removed = null;
        var outcome = Change(
            () =>
            {
                beneath = Beneath(groupPath);
                return _interop.DeleteGroup(groupPath, out removed);
            },
            deleting => deleting == GroupOutcome.Deleted ? VaultEdit.Of(beneath) : null);
        deleted = removed;
        return outcome;
    }

    /// <summary>Undoes a group's deletion: the group, the groups inside it and their items, each where it was. Call <see cref="Save"/> to persist it.</summary>
    /// <param name="deleted">What the deletion removed.</param>
    /// <returns>
    /// <see cref="GroupOutcome.Restored"/>, or why nothing changed: the group's place is gone or taken, or one of its items is not in
    /// the recycle bin any more.
    /// </returns>
    public GroupOutcome RestoreDeletedGroup(DeletedGroup deleted)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(deleted);

        var path = string.Empty;
        return Change(
            () => _interop.RestoreDeletedGroup(deleted, out path),
            restored => restored == GroupOutcome.Restored ? VaultEdit.Of(Beneath(path)) : null);
    }

    /// <summary>Every live entry in the group at this path or under it, keypaste's own included.</summary>
    private List<EntryName> Beneath(string groupPath) =>
        [.. _interop.ReadListing().Select(listed => listed.Name).Where(entry => IsBeneath(entry.GroupPath, groupPath))];

    /// <summary>Copies groups of another vault into this one, all or none. Call <see cref="Save"/> to persist it.</summary>
    /// <param name="source">The vault copied from; <see cref="ImportSource.ApplyTo"/> has checked every destination.</param>
    /// <param name="pieces">What to copy, and where.</param>
    /// <returns>What was copied.</returns>
    internal ImportResult Import(ImportSource source, IReadOnlyList<ImportPiece> pieces)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(pieces);

        var groupsBefore = 0;
        VaultEdit edit = VaultEdit.Of();
        var copied = Change(
            () =>
            {
                groupsBefore = _interop.ReadGroupPaths().Count;
                return _interop.ImportFrom(source.Interop, pieces);
            },
            names => edit = VaultEdit.Of(names));

        HashSet<EntryName> shared;
        int groupsAfter;
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            shared = _interop.Search(SearchText.Blank)
                .CountBy(match => match.Name)
                .Where(pair => pair.Value > 1)
                .Select(pair => pair.Key)
                .ToHashSet();
            groupsAfter = _interop.ReadGroupPaths().Count;
        }

        return new ImportResult(
            copied.Count, groupsAfter - groupsBefore, copied.Count(shared.Contains), edit);
    }

    /// <summary>Adds the items an export import built, each whole, in one change with no history item of their own. Call <see cref="Save"/> to persist them.</summary>
    /// <param name="entries">The items; <see cref="ExportSource.Plan"/> has checked every name.</param>
    /// <returns>The name of every item added.</returns>
    internal IReadOnlyList<EntryName> AddImported(IReadOnlyList<ImportedEntry> entries)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(entries);

        return Change(() => _interop.AddImported(entries), names => VaultEdit.Of(names));
    }

    /// <summary>Sets an entry's KeePass expiry as an edit with one history revision. Call <see cref="Save"/> to persist it.</summary>
    /// <param name="name">The entry.</param>
    /// <param name="expires">When it expires.</param>
    /// <returns>Whether there was such an entry.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal bool SetExpiry(EntryName name, DateTimeOffset expires) =>
        Change(() => _interop.SetExpiry(name, expires), set => set ? VaultEdit.Of(name) : null);

    /// <summary>Removes an entry and its history for good, Trash or not. Call <see cref="Save"/> to persist it.</summary>
    /// <param name="name">The entry.</param>
    /// <returns>Whether there was such an entry.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal bool DeleteForGood(EntryName name) =>
        Change(() => _interop.DeleteForGood(name), deleted => deleted ? VaultEdit.Of(name) : null);

    /// <summary>Marks an entry an approved save just created as that agent's, which lets that agent alone ask to delete it for good. Call <see cref="Save"/> to persist it.</summary>
    /// <param name="name">The entry.</param>
    /// <param name="agent">The agent's label.</param>
    /// <exception cref="VaultException">No entry, or more than one, answers to that name.</exception>
    internal void MarkAgentCreated(EntryName name, string agent) =>
        Change(() => _interop.MarkAgentCreated(name, agent), VaultEdit.Of(name));

    /// <summary>Records that the person typed this field's value in keypaste's prompt at an agent's request, until the value changes. Call <see cref="Save"/> to persist it.</summary>
    /// <param name="name">The entry.</param>
    /// <param name="field">The field, by the name an agent asks for it.</param>
    /// <param name="mark">The agent and the day.</param>
    /// <exception cref="VaultException">No entry, or more than one, answers to that name, or it holds no such field.</exception>
    internal void MarkTypedFor(EntryName name, string field, TypedMark mark) =>
        Change(() => _interop.MarkTypedFor(name, field, mark), VaultEdit.Of(name));

    /// <summary>The agent the person typed this field's value for, or null when none did or the value has changed since.</summary>
    /// <param name="name">The entry.</param>
    /// <param name="field">The field, by the name an agent asks for it.</param>
    /// <returns>The mark, or null.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal TypedMark? TypedFor(EntryName name, string field)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(field);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.TypedFor(name, field);
        }
    }

    /// <summary>Records that an agent supplied this field's value and the person saved it, until the value changes. Call <see cref="Save"/> to persist it.</summary>
    /// <param name="name">The entry.</param>
    /// <param name="field">The field, by the name an agent asks for it.</param>
    /// <param name="mark">The agent and the day.</param>
    /// <exception cref="VaultException">No entry, or more than one, answers to that name, or it holds no such field.</exception>
    internal void MarkSuppliedBy(EntryName name, string field, TypedMark mark) =>
        Change(() => _interop.MarkSuppliedBy(name, field, mark), VaultEdit.Of(name));

    /// <summary>The agent that supplied this field's value, or null when none did or the value has changed since.</summary>
    /// <param name="name">The entry.</param>
    /// <param name="field">The field, by the name an agent asks for it.</param>
    /// <returns>The mark, or null.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal TypedMark? SuppliedBy(EntryName name, string field)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(field);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.SuppliedBy(name, field);
        }
    }

    /// <summary>Each field of an entry whose value an agent supplied, while it is still that value; one whose value changed since is left out.</summary>
    /// <param name="name">The entry.</param>
    /// <returns>The origins, by field; empty for an entry not here.</returns>
    public IReadOnlyList<FieldOrigin> FieldOrigins(EntryName name)
    {
        ArgumentNullException.ThrowIfNull(name);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _interop.SuppliedOrigins(name);
        }
    }

    /// <summary>When an entry was last changed, or null for one not here.</summary>
    /// <param name="name">The entry.</param>
    /// <returns>The time.</returns>
    public DateTimeOffset? ModifiedAt(EntryName name)
    {
        ArgumentNullException.ThrowIfNull(name);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _interop.EntryModified(name);
        }
    }

    /// <summary>What tells whether an entry was saved again since it was last read, or null for one not here.</summary>
    /// <param name="name">The entry.</param>
    internal string? VersionOf(EntryName name)
    {
        ArgumentNullException.ThrowIfNull(name);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _interop.EntryVersion(name);
        }
    }

    /// <summary>The label of the agent whose approved save created this entry, or null when no agent's save did.</summary>
    /// <param name="name">The entry.</param>
    /// <returns>The label, or null.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal string? AgentThatCreated(EntryName name)
    {
        ArgumentNullException.ThrowIfNull(name);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.AgentThatCreated(name);
        }
    }

    /// <summary>How many values the person generated the generator history keeps; adding one past it deletes their oldest.</summary>
    public const int GeneratorHistoryCap = 100;

    /// <summary>The generator settings last used for an item, or null when it remembers none, or none it can still generate from.</summary>
    /// <param name="name">The item.</param>
    /// <returns>The settings, or null.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public SecretRecipe? ReadGeneratorSettings(EntryName name)
    {
        ArgumentNullException.ThrowIfNull(name);

        string? json;
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            json = _interop.ReadGeneratorSettings(name);
        }

        return json is not null && SecretRecipeJson.TryRead(json, out var recipe) ? recipe : null;
    }

    /// <summary>Remembers on an item the generator settings just used for it. Call <see cref="Save"/> to persist it.</summary>
    /// <param name="name">The item, outside keypaste's own groups.</param>
    /// <param name="recipe">The settings.</param>
    /// <returns>Whether anything changed: false when no item answers to the name, it is in a reserved group, or it already remembers these.</returns>
    /// <exception cref="ArgumentException">The recipe cannot be generated from.</exception>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    /// <remarks>
    /// Kept in the entry's custom data, which KeePassXC keeps and ignores. The entry as it was is kept in its history and the
    /// change stamped as an edit, since a merge with another copy joins changes only from a version both keep.
    /// </remarks>
    public bool RememberGeneratorSettings(EntryName name, SecretRecipe recipe) =>
        RememberGeneratorSettings(name, recipe, keepRevision: true);

    /// <summary>Remembers settings as <see cref="RememberGeneratorSettings(EntryName, SecretRecipe)"/> does, keeping no revision when <paramref name="keepRevision"/> is false: only right after this change wrote the same item and kept one, or created it.</summary>
    /// <param name="name">The item, outside keypaste's own groups.</param>
    /// <param name="recipe">The settings.</param>
    /// <param name="keepRevision">Whether to keep the item as it was in its history.</param>
    /// <returns>Whether anything changed.</returns>
    public bool RememberGeneratorSettings(EntryName name, SecretRecipe recipe, bool keepRevision)
    {
        ArgumentNullException.ThrowIfNull(name);

        if (!recipe.TryValidate(out var error))
        {
            throw new ArgumentException(error, nameof(recipe));
        }

        if (ReservedGroups.IsReserved(name.GroupPath))
        {
            return false;
        }

        var json = SecretRecipeJson.Write(recipe);
        return Change(() => _interop.WriteGeneratorSettings(name, json, keepRevision), changed => changed ? VaultEdit.Of(name) : null);
    }

    /// <summary>Keeps a generated value in the generator history, deleting the oldest past <see cref="GeneratorHistoryCap"/>. Call <see cref="Save"/> to persist it.</summary>
    /// <param name="value">The value.</param>
    /// <param name="itemUuid">The UUID of the item it was generated for, or null.</param>
    /// <returns>The kept value's id.</returns>
    /// <remarks>
    /// It is kept as a protected string in <see cref="ReservedGroups.Generated"/>, which no list, search, agent or browser
    /// reaches (THREATS T-71). An item's own edit is not touched.
    /// </remarks>
    public string KeepGenerated(SecretBuffer value, string? itemUuid) => KeepGenerated(value, itemUuid, field: null);

    /// <summary>Keeps a generated value as <see cref="KeepGenerated(SecretBuffer, string?)"/> does, for one custom field of the item.</summary>
    /// <param name="value">The value.</param>
    /// <param name="itemUuid">The UUID of the item it was generated for, or null.</param>
    /// <param name="field">The item's custom field it was generated for, or null for its password; a name, never a value.</param>
    /// <returns>The kept value's id.</returns>
    public string KeepGenerated(SecretBuffer value, string? itemUuid, string? field)
    {
        ArgumentNullException.ThrowIfNull(value);

        byte[] utf8 = new byte[Encoding.UTF8.GetByteCount(value.Value)];

        try
        {
            Encoding.UTF8.GetBytes(value.Value, utf8);
            return Change(() => _interop.KeepGenerated(utf8, itemUuid, field, GeneratorHistoryCap), _ => VaultEdit.Of());
        }
        finally
        {
            CryptographicOperations.ZeroMemory(utf8);
        }
    }

    /// <summary>How many values generated at browsers' requests the history keeps, apart from <see cref="GeneratorHistoryCap"/> of the person's own.</summary>
    public const int BrowserGeneratorHistoryCap = 20;

    /// <summary>
    /// Keeps a value generated at a paired browser's request in the generator history, deleting the oldest such value past
    /// <see cref="BrowserGeneratorHistoryCap"/> and never one the person generated (THREATS.md T-71). Call <see cref="Save"/> to persist it.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="pairing">The browser pairing it was generated for.</param>
    /// <returns>The kept value's id.</returns>
    public string KeepGeneratedForBrowser(SecretBuffer value, string pairing)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(pairing);

        byte[] utf8 = new byte[Encoding.UTF8.GetByteCount(value.Value)];

        try
        {
            Encoding.UTF8.GetBytes(value.Value, utf8);
            return Change(() => _interop.KeepGenerated(utf8, null, null, BrowserGeneratorHistoryCap, pairing), _ => VaultEdit.Of());
        }
        finally
        {
            CryptographicOperations.ZeroMemory(utf8);
        }
    }

    /// <summary>The generator history, newest first, without its values.</summary>
    /// <returns>Each kept value's id, time and item.</returns>
    public IReadOnlyList<GeneratedValue> ReadGeneratorHistory()
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.ReadGenerated();
        }
    }

    /// <summary>One value the generator history keeps.</summary>
    /// <param name="id">Its id, from <see cref="ReadGeneratorHistory"/>.</param>
    /// <returns>The value in a buffer the caller disposes, or null when the history no longer holds it.</returns>
    public SecretBuffer? ReadGenerated(string id)
    {
        ArgumentNullException.ThrowIfNull(id);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.ReadGeneratedValue(id);
        }
    }

    /// <summary>Deletes one value from the generator history for good. Call <see cref="Save"/> to persist it.</summary>
    /// <param name="id">Its id.</param>
    /// <returns>Whether the history held it.</returns>
    public bool ForgetGenerated(string id)
    {
        ArgumentNullException.ThrowIfNull(id);

        return Change(() => _interop.ForgetGenerated(id), forgotten => forgotten ? VaultEdit.Of() : null);
    }

    /// <summary>Deletes every value in the generator history for good. Call <see cref="Save"/> to persist it.</summary>
    /// <returns>How many were deleted.</returns>
    /// <remarks>Backups and synced copies keep them until they roll over (THREATS T-71).</remarks>
    public int ClearGeneratorHistory() =>
        Change(() => _interop.ClearGenerated(), count => count > 0 ? VaultEdit.Of() : null);

    /// <summary>Whether an item's switch lists it on any page of its registrable domain in a browser.</summary>
    /// <param name="name">The item.</param>
    /// <returns>Whether it is on, or null when no item answers to the name.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public bool? ReadAnyPageOnDomain(EntryName name)
    {
        ArgumentNullException.ThrowIfNull(name);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.ReadAnyPageOnDomain(name);
        }
    }

    /// <summary>Turns on or off an item's switch listing it on any page of its registrable domain in a browser. Call <see cref="Save"/> to persist it.</summary>
    /// <param name="name">The item, outside keypaste's own groups.</param>
    /// <param name="on">Whether it is listed on every page of its registrable domain, not only its own host and subdomains.</param>
    /// <returns>Whether anything changed.</returns>
    /// <remarks>
    /// Kept in the entry's custom data, which KeePassXC keeps and ignores, with the entry as it was kept in its history. A widened
    /// login is listed on every page of the domain, which the page's list names (THREATS.md T-58).
    /// </remarks>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public bool SetAnyPageOnDomain(EntryName name, bool on)
    {
        ArgumentNullException.ThrowIfNull(name);

        return !ReservedGroups.IsReserved(name.GroupPath)
            && Change(() => _interop.WriteAnyPageOnDomain(name, on), changed => changed ? VaultEdit.Of(name) : null);
    }

    /// <summary>Adds a login a browser's page held, or a draft of one, to a folder the vault has. Call <see cref="Save"/> to persist it.</summary>
    /// <param name="entry">Its folder, title, username, password and website.</param>
    /// <param name="draft">Whether it is a draft a sign-up kept, until the person saves or cancels it (THREATS.md T-71).</param>
    /// <param name="email">The email kept in its Email field, or null for none.</param>
    /// <returns>Its name, under the title asked or the first <c>title (2)</c> and on that the folder doesn't hold, with its UUID.</returns>
    /// <exception cref="VaultException">The folder is missing. Nothing is changed.</exception>
    internal EntryName AddBrowserLogin(VaultEntry entry, bool draft, string? email = null)
    {
        ArgumentNullException.ThrowIfNull(entry);

        EntryName? added = null;
        Change(
            () =>
            {
                var (title, uuid) = _interop.AddBrowserLogin(entry, draft, email);
                added = new EntryName(entry.GroupPath, title) { Uuid = uuid };
                return true;
            },
            _ => VaultEdit.Of(added));
        return added!;
    }

    /// <summary>Adds an Email field to an item that has none, right after a write to it, whose history revision it shares. Call <see cref="Save"/> to persist it.</summary>
    /// <param name="name">The item.</param>
    /// <param name="email">The email.</param>
    /// <returns>Whether it was added; an Email field already there is left alone.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal bool AddEmailToLastEdit(EntryName name, string email) =>
        Change(() => _interop.AddEmailToLastEdit(name, email), added => added ? VaultEdit.Of(name) : null);

    /// <summary>Marks an item as a browser's draft login, or no longer one. Call <see cref="Save"/> to persist it.</summary>
    /// <param name="name">The item.</param>
    /// <param name="on">Whether it is a draft.</param>
    /// <param name="keepRevision">Whether to keep the item as it was in its history first; false only right after a write to it that kept one.</param>
    /// <returns>Whether anything changed.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal bool MarkBrowserDraft(EntryName name, bool on, bool keepRevision) =>
        Change(() => _interop.WriteBrowserDraft(name, on, keepRevision), changed => changed ? VaultEdit.Of(name) : null);

    /// <summary>Sets an entry's expiry. A test seam; KeePassXC is what writes expiry.</summary>
    internal void SetExpiryUnchecked(EntryName name, DateTimeOffset? expires) =>
        Change(() => _interop.SetExpiryUnchecked(name, expires), VaultEdit.Of(name));

    /// <summary>Sets an entry's Auto-Type settings. A test seam; keypaste writes none, and KeePass and KeePassXC are what write them.</summary>
    internal void SetAutoTypeUnchecked(EntryName name, bool enabled, bool obfuscated, string sequence, IReadOnlyList<(string Window, string Sequence)> associations) =>
        Change(() => _interop.SetAutoTypeUnchecked(name, enabled, obfuscated, sequence, associations), VaultEdit.Of(name));

    /// <summary>Sets a group's Auto-Type settings. A test seam; keypaste writes none, and KeePass and KeePassXC are what write them.</summary>
    internal void SetGroupAutoTypeUnchecked(string groupPath, bool? enabled, string sequence) =>
        Change(() => _interop.SetGroupAutoTypeUnchecked(groupPath, enabled, sequence));

    /// <summary>Sets a group's notes. A test seam; KeePass and KeePassXC are what write them.</summary>
    internal void SetGroupNotesUnchecked(string groupPath, string notes) =>
        Change(() => _interop.SetGroupNotesUnchecked(groupPath, notes));

    /// <summary>Sets custom fields without <see cref="FieldNameRules"/>. A test seam; KeePassXC is what writes its own attributes, such as <c>otp</c>.</summary>
    internal void SetFieldsUnchecked(EntryName name, IReadOnlyList<FieldWrite> writes) =>
        Change(() => _interop.SetFields(name, writes), VaultEdit.Of(name));

    /// <summary>Adds a group without applying any of the rules. A test seam; nothing else uses it.</summary>
    /// <remarks>
    /// Two sibling groups of one name is a shape KDBX permits, KeePassXC makes and keypaste refuses
    /// to create, and keypaste still has to have an answer for a vault that holds one. Internal so a test can
    /// build one, as with <see cref="SetRecyclesDeletedEntries"/>.
    /// </remarks>
    internal void AddGroupUnchecked(string parentGroupPath, string name) =>
        Change(() => _interop.AddGroupUnchecked(parentGroupPath, name));

    /// <summary>Moves a whole group into the recycle bin, as KeePassXC deletes one. A test seam; keypaste itself puts no group there.</summary>
    internal void RecycleGroupUnchecked(string groupPath) =>
        Change(() => _interop.RecycleGroupUnchecked(groupPath));

    /// <summary>Everything in the recycle bin, or an empty list when there is nothing to recover.</summary>
    /// <remarks>
    /// The rows carry no field values — see <see cref="RecycledEntry"/>. A restored entry is read
    /// back through <see cref="Find(EntryName)"/> like any other.
    /// </remarks>
    public IReadOnlyList<RecycledEntry> ReadRecycled()
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.ReadRecycled();
        }
    }

    /// <summary>What one recycled entry is and which fields it holds, without a value, or null when the bin holds no such entry.</summary>
    /// <param name="id">The identity from <see cref="ReadRecycled"/>.</param>
    public RecycledItem? FindRecycled(RecycledEntryId id)
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.FindRecycled(id);
        }
    }

    /// <summary>One field's value of one recycled entry, for a person who asks to see or copy it in the Trash.</summary>
    /// <param name="id">The identity from <see cref="ReadRecycled"/>.</param>
    /// <param name="field">The field's name, as <see cref="RecycledItem"/> gives it.</param>
    /// <returns>The value, or null when the bin holds no such entry or it no such field.</returns>
    public string? ReadRecycledField(RecycledEntryId id, string field)
    {
        ArgumentNullException.ThrowIfNull(field);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.ReadRecycledField(id, field);
        }
    }

    /// <summary>Where one recycled entry's custom field that is a reference leads, as <see cref="FollowReference"/> follows it.</summary>
    /// <param name="id">The identity from <see cref="ReadRecycled"/>.</param>
    /// <param name="field">The custom field's name.</param>
    /// <returns>The source and its field, or why it leads nowhere; null when there is no such item or field, or it holds no reference.</returns>
    public FollowedReference? FollowRecycledReference(RecycledEntryId id, string field)
    {
        ArgumentNullException.ThrowIfNull(field);

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return _interop.FollowRecycledReference(id, field);
        }
    }

    /// <summary>Puts a recycled entry back. Call <see cref="Save"/> to persist it.</summary>
    /// <param name="id">The identity from <see cref="ReadRecycled"/>.</param>
    /// <returns>What happened to the entry. Nothing is changed unless this is a restore.</returns>
    public RestoreOutcome RestoreRecycled(RecycledEntryId id)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        EntryName? restored = null;
        return Change(
            () => _interop.RestoreRecycled(id, out restored),
            _ => restored is null ? null : VaultEdit.Of(restored));
    }

    /// <summary>Removes one recycled entry and its history for good. Call <see cref="Save"/> to
    /// persist it.</summary>
    /// <param name="id">The identity from <see cref="ReadRecycled"/>.</param>
    /// <returns><see langword="true"/> if an entry was removed.</returns>
    /// <remarks>
    /// Irreversible, and the only route to that: an entry has to be in the bin before this can
    /// reach it, so losing a value takes two deliberate acts rather than one.
    /// </remarks>
    public bool PurgeRecycled(RecycledEntryId id)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return Change(() => _interop.PurgeRecycled(id), purged => purged ? VaultEdit.Of() : null);
    }

    /// <summary>Whether <see cref="RemoveEntry(EntryName)"/> moves an entry to the recycle bin, where it can be restored, rather than deleting it.</summary>
    internal bool RecyclesItems
    {
        get
        {
            lock (_state)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return _interop.RecyclesItems;
            }
        }
    }

    /// <summary>Removes everything in the recycle bin for good. Call <see cref="Save"/> to persist
    /// it.</summary>
    /// <returns>The number of entries removed.</returns>
    public int EmptyRecycleBin()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var changed = false;
        return Change(() => _interop.EmptyRecycleBin(out changed), _ => changed ? VaultEdit.Of() : null);
    }

    /// <summary>Whether something else has written to <see cref="Path"/> since this vault read
    /// it.</summary>
    /// <remarks>
    /// <see langword="false"/> for a vault from <see cref="Create(VaultClaim, string, ReadOnlySpan{char})"/> that has never been saved, and for
    /// a file that is gone or could not be read, of which nothing can be said. A save asks for itself rather than resting on this answer: it
    /// takes a file it can't read for a failed attempt, waits a moment and tries again, and gives up, leaving the file alone, when that doesn't pass.
    /// A detector, not a lock, which KDBX does not define: a save reads the file again across every wait and before its rename, and
    /// looks at it once more after that read, so what stays open is a writer that commits between that last look and the rename.
    /// </remarks>
    public bool HasFileChangedSinceOpen() => HasFileChanged(IsAnotherFile);

    private bool HasFileChanged(KeePassInterop.ChangeCheck isAnotherFile)
    {
        try
        {
            return _stamp is not null && isAnotherFile(null, null);
        }
        catch (UnreadableVaultFileException)
        {
            return false;
        }
    }

    /// <summary><see cref="HasFileChangedSinceOpen"/> as a save asks it, a <see cref="KeePassInterop.ChangeCheck"/>.</summary>
    /// <remarks>Before the first confirmed save, only the exact bytes of an unconfirmed save can be this vault's.</remarks>
    /// <exception cref="UnreadableVaultFileException">The file is there and cannot be read.</exception>
    /// <exception cref="FileNotFoundException">The file about to be replaced is gone, so one that arrives now would be replaced unseen.</exception>
    private bool IsAnotherFile(string? replacing, Action? beforeLastLook) => IsAnotherFile(_stamp ?? _interop.UnconfirmedFirstSave, replacing, beforeLastLook);

    /// <summary>Whether the vault's path holds other bytes than those with the digest <paramref name="expected"/>, or any at all where it is null.</summary>
    private bool IsAnotherFile(byte[]? expected, string? replacing, Action? beforeLastLook)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (expected is not { } stamp)
        {
            return File.Exists(replacing ?? Path);
        }

        try
        {
            return !VaultFiles.StillHolds(replacing ?? Path, stamp, beforeLastLook);
        }
        catch (Exception ex) when (replacing is null && ex is (FileNotFoundException or DirectoryNotFoundException))
        {
            // Nothing there to lose, so the save writes a first file, which replaces none that arrives.
        }

        beforeLastLook?.Invoke();
        return false;
    }

    /// <summary>Writes the vault to <see cref="Path"/>, encrypted, unless something else wrote
    /// there first.</summary>
    /// <remarks>
    /// Two saves of the same content differ byte for byte: the master seed, the nonces and the keys made from
    /// them are new on every write. The salt is new only with a new key, new settings or a hardware key.
    /// On <see cref="VaultChangedOnDiskException"/> nothing is written; a caller that has asked a
    /// person and been told to go ahead calls <see cref="SaveOverwriting"/>.
    /// </remarks>
    /// <exception cref="VaultChangedOnDiskException">Something else wrote to <see cref="Path"/>.</exception>
    public void Save()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ThrowIfRekeyed();

        // The check is handed to the retry loop, not just made before it. The name a save contends
        // for is most often held by another process saving this same vault, so a retry that waits
        // that out and then writes reverts it — see KeePassInterop.Save.
        Commit(IsAnotherFile, null, KeePassInterop.SaveAttempts, backUp: !_backedUp);
    }

    /// <summary>Changes the bytes a save produced, so a test can stand in for a writer that made a bad file.</summary>
    internal Func<byte[], byte[]>? AfterSerializing { set => _interop.AfterSerializing = value; }

    /// <summary>Called once a save has read the file it is about to replace and before its last look at it, so a test can replace the file there.</summary>
    internal Action? BeforeLastLook { set => _interop.BeforeLastLook = value; }

    /// <summary>Called once a save has written its file and before it replaces the vault, so a test can open the file there.</summary>
    internal Action? WhenWritten { set => _interop.WhenWritten = value; }

    /// <summary>Called once a save has put its file at <see cref="Path"/> and before it looks for it there, so a test can take it.</summary>
    internal Action? AfterReplacing { set => _interop.AfterReplacing = value; }

    /// <summary>Called with the file a save writes, before its flush, so a test can fail the write as a full disk does.</summary>
    internal Action<string>? WhileWriting { set => _interop.WhileWriting = value; }

    /// <summary>Writes the vault over the file a person was asked about, once a copy of that file is kept, and over no other.</summary>
    /// <param name="asked">The SHA-256 of the file they were asked about, or null when there was none.</param>
    /// <remarks>
    /// For a caller that has put the choice to a person and been told to proceed, and for nothing
    /// else: one reaching for this to avoid handling <see cref="VaultChangedOnDiskException"/> has
    /// turned an audible data loss back into a silent one.
    /// </remarks>
    /// <exception cref="VaultChangedOnDiskException">Another file is there than the one asked about. Nothing was written.</exception>
    public void SaveOverwriting(byte[]? asked)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ThrowIfRekeyed();

        // Always with a copy, whatever this unlock has kept and however recent: it is what somebody needs when overwriting was the wrong choice.
        Commit((replacing, beforeLastLook) => IsAnotherFile(asked, replacing, beforeLastLook), null, KeePassInterop.SaveAttempts, backUp: true, applyFloor: false);
    }

    /// <summary>Changes what unlocks this vault: its master password, its keyfile, its hardware key, or several.</summary>
    /// <param name="change">What to change.</param>
    /// <param name="newPassword">The new master password; read only when <see cref="VaultAccessChange.SetPassword"/> is set.</param>
    /// <param name="confirmation">The same password, typed again.</param>
    /// <returns>What happened, and on success the kept copy of the file that was replaced.</returns>
    /// <exception cref="VaultChangedOnDiskException">Something else wrote to <see cref="Path"/>. Nothing was written.</exception>
    /// <exception cref="VaultAccessUnconfirmedException">The file was replaced and then did not open with the new credentials.</exception>
    /// <exception cref="VaultException">The backup, the check of the new bytes or the write failed; the vault is as it was, or the message says what opens it.</exception>
    /// <remarks>
    /// <para>
    /// <b>A password is never taken away.</b> A vault that has one keeps one, and a vault a keyfile
    /// alone protects may change its keyfile but loses it only for a password. Only a keyfile that
    /// already exists is attached, and never one keyed by its hash. A hardware key
    /// is attached only while a key with that slot is connected, and is asked once, by the save.
    /// </para>
    /// <para>
    /// The save always keeps the file it replaces, like <see cref="SaveOverwriting"/>, but refuses a
    /// changed file like <see cref="Save"/>. Once the vault has been replaced this object is
    /// sealed: every later write throws, and the vault is opened again with the new credentials.
    /// </para>
    /// </remarks>
    public VaultAccessResult ChangeAccess(
        VaultAccessChange change, ReadOnlySpan<char> newPassword, ReadOnlySpan<char> confirmation) =>
        ChangeAccess(change, newPassword, confirmation, duringAttempt: null);

    /// <summary>
    /// <see cref="ChangeAccess(VaultAccessChange, ReadOnlySpan{char}, ReadOnlySpan{char})"/>, with a
    /// hook inside each write attempt so a test can act between the backup and the write.
    /// </summary>
    internal VaultAccessResult ChangeAccess(
        VaultAccessChange change,
        ReadOnlySpan<char> newPassword,
        ReadOnlySpan<char> confirmation,
        Action<int>? duringAttempt)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(change);
        ThrowIfRekeyed();

        var keyfilePath = change.Keyfile == AccessKeyfileChange.Attach && !string.IsNullOrEmpty(change.KeyfilePath)
            ? System.IO.Path.GetFullPath(change.KeyfilePath)
            : null;

        if (_stamp is null)
        {
            throw new VaultException("This vault has not been saved yet, so there is no file to change.");
        }

        ThrowIfReadOnly();

        if (RefuseAccessChange(change, keyfilePath, newPassword, confirmation) is { } refused)
        {
            return refused;
        }

        if (HasFileChangedSinceOpen())
        {
            throw new VaultChangedOnDiskException();
        }

        var keyfileAfter = change.Keyfile switch
        {
            AccessKeyfileChange.Attach => keyfilePath,
            AccessKeyfileChange.Remove => null,
            _ => _interop.KeyfilePath,
        };

        var hardwareKeyAfter = change.HardwareKeyChange switch
        {
            AccessHardwareKeyChange.Attach => change.HardwareKey,
            AccessHardwareKeyChange.Remove => null,
            _ => _interop.HardwareKey,
        };

        // Nothing released under the old factors is reused under the new ones, and nothing
        // is read from this vault while its file is being replaced.
        bool wasPending;
        Action? putBackIconsKey;
        lock (_state)
        {
            // Whoever holds an old copy and its old password can read the key in it, so the saved website icons get another in this save.
            // No edit names it, since the person changed no item.
            putBackIconsKey = SiteIcons.SiteIconKey.Replace(new VaultUpkeep(_interop));
            wasPending = _pending;
            _pending = true;
            _changes++;
        }

        Edited?.Invoke(this, VaultEdit.Everything);

        var keepKeyfile = change.Keyfile == AccessKeyfileChange.Keep;
        var pending = change.SetPassword
            ? WithUtf8Password(newPassword, utf8 => _interop.ChangeKey(utf8, keyfileAfter, keepKeyfile, hardwareKeyAfter))
            : _interop.ChangeKey(null, keyfileAfter, keepKeyfile, hardwareKeyAfter);

        _lastKept = null;
        try
        {
            Commit(IsAnotherFile, null, KeePassInterop.SaveAttempts, duringAttempt,
                backUp: true, applyFloor: false, keyChange: pending);
        }
        catch (VaultException ex) when (!pending.Committed && _lastKept is { } copy && ex is not VaultBackupException)
        {
            if (NotChanged(ex, KeePassInterop.WhichOpens(pending, Path, _stamp), copy.Path) is { } said)
            {
                throw new VaultException($"{ex.Message} {said}", ex);
            }

            throw;
        }
        finally
        {
            if (pending.Committed)
            {
                _rekeyed = true;
                SiteIcons.SavedSiteIcons.Delete(_claim!.Home, _claim.Vault);
            }
            else
            {
                _interop.Revert(pending);

                lock (_state)
                {
                    if (!_disposed)
                    {
                        putBackIconsKey?.Invoke();
                    }

                    _pending = wasPending;
                }
            }
        }

        var kept = _lastKept ?? throw new VaultException("The vault was changed without keeping the file it replaced.");

        try
        {
            _interop.ConfirmOnDisk(pending);
        }
        catch (VaultException ex)
        {
            throw new VaultAccessUnconfirmedException(kept, ex);
        }

        return new VaultAccessResult(VaultAccessOutcome.Changed, kept, default);
    }

    /// <summary>What a failed access change says of the vault as it is on disk, by which credentials open it; null when the failure says it all.</summary>
    private static string? NotChanged(VaultException failure, KeyOnDisk opens, string copy) => opens switch
    {
        KeyOnDisk.Old when failure is VaultChangedOnDiskException => null,
        KeyOnDisk.Old => $"The vault is unchanged; a copy of it was kept at '{copy}'.",
        KeyOnDisk.New => $"The vault's file opens with the new credentials. Its previous version is kept at '{copy}' and opens with the old ones.",
        KeyOnDisk.NoFile => $"The copy at '{copy}' opens with the old credentials.",
        KeyOnDisk.NoFileButPut => $"The copy at '{copy}' opens with the old credentials, and the file that program took with the new ones.",
        _ => $"keypaste can't tell which credentials open the vault's file now, so try the new ones, then the old ones. The copy at '{copy}' opens with the old ones.",
    };

    private VaultAccessResult? RefuseAccessChange(
        VaultAccessChange change, string? keyfilePath, ReadOnlySpan<char> newPassword, ReadOnlySpan<char> confirmation)
    {
        if (!change.SetPassword && change.Keyfile == AccessKeyfileChange.Keep && change.HardwareKeyChange == AccessHardwareKeyChange.Keep)
        {
            return Refused(VaultAccessOutcome.NothingToChange);
        }

        if (change.Keyfile == AccessKeyfileChange.Remove && _interop.KeyfilePath is null)
        {
            return Refused(VaultAccessOutcome.NoKeyfileToRemove);
        }

        if (change.HardwareKeyChange == AccessHardwareKeyChange.Remove && _interop.HardwareKey is null)
        {
            return Refused(VaultAccessOutcome.NoHardwareKeyToRemove);
        }

        var passwordAfter = change.SetPassword || _interop.KeyHasPassword;
        var keyfileAfter = change.Keyfile == AccessKeyfileChange.Attach
            || (change.Keyfile == AccessKeyfileChange.Keep && _interop.KeyfilePath is not null);

        if ((change.Keyfile == AccessKeyfileChange.Remove || change.HardwareKeyChange == AccessHardwareKeyChange.Remove)
            && !passwordAfter && !keyfileAfter)
        {
            return Refused(VaultAccessOutcome.WouldLeaveNoPassword);
        }

        if (change.Keyfile == AccessKeyfileChange.Attach && RefuseAttaching(Path, keyfilePath) is { } refusedKeyfile)
        {
            return refusedKeyfile;
        }

        if (change.HardwareKeyChange == AccessHardwareKeyChange.Attach)
        {
            var attached = change.HardwareKey
                ?? throw new ArgumentException("A hardware key to attach is required.", nameof(change));

            if (!attached.IsConnected())
            {
                return Refused(VaultAccessOutcome.HardwareKeyNotFound);
            }
        }

        if (change.SetPassword && newPassword.IsEmpty)
        {
            return Refused(VaultAccessOutcome.EmptyPassword);
        }

        if (change.SetPassword && !newPassword.SequenceEqual(confirmation))
        {
            return Refused(VaultAccessOutcome.PasswordsDoNotMatch);
        }

        return null;

        static VaultAccessResult Refused(VaultAccessOutcome outcome, KeyfileInspection keyfile = default) =>
            new(outcome, null, keyfile);
    }

    /// <summary>Why <paramref name="keyfilePath"/> may not become a factor of the vault at <paramref name="vaultPath"/>, or null when it may.</summary>
    /// <remarks>
    /// One rule for attaching a keyfile to an existing vault and for creating one with it: only a file
    /// that exists, is not the vault or one of its copies, and is not keyed by its hash.
    /// </remarks>
    internal static VaultAccessResult? RefuseAttaching(string vaultPath, string? keyfilePath)
    {
        if (keyfilePath is null)
        {
            return Refused(VaultAccessOutcome.KeyfileUnusable, new KeyfileInspection(KeyfileOutcome.Missing, default));
        }

        if (VaultBackups.BelongsTo(vaultPath, keyfilePath))
        {
            return Refused(VaultAccessOutcome.KeyfileIsThisVault);
        }

        var inspection = VaultKeyfile.Inspect(keyfilePath);
        if (!inspection.Accepted)
        {
            return Refused(VaultAccessOutcome.KeyfileUnusable, inspection);
        }

        return inspection.IsFragile ? Refused(VaultAccessOutcome.KeyfileIsFragile, inspection) : null;

        static VaultAccessResult Refused(VaultAccessOutcome outcome, KeyfileInspection keyfile = default) =>
            new(outcome, null, keyfile);
    }

    private void ThrowIfRekeyed()
    {
        if (_rekeyed)
        {
            throw new VaultException(
                "This vault's access was changed; open it again with the new credentials before saving.");
        }
    }

    /// <summary>Writes an exact encrypted copy of the saved vault to a new file.</summary>
    /// <param name="destination">A path nothing occupies, outside this vault's backup directory.</param>
    /// <exception cref="VaultChangedOnDiskException">
    /// The file is no longer what this vault opened or last saved, so the copy would be somebody
    /// else's vault. Nothing was written.
    /// </exception>
    /// <exception cref="VaultException">The destination was refused or could not be written.</exception>
    /// <remarks>
    /// <para>
    /// The file's bytes and not a fresh serialisation, for <see cref="VaultBackups"/>' reason, so the
    /// copy opens with this vault's master password. Read once: the bytes compared with what was
    /// opened are the bytes written, and a second read would be a second chance to disagree.
    /// </para>
    /// <para>
    /// The refusals take no override. The backup directory is refused by where it is and not by what
    /// the file is called: a name <see cref="VaultBackups.List"/> recognises there would be pruned as
    /// a backup, and any other would sit among them looking like one.
    /// </para>
    /// </remarks>
    public void ExportTo(string destination)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ThrowIfRekeyed();
        ArgumentException.ThrowIfNullOrEmpty(destination);

        if (_stamp is not { } stamp)
        {
            throw new VaultException("This vault has not been saved yet, so there is no file to copy.");
        }

        destination = System.IO.Path.GetFullPath(destination);
        RefuseAsExportDestination(destination);

        byte[] bytes;
        try
        {
            bytes = VaultFiles.ReadAllBytes(Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new VaultException($"Could not read '{Path}' to copy it: {ex.Message}", ex);
        }

        if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(bytes), stamp))
        {
            throw new VaultChangedOnDiskException(
                "The vault file changed since it was opened, so the copy would not be the vault on screen.");
        }

        WriteNew(destination, bytes);
    }

    private void RefuseAsExportDestination(string destination)
    {
        if (PathIdentity.SameFile(destination, Path))
        {
            throw new VaultException("That is the vault itself. Nothing was written; name another file.");
        }

        // The directory's own name too: a file there would stop the directory ever being created, and
        // a save that cannot keep a backup does not happen.
        if (VaultBackups.BelongsTo(Path, destination))
        {
            throw new VaultException(
                "That is this vault's backup directory. Nothing was written; choose another folder.");
        }

        if (File.Exists(destination) || Directory.Exists(destination))
        {
            throw new VaultException($"'{destination}' already exists. Nothing was written; name a new file.");
        }
    }

    private static void WriteNew(string destination, byte[] bytes)
    {
        try
        {
            VaultFiles.WriteNew(destination, bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new VaultException($"Could not write '{destination}': {ex.Message}", ex);
        }
    }

    /// <summary>Whether <see cref="Find(string)"/> finds an entry at this path, told without reading its values.</summary>
    /// <param name="entryPath">The path.</param>
    /// <exception cref="VaultException">More than one entry answers to that path.</exception>
    internal bool HoldsPath(string entryPath)
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return ResolveByPath(_interop.ReadNamesAt(entryPath), entryPath) is not null;
        }
    }

    /// <summary>
    /// The whole of what a typed path means, in one place. Reading and removing ask this same question
    /// so they cannot reach different answers about the same file — three resolvers that disagreed is
    /// the duplicate-name defect, and a fourth would be the same mistake again.
    /// </summary>
    private static T? ResolveByPath<T>(IReadOnlyList<T> found, string entryPath)
        where T : class
    {
        if (found.Count > 1)
        {
            throw new VaultException(
                $"'{entryPath}' names more than one item: a title containing a separator and " +
                "a group of that name produce the same path. Rename one of them in KeePassXC.");
        }

        return found.Count == 0 ? null : found[0];
    }

    /// <summary>Saves, resolving a conflict from inside the retry wait rather than on a timer.</summary>
    /// <remarks>
    /// Exists so a test of a save racing another program's save can hold the vault's name, and then release
    /// or commit at the one instant that makes the outcome deterministic: after an attempt has been
    /// refused and before the vault is re-read. A timer cannot do it: which of a save's checks a
    /// commit at an unknown instant meets decides the outcome, and the test flakes.
    /// </remarks>
    /// <param name="waitBetweenAttempts">
    /// Called instead of sleeping, so a test can act at the one deterministic instant.
    /// </param>
    /// <param name="attempts">
    /// The retry budget. Defaults to the shipped one; a test pins it to 1, so a green run proves the
    /// contention is gone rather than that the budget outlasted it. Reachable only through
    /// <c>InternalsVisibleTo</c> — it is not a knob a consumer or a command line can turn, because
    /// a smaller budget is strictly worse in production and a larger one hides the contention that test catches.
    /// </param>
    /// <param name="duringAttempt">
    /// Called inside each attempt, after the gate is taken and before it writes, so a test can hold
    /// the gate the way a slow attempt does or land another program's save after the re-read.
    /// </param>
    /// <param name="afterReplacing">
    /// Called once the file is replaced and before this vault takes its new stamp, so a test can land
    /// another program's write in that gap.
    /// </param>
    internal void SaveWaiting(
        Action<int>? waitBetweenAttempts,
        int attempts = KeePassInterop.SaveAttempts,
        Action<int>? duringAttempt = null,
        Action? afterReplacing = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ThrowIfRekeyed();

        Commit(IsAnotherFile, waitBetweenAttempts, attempts, duringAttempt, backUp: !_backedUp, afterReplacing: afterReplacing);
    }

    private void Commit(
        KeePassInterop.ChangeCheck hasChangedOnDisk,
        Action<int>? waitBetweenAttempts,
        int attempts,
        Action<int>? duringAttempt = null,
        bool backUp = false,
        bool applyFloor = true,
        KeePassInterop.KeyChange? keyChange = null,
        Action? afterReplacing = null)
    {
        ThrowUnlessHeld();

        // Before the bytes are made, which can ask a hardware key for its touch.
        ThrowIfReadOnly();

        var clock = new SaveClock();
        var succeeded = false;
        bool dropsForeignData;
        bool replacesOldFormat;
        bool changesKeyDerivation;
        bool upgradesFormat;
        VaultBackup? keptBeforeSave = null;

        lock (_state)
        {
            dropsForeignData = _holdsForeignData;
            replacesOldFormat = _isOldFormat;
            changesKeyDerivation = _keyDerivationChanged;
            upgradesFormat = _upgradesFormat;
        }

        var mustKeepCopy = dropsForeignData || replacesOldFormat || changesKeyDerivation || upgradesFormat;
        long usesWritten;

        try
        {
            if (clock.Check(() => HasFileChanged(hasChangedOnDisk)))
            {
                throw new VaultChangedOnDiskException();
            }

            BeforeEachSave?.Invoke(this);

            lock (_state)
            {
                foreach (var upkeep in _beforeEachWrite)
                {
                    upkeep(new VaultUpkeep(_interop));
                }

                _upkeeps++;

                _writing = true;

                // A use counted while the bytes are produced may miss them, so only those counted before stay written.
                usesWritten = _usesCounted;
            }

            // An edit on another thread while the bytes are made has them made again; one made after them stays pending and out of the merge base.
            KeePassInterop.MergeBase? written = null;
            var changesWritten = 0L;
            var stamp = _interop.Save(
                _state,
                _baseKey,
                hasChangedOnDisk, waitBetweenAttempts, clock, attempts, duringAttempt,
                backUp || mustKeepCopy ? Keep : null,
                keyChange,
                () => _changes,
                taken => (written, changesWritten) = (taken, _changes),
                hadFile: _stamp is not null);
            _claim!.RememberSaveCount(_interop.SaveCount);
            afterReplacing?.Invoke();

            lock (_state)
            {
                _stamp = stamp;
                _savedAt = WrittenAt(Path);
                _base = written!;
                _pending = _changes != changesWritten;
                _usesSaved = usesWritten;
                _changes++;
                _writing = false;
                _unflushed = !_interop.LastSaveFlushedItsFolder;

                if (changesKeyDerivation)
                {
                    _keyDerivationChanged = false;
                }

                if (upgradesFormat)
                {
                    _upgradesFormat = false;
                }

                if (dropsForeignData || replacesOldFormat)
                {
                    _holdsForeignData = false;
                    _isOldFormat = false;
                    _leftBehind = keptBeforeSave is null ? null : new VaultLeftBehind(keptBeforeSave, dropsForeignData, replacesOldFormat);
                }
            }

            succeeded = true;
        }
        finally
        {
            if (!succeeded)
            {
                lock (_state)
                {
                    _writing = false;
                }
            }

            clock.Publish(succeeded);
        }

        Saved?.Invoke(this, EventArgs.Empty);

        void Keep(string path) => keptBeforeSave = PreserveBefore(path, applyFloor && !mustKeepCopy, dropsForeignData || replacesOldFormat || upgradesFormat);
    }

    private void ThrowUnlessHeld()
    {
        if (_claim is null)
        {
            throw new InvalidOperationException("This vault was opened read-only, so keypaste never saves it.");
        }

        if (!_claim.IsHeld)
        {
            throw new VaultException("This process no longer holds the vault, so nothing was saved.");
        }
    }

    private static DateTimeOffset? WrittenAt(string path)
    {
        try
        {
            return File.Exists(path) ? new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Keeps the bytes this save is about to replace, returning the copy or null when the floor left it out. Called with the save gate held.</summary>
    /// <remarks>
    /// <paramref name="applyFloor"/> is false only on the overwriting, merging and access-changing paths and for a save that leaves out
    /// another program's data, replaces a format older than KDBX 4 or changes the key derivation, and
    /// <see cref="_backedUp"/> is set only when the floor applies, so an overwriting save can neither
    /// be suppressed by an ordinary edit earlier in the unlock nor suppress one later in it.
    /// <paramref name="keepApart"/> keeps the copy out of rotation for the weeks <see cref="VaultLeftBehind"/> promises.
    /// </remarks>
    private VaultBackup? PreserveBefore(string path, bool applyFloor, bool keepApart)
    {
        var outcome = VaultBackups.Preserve(
            path, Clock.GetUtcNow(), applyFloor, out var createdDirectory, out _lastKept, keepApart);

        if (applyFloor)
        {
            _backedUp = true;
        }

        LastBackup = new VaultBackupReport(
            VaultBackups.DirectoryFor(path), outcome, createdDirectory, VaultBackups.Retained);
        return _lastKept;
    }

    /// <summary>Whether <see cref="Dispose"/> has begun, after which nothing reads or saves the vault while its key is released.</summary>
    public bool IsClosed => Volatile.Read(ref _disposed);

    /// <summary>Releases the vault's key material and decrypted contents, and those of a copy still being merged or reloaded from it.</summary>
    public void Dispose()
    {
        lock (_state)
        {
            if (_disposed)
            {
                return;
            }

            // First, so a save the copies' closing ends knows why.
            _disposed = true;

            foreach (var copy in _merging)
            {
                copy.Dispose();
            }

            _merging.Clear();

            _interop.Dispose();
            CryptographicOperations.ZeroMemory(_baseKey);
        }
    }

    /// <summary>Makes a change under the state lock and reports the entries it touched.</summary>
    /// <param name="apply">The change.</param>
    /// <param name="touched">What the outcome touched, or null when it changed nothing.</param>
    /// <returns>The outcome.</returns>
    /// <remarks>
    /// Until the next successful save the vault then holds something its file does not, and
    /// <see cref="ReadSaved(out IReadOnlyList{VaultEntry}?)"/> refuses it. <see cref="Edited"/> is raised outside the lock.
    /// </remarks>
    private T Change<T>(Func<T> apply, Func<T, VaultEdit?> touched)
    {
        T outcome;
        VaultEdit? edit;

        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            outcome = apply();
            edit = touched(outcome);

            if (edit is not null)
            {
                _pending = true;
                _changes++;
            }
        }

        if (edit is { Entries.Count: > 0 })
        {
            Edited?.Invoke(this, edit);
        }

        return outcome;
    }

    /// <summary><see cref="Change{T}(Func{T}, Func{T, VaultEdit?})"/> for a change that always changes something.</summary>
    private void Change(Action apply, VaultEdit? touched = null) =>
        Change(
            () =>
            {
                apply();
                return true;
            },
            _ => touched ?? VaultEdit.Of());

    /// <summary>Adds or replaces one attachment with what <paramref name="content"/> holds, under the cap, zeroing the buffer it was read into.</summary>
    private bool Attach(EntryName name, string attachment, Stream content, bool replacing, out bool keptInHistory, bool creating = false)
    {
        if (content.CanSeek && content.Length - content.Position > EntryAttachment.MaximumSize)
        {
            throw TooLargeToAttach();
        }

        // One byte past the cap, so content larger than it fills the buffer and is refused rather than cut short.
        byte[] buffer = new byte[EntryAttachment.MaximumSize + 1];

        try
        {
            int length = content.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);

            if (length > EntryAttachment.MaximumSize)
            {
                throw TooLargeToAttach();
            }

            bool kept = false;
            bool attached = Change(
                () =>
                {
                    if (creating)
                    {
                        if (_interop.FindEntry(name) is not null)
                        {
                            throw new VaultException($"'{name.Title}' is already in that group. Choose another title.");
                        }

                        _interop.AddEntry(new VaultEntry { GroupPath = name.GroupPath, Title = name.Title });
                        return _interop.SetAttachment(name, attachment, buffer, length, out kept, backUp: false) > 0;
                    }

                    if (_interop.ReadAttachments(name) is not { } current)
                    {
                        return false;
                    }

                    bool present = current.Any(held => string.Equals(held.Name, attachment, StringComparison.Ordinal));

                    if (present && !replacing)
                    {
                        throw new VaultException($"This item already has an attachment called {EntryNameSanitizer.Sanitize(attachment).Text}. Replace it instead.");
                    }

                    if (!present && replacing)
                    {
                        return false;
                    }

                    return _interop.SetAttachment(name, attachment, buffer, length, out kept) > 0;
                },
                done => done ? VaultEdit.Of(name) : null);

            keptInHistory = kept;
            return attached;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(buffer);
        }
    }

    /// <summary>Content over <see cref="EntryAttachment.MaximumSize"/>, as a sentence.</summary>
    private static VaultException TooLargeToAttach() =>
        new($"That file is larger than {EntryAttachment.MaximumSize / (1024 * 1024)} MiB, the most keypaste attaches.");

    /// <summary>Every live entry's lost project memberships, for <see cref="LostProjectTagCheck"/>.</summary>
    internal IReadOnlyList<LostProjectTag> ReadLostProjectTags() => InTurns(_interop.ReadLostProjectTags);

    /// <summary>Every live entry with notes, for <see cref="NoteKeyCheck"/>.</summary>
    internal IReadOnlyList<EntryNotes> ReadNotes() => InTurns(_interop.ReadNotes);

    /// <summary>Every live entry's password rating and expiry outside keypaste's own groups, for <see cref="PasswordHealthCheck"/>.</summary>
    internal IReadOnlyList<EntryPasswordHealth> ReadPasswordHealth() => InTurns(_interop.ReadPasswordHealth);

    /// <summary>Every live entry's expiry, URL, kind and needs-update tag outside keypaste's own groups, for <see cref="ItemReminderCheck"/>.</summary>
    internal IReadOnlyList<EntryReminderFacts> ReadReminderFacts() => InTurns(_interop.ReadReminderFacts);

    /// <summary>What one entry's move writes, or null with its refusals added.</summary>
    private (List<FieldWrite> Writes, string Notes)? PlanNoteMove(
        NoteKeyCheck check,
        EntryName name,
        IReadOnlyList<NoteKeyFinding> findings,
        List<NoteKeyRefusal> refusals)
    {
        // The name is what the finding said, so one renamed since the check goes round again rather than moving under a name it no longer has.
        if (_interop.ReadNotes(name) is not { } current || current.Uuid != findings[0].EntryUuid || !_interop.IsStillCalled(name))
        {
            refusals.AddRange(findings.Select(finding => new NoteKeyRefusal(finding, NoteKeyRefusalReason.EntryGone)));
            return null;
        }

        var parsed = NoteKeyCheck.Parse(current.Notes);
        var repeated = NoteKeyCheck.Repeated(parsed);
        List<ParsedNoteKey> moving = [];
        List<FieldWrite> writes = [];
        var before = refusals.Count;

        foreach (var finding in findings)
        {
            var key = parsed.FirstOrDefault(key => key.Line == finding.Line && key.Field == finding.Field && key.Kind == finding.Kind);

            if (!check.Matches(finding, current.Notes) || key is null)
            {
                refusals.Add(new NoteKeyRefusal(finding, NoteKeyRefusalReason.NotesChanged));
                continue;
            }

            if (repeated.Contains(key.Field))
            {
                refusals.Add(new NoteKeyRefusal(finding, NoteKeyRefusalReason.KeyRepeated));
                continue;
            }

            var existing = _interop.ReadCustomField(name, key.Field);

            if (existing is not null && existing != key.Value)
            {
                refusals.Add(new NoteKeyRefusal(finding, NoteKeyRefusalReason.FieldHoldsOtherValue));
                continue;
            }

            if (existing is null)
            {
                writes.Add(new FieldWrite(key.Field, key.Value, Protect: true));
            }

            moving.Add(key);
        }

        return refusals.Count > before ? null : (writes, NoteKeyCheck.Without(current.Notes, moving));
    }

    /// <summary>A refused field name or tag, as a sentence.</summary>
    private static VaultException Refused(string error) =>
        new(string.Concat(InvariantUpper.Of(error[0]).ToString(), error.AsSpan(1), "."));

    /// <summary>Whether a group path is <paramref name="groupPath"/> or lies inside it.</summary>
    private static bool IsBeneath(string candidate, string groupPath) =>
        string.Equals(candidate, groupPath, StringComparison.Ordinal)
        || candidate.StartsWith(groupPath + "/", StringComparison.Ordinal);

    /// <summary>Encodes the password to UTF-8, runs <paramref name="use"/>, and zeroes the buffer
    /// whether or not that succeeded.</summary>
    private static T WithUtf8Password<T>(
        ReadOnlySpan<char> masterPassword,
        Func<byte[], T> use)
    {
        byte[] utf8 = new byte[Encoding.UTF8.GetByteCount(masterPassword)];
        try
        {
            Encoding.UTF8.GetBytes(masterPassword, utf8);
            return use(utf8);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(utf8);
        }
    }
}
