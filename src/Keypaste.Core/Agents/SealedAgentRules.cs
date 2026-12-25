using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Keypaste.Core.Agents;

/// <summary>
/// The rules a vault's owner decides by: the vault's file in this home only while its seal holds, an HMAC-SHA256 under a key the
/// vault keeps in <see cref="ReservedGroups.Keys"/>, over this home's identity, the vault's count of this home's sealed writes and the rules;
/// otherwise the defaults.
/// </summary>
/// <remarks>
/// <para>
/// Any program the person runs can write the file, so nothing it says gives an agent more unless the owner wrote it:
/// a missing or wrong seal, a vault without the key, or a home without its identity leaves every category Ask and every
/// agent's run off, and the file as it is. The identity is random per home and covered by the seal, so a file and the
/// vault's key synced or copied from another computer do not make that computer's rules valid here.
/// </para>
/// <para>
/// Every change is read, made and written under the file's one lock, so no two lose each other's. The new rules are written sealed beside
/// the file first; the vault then counts up this home's count and keeps their seal, in one save and in a record of the home's own; and the
/// new rules take the file's place last. A change that stops before the save leaves the rules as they were, and one that stops after it is
/// finished by the next read. A file sealed before the home's latest write, put back, is ignored, as is one the vault never counted, and
/// another home sharing the vault changes nothing here. A file an earlier keypaste sealed has a count and no kept seal, and holds by its count.
/// </para>
/// <para>
/// While the seal does not hold, or the file is gone though the vault counted one, nothing is written until the person changes a rule:
/// neither the types seen nor the types set on an item start the rules over.
/// </para>
/// <para>
/// How long a new Always allow lasts is no rule in the file but a record of this home's own in the vault, beside its count, so only the
/// owner holding the vault unlocked changes it, a file any program writes says nothing about it, and keypaste 1.0.0, which reads only the
/// records it knows by title, leaves it as it is.
/// </para>
/// <para>
/// Each vault keeps its own file, so two vaults open at once never seal over each other's rules. The one
/// <c>agents.toml</c> a home kept before moves, whole and as it is, to the first vault whose key sealed it, read while that
/// vault has no file of its own; one no open vault's key sealed stays where it is, and every vault asks about everything.
/// </para>
/// </remarks>
/// <param name="file">This vault's rules in this home.</param>
/// <param name="vault">The owner's unlocked vault, or null while it is locked.</param>
/// <param name="save">Saves an edit to that vault under the owner's claim, which the key is created by when there is none.</param>
/// <param name="shared">The home's earlier <c>agents.toml</c>, from <see cref="AgentRulesFile.Shared"/>, or null to move nothing.</param>
/// <param name="notKept">Told when a change somebody asked for was not kept, never of a record keypaste makes by itself, or null.</param>
public sealed class SealedAgentRules(
    AgentRulesFile file, Func<Vault?> vault, Func<Func<Vault, bool>, AgentSave> save, AgentRulesFile? shared = null, Action? notKept = null) : IAgentRules
{
    /// <summary>What the app says while the file's rules are ignored.</summary>
    public const string IgnoredText = "agent rules were changed outside keypaste and are ignored until you set them again";

    /// <summary>The title of the vault's record that holds the key.</summary>
    internal const string KeyTitle = ReservedGroups.AgentRulesKey;

    /// <summary>The record's field that holds the key, as base64.</summary>
    internal const string KeyField = "key";

    /// <summary>The field of each home's own record that counts that home's sealed writes, as a decimal number.</summary>
    internal const string CountField = "count";

    /// <summary>The field of the same record that holds the seal counted last, after its count and a colon.</summary>
    internal const string KeptField = "seal";

    /// <summary>The field of each home's own record that says how long a new Always allow lasts: <see cref="UntilRemovedWord"/>, or absent for the default.</summary>
    internal const string LastsField = "lasts";

    /// <summary>What <see cref="LastsField"/> holds while a new Always allow lasts until removed.</summary>
    internal const string UntilRemovedWord = "until-removed";

    private readonly AgentRulesFile _file = file ?? throw new ArgumentNullException(nameof(file));
    private readonly Func<Vault?> _vault = vault ?? throw new ArgumentNullException(nameof(vault));
    private readonly Func<Func<Vault, bool>, AgentSave> _save = save ?? throw new ArgumentNullException(nameof(save));
    private volatile string? _ignored;

    /// <inheritdoc/>
    public string? Ignored => _ignored;

    /// <inheritdoc/>
    public bool TryRead([NotNullWhen(true)] out AgentRules? rules, out string problem)
    {
        var open = _vault();
        TakeShared(open);
        SettleIfFree(open);

        while (true)
        {
            var ended = open?.RulesWrite.Ended;

            if (open?.RulesWrite.KeptFor(_file.Path) is { } kept)
            {
                _ignored = kept.Ignored;
                rules = kept.Rules.Following(open.Types.Renames).Deciding(open.Types.Decided).Seeing(open.Types.Seen);
                problem = string.Empty;
                return true;
            }

            var readable = _file.TryReadFile(out var read, out problem);
            var holds = readable && Holds(read!, open);

            if (readable && !holds && _file.TryReadNext(out var next) && Sealed(next, open))
            {
                read = next;
                holds = true;
            }

            if (!holds && open is not null && (open.RulesWrite.Ended != ended || open.RulesWrite.KeptFor(_file.Path) is not null))
            {
                continue;
            }

            if (!readable)
            {
                rules = null;
                return false;
            }

            _ignored = holds ? null : IgnoredText;

            // A file whose seal does not hold may have dropped records to loosen a type, so every field it does not record counts as at least a Secret.
            rules = (holds ? read!.Rules : AgentRules.Defaults.WithRecordsFull()) with { AlwaysAllowLasts = Lasts(open, _file.HomeId()) };
            rules = WithSeen(open, rules);
            return true;
        }
    }

    /// <summary>Settles a change that stopped part-way through, unless one is under way.</summary>
    private void SettleIfFree(Vault? open)
    {
        if (open is null || !_file.HasNext)
        {
            return;
        }

        using var held = _file.HoldIfFree();

        if (held is not null)
        {
            _ = TrySettle(open, out _);
        }
    }

    /// <summary>Finishes a change the vault counted and drops one it never did. The caller holds the file's lock.</summary>
    /// <returns>False when the only copy of the rules the vault counted is still beside the file, which another change would write over.</returns>
    private bool TrySettle(Vault? open, out string problem)
    {
        problem = string.Empty;

        if (open is null || !_file.HasNext || !_file.TryReadFile(out var read, out _))
        {
            return true;
        }

        if (!Holds(read, open))
        {
            return !_file.TryReadNext(out var next) || !Sealed(next, open) || _file.TryTakeNext(out problem);
        }

        if (!ChangedOnDisk(open))
        {
            // A vault saved since this copy was opened may have counted them.
            _file.DropNext();
        }

        return true;
    }

    private static bool ChangedOnDisk(Vault open)
    {
        try
        {
            return open.HasFileChangedSinceOpen();
        }
        catch (Exception failure) when (failure is VaultException or ObjectDisposedException or IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>
    /// The rules with the types seen in this unlock and not yet recorded, every live field seen once when the vault's records are first
    /// read; the next sealed change writes them, so seeing one forces no save.
    /// </summary>
    private static AgentRules WithSeen(Vault? open, AgentRules rules)
    {
        if (open is null)
        {
            return rules;
        }

        var first = !open.Types.Loaded;
        open.Types.Load(rules.Records, rules.RecordsFull);

        if (first)
        {
            open.SeeEveryType();
        }

        return Following(open, rules).Deciding(open.Types.Decided).Seeing(open.Types.Seen);
    }

    /// <summary>The rules with every block a rename of this unlock moved; once they hold them all, the renames are forgotten.</summary>
    private static AgentRules Following(Vault open, AgentRules rules)
    {
        var renames = open.Types.Renames;
        var followed = rules.Following(renames);

        if (ReferenceEquals(followed, rules))
        {
            open.Types.Settle(renames);
        }

        return followed;
    }

    /// <summary>Moves the home's earlier rules here when this vault's key sealed them and this vault has none of its own yet.</summary>
    private void TakeShared(Vault? open)
    {
        if (shared is null || open is null || File.Exists(_file.Path) || !shared.TryReadFile(out var read, out _) || !read.Present || !Sealed(read, open))
        {
            return;
        }

        try
        {
            HomeFiles.MoveWithoutReplacing(shared.Path, _file.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Another vault took it, or it cannot move: this vault reads what its own file says, the defaults while there is none.
        }
    }

    /// <summary>Whether the vault vouches for what was read: its seal, or, with no file, that the vault never counted one.</summary>
    private bool Holds(RulesFileRead read, Vault? open) =>
        read.Present ? Sealed(read, open) : _file.HomeId() is not { } home || Count(open, home) is null or 0;

    private bool Sealed(RulesFileRead read, Vault? open) =>
        read.Seal is { } seal && KeyOf(open) is { } key && _file.HomeId() is { } home && Count(open, home) is { } count
        && Matches(Seal(key, home, count, read.Covered), seal)
        && (Kept(open, home) is not { } kept || !kept.StartsWith(KeptOf(count, string.Empty), StringComparison.Ordinal) || Matches(kept, KeptOf(count, seal)));

    /// <inheritdoc/>
    /// <remarks>
    /// Applied to the rules that hold now, the defaults while the file's are ignored, so a change made outside keypaste is replaced, never
    /// carried on. Refused while they are ignored and the vault's file changed since it was opened, since the newer vault may vouch for them.
    /// </remarks>
    public bool TryChange(Func<AgentRules, AgentRules> change, out string problem)
    {
        ArgumentNullException.ThrowIfNull(change);

        if (TryWrite(change, startsOver: true, out problem))
        {
            return true;
        }

        notKept?.Invoke();
        return false;
    }

    /// <summary>Records under the seal what the person set elsewhere, such as a field's type, which never starts ignored rules over.</summary>
    /// <param name="change">The new rules from those that hold now.</param>
    /// <param name="problem">Why nothing was written, otherwise empty.</param>
    /// <returns>Whether the rules now hold it.</returns>
    public bool TryRecord(Func<AgentRules, AgentRules> change, out string problem)
    {
        ArgumentNullException.ThrowIfNull(change);
        return TryWrite(change, startsOver: false, out problem);
    }

    /// <param name="change">The new rules from those that hold now.</param>
    /// <param name="startsOver">Whether the change replaces rules that are ignored, as only one the person makes to the rules does.</param>
    /// <param name="problem">Why nothing was written, otherwise empty.</param>
    private bool TryWrite(Func<AgentRules, AgentRules> change, bool startsOver, out string problem)
    {
        using var held = _file.Hold(out problem);

        if (held is null || !TrySettle(_vault(), out problem))
        {
            return false;
        }

        if (!TryRead(out var current, out problem))
        {
            problem = $"{problem}; keypaste left it as it is";
            return false;
        }

        if (_ignored is { } ignored)
        {
            if (!startsOver)
            {
                problem = ignored;
                return false;
            }

            if (_vault() is { } ignoring && ChangedOnDisk(ignoring))
            {
                problem = "another program changed the vault since keypaste opened it, and the changed vault may hold these agent rules; lock and unlock it, then try again";
                return false;
            }
        }

        if (!TryKey(out var key, out problem) || !_file.TryEnsureHomeId(out var home, out problem))
        {
            return false;
        }

        var next = change(current);

        if (Count(_vault(), home) is not { } count || count == ulong.MaxValue)
        {
            problem = "the vault's count of agent rule changes cannot be read";
            return false;
        }

        var seal = Seal(key, home, count + 1, next);
        var counted = (count + 1).ToString(CultureInfo.InvariantCulture);
        var record = new EntryName(ReservedGroups.Keys, CountTitle(home));
        var lasts = next.AlwaysAllowLasts == AlwaysAllowLasts.UntilRemoved ? UntilRemovedWord : string.Empty;

        if (!_file.TryWriteNext(next, seal, out problem))
        {
            return false;
        }

        // The save may put another open copy in place of this one, which shares what is under way.
        var writing = _vault()?.RulesWrite;
        writing?.Start(new RulesWrite.Kept(_file.Path, current, _ignored));

        try
        {
            var saved = _save(vault =>
                vault.WriteRecord(record, AcafIds.Agent, CountField, counted)
                | vault.WriteRecord(record, AcafIds.Agent, KeptField, KeptOf(count + 1, seal))
                | (next.AlwaysAllowLasts != current.AlwaysAllowLasts && vault.WriteRecord(new EntryName(ReservedGroups.Keys, LastsTitle(home)), AcafIds.Agent, LastsField, lasts)));

            // A vault that cannot be read any more, locked meanwhile, may have counted them, so they wait for the next unlock.
            var now = Count(_vault(), home);
            var isCounted = now is null || (now == count + 1 && Kept(_vault(), home) == KeptOf(count + 1, seal));

            if (!isCounted)
            {
                _file.DropNext();
            }

            if (!saved.Holds || !isCounted)
            {
                problem = saved.Holds
                    ? "another copy of the vault changed these agent rules at the same time; try again"
                    : $"the change could not be saved in the vault: {saved.Reason}";
                return false;
            }

            // Kept either way: rules that cannot take the file's place yet are read from beside it.
            _ = _file.TryTakeNext(out _);

            if (_vault() is { } written)
            {
                written.Types.Written(next.Records, next.RecordsFull);
                _ = Following(written, next);
            }

            _ignored = null;
            return true;
        }
        finally
        {
            writing?.End();
        }
    }

    /// <summary>Whether a vault holds field types seen in this unlock that the rules do not yet record.</summary>
    /// <param name="vault">The vault.</param>
    /// <returns>True when there is something for <see cref="TryRecordSeenAtClose"/> to write.</returns>
    public static bool HoldsSeenTypes(Vault vault)
    {
        ArgumentNullException.ThrowIfNull(vault);
        return vault.Types.HoldsNews;
    }

    /// <summary>
    /// Writes the types a vault saw and the rules do not yet record, as a lock or a quit does on a thread of its own once the vault is
    /// detached: saved only when nothing else unsaved would go with it, and never waited on past the cancellation.
    /// </summary>
    /// <param name="file">The vault's rules in this home.</param>
    /// <param name="vault">The detached vault, which no one else saves.</param>
    /// <param name="problem">Why nothing was written, otherwise empty.</param>
    /// <returns>Whether every type seen is recorded.</returns>
    /// <remarks>A save that is refused, fails or is ended by the close leaves them unrecorded; the next unlock sees the types the vault stores then.</remarks>
    public static bool TryRecordSeenAtClose(AgentRulesFile file, Vault vault, out string problem)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(vault);

        var rules = new SealedAgentRules(
            file,
            () => vault,
            edit => vault.SaveOnly(edit) ? AgentSave.Saved : new AgentSave(AgentSaveOutcome.Refused, "the vault holds other unsaved changes"));

        return rules.TryRecordSeen(out problem);
    }

    /// <summary>
    /// Writes under the seal the field types seen in this unlock and not yet recorded, as the app does when the vault locks or keypaste
    /// quits; with none, nothing is written, so the vault's count of sealed writes moves only when there is something new.
    /// </summary>
    /// <param name="problem">Why they could not be written, otherwise empty.</param>
    /// <returns>Whether every type seen is recorded.</returns>
    /// <remarks>
    /// A crash before this, or before any other sealed change, loses what was seen; the next unlock sees the types the vault stores then. So
    /// do rules that are ignored, which nothing but the person's own change writes over.
    /// </remarks>
    public bool TryRecordSeen(out string problem)
    {
        problem = string.Empty;

        // Reading settles a rename no block has to follow, which leaves nothing to write.
        return _vault() is not { } open || !open.Types.HoldsNews || (TryRead(out _, out problem) && !open.Types.HoldsNews) || TryWrite(rules => rules, startsOver: false, out problem);
    }

    /// <summary>
    /// How many of this computer's rules the upgrade to rules by type resets, read before <see cref="TryRewriteEarlierForm"/> writes the
    /// file again (<see cref="RulesFileRead.Reset"/>); 0 for a file whose seal does not hold, whose rules are ignored whole anyway.
    /// </summary>
    /// <returns>The count.</returns>
    public int PendingReset()
    {
        var open = _vault();
        SettleIfFree(open);
        return _file.TryReadFile(out var read, out _) && read.Reset > 0 && Sealed(read, open) ? read.Reset : 0;
    }

    /// <inheritdoc/>
    /// <remarks>A file whose seal does not hold is left as it is, so it still says the defaults hold.</remarks>
    public bool TryRewriteEarlierForm(Func<bool> mayWrite, out string problem)
    {
        ArgumentNullException.ThrowIfNull(mayWrite);

        problem = string.Empty;
        var open = _vault();
        SettleIfFree(open);

        if (!_file.TryReadFile(out var read, out _) || !read.HoldsEarlierForm || !Sealed(read, open) || !mayWrite())
        {
            return false;
        }

        return TryWrite(rules => rules, startsOver: false, out problem);
    }

    /// <summary>The seal of rules for a home under a key.</summary>
    /// <param name="key">The vault's key.</param>
    /// <param name="home">This home's identity.</param>
    /// <param name="count">The vault's count of sealed writes, this one's included.</param>
    /// <param name="rules">The rules.</param>
    /// <returns>The HMAC-SHA256, as lower-case hex.</returns>
    internal static string Seal(byte[] key, string home, ulong count, AgentRules rules) => Seal(key, home, count, AgentRulesFile.Canonical(rules));

    private static string Seal(byte[] key, string home, ulong count, string covered) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(
            key,
            Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"keypaste agents.toml 2\n{home}\n{count}\n{covered}"))));

    private static bool Matches(string expected, string seal) =>
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(seal));

    /// <summary>The vault's agent-rules key, or null while it is locked or holds none.</summary>
    internal static byte[]? KeyOf(Vault? vault)
    {
        try
        {
            return vault?.ReadRecords(ReservedGroups.Keys, KeyField).FirstOrDefault(record => string.Equals(record.Title, KeyTitle, StringComparison.Ordinal))?.Value is { } text
                && Convert.TryFromBase64String(text, new byte[32], out var length) && length == 32
                ? Convert.FromBase64String(text)
                : null;
        }
        catch (Exception failure) when (failure is VaultException or ObjectDisposedException)
        {
            return null;
        }
    }

    /// <summary>Writes a new random key into the vault, unless it already holds one.</summary>
    internal static bool WriteNewKey(Vault vault) =>
        KeyOf(vault) is null
        && vault.WriteRecord(new EntryName(ReservedGroups.Keys, KeyTitle), AcafIds.Agent, KeyField, Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));

    /// <summary>The title of a home's own record of its count.</summary>
    /// <remarks>A record of its own, with a UUID derived from its title, because a merge takes an entry changed in both copies as the newer whole: two homes' counts in one entry would lose one.</remarks>
    internal static string CountTitle(string home) => $"{KeyTitle}-{home}";

    /// <summary>The title of a home's own record of how long a new Always allow lasts.</summary>
    /// <remarks>A record of its own beside the count, for the same reason, under a title keypaste 1.0.0 neither reads nor writes.</remarks>
    internal static string LastsTitle(string home) => $"{KeyTitle}-lasts-{home}";

    /// <summary>How long a new Always allow lasts for this home: until removed only when its record says so, otherwise, locked or unreadable included, until the vault locks.</summary>
    internal static AlwaysAllowLasts Lasts(Vault? vault, string? home)
    {
        try
        {
            var title = home is null ? null : LastsTitle(home);
            return title is not null
                && vault?.ReadRecords(ReservedGroups.Keys, LastsField).FirstOrDefault(record => string.Equals(record.Title, title, StringComparison.Ordinal))?.Value is UntilRemovedWord
                    ? AlwaysAllowLasts.UntilRemoved
                    : AlwaysAllowLasts.UntilLocked;
        }
        catch (Exception failure) when (failure is VaultException or ObjectDisposedException)
        {
            return AlwaysAllowLasts.UntilLocked;
        }
    }

    private static string KeptOf(ulong count, string seal) => string.Create(CultureInfo.InvariantCulture, $"{count}:{seal}");

    /// <summary>The seal the vault counted last for this home, after its count, or null when it holds none, as before the first change this keypaste makes, or is locked.</summary>
    private static string? Kept(Vault? vault, string home)
    {
        try
        {
            var title = CountTitle(home);
            return vault?.ReadRecords(ReservedGroups.Keys, KeptField).FirstOrDefault(record => string.Equals(record.Title, title, StringComparison.Ordinal))?.Value is { Length: > 0 } kept ? kept : null;
        }
        catch (Exception failure) when (failure is VaultException or ObjectDisposedException)
        {
            return null;
        }
    }

    /// <summary>The vault's count of this home's sealed writes: none before the first, or null when the vault is locked or the count unreadable.</summary>
    private static ulong? Count(Vault? vault, string home)
    {
        try
        {
            if (vault?.ReadRecords(ReservedGroups.Keys, CountField) is not { } records)
            {
                return null;
            }

            var title = CountTitle(home);
            var text = records.FirstOrDefault(record => string.Equals(record.Title, title, StringComparison.Ordinal))?.Value;

            return text is not { Length: > 0 }
                ? 0
                : ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var count) ? count : null;
        }
        catch (Exception failure) when (failure is VaultException or ObjectDisposedException)
        {
            return null;
        }
    }

    /// <summary>The vault's key, made and saved in the vault when it holds none.</summary>
    private bool TryKey([NotNullWhen(true)] out byte[]? key, out string problem)
    {
        if (_vault() is not { } open)
        {
            key = null;
            problem = "the vault is locked";
            return false;
        }

        key = KeyOf(open);

        if (key is not null)
        {
            problem = string.Empty;
            return true;
        }

        var made = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var saved = _save(vault => vault.WriteRecord(new EntryName(ReservedGroups.Keys, KeyTitle), AcafIds.Agent, KeyField, made));

        key = saved.Holds ? KeyOf(_vault()) : null;
        problem = key is not null ? string.Empty : $"the key could not be saved in the vault: {saved.Reason}";
        return key is not null;
    }
}
