extern alias KeePass;

using System.Globalization;
using KeePass::KeePassLib;
using KeePass::KeePassLib.Keys;
using KeePass::KeePassLib.Serialization;

namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    /// <summary>The custom-data item KeePassXC rewrites on every save, so a new value of it is no change to its owner.</summary>
    private const string _keePassXcStamp = "_LAST_MODIFIED";

    // The root group's custom data counting keypaste's saves of the vault, which KeePassXC keeps, so an older copy put back reads lower (T-26).
    // Not the database's: KeePassLib dates each of its items, a KDBX 4.1 element, so a vault holding nothing else of 4.1 stays 4.0.
    private const string _saveCountKey = "keypaste.save-count";

    /// <summary>What the next save counts up from: the file's count as last read or written, or after a merge the larger of both copies'; null when no keypaste save has counted it.</summary>
    internal long? SaveCount => _saveCount;

    /// <summary>Whether the last save's rename reached the disk with its folder; false when the system would not flush the folder.</summary>
    internal bool LastSaveFlushedItsFolder { get; private set; } = true;

    /// <summary>The digest of a first save that may be at the path but could not be read back, for the next save's change check.</summary>
    internal byte[]? UnconfirmedFirstSave { get; private set; }

    private static long? SaveCountOf(PwDatabase database) =>
        long.TryParse(database.RootGroup.CustomData.Get(_saveCountKey), NumberStyles.None, CultureInfo.InvariantCulture, out var count) ? count : null;

    /// <summary>Changes the bytes a save produced, so a test can stand in for a writer that made a bad file.</summary>
    internal Func<byte[], byte[]>? AfterSerializing { get; set; }

    /// <summary>Called with the file a save writes, after its bytes and before its flush, so a test can fail the write as a full disk does.</summary>
    internal Action<string>? WhileWriting { get; set; }

    /// <summary>Called once a save has read the file it is about to replace and before its last look at it, so a test can replace the file there.</summary>
    internal Action? BeforeLastLook { get; set; }

    /// <summary>Called once a save has written its file and before it replaces the vault, so a test can open the file there.</summary>
    internal Action? WhenWritten { get; set; }

    /// <summary>Called once a save has put its file at the vault's path and before it looks for it there, so a test can take it.</summary>
    internal Action? AfterReplacing { get; set; }

    /// <summary>What one save produced: the bytes, and what they hold as the vault held it while they were made.</summary>
    private sealed record Produced(byte[] Bytes, HashSet<PwUuid> Entries, long? SaveCount);

    /// <summary>Makes the items what the file will hold, which a save does to them with no new date.</summary>
    /// <exception cref="VaultException">An item holds a value the file can't.</exception>
    private void SettleForTheFile()
    {
        SettleForTheFile([.. _database.RootGroup.GetEntries(true)]);
        MarkRecords();
    }

    /// <summary>Makes these items what the file will hold, but for the marks <see cref="MarkRecords"/> gives keypaste's own records.</summary>
    private void SettleForTheFile(IReadOnlyList<PwEntry> entries)
    {
        SettledItems += entries.Count;
        KeepInferredKinds(entries);
        SettleUnstorable(entries);
        GiveLineEndsTheFileKeeps(entries);
        ProtectProjectValues(entries);
    }

    /// <summary>How many times an item was made what the file will hold. A test seam.</summary>
    internal int SettledItems { get; private set; }

    /// <summary>The vault as KDBX bytes, proven to open again, under the new key for a key change, before they can replace the file.</summary>
    /// <remarks>
    /// <para>
    /// The bytes are made outside <paramref name="state"/>, the vault's lock, because KeePassLib can derive the key, and ask a
    /// hardware key for its touch, inside its save, and nothing reading the vault should wait for either. They are kept only
    /// if <paramref name="version"/>, read under the lock, says no edit changed the vault while they were made; otherwise they
    /// are made again, and the last of <see cref="ProduceAttempts"/>, or the second with a hardware key, which each attempt asks for a touch, is made under the lock. The entries, the save count,
    /// the digests the comparison and a later merge use are read once under the lock at the moment the bytes are kept, so
    /// they describe exactly what the bytes hold.
    /// </para>
    /// <para>
    /// The read-back shows that the person's password opens the bytes (docs/security-model.md law 12). Bytes made with a key derived for
    /// this save are opened by deriving it again, so a wrong derivation is caught rather than passing its own check, and the key is
    /// then kept. Bytes made with a kept key are opened with that key, which shows they are whole under it but not that the password
    /// gives it. <see cref="ProvenKey.Opened"/> shows that, without deriving: the settings in the bytes' own header, salt included, and the
    /// key that opened them are, by one digest, those an earlier file opened with when its key was derived from this same composite key.
    /// A derivation gives one answer for one composite key and one set of settings. That digest was taken from the settings as they
    /// went into that derivation and the key as it opened that file, so damage to either since is refused. After a refusal the
    /// kept key is dropped and the next save derives.
    /// </para>
    /// <para>A hardware key is asked once: the bytes open on the answer it gave the save, which <see cref="HardwareKey"/> keeps for the same challenge.</para>
    /// </remarks>
    /// <exception cref="VaultException">The bytes did not open, or must not replace the file.</exception>
    private Produced Produce(KeyChange? keyChange, Lock state, byte[] baseKey, Func<long> version, Action<MergeBase>? asWritten, SaveClock clock)
    {
        CompositeKey key = _database.MasterKey;
        byte[]? bytes = null;
        Produced produced = null!;
        ProvenKey? under = null;
        List<string> fingerprint = [];

        using ContentDigests digests = new(baseKey);

        for (var attempt = 1; bytes is null; attempt++)
        {
            long seen;
            byte[] made;

            lock (state)
            {
                key = _database.MasterKey;
                _database.RootGroup.CustomData.Set(_saveCountKey, ((_saveCount ?? 0) + 1).ToString(CultureInfo.InvariantCulture));
                SettleForTheFile();
                seen = version();

                // Each attempt asks a hardware key for a touch, so with one attached the second attempt is already the last.
                // The last is made and kept in one hold of the lock, so no edit can land between them and send it round again.
                if (attempt == ProduceAttempts || (attempt > 1 && HardwareKey is not null))
                {
                    bytes = Serialize(out under);
                    produced = new Produced(bytes, EntryIds(_database), SaveCountOf(_database));
                    TakeWritten();
                    continue;
                }
            }

            try
            {
                made = Serialize(out under);
            }
            catch (InvalidOperationException) when (Changed(state, version, seen))
            {
                // An edit changed a collection the serializer was reading; the next attempt reads the vault again.
                continue;
            }

            lock (state)
            {
                if (version() == seen)
                {
                    bytes = made;
                    produced = new Produced(bytes, EntryIds(_database), SaveCountOf(_database));
                    TakeWritten();
                    continue;
                }
            }

            CryptographicOperations.ZeroMemory(made);
        }

        if (AfterSerializing is { } change)
        {
            bytes = change(bytes);
            produced = produced with { Bytes = bytes };
        }

        PwDatabase check = new();
        KdbxFile reader = new(check) { TransformedKey = under?.Derived };
        var isKeyKept = false;

        try
        {
            try
            {
                check.MasterKey = keyChange is null ? key : Reread(keyChange.Verify);
                reader.Load(new MemoryStream(bytes, writable: false), KeePass::KeePassLib.Serialization.KdbxFormat.Default, null);

                if (under?.Opened(reader) == false)
                {
                    throw new InvalidDataException("The kept key is not the one the file's settings derive.");
                }
            }
            catch (Exception ex) when (!Volatile.Read(ref _disposed))
            {
                throw new VaultException(
                    keyChange is null
                        ? "keypaste could not read back what it was about to save. Nothing was replaced."
                        : "The new credentials did not open what was about to be saved. Nothing was replaced.",
                    ex);
            }

            RefuseUnfaithful(check, fingerprint, digests);

            // After an access change the vault is opened again, which proves the new key.
            if (under is null && keyChange is null)
            {
                Keep(ProvenKey.Of(key, check.KdfParameters, reader));
            }

            isKeyKept = keyChange is null;
            return produced;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(bytes);

            if (under is not null)
            {
                Keep(null);
            }

            throw;
        }
        finally
        {
            if (!isKeyKept)
            {
                reader.TransformedKey?.Erase();
            }

            check.Close();
        }

        void TakeWritten()
        {
            fingerprint = [];
            var taken = TakeBase(baseKey, fingerprint);
            fingerprint.Sort(StringComparer.Ordinal);
            asWritten?.Invoke(taken);
        }
    }

    /// <summary>How many times a save makes its bytes outside the vault's lock before it makes them under it.</summary>
    internal const int ProduceAttempts = 3;

    private static bool Changed(Lock state, Func<long> version, long seen)
    {
        lock (state)
        {
            return version() != seen;
        }
    }

    private static HashSet<PwUuid> EntryIds(PwDatabase database) => [.. database.RootGroup.GetEntries(true).Select(entry => entry.Uuid)];

    /// <summary>Refuses a read-back that drops an entry of the file it replaces without recording its deletion, or that is not the vault as it was written.</summary>
    /// <remarks>A delete for good and a merge record the deletion in the file's DeletedObjects; a move to the recycle bin keeps the entry.</remarks>
    /// <param name="written">The bytes, read back.</param>
    /// <param name="fingerprint">The open vault's <see cref="Fingerprint"/>, taken as the bytes were made.</param>
    /// <param name="digests">Digests under the key the fingerprint was taken with.</param>
    /// <exception cref="VaultException">The bytes must not replace the file.</exception>
    private void RefuseUnfaithful(PwDatabase written, List<string> fingerprint, ContentDigests digests)
    {
        HashSet<PwUuid> kept = EntryIds(written);
        HashSet<PwUuid> deleted = [.. written.DeletedObjects.Select(tombstone => tombstone.Uuid)];
        var lost = _entriesOnDisk.Count(id => !kept.Contains(id) && !deleted.Contains(id));

        if (lost > 0)
        {
            throw new VaultException(Invariant(
                $"keypaste did not save: the new file would lose {lost} item(s) nobody deleted. Nothing was replaced."));
        }

        if (!fingerprint.SequenceEqual(Fingerprint(written, digests), StringComparer.Ordinal))
        {
            throw new VaultException("keypaste did not save: what it was about to write is not the open vault. Nothing was replaced.");
        }
    }

    /// <summary>Each entry's UUID, keyed content digest and hidden notes by name, which the digest leaves out, in order.</summary>
    private static List<string> Fingerprint(PwDatabase database, ContentDigests digests) =>
        [.. database.RootGroup.GetEntries(true).Select(entry => FingerprintLine(entry, digests.Of(entry))).Order(StringComparer.Ordinal)];

    private static string FingerprintLine(PwEntry entry, byte[] digest) => entry.Uuid.ToHexString() + Convert.ToHexString(digest) + entry.CustomData.Get(_hiddenNotes);

    /// <summary>The vault as KDBX bytes, written to memory, where closing KeePassLib's streams cannot fail.</summary>
    /// <remarks>
    /// Never through <c>PwDatabase.Save</c>: KeePassLib writes a vault's last blocks while it closes its
    /// streams and discards what that write throws, so a disk that filled during the save was committed
    /// over the vault as a truncated file. Its file lock is off in keypaste and its hash fields
    /// have no reader here.
    /// </remarks>
    /// <param name="under">The kept key the bytes were made with, or null when one was derived for them under a new salt.</param>
    private byte[] Serialize(out ProvenKey? under)
    {
        under = Volatile.Read(ref _proven) is { } proven && proven.IsOf(_database.MasterKey, _database.KdfParameters) ? proven : null;
        MemoryStream buffer = new();
        KdbxFile writer = new(_database) { TransformedKey = under?.Derived };

        try
        {
            // KdbxFile.Save closes the stream it is given; the buffer survives the close.
            writer.Save(buffer, null, KeePass::KeePassLib.Serialization.KdbxFormat.Default, null);
            return buffer.ToArray();
        }
        finally
        {
            if (under is null)
            {
                writer.TransformedKey?.Erase();
            }

            CryptographicOperations.ZeroMemory(buffer.GetBuffer());
            buffer.Dispose();
        }
    }

    /// <summary>Puts a save's bytes at the vault's path, or at the file its link points to, flushed to disk before the step that commits them, and looks that they are there.</summary>
    /// <remarks>
    /// <paramref name="hasChangedOnDisk"/> is asked last, after the flush and immediately before the vault is replaced, and
    /// a change it reports, or a file it can't read, discards the written file and leaves the vault as the other program saved it. A vault
    /// with no file, or whose file went meanwhile, gets one by a rename that refuses a file that arrives.
    /// </remarks>
    /// <param name="placement">The bytes, and what the attempts before this one found.</param>
    /// <param name="hasChangedOnDisk">Whether the vault's file is another program's.</param>
    /// <param name="gated">Whether the attempt found a file to replace, and so holds the gate and kept its copy.</param>
    /// <exception cref="VaultChangedOnDiskException">Something else wrote to the vault, before it was replaced or after.</exception>
    /// <exception cref="VaultNotSavedException">The file was marked read-only meanwhile; nothing was replaced.</exception>
    /// <exception cref="TakenVaultFileException">Another program took the file from the vault's path. The next attempt writes it again.</exception>
    private void Replace(VaultPlacement placement, ChangeCheck hasChangedOnDisk, bool gated)
    {
        // Resolved on every save, since a link can be pointed elsewhere while the vault is open.
        var target = VaultFiles.WriteTarget(placement.Path);
        var exists = File.Exists(target);
        VaultFiles.Sighting? own = null;

        if (exists && !gated)
        {
            throw new ArrivedVaultFileException();
        }

        if (exists)
        {
            // Permissions can change while a save waits. Only a missing file leaves the last attempt's properties in force.
            placement.Properties = KeptProperties.Of(target);
        }

        if (!exists || !OperatingSystem.IsWindows() || !TryTransaction())
        {
            Rename();
        }

        AfterReplacing?.Invoke();
        placement.Look(target, own);

        // Replaces the vault as a Windows transaction, and says whether that was done. One Windows refused, as while another program has its file open, leaves the vault
        // as it was and nothing of its own, so the same bytes then fit beside the vault.
        bool TryTransaction()
        {
            // KeePassLib hands its paths straight to Windows. Given the long form it makes no transaction.
            var replaced = VaultFiles.ForWindows(Path.GetFullPath(target), StrandedTemporarySuffix.Length);
            using FileTransactionEx transaction = new(LocalFile(replaced), _database.UseFileTransactions);

            if (!transaction.IsTransactedMove)
            {
                return false;
            }

            var writtenTo = WriteThrough(transaction);

            try
            {
                own = own?.AfterWriting(writtenTo);
                Written();

                if (!transaction.CommitTransaction(() =>
                {
                    LastLook();
                    placement.Putting();
                }))
                {
                    return false;
                }

                LastSaveFlushedItsFolder = true;
                return true;
            }
            catch
            {
                VaultFiles.Discard(writtenTo, own);
                throw;
            }
        }

        // Written beside the vault, where a new file has the folder's own access rules.
        void Rename()
        {
            var beside = target + StrandedTemporarySuffix;

            if (!exists)
            {
                // One a crash left there goes first, unless another handle holds it.
                VaultFiles.DiscardStale(beside);
            }

            using var pending = placement.Write(beside, WhileWriting);
            own = pending.Own;
            Written();

            if (exists)
            {
                LastLook();
            }

            try
            {
                LastSaveFlushedItsFolder = placement.Put(pending, target, overwrite: exists);
            }
            catch (Exception ex) when (!exists && ex is IOException or UnauthorizedAccessException && File.Exists(target))
            {
                throw new VaultChangedOnDiskException();
            }
        }

        string WriteThrough(FileTransactionEx transaction)
        {
            var written = (FileStream)transaction.OpenWrite();
            var writtenTo = written.Name;

            try
            {
                using (written)
                {
                    own = VaultFiles.Sighting.Of(writtenTo);
                    written.Write(placement.Bytes);
                    WhileWriting?.Invoke(writtenTo);
                    VaultFiles.Flush(written);
                }
            }
            catch
            {
                // A half-written one on a full disk holds space the next attempt needs.
                VaultFiles.Discard(writtenTo, own);
                throw;
            }

            return writtenTo;
        }

        void Written()
        {
            // Closed while this wrote, as when a lock's wait ran out: the file may belong to another unlock by now.
            ObjectDisposedException.ThrowIf(_disposed, typeof(Vault));
            WhenWritten?.Invoke();
        }

        void LastLook()
        {
            if (hasChangedOnDisk(target, RefuseMovedOrMarked))
            {
                throw new VaultChangedOnDiskException();
            }
        }

        // The file looked at is the one replaced, so a link pointed at another meanwhile leaves this one alone.
        void RefuseMovedOrMarked()
        {
            RefuseMarked();

            if (VaultFiles.WriteTarget(placement.Path) != target)
            {
                throw new VaultChangedOnDiskException();
            }
        }

        // Asked again here, since the rename needs only the folder's permission and would replace a file marked while this wrote.
        void RefuseMarked()
        {
            BeforeLastLook?.Invoke();

            if (ReadOnlyMarks.Of(target) is { } marked)
            {
                throw new VaultNotSavedException(marked);
            }
        }
    }

    /// <summary>How many times a save is attempted before the failure is reported.</summary>
    /// <remarks>
    /// Eight attempts at a rising delay is about 2.2 seconds of contention absorbed. Four at 60ms
    /// bought 360ms, which run 34303291945 exhausted twice on a Windows runner.
    /// </remarks>
    internal const int SaveAttempts = 8;

    /// <summary>Base delay between save attempts. Multiplied by the attempt number.</summary>
    internal const int SaveRetryDelayMilliseconds = 80;

    /// <summary>
    /// What KeePassLib appends to the vault's own path for the temporary file it moves into place.
    /// </summary>
    /// <remarks>
    /// Restated because <c>FileTransactionEx.StrTempSuffix</c> is internal to the vendored
    /// assembly. <c>TheVendoredTemporarySuffixIsStillTheOneWeSweep</c> reads that constant by
    /// reflection and fails if the two ever disagree — on every platform, not only the one where
    /// the Windows regression for this can run.
    /// </remarks>
    internal const string StrandedTemporarySuffix = ".tmp";

    /// <summary>Whether the vault's file holds another program's version.</summary>
    /// <param name="replacing">The file the save is about to replace, which has to be there and readable or the check throws; null to ask before an attempt, of a vault that may be gone.</param>
    /// <param name="beforeLastLook">Called between reading the file and the last look at it.</param>
    internal delegate bool ChangeCheck(string? replacing, Action? beforeLastLook);

    /// <summary>Writes the vault to its backing file.</summary>
    /// <param name="hasChangedOnDisk">
    /// Asked as each attempt after a wait begins and again immediately before each rename, and the save
    /// is abandoned if it answers true; a throw is a failed attempt, retried like any other.
    /// </param>
    /// <param name="waitBetweenAttempts">
    /// Stands in for the wait, so a test can resolve a real conflict at the one moment that makes
    /// the outcome deterministic. Null outside a test.
    /// </param>
    /// <remarks>
    /// <para>
    /// Retried on a transient file error. Saving goes through a file transaction — write a
    /// temporary file, then replace the original — and on Windows that competes with every other
    /// process that watches the filesystem: Defender and the search indexer open a newly written
    /// file to scan it, which makes the replace fail for a few milliseconds at a time.
    /// </para>
    /// <para>
    /// <b>Concurrent saves contend with each other too, and harder — for a reason nobody has
    /// established.</b> KeePassLib's Windows path is Transactional NTFS with its temporary file in
    /// the one shared <c>%TEMP%</c>, and a save there fails "The function attempted to use a name
    /// that is reserved for use by another transaction". That refusal lands in two places: where
    /// the temporary file is opened, upstream of the fallback TxF has for the move, and on the
    /// fallback move itself, where the name refused is the vault's own. Observed on Windows CI in
    /// runs 34303291945 and 34403613553; not reproducible here at 32 overlapping savers, which is
    /// why the budget is set from what the runner needed. <b>Do not write down a mechanism this
    /// retry rests on:</b> the previous one — a directory enlisted in a transaction refusing
    /// operations from outside it — was refuted, and the cause is still undiagnosed.
    /// </para>
    /// <para>
    /// <b>Waiting is why the vault is re-read between attempts.</b> The thing most likely to be
    /// holding the vault's name is another process saving this same vault, so a retry that simply
    /// outlasts it writes a stale copy over the save it was waiting for — and that revert leaves no
    /// history item, because the entry it discarded never existed in this process's tree. That is
    /// the loss <see cref="VaultChangedOnDiskException"/> exists to refuse.
    /// </para>
    /// <para>
    /// <b>The bytes are produced once, before the gate, and the disk is asked again before each rename.</b>
    /// Encryption and any key derivation are nearly all of a save, so they run before the first attempt,
    /// hold no gate, and every retry writes the same bytes. An attempt re-reads the file as it begins
    /// and asks again after its flush, immediately before the rename, so another program's save that
    /// lands while keypaste makes the bytes, writes or reads is refused rather than overwritten. What remains is
    /// a writer that commits between the last look at the file (<see cref="VaultFiles.StillHolds(string, ReadOnlySpan{byte}, Action?)"/>)
    /// and the rename that follows it at once: a detector, not a lock, since KDBX defines no file lock and KeePassXC takes none.
    /// </para>
    /// <para>
    /// Retrying is otherwise safe because the commit is one replacing move: Transactional NTFS where
    /// it works, and a single rename over the vault everywhere else (<see cref="PendingFile"/>). Even a rename
    /// reported as refused may have put the file there, so the next attempt looks for it first.
    /// </para>
    /// <para>
    /// <b>A replacement is looked at before it is told.</b> Another program can take the new file, or keep it from being read, as soon as it
    /// is there. A taken one is written again, as often as <see cref="VaultPlacement"/> says. Whatever an attempt fails on, a vault that then
    /// holds this save's own bytes is saved, and one that is gone is told so.
    /// </para>
    /// <para>
    /// <b>The retry schedule bounds the sleeps and nothing else.</b> A caller waits for the
    /// changed-on-disk checks, producing the bytes, the gate, every attempt's work and the sleeps; <see cref="SaveTiming"/>
    /// keeps each separately, because <c>SaveAttempts × SaveRetryDelayMilliseconds</c> describes only
    /// the last of them and a claim about elapsed time needs all of them.
    /// </para>
    /// </remarks>
    /// <exception cref="VaultChangedOnDiskException">
    /// Something else wrote to the vault after its caller last checked it, and that version is there.
    /// </exception>
    /// <exception cref="VaultNotSavedException">The bytes are not at the path, or that can't be told.</exception>
    /// <returns>The SHA-256 of the bytes that replaced the vault.</returns>
    /// <param name="clock">Receives this save's timing; the caller publishes it.</param>
    /// <param name="attempts">
    /// How many times to try. Defaults to the shipped budget; a test that measures contention
    /// passes 1 so a retry cannot absorb what it measures.
    /// </param>
    /// <param name="duringAttempt">Called inside each attempt before it writes; null outside a test.</param>
    /// <param name="beforeReplacing">
    /// Called on the attempt that is about to replace an existing vault, after the re-read has
    /// passed and while the gate is held. Preserves the bytes being replaced; a
    /// throw from it abandons the save. Called once. Null when the caller has already taken its backup, or has none to take.
    /// </param>
    /// <param name="hadFile">Whether the vault was read from or saved to its path before, so nothing there now is a file that went.</param>
    /// <param name="keyChange">A key change this save commits, verifying the bytes before they replace the vault; null for an ordinary save.</param>
    /// <param name="state">The vault's lock, which every edit takes, held while the bytes are made.</param>
    /// <param name="version">Read under <paramref name="state"/>: a number every edit of the vault raises, so bytes made while one landed are made again.</param>
    /// <param name="baseKey">The key of <see cref="TakeBase"/>, which the read-back is compared under too.</param>
    /// <param name="asWritten">Given what the bytes hold, for a later merge, under <paramref name="state"/> as they are kept.</param>
    internal byte[] Save(
        Lock state,
        byte[] baseKey,
        ChangeCheck hasChangedOnDisk,
        Action<int>? waitBetweenAttempts,
        SaveClock clock,
        int attempts = SaveAttempts,
        Action<int>? duringAttempt = null,
        Action<string>? beforeReplacing = null,
        KeyChange? keyChange = null,
        Func<long>? version = null,
        Action<MergeBase>? asWritten = null,
        bool hadFile = false)
    {
        // Read before the question, since closing the vault forgets where it is.
        var path = _database.IOConnectionInfo.Path;
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_readOnly)
        {
            throw new InvalidOperationException("A vault opened to import from is never written.");
        }

        clock.Redirect(ProcessTemporaryDirectory.EnsureRedirected);

        var isKept = false;
        Produced produced;
        try
        {
            produced = clock.Produce(() => Produce(keyChange, state, baseKey, version ?? (() => 0), asWritten, clock));
        }
        catch (Exception ex) when (ex is not VaultException)
        {
            // Closed meanwhile, which emptied what the bytes were being made from and zeroed the kept key.
            throw CouldNotSave(Volatile.Read(ref _disposed) ? new ObjectDisposedException(nameof(Vault)) : ex);
        }

        var bytes = produced.Bytes;

        try
        {
            var wait = waitBetweenAttempts ?? (attempt => SleepAfter(attempt, Clock));
            var attempt = 0;
            var placement = clock.Stamp(() => new VaultPlacement(path, bytes));
            keyChange?.Placement = placement;
            Retries.OnThisThread(attempts, outcome => outcome is { Exception: null, Result: false }, retry => clock.Wait(() => wait(retry)))
                .Execute(() => TryAttempt(placement, hasChangedOnDisk, clock, ++attempt, attempts, duringAttempt, KeepOnce, hadFile));

            UnconfirmedFirstSave = null;
            _entriesOnDisk = produced.Entries;
            _saveCount = produced.SaveCount;
            if (keyChange is not null)
            {
                keyChange.Committed = true;
                Keep(null);
            }

            _database.Modified = false;
            return placement.Digest;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }

        void KeepOnce()
        {
            if (beforeReplacing is null || isKept)
            {
                return;
            }

            // Set before the call rather than after, so a backup is attempted once however many attempts follow. A throw abandons the save with the vault untouched.
            isKept = true;
            beforeReplacing(path);
        }
    }

    // The cause is named, not merely kept as an inner exception nobody prints: the disk is full, the file is open in KeePassXC, permissions changed.
    private static VaultNotSavedException CouldNotSave(Exception ex) => new(VaultNotSavedException.WhyOf(ex), ex);

    /// <summary>What a save that is given up is told as, by what is at the vault's path then and not only by what the last attempt failed on.</summary>
    private VaultException Told(Exception failure, VaultPlacement placement, bool hadFile)
    {
        if ((hadFile || placement.WasThere) && VaultFiles.IsGone(placement.Path))
        {
            return VaultNotSavedException.Gone(failure, VaultBackups.List(placement.Path).Count > 0 ? VaultBackups.DirectoryFor(placement.Path) : null);
        }

        if (failure is UnreadableVaultFileException && placement.WasPut)
        {
            if (!hadFile)
            {
                UnconfirmedFirstSave = placement.Digest;
            }

            return new VaultNotSavedException("the vault's file can't be read, so keypaste can't tell whether it was saved", failure);
        }

        return failure as VaultException ?? CouldNotSave(failure);
    }

    /// <summary>Whether this save's own bytes are at the vault's path after an attempt that failed.</summary>
    private bool IsSavedAfterAll(VaultPlacement placement)
    {
        if (!placement.IsThereAfterAll())
        {
            return false;
        }

        LastSaveFlushedItsFolder = VaultFiles.SyncDirectory(Path.GetDirectoryName(Path.GetFullPath(VaultFiles.WriteTarget(placement.Path)))!);
        return true;
    }

    /// <summary>Sleeps after a refused save attempt, <see cref="SaveRetryDelayMilliseconds"/> times its number, on <paramref name="clock"/>.</summary>
    internal static void SleepAfter(int attempt, TimeProvider clock)
    {
        var delay = TimeSpan.FromMilliseconds(SaveRetryDelayMilliseconds * attempt);

        // The system's clock sleeps the thread, as before, so no busy thread pool can hold up the timer that wakes it.
        if (ReferenceEquals(clock, TimeProvider.System))
        {
            Thread.Sleep(delay);
            return;
        }

        using var woken = new ManualResetEventSlim();
        using var timer = clock.CreateTimer(_ => woken.Set(), null, delay, Timeout.InfiniteTimeSpan);
        woken.Wait();
    }

    /// <summary>One attempt, gated if it can transact; false if it was refused and may be retried.</summary>
    /// <remarks>
    /// <para>
    /// <b>The gate is released before the sleep that follows a refusal</b>, so another save in this
    /// process can finish while this one waits. That makes the gate wait a wait like the sleep:
    /// another save of this vault can commit during either, so the re-read follows the gate, and a
    /// save that would otherwise queue behind that commit and overwrite it is refused instead.
    /// </para>
    /// </remarks>
    private bool TryAttempt(
        VaultPlacement placement,
        ChangeCheck hasChangedOnDisk,
        SaveClock clock,
        int attempt,
        int attempts,
        Action<int>? duringAttempt,
        Action keepCopy,
        bool hadFile)
    {
        clock.BeginAttempt();
        var gated = EnterGateIfTransacting(clock, placement.Path);

        try
        {
            // An earlier attempt's file that was away or unreadable for a moment is the save, not another version of the vault.
            if (placement.IsThere())
            {
                return true;
            }

            if ((gated || attempt > 1) && clock.Reread(() => hasChangedOnDisk(null, null)))
            {
                throw new VaultChangedOnDiskException();
            }

            if (gated)
            {
                // Here and nowhere else. The gate is held, so no other save in this process can
                // replace the vault between the copy and the write it is a backup of; the re-read
                // above has just established that the bytes on disk are the ones this vault was
                // opened from, so the copy is of a file keypaste is known to have read; and `gated`
                // is false exactly when the file does not exist, so a first creation has nothing to
                // preserve and never reaches this.
                keepCopy();

                // By name, since a crash can leave it a hard link to the vault.
                VaultFiles.Unlink(VaultFiles.WriteTarget(placement.Path) + StrandedTemporarySuffix);
            }

            clock.Attempt(() =>
            {
                duringAttempt?.Invoke(attempt);
                Replace(placement, hasChangedOnDisk, gated);
            });
            return true;
        }
        catch (Exception ex)
        {
            if (IsSavedAfterAll(placement))
            {
                return true;
            }

            if (attempt < attempts && IsTransient(ex) && !placement.IsTakenEachTime)
            {
                return false;
            }

            var told = Told(ex, placement, hadFile);

            if (ReferenceEquals(told, ex))
            {
                throw;
            }

            throw told;
        }
        finally
        {
            if (gated)
            {
                clock.ReleaseGate();
                Volatile.Write(ref _gateHolder, 0);
                _saveGate.Release();
            }
        }
    }

    /// <summary>Takes the save gate before an attempt that can transact, and reports whether it did.</summary>
    /// <remarks>
    /// <para>
    /// <b>Transacted attempts go one at a time in this process.</b> The private directory is the whole
    /// process's, so two transacted attempts would name their temporaries in it together and collide
    /// exactly as two processes sharing one directory would, and on every platform they would share
    /// <c>&lt;vault&gt;.tmp</c> beside one vault. TMP cannot be made per-thread, so those attempts are
    /// serialised instead.
    /// </para>
    /// <para>
    /// <b>Only an attempt over an existing file is gated.</b> KeePassLib transacts only when the
    /// vault file exists, so a first save, whose temporary beside the vault the vault's claim keeps to one
    /// writer (<see cref="Replace"/>), or one whose directory is gone never uses the private directory,
    /// and queueing it behind other saves would only lengthen its wait. Gating an
    /// attempt that then does not transact is harmless. The residual is a vault file created
    /// between this check and the write, whose attempt is given up and made again with the gate
    /// (<c>TheVendoredSaveTransactsOnlyOverAnExistingFile</c> pins the rule this restates).
    /// </para>
    /// <para>Closing the vault ends the wait, and nothing else does: a save that has begun is not given up for waiting its turn.</para>
    /// </remarks>
    private bool EnterGateIfTransacting(SaveClock clock, string path)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        try
        {
            clock.WaitForGate(Volatile.Read(ref _gateHolder), () => _saveGate.Wait(_closed));
        }
        catch (OperationCanceledException)
        {
            // Closed before its turn came, as when a lock's wait ran out.
            throw CouldNotSave(new ObjectDisposedException(nameof(Vault)));
        }

        Volatile.Write(ref _gateHolder, clock.Operation);
        return true;
    }

    /// <summary>Serialises transacted saves in this process. See <see cref="EnterGateIfTransacting"/>.</summary>
    private static readonly SemaphoreSlim _saveGate = new(1, 1);

    /// <summary>The <see cref="SaveClock.Operation"/> holding <see cref="_saveGate"/>; 0 when free.</summary>
    private static long _gateHolder;

    /// <summary>What <see cref="_gateHolder"/> reads while a restore, which has no save clock, holds the gate.</summary>
    internal const long HeldByAFileOperation = -1;

    /// <summary>Runs <paramref name="act"/> while no save in this process can replace a vault.</summary>
    /// <remarks>
    /// Taken whether or not the vault exists: gating something that does not transact is harmless,
    /// and asking first would be a check a file appearing could outrun. Held across the caller's own
    /// retry sleeps, unlike a save, which releases it before each sleep, because nothing inside
    /// derives a key and releasing it would separate keeping a vault from replacing it.
    /// </remarks>
    internal static T WhileNoSaveReplaces<T>(Func<T> act)
    {
        _saveGate.Wait();
        Volatile.Write(ref _gateHolder, HeldByAFileOperation);

        try
        {
            return act();
        }
        finally
        {
            Volatile.Write(ref _gateHolder, 0);
            _saveGate.Release();
        }
    }

    /// <summary>
    /// Whether a failure is the kind that another attempt might get past.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Every file and access failure but a full disk or quota is retried, since a scanner holding the
    /// file raises the same types as a bad path or a wrong permission, which take the whole budget to
    /// be reported. A full disk fails on the first attempt: waiting does not free space.
    /// </para>
    /// </remarks>
    private static bool IsTransient(Exception ex) => ex switch
    {
        IOException full when IsFullDisk(full) => false,
        IOException or UnauthorizedAccessException => true,
        _ => false,
    };

    /// <summary>Whether the disk or the person's quota is full: ERROR_DISK_FULL or ERROR_HANDLE_DISK_FULL on Windows, ENOSPC or EDQUOT elsewhere.</summary>
    /// <remarks>.NET carries a Windows error as its HRESULT and a Unix one as the bare errno, and EDQUOT is 122 on Linux and 69 on macOS.</remarks>
    internal static bool IsFullDisk(IOException ex) =>
        OperatingSystem.IsWindows()
            ? ex.HResult is unchecked((int)0x80070070) or unchecked((int)0x80070027)
            : ex.HResult == 28 || ex.HResult == (OperatingSystem.IsLinux() ? 122 : 69);
}
