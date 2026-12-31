using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Keypaste.Core.Upgrades;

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
/// A file keypaste 1.0.2 or earlier wrote holds by the count it left, until the vault counts a file of this form in a record of its own.
/// The person's Blocks in it are read as sentences (<see cref="AccessConversion"/>). Before the first file of this form takes its place it is
/// copied to the folder of kept files, where nothing drops it: with it back in place, that keypaste follows it again, since its count and
/// seal are as it left them, and this one doesn't, so an old file can't undo what was said since.
/// </para>
/// <para>
/// A file keypaste 1.1.0 to 1.1.2 wrote is read in this form (<see cref="AgentRulesUpgrade"/>) and kept the same way before the first change
/// or start writes it. It shares this form's count, so once that is written neither keypaste follows the earlier file put back.
/// </para>
/// <para>
/// An agent counts as connected only while its ID in the rules is the one this computer has for it (<see cref="AgentConnections"/>), so one
/// disconnected while the vault was locked has nothing in it from the next read on. The vault keeps a fingerprint of each connected agent's
/// ID beside the count, so while the file's rules don't hold those agents still ask, as newly connected ones do. It lets an agent do nothing else,
/// and one that saw less than a newly connected one does is told no names then.
/// </para>
/// <para>
/// While the seal does not hold, or the file is gone though the vault counted one, nothing is written until the person starts the rules
/// over (<see cref="TryStartOver"/>), which keeps the file aside: no change to a rule does, nor the types seen or set on an item.
/// </para>
/// <para>
/// Rules go by the vault's path. While the file there doesn't hold, each other file in the home this vault's key sealed, at its count or a
/// later one, is the rules it had at another path, before it was moved or copied, and what they block holds. Nothing they allow does, since
/// a moved vault can't be told from a copy, until the person says it moved (<see cref="TryMove"/>).
/// </para>
/// <para>
/// How long a new Always allow lasts is no rule in the file but a record of this home's own in the vault, beside its count, so only the
/// owner holding the vault unlocked changes it, a file any program writes says nothing about it, and keypaste 1.0.0, which reads only the
/// records it knows by title, leaves it as it is.
/// </para>
/// <para>
/// Each vault keeps its own file, so two vaults open at once never seal over each other's rules. The one
/// <c>agents.toml</c> a home kept before stays as it is. A vault whose key sealed it, and which has no file of its own yet, starts anew from
/// what it blocks, whichever copy of the vault is opened first; nothing it allows goes to any.
/// </para>
/// </remarks>
/// <param name="file">This vault's rules in this home.</param>
/// <param name="vault">The owner's unlocked vault, or null while it is locked.</param>
/// <param name="writing">The change under way in the unlock <paramref name="vault"/> is of, which every reader and writer of its rules shares.</param>
/// <param name="save">Saves an edit to that vault under the owner's claim, which the key is created by when there is none.</param>
/// <param name="shared">The home's earlier <c>agents.toml</c>, from <see cref="AgentRulesFile.Shared"/>, or null for none.</param>
/// <param name="runs">The runs agents without a maker are allowed things in; null for those this process knows of.</param>
/// <param name="notKept">Told when a change somebody asked for was not kept, never of a record keypaste makes by itself, or null.</param>
public sealed class SealedAgentRules(
    AgentRulesFile file, Func<Vault?> vault, RulesWrite writing, Func<Func<Vault, bool>, AgentSave> save, AgentRulesFile? shared = null, Action? notKept = null, AgentRuns? runs = null) : IAgentRules
{
    /// <summary>Why rules are ignored whose file the vault does not vouch for.</summary>
    public const string IgnoredText = "keypaste isn't using this vault's agent rules, because their file doesn't match the vault";

    /// <summary>Why there are none where the vault counted some.</summary>
    public const string MissingText = "this vault's agent rules are missing from this computer";

    /// <summary>Why rules are ignored that a later copy of the vault sealed.</summary>
    public const string NewerText = "this vault's agent rules are newer than this copy of the vault; open the newer copy to use them";

    /// <summary>Why a vault follows only what its rules at another path block.</summary>
    public const string MayBeCopyText = "this vault was moved or copied here, so keypaste keeps to what its earlier agent rules block and to nothing they allow";

    /// <summary>Why rules are ignored when the vault's count of them is damaged.</summary>
    public const string UncountedText = "this vault's record of its agent rules can't be read, so keypaste isn't using them";

    /// <summary>What the person can do while the rules are ignored or can't be read.</summary>
    public const string WayOut = "For now the only way to set rules again is to start over: unlock this vault in the keypaste app and run `keypaste agents start-over`; the app asks you first and the old file is kept";

    // How many changes ahead of a copy of the vault its rules are still told apart from a file somebody edited.
    private const int _changesAhead = 200;

    /// <summary>The title of the vault's record that holds the key.</summary>
    internal const string KeyTitle = ReservedGroups.AgentRulesKey;

    /// <summary>The record's field that holds the key, as base64.</summary>
    internal const string KeyField = "key";

    /// <summary>The field of each home's own record that counts that home's sealed writes, as a decimal number.</summary>
    internal const string CountField = "count";

    /// <summary>The field of the same record that holds the seal counted last, after its count and a colon.</summary>
    internal const string KeptField = "seal";

    /// <summary>The field of the same record that holds a fingerprint of each agent connected then and of what they saw (<see cref="AgentConnections.Recorded"/>).</summary>
    internal const string ConnectedField = "connected";

    // Counted in the same save, so a stop before or after it leaves no doubt which move to finish.
    private const string _moveField = "moved-from";

    private readonly AgentRulesFile _file = file ?? throw new ArgumentNullException(nameof(file));
    private readonly AgentConnections _connections = AgentConnections.Beside(file.HomeIdPath);
    private readonly Func<Vault?> _vault = vault ?? throw new ArgumentNullException(nameof(vault));
    private readonly RulesWrite _writing = writing ?? throw new ArgumentNullException(nameof(writing));
    private readonly Func<Func<Vault, bool>, AgentSave> _save = save ?? throw new ArgumentNullException(nameof(save));
    private readonly AgentRuns _runs = runs ?? AgentRuns.OfThisProcess;
    private volatile IReadOnlySet<string> _saidSinceUnlock = new HashSet<string>(StringComparer.Ordinal);
    private volatile string? _ignored;
    private volatile Found? _found;
    private volatile Elsewhere? _from;

    /// <inheritdoc/>
    public string? Ignored => _ignored;

    /// <inheritdoc/>
    public string? MovedFrom => _ignored == MayBeCopyText ? _from?.Key : null;

    /// <inheritdoc/>
    public bool TryRead([NotNullWhen(true)] out AgentRules? rules, out string problem)
    {
        SettleIfFree(_vault());

        while (true)
        {
            var ended = _writing.Reading(_file.VaultKey);

            // Asked for again each time, since a change that ended meanwhile may have put another open copy in place.
            var open = _vault();

            if (open is not null && _writing.KeptFor(_file.Path) is { } kept)
            {
                _ignored = kept.Ignored;
                rules = _runs.Of(_file.VaultKey, _connections.Without(kept.Rules.Deciding(open.Types.Decided).Seeing(open.Types.Seen)));
                problem = string.Empty;
                return true;
            }

            var readable = _file.TryReadFile(out var read, out problem);
            var before = readable && !read!.Present ? BlocksBefore(open) : null;
            var holds = before is not null || (readable && Holds(read!, open));

            if (readable && !holds && CountedNext(_file, open, out var next, out var move))
            {
                if (move is not null)
                {
                    rules = null;
                    problem = "the move of this vault's agent rules hasn't finished; try again";
                    return false;
                }

                read = next;
                holds = true;
            }

            if (open is not null && (_writing.Ended != ended || (!holds && _writing.KeptFor(_file.Path) is not null)))
            {
                continue;
            }

            if (!readable)
            {
                rules = null;
                return false;
            }

            string? reason = null;
            Elsewhere? from = null;

            // A file whose seal does not hold may have dropped records to loosen a type, so every field it does not record counts as at least a Secret.
            rules = before ?? (holds ? Said(read!, open) : Blocks(open, read, out reason, out _, out from).AskingByDefault());
            // A missing or unreadable file cannot undo what this unlock kept. A copy cannot use it.
            if (open is not null && ((holds && read is { Present: true }) || reason is MayBeCopyText or NewerText))
            {
                // An earlier file's conversion and another file's blocks can name a vault this file hasn't kept.
                _writing.Remember(open, _file.VaultKey, holds && read is { Earlier: null } ? read.Rules.Sentences : null, ended);
            }

            rules = rules with { Sentences = rules.Sentences.SinceUnlock(_saidSinceUnlock) };

            rules = _runs.Of(_file.VaultKey, _connections.Without(WithSeen(open, rules)));
            (_from, _ignored) = (from, reason);
            return true;
        }
    }

    /// <summary>
    /// What holds while the file's rules don't: what they block when a later copy of the vault sealed them, and what every other file in the
    /// home blocks that this vault's key sealed at its count or a later one.
    /// </summary>
    /// <param name="open">The unlocked vault, or null.</param>
    /// <param name="own">What the vault's own file says, or null when it can't be read.</param>
    /// <param name="reason">Why the file's rules don't hold.</param>
    /// <param name="unopened">Another file that couldn't be opened now, whose blocks may be missing, or null.</param>
    /// <param name="from">The rules the vault had at another path, or null when none are found.</param>
    private AgentRules Blocks(Vault? open, RulesFileRead? own, out string reason, out string? unopened, out Elsewhere? from)
    {
        (unopened, from) = (null, null);

        if (open is null || KeyOf(open) is not { } key || _file.HomeId() is not { } home)
        {
            reason = own is { Present: true } ? IgnoredText : MissingText;
            return AgentRules.Defaults.WithRecordsFull();
        }

        // With a count damaged, the seal the vault kept last still says where to look.
        var counted = Count(open, CountTitle(home));
        var count = counted ?? KeptCount(open, CountTitle(home));
        var earlierCount = Count(open, EarlierCountTitle(home));
        var isCounted = counted is not null && (counted > 0 || earlierCount is not null);
        IReadOnlyList<(string Path, string Written)> others = [.. _file.Others(), .. shared?.Itself() ?? []];
        var stamp = string.Create(CultureInfo.InvariantCulture, $"{home} {isCounted} {count} {earlierCount} {own?.Seal} {own?.Covered}")
            + string.Concat(others.Select(file => $"\n{file.Written}"));

        // Looked for once for the same files and count, not at every request.
        if (_found is not { } found || found.Stamp != stamp)
        {
            var isReplaced = own?.Earlier is not null && count > 0;
            var isSealed = own is { Present: true } && IsSealedWithin(own, first: isReplaced || !isCounted ? 0 : 1);
            var isNewer = isSealed && !isReplaced;
            string? unread = null;
            List<AgentRules> fit = isSealed ? [Said(own!, open)] : [];
            Elsewhere? before = null;

            foreach (var file in others)
            {
                if (!AgentRulesFile.TryReadFile(file.Path, out var read, out _))
                {
                    unread = AgentRulesFile.CanOpen(file.Path) ? unread : file.Path;
                }
                else if (IsSealedWithin(read, first: 0))
                {
                    var said = Said(read, open);
                    var its = AgentRulesFile.KeyOf(file.Path);

                    // A copy can still name the original by this path long after its own rules moved away.
                    if (its is not null && said.Sentences.Vaults.FirstOrDefault(vault => vault.Key == its) is { } there
                        && AccessMap.KnownAt(said.Sentences, _file.VaultKey, there.Root) is { } stale)
                    {
                        said = said with { Sentences = said.Sentences with { Vaults = [.. said.Sentences.Vaults.Where(vault => vault != stale)] } };
                    }

                    fit.Add(said);

                    // Of several, the one the vault counted last is where it was; a later copy's says no more than what it blocks.
                    if (its is not null && before?.Rules is null)
                    {
                        before = new Elsewhere(its, RulesMove.FingerprintOf(read), Sealed(read, open) ? said : null);
                    }
                }
            }

            found = new Found(stamp, AgentRules.OnlyBlocks(fit), isNewer, IsElsewhere: fit.Count > (isSealed ? 1 : 0), before, unread);

            // A file that couldn't be opened may be the one whose blocks hold, so it is looked for again.
            _found = unread is null ? found : null;
        }

        reason = !isCounted ? UncountedText : found.IsNewer ? NewerText : found.IsElsewhere ? MayBeCopyText : own is { Present: true } ? IgnoredText : MissingText;
        (unopened, from) = (found.Unopened, found.From);
        var recorded = Field(open, CountTitle(home), ConnectedField);
        return found.Blocks.AlsoKnowing(_connections.Known(recorded, key, home)) with { AllSawLess = AgentConnections.AllSawLess(recorded, key, home) };

        bool IsSealedWithin(RulesFileRead read, int first)
        {
            var from = read.Earlier is null ? count : earlierCount ?? 0;
            return read.Seal is { } seal
                && Enumerable.Range(first, _changesAhead + 1 - first).Any(ahead => from <= ulong.MaxValue - (ulong)ahead && Matches(Seal(key, home, from + (ulong)ahead, read.Covered), seal));
        }
    }

    private sealed record Found(string Stamp, AgentRules Blocks, bool IsNewer, bool IsElsewhere, Elsewhere? From, string? Unopened);

    /// <summary>The rules a vault had at another path.</summary>
    /// <param name="Key">That path, as <see cref="Home.VaultIdentity.Key"/> names it.</param>
    /// <param name="Fingerprint">Which sealed rules were read there.</param>
    /// <param name="Rules">All they say, or null when a later copy of the vault sealed them.</param>
    private sealed record Elsewhere(string Key, string Fingerprint, AgentRules? Rules);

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
            return !CountedNext(_file, open, out var next, out var move) || TryFinish(_file, next, move, out problem);
        }

        if (!ChangedOnDisk(open))
        {
            // A vault saved since this copy was opened may have counted them.
            _file.DropNext();
        }

        return true;
    }

    /// <summary>The next rules the vault counted, and which earlier file that very change replaces on a move.</summary>
    private bool CountedNext(AgentRulesFile file, Vault? open, [NotNullWhen(true)] out RulesFileRead? next, out RulesMove? move)
    {
        move = null;
        if (!file.TryReadNext(out next) || next.Seal is null || file.HomeId() is not { } home)
        {
            return false;
        }

        // Read before checking the seal, so a lock between the two cannot turn a move into an ordinary write.
        var recorded = Field(open, CountTitle(home), _moveField);
        if (!Sealed(next, open))
        {
            return false;
        }

        move = RulesMove.Counted(file, next.Seal, recorded);
        return true;
    }

    /// <summary>Finishes a counted change under the destination's lock. A move keeps its next file until the earlier rules are aside.</summary>
    private static bool TryFinish(AgentRulesFile destination, RulesFileRead next, RulesMove? move, out string problem, bool sourceHeld = false)
    {
        using var held = sourceHeld ? null : move?.Source.HoldIfFree();
        if (move is not null)
        {
            if (!sourceHeld && held is null)
            {
                problem = RulesMove.Busy;
                return false;
            }

            if (!move.TrySetAside(destination.VaultKey, next.Rules.Sentences, out problem))
            {
                return false;
            }
        }

        return destination.TryTakeNext(out problem);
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

        return rules.Deciding(open.Types.Decided).Seeing(open.Types.Seen);
    }

    /// <summary>What the home's earlier file for every vault blocks, where this vault's key sealed it as it counts now; null for any other.</summary>
    private AgentRules? BlocksBefore(Vault? open) => Before(open) is { } read ? AgentRules.OnlyBlocks([Said(read, open)]) : null;

    private RulesFileRead? Before(Vault? open) =>
        shared is not null && open is not null && shared.TryReadFile(out var read, out _) && read.Present && Sealed(read, open) ? read : null;

    /// <summary>What is read as an earlier keypaste's: this vault's own file, or, while it has none, the home's earlier one.</summary>
    private RulesFileRead? Earlier(Vault? open) =>
        !_file.TryReadFile(out var read, out _) ? null
            : !read.Present ? Before(open)
            : read.Format < AgentRulesFile.CurrentFormat && Sealed(read, open) ? read : null;

    /// <summary>Whether the vault vouches for what was read: its seal, or, with no file, that the vault never counted one or is locked.</summary>
    private bool Holds(RulesFileRead read, Vault? open) =>
        read.Present ? Sealed(read, open) : open is null || _file.HomeId() is not { } home || (Count(open, CountTitle(home)) is 0 && Count(open, EarlierCountTitle(home)) is 0);

    private bool Sealed(RulesFileRead read, Vault? open) =>
        read.Seal is { } seal && KeyOf(open) is { } key && _file.HomeId() is { } home
        && (read.Earlier is null || Count(open, CountTitle(home)) is 0)
        && (read.Earlier is null ? CountTitle(home) : EarlierCountTitle(home)) is var title && Count(open, title) is { } count
        && Matches(Seal(key, home, count, read.Covered), seal)
        && (Kept(open, title) is not { } kept || !kept.StartsWith(KeptOf(count, string.Empty), StringComparison.Ordinal) || Matches(kept, KeptOf(count, seal)));

    /// <summary>What a file sealed for this vault says; the Blocks of one keypaste 1.0.2 or earlier wrote are the sentences they become.</summary>
    private AgentRules Said(RulesFileRead read, Vault? open)
    {
        if (read.Earlier is not { } earlier || open is null || _file.HomeId() is not { } home)
        {
            return read.Rules;
        }

        return AgentRulesUpgrade.FromFirst(read.Rules, earlier, Here(home, open), open.ReadAccessPlaces().Items);
    }

    private KnownVault Here(string home, Vault open)
    {
        var root = open.ReadAccessPlaces().Root;
        return new(AccessConversion.VaultId(home, _file.VaultKey, root), _file.VaultKey, root, open.Path);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Refused while the file's rules are ignored, since writing would start them over: a change made outside keypaste is neither carried on
    /// nor replaced until the person says so.
    /// </remarks>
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

    /// <summary>Records under the seal what the person set elsewhere, such as a field's type.</summary>
    /// <param name="change">The new rules from those that hold now.</param>
    /// <param name="problem">Why nothing was written, otherwise empty.</param>
    /// <returns>Whether the rules now hold it.</returns>
    public bool TryRecord(Func<AgentRules, AgentRules> change, out string problem)
    {
        ArgumentNullException.ThrowIfNull(change);
        return TryWrite(change, out problem);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// They start at the defaults and at what the vault's rules at another path, or a later copy's, block, which its seal vouches for.
    /// Refused while the vault's file changed since it was opened, since the newer vault may vouch for the rules.
    /// </remarks>
    public bool TryStartOver(string? said, out string problem) => StartOver(said, isMoved: false, out problem);

    /// <inheritdoc/>
    /// <remarks>
    /// Once the new rules hold, the earlier file is kept aside. A backup or the original left there then gets only the restrictions until
    /// the person settles the copy. A move also takes along what other copies block and leaves out permissions that ended at lock.
    /// </remarks>
    public bool TryMove(out string problem) => StartOver(MayBeCopyText, isMoved: true, out problem);

    private bool StartOver(string? said, bool isMoved, out string problem)
    {
        if (!CanCount(out problem))
        {
            return false;
        }

        using var held = _file.Hold(out problem);

        if (held is null || !TrySettle(_vault(), out problem))
        {
            return false;
        }

        if (_vault() is not { } open)
        {
            problem = "the vault is locked";
            return false;
        }

        var readable = TryRead(out var current, out _);

        if (readable && _ignored is null)
        {
            problem = "this vault's agent rules are in use, so there is nothing to start over";
            return false;
        }

        if (said != (readable ? _ignored : null))
        {
            problem = "why keypaste isn't using this vault's agent rules changed while it asked, so nothing changed; try again";
            return false;
        }

        if (ChangedOnDisk(open))
        {
            problem = "another program changed the vault since keypaste opened it, and the changed vault may hold these agent rules; lock and unlock it, then try again";
            return false;
        }

        var fresh = Blocks(open, _file.TryReadFile(out var own, out _) ? own : null, out _, out var unopened, out var from);

        if (unopened is not null)
        {
            problem = $"{unopened} can't be opened now, and it may hold what this vault's earlier agent rules block; try again, or fix or move that file first";
            return false;
        }

        if (isMoved && from?.Rules is null)
        {
            problem = NewerText;
            return false;
        }

        var move = isMoved && _file.At(from!.Key) is { } source ? new RulesMove(source, from.Fingerprint) : null;

        // Never wait for a second lock while holding the first one.
        using var earlier = move?.Source.HoldIfFree();
        if (isMoved && (move is null || earlier is null))
        {
            problem = RulesMove.Busy;
            return false;
        }

        if (move is not null && !TryCheckSource(move, open, out problem))
        {
            return false;
        }

        fresh = isMoved ? from!.Rules! with { Sentences = from.Rules.Sentences.SinceUnlock(_saidSinceUnlock).AlsoRefusing(fresh.Sentences) } : fresh.KeepingLessSeen();
        var linked = LinkedAccess.ReadAt(open, _file.VaultKey, fresh.Sentences);
        var known = isMoved ? linked.MayBe.FirstOrDefault(each => string.Equals(each.Key, from!.Key, StringComparison.Ordinal)) : null;
        fresh = _connections.Without(WithSeen(open, fresh with
        {
            Sentences = known is null ? linked.Separate() : linked.Moved(known.Id),
        }));

        if (fresh.Sentences.Count > AccessSentenceSections.Maximum)
        {
            problem = "this vault's earlier agent rules block more than one file holds; remove one of its copies' rules, then try again";
            return false;
        }

        if (!_file.TrySetAside(out var aside, out problem))
        {
            return false;
        }

        // Beside a file that can't be read may wait the rules the vault did count, which then hold as they are.
        if (CountedNext(_file, open, out var next, out var countedMove))
        {
            return TryFinish(_file, next, countedMove, out problem);
        }

        _file.DropNext();

        if (!TrySave(current ?? fresh, _ => fresh, startsOver: true, out problem, move))
        {
            if (aside is not null && (move is null || !CountedNext(_file, _vault(), out _, out _)))
            {
                _file.PutBack(aside);
            }

            return false;
        }

        _file.DropOldest();
        return true;
    }

    /// <summary>Checks again under the earlier file's lock, finishing its own counted write if one was interrupted.</summary>
    private bool TryCheckSource(RulesMove move, Vault open, out string problem)
    {
        if (move.Source.HasNext)
        {
            if (!CountedNext(move.Source, open, out var next, out var previous) || !move.Matches(next))
            {
                problem = RulesMove.Unfinished;
                return false;
            }

            return TryFinish(move.Source, next, previous, out problem, sourceHeld: previous?.Source.VaultKey == _file.VaultKey);
        }

        if (move.Source.TryReadFile(out var read, out problem) && Sealed(read, open) && move.Matches(read))
        {
            return true;
        }

        problem = "the earlier agent rules changed while keypaste asked; try again";
        return false;
    }

    // Each change is counted in the vault, so one that can't be saved is refused before any file beside it is touched.
    private bool CanCount(out string problem)
    {
        problem = _vault()?.WriteBlock is { } block ? VaultWriteBlocks.Why(block) : string.Empty;
        return problem.Length == 0;
    }

    private bool TryWrite(Func<AgentRules, AgentRules> change, out string problem)
    {
        if (!CanCount(out problem))
        {
            return false;
        }

        using var held = _file.Hold(out problem);

        if (held is null || !TrySettle(_vault(), out problem))
        {
            return false;
        }

        if (!TryRead(out var current, out problem))
        {
            problem = $"{problem}. keypaste left it as it is. {WayOut}";
            return false;
        }

        if (_ignored is { } ignored)
        {
            problem = $"{ignored}. {WayOut}";
            return false;
        }

        return TrySave(current, change, startsOver: false, out problem);
    }

    /// <summary>Counts a change in the vault and writes it, counting on from the seal kept last when rules start over from a damaged count. The caller holds the file's lock.</summary>
    private bool TrySave(AgentRules current, Func<AgentRules, AgentRules> change, bool startsOver, out string problem, RulesMove? move = null)
    {
        if (!TryKey(out var key, out problem) || !_file.TryEnsureHomeId(out var home, out problem))
        {
            return false;
        }

        if (!_connections.TryMark(change(current), out var next, out problem))
        {
            return false;
        }

        var title = CountTitle(home);

        if ((Count(_vault(), title) ?? (startsOver ? KeptCount(_vault(), title) : null)) is not { } count)
        {
            problem = "the vault's count of agent rule changes cannot be read";
            return false;
        }

        var seal = Seal(key, home, count + 1, next);
        var counted = (count + 1).ToString(CultureInfo.InvariantCulture);
        var record = new EntryName(ReservedGroups.Keys, title);

        // An earlier keypaste's own file is kept whatever happens to the ones after it.
        if ((_file.TryReadFile(out var replaced, out _) && replaced.Format < AgentRulesFile.CurrentFormat && Sealed(replaced, _vault()) && !_file.TryKeepEarlier(replaced.Format, out problem)) || !_file.TryWriteNext(next, seal, out problem))
        {
            return false;
        }

        _writing.Start(new RulesWrite.Kept(_file.Path, current, _ignored));

        try
        {
            var saved = _save(vault =>
                vault.WriteRecord(record, AcafIds.Agent, CountField, counted)
                | vault.WriteRecord(record, AcafIds.Agent, KeptField, KeptOf(count + 1, seal))
                | vault.WriteRecord(record, AcafIds.Agent, ConnectedField, AgentConnections.Recorded(next, key, home))
                | (move is not null && vault.WriteRecord(record, AcafIds.Agent, _moveField, move.Recorded(_file, seal))));

            // A vault that cannot be read any more, locked meanwhile, may have counted them, so they wait for the next unlock.
            var now = Count(_vault(), title);
            var isCounted = now is null || (now == count + 1 && Kept(_vault(), title) == KeptOf(count + 1, seal));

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

            if (move is not null)
            {
                if (now is null || !CountedNext(_file, _vault(), out var pending, out var recorded)
                    || recorded is null || recorded.Source.VaultKey != move.Source.VaultKey || recorded.Fingerprint != move.Fingerprint)
                {
                    problem = "the move of this vault's agent rules couldn't be checked; unlock it again to finish";
                    return false;
                }

                if (!TryFinish(_file, pending, move, out problem, sourceHeld: true))
                {
                    return false;
                }
            }
            else
            {
                // Kept either way: rules that cannot take the file's place yet are read from beside it.
                _ = _file.TryTakeNext(out _);
            }

            if (_vault() is { } written)
            {
                _writing.Remember(written, _file.VaultKey, next.Sentences);
                written.Types.Written(next.Records, next.RecordsFull);
            }

            _saidSinceUnlock = next.Sentences.UntilLock;
            _runs.Keep(_file.VaultKey, next);
            _ignored = null;
            return true;
        }
        finally
        {
            _writing.End();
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
    /// <param name="writing">The change under way in the unlock that is ending.</param>
    /// <param name="problem">Why nothing was written, otherwise empty.</param>
    /// <param name="runs">The runs agents without a maker are allowed things in; null for those this process knows of.</param>
    /// <returns>Whether every type seen is recorded.</returns>
    /// <remarks>A save that is refused, fails or is ended by the close leaves them unrecorded; the next unlock sees the types the vault stores then.</remarks>
    public static bool TryRecordSeenAtClose(AgentRulesFile file, Vault vault, RulesWrite writing, out string problem, AgentRuns? runs = null)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(vault);

        var rules = new SealedAgentRules(
            file,
            () => vault,
            writing,
            edit => vault.SaveOnly(edit) ? AgentSave.Saved : new AgentSave(AgentSaveOutcome.Refused, "the vault holds other unsaved changes"),
            runs: runs);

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
    /// do rules that are ignored, which nothing writes over until the person starts them over.
    /// </remarks>
    public bool TryRecordSeen(out string problem)
    {
        problem = string.Empty;

        return _vault() is not { } open || !open.Types.HoldsNews || TryWrite(rules => rules, out problem);
    }

    /// <summary>
    /// What an earlier keypaste's file gave without asking and doesn't any more, and whether it has Blocks that stay, read before
    /// <see cref="TryRewriteEarlierForm"/> writes the file again; nothing for a file whose seal does not hold, whose rules are ignored whole anyway.
    /// </summary>
    /// <returns>How many of its settings are reset, and whether Blocks stay.</returns>
    public (int Reset, bool KeepsBlocks) PendingReset()
    {
        var open = _vault();
        SettleIfFree(open);
        return Earlier(open)?.Earlier is { } earlier ? (earlier.Reset, earlier.HasBlocks) : default;
    }

    /// <inheritdoc/>
    /// <remarks>A file whose seal does not hold is left as it is, so it still says the defaults hold.</remarks>
    public bool TryRewriteEarlierForm(Func<bool> mayWrite, Func<IReadOnlyList<EarlierAgent>> agents, out int from, out string problem)
    {
        ArgumentNullException.ThrowIfNull(mayWrite);
        ArgumentNullException.ThrowIfNull(agents);

        problem = string.Empty;
        var open = _vault();
        SettleIfFree(open);

        var earlier = Earlier(open);
        from = earlier?.Format ?? AgentRulesUpgrade.FirstFormat;

        if (earlier is null && (!_file.TryReadFile(out var own, out _) || own.Present))
        {
            return false;
        }

        // Only the first form didn't say which agents were connected.
        var used = from == AgentRulesUpgrade.FirstFormat ? agents() : [];

        if ((earlier is null && used.Count == 0) || !mayWrite())
        {
            return false;
        }

        return TryWrite(rules => _connections.Without(used.Aggregate(rules, Connecting)), out problem);

        AgentRules Connecting(AgentRules rules, EarlierAgent agent)
        {
            if (rules.Agents.Count >= AgentRules.MaximumAgents || open is null || _file.HomeId() is not { } home)
            {
                return rules;
            }

            var connected = rules.Connecting(agent.Name);
            var here = Here(home, open);
            var sentences = connected.Sentences;
            return connected with
            {
                Sentences = sentences with
                {
                    Vaults = sentences.Vaults.Count == 0 ? [here] : sentences.Vaults,
                    Seen = [.. sentences.Seen, .. AccessConversion.Seen(agent.Name, agent.Patterns, sentences.Vaults.Count == 0 ? here.Id : sentences.Vaults[0].Id, isReached: true)],
                },
            };
        }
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
    internal static string CountTitle(string home) => $"{KeyTitle}-sealed-{home}";

    /// <summary>The title of the record keypaste 1.0.2 and earlier count a home's writes in, which this one only reads.</summary>
    internal static string EarlierCountTitle(string home) => $"{KeyTitle}-{home}";

    private static string KeptOf(ulong count, string seal) => string.Create(CultureInfo.InvariantCulture, $"{count}:{seal}");

    /// <summary>The seal the vault counted last for this home, after its count, or null when it holds none, as before the first change this keypaste makes, or is locked.</summary>
    private static string? Kept(Vault? vault, string title) => Field(vault, title, KeptField);

    /// <summary>A field of a home's own record, or null when it holds none or the vault is locked.</summary>
    private static string? Field(Vault? vault, string title, string field)
    {
        try
        {
            return vault?.ReadRecords(ReservedGroups.Keys, field).FirstOrDefault(record => string.Equals(record.Title, title, StringComparison.Ordinal))?.Value is { Length: > 0 } kept ? kept : null;
        }
        catch (Exception failure) when (failure is VaultException or ObjectDisposedException)
        {
            return null;
        }
    }

    /// <summary>The count the seal kept last was made at, or none when no usable one is kept.</summary>
    private static ulong KeptCount(Vault? vault, string title) =>
        Kept(vault, title)?.Split(':') is [var text, _] && ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var count) && count < ulong.MaxValue ? count : 0;

    /// <summary>The vault's count of this home's sealed writes: none before the first, or null when the vault is locked or the count unreadable.</summary>
    private static ulong? Count(Vault? vault, string title)
    {
        try
        {
            if (vault?.ReadRecords(ReservedGroups.Keys, CountField) is not { } records)
            {
                return null;
            }

            var text = records.FirstOrDefault(record => string.Equals(record.Title, title, StringComparison.Ordinal))?.Value;

            return text is not { Length: > 0 }
                ? 0
                : ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var count) && count < ulong.MaxValue ? count : null;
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
