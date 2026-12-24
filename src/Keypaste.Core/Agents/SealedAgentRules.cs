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
/// Each sealed write counts up this home's count in the vault first, in a record of the home's own, and writes the file
/// after, so a file sealed before the home's latest write, put back, is ignored too, a write whose file never lands leaves
/// the defaults, and another home sharing the vault changes nothing here.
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
/// <para>
/// A project keypaste renamed is a record in the vault, written in the save that changes the project's tags
/// (<see cref="ProjectNameChange"/>), and the rules follow it as they are read until this home's next sealed write holds it. So the rules
/// change at the moment the project does, with no second file whose write could fail between.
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
    public bool TryRead([NotNullWhen(true)] out AgentRules? rules, out string problem) => TryRead(out rules, out _, out problem);

    /// <summary>The rules now, and the renames they follow that the file does not hold yet.</summary>
    private bool TryRead([NotNullWhen(true)] out AgentRules? rules, out IReadOnlyList<ProjectNameChange> followed, out string problem)
    {
        var open = _vault();
        followed = [];
        TakeShared(open);

        if (!_file.TryReadFile(out var read, out problem))
        {
            rules = null;
            return false;
        }

        // Before the seal's count: a sealed write counts up first and marks the changes it holds after, so changes read as marked never go with the file from before it.
        var unwritten = Unwritten(open, _file.HomeId());
        var key = KeyOf(open);
        var holds = !read.Present || Sealed(read, open, key);
        _ignored = holds ? null : IgnoredText;

        // A file whose seal does not hold may have dropped records to loosen a type, so every field it does not record counts as at least a Secret.
        followed = unwritten;
        rules = (holds ? unwritten.Aggregate(read.Rules, (held, change) => held.Renaming(change.Project, change.Renamed)) : AgentRules.Defaults.WithRecordsFull()) with { AlwaysAllowLasts = Lasts(open, _file.HomeId()) };
        rules = WithSeen(open, rules);
        return true;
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

        return rules.Seeing(open.Types.Seen);
    }

    /// <summary>Moves the home's earlier rules here when this vault's key sealed them and this vault has none of its own yet.</summary>
    private void TakeShared(Vault? open)
    {
        if (shared is null || open is null || File.Exists(_file.Path) || !shared.TryReadFile(out var read, out _) || !read.Present || !Sealed(read, open, KeyOf(open)))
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

    private bool Sealed(RulesFileRead read, Vault? open, byte[]? key) =>
        read.Seal is { } seal && key is not null && _file.HomeId() is { } home && Count(open, home) is { } count
        && Matches(Seal(key, home, count, read.Covered), seal);

    /// <inheritdoc/>
    /// <remarks>Applied to the rules that hold now, the defaults while the file's are ignored, so a change made outside keypaste is replaced, never carried on.</remarks>
    public bool TryChange(Func<AgentRules, AgentRules> change, out string problem)
    {
        ArgumentNullException.ThrowIfNull(change);

        if (TryWrite(change, out problem))
        {
            return true;
        }

        notKept?.Invoke();
        return false;
    }

    private bool TryWrite(Func<AgentRules, AgentRules> change, out string problem)
    {
        if (!TryRead(out var current, out var followed, out problem))
        {
            problem = $"{problem}; keypaste left it as it is";
            return false;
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

        var counted = (count + 1).ToString(CultureInfo.InvariantCulture);
        var lasts = next.AlwaysAllowLasts == AlwaysAllowLasts.UntilRemoved ? UntilRemovedWord : string.Empty;
        var saved = _save(vault =>
            vault.WriteRecord(new EntryName(ReservedGroups.Keys, CountTitle(home)), AcafIds.Agent, CountField, counted)
            | ProjectNameChange.MarkWritten(vault, home, followed)
            | (next.AlwaysAllowLasts != current.AlwaysAllowLasts && vault.WriteRecord(new EntryName(ReservedGroups.Keys, LastsTitle(home)), AcafIds.Agent, LastsField, lasts)));

        if (!saved.Holds)
        {
            problem = $"the change could not be saved in the vault: {saved.Reason}";
            return false;
        }

        if (!_file.TryWrite(next, Seal(key, home, count + 1, next), out problem))
        {
            return false;
        }

        _vault()?.Types.Load(next.Records, next.RecordsFull);
        _ignored = null;
        return true;
    }

    /// <summary>Whether a vault holds field types seen in this unlock that the rules do not yet record.</summary>
    /// <param name="vault">The vault.</param>
    /// <returns>True when there is something for <see cref="TryRecordSeenAtClose"/> to write.</returns>
    public static bool HoldsSeenTypes(Vault vault)
    {
        ArgumentNullException.ThrowIfNull(vault);
        return vault.Types.Seen.Count > 0;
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
    /// <remarks>A crash before this, or before any other sealed change, loses what was seen; the next unlock sees the types the vault stores then.</remarks>
    public bool TryRecordSeen(out string problem)
    {
        problem = string.Empty;
        return _vault() is not { } open || open.Types.Seen.Count == 0 || TryWrite(rules => rules, out problem);
    }

    /// <summary>
    /// How many of this computer's rules the upgrade to rules by type resets, read before <see cref="TryRewriteEarlierForm"/> writes the
    /// file again (<see cref="RulesFileRead.Reset"/>); 0 for a file whose seal does not hold, whose rules are ignored whole anyway.
    /// </summary>
    /// <returns>The count.</returns>
    public int PendingReset()
    {
        var open = _vault();
        return _file.TryReadFile(out var read, out _) && read.Reset > 0 && Sealed(read, open, KeyOf(open)) ? read.Reset : 0;
    }

    /// <inheritdoc/>
    /// <remarks>A file whose seal does not hold is left as it is, so it still says the defaults hold.</remarks>
    public bool TryRewriteEarlierForm(Func<bool> mayWrite, out string problem)
    {
        ArgumentNullException.ThrowIfNull(mayWrite);

        problem = string.Empty;
        var open = _vault();

        if (!_file.TryReadFile(out var read, out _) || !read.HoldsEarlierForm || !Sealed(read, open, KeyOf(open)) || !mayWrite())
        {
            return false;
        }

        return TryWrite(rules => rules, out problem);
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

    /// <summary>The renames this home's file does not hold yet; none while the vault is locked, when no seal holds either.</summary>
    private static IReadOnlyList<ProjectNameChange> Unwritten(Vault? vault, string? home)
    {
        try
        {
            return vault is null || home is null ? [] : ProjectNameChange.Unwritten(vault, home);
        }
        catch (Exception failure) when (failure is VaultException or ObjectDisposedException)
        {
            return [];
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
