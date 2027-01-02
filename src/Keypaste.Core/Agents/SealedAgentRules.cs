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
/// Every change is read, made and written under the file's lock. The new rules are sealed beside the file, the vault counts the change
/// and keeps its seal in one save, and the new rules take the file's place last. A stop before the save leaves the rules as they were.
/// A counted change holds from the next read. A counted conversion waits beside the file until the owner can log it.
/// When repairing the home's identity or replacing a waiting change, the old files must remain available through the save.
/// A stop then can require another confirmed fresh start.
/// A file sealed before the home's latest write, put back, is ignored, as is one the vault never counted, and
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
/// Rules go by the vault's path. A file that holds here and names the same vault ID as another path's at the same or a higher count
/// may be a copy. What both files block holds and nothing they allow does, until the person says which it is. Where this vault's file
/// does not hold, what every other file this vault sealed at its count or later blocks still holds.
/// So does what its files block from before this home's identity was lost or replaced, until the vault counts rules under the new one.
/// A file that may be one of those and can't be used has the person told that rules are missing.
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

    /// <summary>Confirmation to replace the shared identity is only for a missing or damaged file.</summary>
    internal const string LostIdentityText = "agents.id is missing or damaged, so keypaste can't tell which agent rules the vault counted";

    internal const string UnknownIdentityText = "agents.id is missing or damaged and this vault has no record with which to verify the earlier rules";

    // Only earlier formats need a search for the count the seal covers.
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

    private readonly AgentRulesFile _file = file ?? throw new ArgumentNullException(nameof(file));
    private readonly AgentConnections _connections = AgentConnections.Beside(file.HomeIdPath);
    private readonly Func<Vault?> _vault = vault ?? throw new ArgumentNullException(nameof(vault));
    private readonly RulesWrite _writing = writing ?? throw new ArgumentNullException(nameof(writing));
    private readonly Func<Func<Vault, bool>, AgentSave> _save = save ?? throw new ArgumentNullException(nameof(save));
    private readonly AgentRuns _runs = runs ?? AgentRuns.OfThisProcess;
    private volatile string? _ignored;
    private volatile Found? _found;
    private volatile string? _from;

    /// <inheritdoc/>
    public string? Ignored => _ignored;

    /// <inheritdoc/>
    public string? MovedFrom => _ignored == MayBeCopyText ? _from : null;

    /// <inheritdoc/>
    public bool TryRead([NotNullWhen(true)] out AgentRules? rules, out string problem)
    {
        rules = null;
        if (!TryHome(out var home, out problem))
        {
            return false;
        }

        _ = TrySettleIfFree(_vault(), home, () => false, out _, out _);
        return TryRead(home, out rules, out problem, out _);
    }

    private bool TryHome(out string? home, out string problem)
    {
        var read = _file.TryReadHomeId(out home, out var damaged, out problem);
        if (damaged || (read && home is null && _file.HasNext))
        {
            problem = _vault() is { } open && KeyOf(open) is not null && RecordedHomes(open) is { Count: > 0 } ? LostIdentityText : UnknownIdentityText;
            return false;
        }

        return read;
    }

    private bool TryRead(string? home, [NotNullWhen(true)] out AgentRules? rules, out string problem, [NotNullWhen(true)] out Decision? decision)
    {
        while (true)
        {
            var ended = _writing.Ended;

            // Asked for again each time, since a change that ended meanwhile may have put another open copy in place.
            var open = _vault();

            if (open is not null && _writing.KeptFor(_file.Path) is { } kept)
            {
                if (kept.Rules is null)
                {
                    decision = null;
                    rules = null;
                    problem = "this vault's agent rules could not be read and are starting over";
                    return false;
                }

                decision = new Decision(kept.Rules, kept.Ignored);
                _ignored = kept.Ignored;
                rules = _runs.Of(_file.VaultKey, _connections.Without(kept.Rules.Deciding(open.Types.Decided).Seeing(open.Types.Seen)));
                problem = string.Empty;
                return true;
            }

            var stamp = _file.Stamp();
            var readable = _file.TryReadFile(out var read, out problem);
            var before = readable && !read!.Present ? Before(open, home) : null;
            var holds = before is not null || (readable && Holds(read!, open, home));

            if (readable && before is null && (!holds || !read!.Present) && _file.HasNext)
            {
                var pending = _file.Stamp(next: true);
                readable = AgentRulesFile.TryReadFile(_file.NextPath, out var next, out _, out problem);
                if (next is { Present: true, Seal: null })
                {
                    readable = false;
                    problem = $"{_file.NextPath} has no seal, so keypaste can't read the waiting change";
                }
                else if (next is { Present: true })
                {
                    holds = Sealed(next, open, home);
                    if (holds)
                    {
                        stamp = pending;
                        read = next;
                    }
                }
            }

            if (open is not null && (_writing.Ended != ended || (!holds && _writing.KeptFor(_file.Path) is not null)))
            {
                continue;
            }

            if (!readable)
            {
                decision = null;
                rules = null;
                return false;
            }

            decision = before is not null
                ? new Decision(AgentRules.OnlyBlocks([Said(before, open, home)]))
                : Decide(open, home, read, holds ? Said(read!, open, home) : null);
            if ((before ?? read)?.Original is { } original)
            {
                decision = decision with { Earlier = [original, .. decision.Earlier] };
            }

            if (open is not null && (_writing.Ended != ended || _writing.KeptFor(_file.Path) is not null))
            {
                continue;
            }

            var reason = decision.Ignored;
            rules = reason is null ? decision.Rules : decision.Rules.AskingByDefault();
            // A missing or unreadable file cannot undo what this unlock kept. A copy cannot use it.
            if (open is not null && ((holds && read is { Present: true }) || reason is MayBeCopyText or NewerText))
            {
                _writing.Remember(open, _file.VaultKey, reason is null && holds && read is { Earlier: null } ? read.Rules.Sentences : null, stamp, ended);
            }

            rules = rules with { Sentences = rules.Sentences.SinceUnlock(_writing.SaidSinceUnlock(_file.VaultKey)) };

            rules = _runs.Of(_file.VaultKey, _connections.Without(WithSeen(open, rules)));
            (_from, _ignored) = (decision.From?.Key, reason);
            return true;
        }
    }

    /// <summary>A file that holds here can still be one of two copies of the same vault.</summary>
    private Decision Decide(Vault? open, string? home, RulesFileRead? own, AgentRules? held)
    {
        var earlierHomes = EarlierHomes(open, home);
        if (held is not null && own is { Rules.Sentences.Vaults.Count: 0 } && (own.Present || earlierHomes.Count == 0))
        {
            return new Decision(held);
        }

        if (open is null || (home is null && earlierHomes.Count == 0) || KeyOf(open) is not { } key || RulesWrite.RootOf(open) is not { } root)
        {
            return new Decision(AgentRules.Defaults.WithRecordsFull(), own is { Present: true } ? IgnoredText : MissingText);
        }

        // Without agents.id, nothing here is sealed under the home's own name.
        home ??= string.Empty;

        // With a count damaged, the seal the vault kept last still says where to look.
        var title = CountTitle(home);
        var counted = Count(open, title);
        var count = counted ?? KeptCount(open, title);
        var earlierCount = Count(open, EarlierCountTitle(home));
        var isCounted = counted is not null && (counted > 0 || earlierCount is not null);
        var here = own is null ? null : AccessMap.KnownAt(own.Rules.Sentences, _file.VaultKey, root);
        var others = FindOthers(open, key, home, root, count, earlierCount, Kept(open, title), earlierHomes);
        if (held is not null && own is { Present: false })
        {
            // With no file that is or may be from any of them, the vault's other homes are other computers.
            if (others is { Files.Count: 0, OfEarlierHomes.Count: 0, Unopened: null, Unusable.Count: 0 })
            {
                return new Decision(held);
            }

            held = null;
        }

        var id = here?.Id ?? (held is null ? null : OnlyIdFor(held.Sentences, root));
        var moved = id is null ? null : others.Latest(id);
        // An identical file copied under another name is still for the path it names. A later move leaves both behind.
        if (held is not null && (moved is null || (here is null && moved.Counted)))
        {
            return new Decision(held);
        }

        var first = own?.Earlier is null ? count : earlierCount ?? 0;
        var verified = held is not null ? first : own is { Present: true } ? SealedCount(own, key, home, first) : null;
        Elsewhere? before;
        HashSet<string> homes = [home, .. others.OfEarlierHomes.Select(file => file.Home)];
        List<AgentRules> fit;
        string reason;

        // A merge can take the other copy's seal and count without taking this file's refusals.
        var keepHere = false;
        if (moved is { Key: { } path } && own is not null && verified <= count && isCounted)
        {
            keepHere = true;
            before = held is null ? others.Before(root) : new Elsewhere(path, moved.Id, moved.Count, held);
            reason = MayBeCopyText;
            // The other path must name the ID first, so this one has no ID until the person says which it is.
            fit = [moved.Rules, .. others.Files.Where(file => file != moved).Select(file => file.Rules), held ?? own.Rules];
        }
        else
        {
            before = others.Before(root);
            fit = [.. others.Files.Concat(others.OfEarlierHomes).Select(file => file.Rules)];
            var replaced = own?.Earlier is not null && count > 0;
            var newer = verified > first && !replaced;
            if (own is not null && verified is not null && (newer || replaced || !isCounted))
            {
                fit.Insert(0, Said(own, open, home));
            }

            if (own is { Present: true } && verified is null && SealedUnder(own, open, key, earlierHomes) is { } earlierHome)
            {
                fit.Insert(0, Said(own, open, earlierHome));
                homes.Add(earlierHome);
            }

            reason = !isCounted ? UncountedText : newer ? NewerText : others.Files.Count > 0 ? MayBeCopyText : own is { Present: true } ? IgnoredText : MissingText;
        }

        var blocks = homes.Aggregate(AgentRules.OnlyBlocks(fit), (held, each) => WithConnections(held, open, key, each));
        // Only a fresh start depends on recovering restrictions from a file that can't be opened.
        return new Decision(blocks, reason, before, keepHere ? null : others.Unopened)
        {
            Sources = fit,
            Earlier = [.. others.Files.Concat(others.OfEarlierHomes).Select(file => file.Original).OfType<AgentRulesFile.EarlierFile>()],
        };
    }

    /// <summary>The vault still remembers which connected tools saw less, even if their settings are unreadable.</summary>
    private AgentRules WithConnections(AgentRules blocks, Vault open, byte[] key, string home)
    {
        var recorded = Field(open, CountTitle(home), ConnectedField);
        return blocks.AlsoKnowing(_connections.Known(recorded, key, home)) with
        {
            AllSawLess = blocks.AllSawLess || AgentConnections.AllSawLess(recorded, key, home),
        };
    }

    /// <summary>What this vault sealed at other paths at its count or later, read again only when the files or the vault changed.</summary>
    private Found FindOthers(Vault open, byte[] key, string home, string root, ulong count, ulong? earlierCount, string? kept, IReadOnlyCollection<string> earlierHomes)
    {
        // A merge can replace the key independently of this home's count.
        var fingerprint = Convert.ToHexStringLower(SHA256.HashData(key));
        var stamp = string.Create(CultureInfo.InvariantCulture, $"{home} {root} {count} {earlierCount} {kept} {fingerprint} {string.Join(' ', earlierHomes.Select(each => $"{each}:{Count(open, CountTitle(each))}"))}");
        var last = _found;
        var cached = last is not null && last.Stamp == stamp && last.Open.TryGetTarget(out var previous) && ReferenceEquals(previous, open) ? last : null;
        HashSet<AgentRulesFile.FileStamp> gone = [];

        while (true)
        {
            IReadOnlyList<AgentRulesFile.FileStamp> others = shared?.Stamp() is { } earlier ? [.. _file.Others(), earlier] : _file.Others();
            if (cached is { Unopened: null } && cached.Checked.Count == others.Count && others.All(cached.Checked.ContainsKey))
            {
                return cached;
            }

            string? unread = null;
            Dictionary<AgentRulesFile.FileStamp, OtherFile?> files = [];
            HashSet<AgentRulesFile.FileStamp> unusable = [];
            var listAgain = false;
            foreach (var file in others)
            {
                if (cached is not null && cached.Checked.TryGetValue(file, out var known))
                {
                    files[file] = known;
                    if (cached.Unusable.Contains(file))
                    {
                        unusable.Add(file);
                    }

                    continue;
                }

                if (!AgentRulesFile.TryReadFile(file.Path, out var read, out var unopened, out _))
                {
                    if (unopened)
                    {
                        unread = file.Path;
                    }
                    else if (file.Length is not null)
                    {
                        files[file] = null;
                        unusable.Add(file);
                    }

                    continue;
                }

                if (!read.Present)
                {
                    // A rename can leave a new file out of this listing.
                    listAgain |= gone.Add(file);
                    continue;
                }

                files[file] = Verified(file.Path, read);
                if (files[file] is null && MayHoldLostRules(read))
                {
                    unusable.Add(file);
                }
            }

            if (!listAgain)
            {
                var found = new Found(new(open), stamp, home, files, unusable, unread);
                _found = found;
                return found;
            }
        }

        // keypaste seals every file, so one without a seal was cut short, and nothing says whose it was.
        bool MayHoldLostRules(RulesFileRead read) =>
            read.Seal is null
            || read.Rules.Sentences.Vaults.Any(vault => string.Equals(vault.Root, root, StringComparison.Ordinal))
            || earlierHomes.Any(each => WasSealed(read, open, key, each));

        OtherFile? Verified(string path, RulesFileRead read)
        {
            if (SealedUnder(read, open, key, [home, .. earlierHomes]) is not { } under || CountUnder(read, open, key, under) is not { } number)
            {
                return null;
            }

            var said = Said(read, open, under);
            var its = AgentRulesFile.KeyOf(path);
            // A settled copy may still name the original. Only the ID at the file's own path counts.
            var there = its is null ? null : AccessMap.KnownAt(said.Sentences, its, root);
            if (its is not null && AccessMap.KnownAt(said.Sentences, _file.VaultKey, root) is { } stale)
            {
                var vaults = said.Sentences.Vaults;
                if (there is not null)
                {
                    vaults = [.. vaults.Where(vault => vault != stale)];
                }
                else if (OnlyIdFor(said.Sentences, root) == stale.Id)
                {
                    // Returning to the recorded path still needs a choice before it can take the other file's ID.
                    vaults = [.. vaults.Select(vault => vault == stale ? vault with { Key = its } : vault)];
                }

                said = said with { Sentences = said.Sentences with { Vaults = vaults } };
            }

            return new OtherFile(its, there?.Id, number, said, Sealed(read, open, home), read.Original, under);
        }
    }

    /// <summary>The homes the vault counted rules under, while it counted none under this one: this home's before its identity was replaced, or other computers'.</summary>
    private static IReadOnlyCollection<string> EarlierHomes(Vault? open, string? home) =>
        open is not null && (home is null || (Count(open, CountTitle(home)) is 0 && Count(open, EarlierCountTitle(home)) is 0))
            ? [.. (RecordedHomes(open) ?? []).Where(each => each != home).Order(StringComparer.Ordinal)]
            : [];

    private static string? SealedUnder(RulesFileRead read, Vault open, byte[] key, IReadOnlyCollection<string> homes) =>
        homes.FirstOrDefault(each => CountUnder(read, open, key, each) is not null);

    /// <summary>The count a file was sealed at under a home, unless the vault counted a later one there.</summary>
    private static ulong? CountUnder(RulesFileRead read, Vault open, byte[] key, string home)
    {
        var title = read.Earlier is null ? CountTitle(home) : EarlierCountTitle(home);
        var first = Count(open, title) ?? KeptCount(open, title);
        return SealedCount(read, key, home, first) is { } number && number >= first ? number : null;
    }

    /// <summary>Whether the vault sealed a file under a home at any count, even one before its last there.</summary>
    private static bool WasSealed(RulesFileRead read, Vault open, byte[] key, string home)
    {
        var title = read.Earlier is null ? CountTitle(home) : EarlierCountTitle(home);
        var first = Count(open, title) ?? KeptCount(open, title);
        return SealedCount(read, key, home, first) is not null
            || (read.Seal is { Count: null } && first > 0 && SealedCount(read, key, home, first > _changesAhead ? first - _changesAhead : 0) is not null);
    }

    /// <summary>The count the seal vouches for. Earlier files without it are tried from this vault's count on.</summary>
    private static ulong? SealedCount(RulesFileRead read, byte[] key, string home, ulong first)
    {
        if (read.Seal is not { } seal)
        {
            return null;
        }

        if (seal.Count is { } number)
        {
            return Matches(Seal(key, home, number, read.Covered), seal.Mac) ? number : null;
        }

        for (ulong ahead = 0; ahead <= _changesAhead && first <= ulong.MaxValue - ahead; ahead++)
        {
            if (Matches(Seal(key, home, first + ahead, read.Covered), seal.Mac))
            {
                return first + ahead;
            }
        }

        return null;
    }

    /// <summary>A counted file can still name an earlier path. Only a single vault with this root identifies which one could have moved.</summary>
    private static string? OnlyIdFor(AccessSentences sentences, string root) =>
        sentences.Vaults.Where(vault => string.Equals(vault.Root, root, StringComparison.Ordinal)).Take(2).ToArray() is [var known] ? known.Id : null;

    private sealed record OtherFile(string? Key, string? Id, ulong Count, AgentRules Rules, bool Counted, AgentRulesFile.EarlierFile? Original, string Home);

    /// <param name="Open">The vault they were checked with.</param>
    /// <param name="Stamp">What the vault held for them then.</param>
    /// <param name="Home">The home's identity now.</param>
    /// <param name="Checked">What each file says, or null for one this vault doesn't vouch for.</param>
    /// <param name="Unusable">Those of them, damaged, changed or put back, that may have held what this vault's rules said.</param>
    /// <param name="Unopened">A file that could not be opened this time.</param>
    private sealed record Found(WeakReference<Vault> Open, string Stamp, string Home, IReadOnlyDictionary<AgentRulesFile.FileStamp, OtherFile?> Checked, IReadOnlySet<AgentRulesFile.FileStamp> Unusable, string? Unopened)
    {
        internal IReadOnlyList<OtherFile> Files { get; } = [.. Checked.Values.OfType<OtherFile>().Where(file => file.Home == Home)];

        /// <summary>Files sealed before this home's identity was replaced. Only what they block counts.</summary>
        internal IReadOnlyList<OtherFile> OfEarlierHomes { get; } = [.. Checked.Values.OfType<OtherFile>().Where(file => file.Home != Home)];

        internal OtherFile? Latest(string id) => Files.Where(file => file.Id == id).MaxBy(file => file.Count);

        /// <summary>A move can take permissions only from the file the vault counted, but must count past every path with its ID.</summary>
        internal Elsewhere? Before(string root)
        {
            var from = Files.FirstOrDefault(file => file.Counted && file.Key is not null) ?? Files.FirstOrDefault(file => file.Key is not null);
            if (from?.Key is not { } path)
            {
                return null;
            }

            var id = from.Id ?? (from.Counted ? OnlyIdFor(from.Rules.Sentences, root) : null);
            var count = id is null ? from.Count : Math.Max(from.Count, Latest(id)?.Count ?? 0);
            return new Elsewhere(path, id, count, from.Counted ? from.Rules : null);
        }
    }

    private sealed record Decision(AgentRules Rules, string? Ignored = null, Elsewhere? From = null, string? Unopened = null)
    {
        internal IReadOnlyList<AgentRules> Sources { get; init; } = [];

        internal IReadOnlyList<AgentRulesFile.EarlierFile> Earlier { get; init; } = [];
    }

    /// <summary>Where the vault was, and the rules it counted that can hold again if it moved.</summary>
    private sealed record Elsewhere(string Key, string? Id, ulong Count, AgentRules? Rules);

    /// <summary>Settles a change that stopped part-way through, unless one is under way.</summary>
    private bool TrySettleIfFree(Vault? open, string? home, Func<bool> mayRewrite, out int? converted, out string problem)
    {
        converted = null;
        problem = string.Empty;
        if (open is null || !_file.HasNext)
        {
            return true;
        }

        using var held = _file.HoldIfFree();
        return held is not null && TrySettle(open, home, out converted, out problem, mayRewrite);
    }

    /// <summary>Finishes a change the vault counted and drops one it never did. The caller holds the file's lock.</summary>
    /// <returns>False when the only copy of the rules the vault counted is still beside the file, which another change would write over.</returns>
    private bool TrySettle(Vault? open, string? home, out int? converted, out string problem, Func<bool>? mayRewrite = null)
    {
        converted = null;
        problem = string.Empty;

        if (open is null || home is null || !_file.HasNext || !_file.TryReadFile(out var read, out _) || !_file.TryReadNext(out var next))
        {
            return true;
        }

        if (!Holds(read, open, home) && Sealed(next, open, home))
        {
            // Readers already follow a counted .next. Leave a conversion there until its owner can record it.
            if (mayRewrite is not null && ConvertedFrom(read, next, open, home) is { } earlier)
            {
                if (!mayRewrite())
                {
                    return false;
                }

                converted = earlier;
            }

            return _file.TryTakeNext(out problem);
        }

        // Drop only a change we can prove was prepared for this home and never counted.
        if (next.Seal?.Count is { } number && Count(open, CountTitle(home)) is { } count && number > count
            && KeyOf(open) is { } key && SealedCount(next, key, home, count) is not null && !ChangedOnDisk(open))
        {
            // A vault saved since this copy was opened may have counted them.
            _file.DropNext();
        }

        return true;
    }

    /// <summary>A conversion replaces an earlier file sealed at the count immediately before this one.</summary>
    private int? ConvertedFrom(RulesFileRead before, RulesFileRead next, Vault open, string home)
    {
        if (next.Seal?.Count is not { } count || KeyOf(open) is not { } key)
        {
            return null;
        }

        if (!before.Present && shared is not null && shared.TryReadFile(out var earlier, out _))
        {
            before = earlier;
        }

        if (before.Format >= AgentRulesFile.CurrentFormat || before.Seal is not { } seal)
        {
            return null;
        }

        // The first format counted in a separate record, left as it was when this one started.
        var prior = before.Earlier is null ? count - 1 : count == 1 ? Count(open, EarlierCountTitle(home)) : null;
        return prior is { } number && Matches(Seal(key, home, number, before.Covered), seal.Mac) ? before.Format : null;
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

    /// <summary>The home's earlier file for every vault, where this vault's key sealed it as it counts now.</summary>
    private RulesFileRead? Before(Vault? open, string? home) =>
        shared is not null && open is not null && shared.TryReadFile(out var read, out _) && read.Present && Sealed(read, open, home) ? read : null;

    /// <summary>What is read as an earlier keypaste's: this vault's own file, or, while it has none, the home's earlier one.</summary>
    private RulesFileRead? Earlier(Vault? open, string? home) =>
        !_file.TryReadFile(out var read, out _) ? null
            : !read.Present ? Before(open, home)
            : read.Format < AgentRulesFile.CurrentFormat && Sealed(read, open, home) ? read : null;

    /// <summary>Whether the vault vouches for what was read: its seal, or, with no file, that the vault never counted one or is locked.</summary>
    private static bool Holds(RulesFileRead read, Vault? open, string? home) =>
        read.Present ? Sealed(read, open, home) : open is null || home is null || (Count(open, CountTitle(home)) is 0 && Count(open, EarlierCountTitle(home)) is 0);

    private static bool Sealed(RulesFileRead read, Vault? open, string? home) =>
        home is not null && read.Seal is { } seal && KeyOf(open) is { } key
        && (read.Earlier is null || Count(open, CountTitle(home)) is 0)
        && (read.Earlier is null ? CountTitle(home) : EarlierCountTitle(home)) is var title && Count(open, title) is { } count
        && (seal.Count is null || seal.Count == count)
        && Matches(Seal(key, home, count, read.Covered), seal.Mac)
        && (Kept(open, title) is not { } kept || !kept.StartsWith(KeptOf(count, string.Empty), StringComparison.Ordinal) || Matches(kept, KeptOf(count, seal.Mac)));

    /// <summary>What a file sealed for this vault says; the Blocks of one keypaste 1.0.2 or earlier wrote are the sentences they become.</summary>
    private AgentRules Said(RulesFileRead read, Vault? open, string? home)
    {
        if (read.Earlier is not { } earlier || open is null || home is null)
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
    /// Only this path's file changes. A move keeps the ID and counts past the other path, taking along what the other copies block
    /// and leaving out permissions that ended at lock.
    /// </remarks>
    public bool TryMove(out string problem) => StartOver(MayBeCopyText, isMoved: true, out problem);

    private bool StartOver(string? said, bool isMoved, out string problem)
    {
        if (!CanCount(out problem))
        {
            return false;
        }

        using var held = _file.Hold(out problem);
        if (held is null)
        {
            return false;
        }

        var repair = TryHome(out var home, out problem) ? null : problem;
        if (repair is not (null or LostIdentityText or UnknownIdentityText))
        {
            return false;
        }

        using var identity = repair is null ? null : AgentRulesFile.Hold(_file.HomeIdPath, out problem);
        if (repair is not null && (identity is null || !_file.CanReplaceHomeId(out problem)))
        {
            return false;
        }

        if (_vault() is not { } open)
        {
            problem = "the vault is locked";
            return false;
        }

        AgentRules? current = null;
        Decision? decision = null;
        var reason = repair;
        if (repair is null)
        {
            if (!TrySettle(open, home, out _, out problem))
            {
                return false;
            }

            if (TryRead(home, out current, out reason, out decision))
            {
                if (decision.Ignored is null)
                {
                    problem = "this vault's agent rules are in use, so there is nothing to start over";
                    return false;
                }

                reason = decision.Ignored;
            }
        }

        if (said != reason && (said is not null || decision is not null))
        {
            problem = "why keypaste isn't using this vault's agent rules changed while it asked, so nothing changed; try again";
            return false;
        }

        if (ChangedOnDisk(open))
        {
            problem = "another program changed the vault since keypaste opened it, and the changed vault may hold these agent rules; lock and unlock it, then try again";
            return false;
        }

        // Only a damaged main file can need a counted change restored here. A duplicate must not undo the answer about a copy.
        if (decision is null && repair is null && _file.TryReadNext(out var next) && Sealed(next, open, home))
        {
            return _file.TryKeep(_file.Path, out problem) && _file.TryTakeNext(out problem);
        }

        // Another vault may already have replaced agents.id. This vault still knows its earlier homes.
        var uncounted = home is null || (Count(open, CountTitle(home)) is 0 && Count(open, EarlierCountTitle(home)) is 0);
        if (!isMoved && decision?.Ignored != MayBeCopyText && (uncounted || _file.HasNext))
        {
            if (RecordedHomes(open) is not { } homes)
            {
                problem = "keypaste couldn't read this vault's record of its agent rules. Unlock it again and try again";
                return false;
            }

            decision = Recover(open, home, homes);
        }

        decision ??= Decide(open, home, null, null);

        var (fresh, _, from, unopened) = decision;

        if (unopened is not null)
        {
            problem = $"{unopened} can't be opened now, and it may hold what this vault's earlier agent rules block; try again, or fix or move that file first";
            return false;
        }

        if (isMoved)
        {
            if (from?.Rules is not { } trusted)
            {
                problem = NewerText;
                return false;
            }

            fresh = trusted with { Sentences = trusted.Sentences.SinceUnlock(_writing.SaidSinceUnlock(_file.VaultKey)).AlsoRefusing(fresh.Sentences) };
            fresh = fresh.WithStrictestTypes(decision.Sources);
        }
        else
        {
            fresh = fresh.KeepingLessSeen();
        }

        var linked = LinkedAccess.ReadAt(open, _file.VaultKey, fresh.Sentences);
        var known = isMoved ? linked.MayBe.FirstOrDefault(each => string.Equals(each.Id, from!.Id, StringComparison.Ordinal)) : null;
        fresh = _connections.Without(WithSeen(open, fresh with
        {
            Sentences = known is null ? linked.Separate() : linked.Moved(known.Id),
        }));

        if (fresh.Sentences.Count > AccessSentenceSections.Maximum)
        {
            problem = "this vault's earlier agent rules block more than one file holds; remove one of its copies' rules, then try again";
            return false;
        }

        if (!_file.TryKeepEarlier(decision.Earlier, out problem) || !_file.TryKeep(_file.Path, out problem))
        {
            return false;
        }

        if (repair is not null && !_file.TryKeep(_file.HomeIdPath, out problem))
        {
            return false;
        }

        var after = isMoved ? from!.Count : 0;
        return TrySave(current, () => fresh, startsOver: true, out problem, after, newHome: repair is null ? null : AgentRulesFile.NewHomeId());
    }

    /// <summary>The title identifies the home even when the count itself is damaged.</summary>
    private static HashSet<string>? RecordedHomes(Vault open)
    {
        IReadOnlyList<ReservedRecord> records;
        try
        {
            records = open.ReadRecords(ReservedGroups.Keys, CountField);
        }
        catch (Exception failure) when (failure is VaultException or ObjectDisposedException)
        {
            return null;
        }

        HashSet<string> homes = new(StringComparer.Ordinal);
        foreach (var record in records)
        {
            var title = record.Title;
            var id = title[(title.LastIndexOf('-', StringComparison.Ordinal) + 1)..];
            if (AgentRulesFile.IsHomeId(id) && (title == CountTitle(id) || title == EarlierCountTitle(id)))
            {
                homes.Add(id);
            }
        }

        return homes;
    }

    /// <summary>Without agents.id, only a seal under a home the vault recorded can recover a refusal. No such file can grant access.</summary>
    private Decision Recover(Vault open, string? currentHome, HashSet<string> homes)
    {
        var key = KeyOf(open);
        HashSet<string> verified = new(StringComparer.Ordinal);
        if (currentHome is not null)
        {
            verified.Add(currentHome);
        }

        List<AgentRules> rules = [];
        List<AgentRulesFile.EarlierFile> earlier = [];
        List<string> paths = [_file.Path, _file.NextPath];
        if (key is not null && homes.Count > 0)
        {
            paths.AddRange(_file.Others().Select(file => file.Path));
            if (shared is not null)
            {
                paths.Add(shared.Path);
            }
        }

        foreach (var path in paths)
        {
            if (!AgentRulesFile.TryReadFile(path, out var read, out var unopened, out _))
            {
                if (unopened && path != _file.Path)
                {
                    return new Decision(AgentRules.Defaults, Unopened: path);
                }

                continue;
            }

            if (read.Original is { } original && (path == _file.Path || path == _file.NextPath))
            {
                earlier.Add(original);
            }

            if (key is null || read.Seal is null)
            {
                continue;
            }

            foreach (var home in homes)
            {
                if (!WasSealed(read, open, key, home))
                {
                    continue;
                }

                verified.Add(home);
                rules.Add(Said(read, open, home));
                if (read.Original is { } other && path != _file.Path && path != _file.NextPath)
                {
                    earlier.Add(other);
                }

                break;
            }
        }

        var blocks = AgentRules.OnlyBlocks(rules);
        if (key is not null)
        {
            blocks = verified.Aggregate(blocks, (held, home) => WithConnections(held, open, key, home));
        }

        return new Decision(blocks with { Sentences = RecoveredHere(open, blocks.Sentences) }) { Earlier = earlier };
    }

    /// <summary>A refusal from another copy must still apply if one of the files already names this path.</summary>
    private AccessSentences RecoveredHere(Vault open, AccessSentences sentences)
    {
        if (RulesWrite.RootOf(open) is not { } root || AccessMap.KnownAt(sentences, _file.VaultKey, root) is not { } here)
        {
            return sentences;
        }

        var copies = sentences.Vaults.Where(vault => vault.Root == root && vault.Id != here.Id).Select(vault => vault.Id).ToHashSet(StringComparer.Ordinal);
        return sentences with
        {
            Access = [.. sentences.Access.Select(sentence => sentence with { Place = HereOnly(sentence.Place) })],
            Seen = [.. sentences.Seen.Select(sentence => sentence with { Place = HereOnly(sentence.Place) })],
        };

        AccessPlace HereOnly(AccessPlace place) => place.Vault is { } id && copies.Contains(id) ? place with { Vault = here.Id } : place;
    }

    // Each change is counted in the vault, so one that can't be saved is refused before any file beside it is touched.
    private bool CanCount(out string problem)
    {
        problem = _vault()?.WriteBlock is { } block ? VaultWriteBlocks.Why(block) : string.Empty;
        return problem.Length == 0;
    }

    private bool TryWrite(Func<AgentRules, AgentRules> change, out string problem, bool rewriting = false)
    {
        if (!CanCount(out problem))
        {
            return false;
        }

        using var held = _file.Hold(out problem);

        if (held is null || !TryHome(out var home, out problem) || !TrySettle(_vault(), home, out _, out problem))
        {
            return false;
        }

        if (!TryRead(home, out var current, out problem, out var decision))
        {
            problem = $"{problem}. keypaste left it as it is. {WayOut}";
            return false;
        }

        if (decision.Ignored is { } ignored)
        {
            problem = $"{ignored}. {WayOut}";
            return false;
        }

        return _file.TryKeepEarlier(decision.Earlier, out problem) && TrySave(current, () => change(current), startsOver: false, out problem, rewriting: rewriting);
    }

    /// <summary>Counts a change in the vault and writes it, counting on from the seal kept last when rules start over from a damaged count. The caller holds the file's lock.</summary>
    private bool TrySave(AgentRules? current, Func<AgentRules> change, bool startsOver, out string problem, ulong after = 0, bool rewriting = false, string? newHome = null)
    {
        var waiting = _file.HasNext;
        if (waiting && !_file.TryKeep(_file.NextPath, out problem))
        {
            return false;
        }

        var home = newHome;
        if (!TryKey(out var key, out problem) || (home is null && !_file.TryEnsureHomeId(out home, out problem)))
        {
            return false;
        }

        if (!_connections.TryMark(change(), startsOver ? null : current, out var next, out problem))
        {
            return false;
        }

        var title = CountTitle(home);

        if ((Count(_vault(), title) ?? (startsOver ? KeptCount(_vault(), title) : null)) is not { } count)
        {
            problem = "the vault's count of agent rule changes cannot be read";
            return false;
        }

        count = Math.Max(count, after);
        var counted = (count + 1).ToString(CultureInfo.InvariantCulture);
        var record = new EntryName(ReservedGroups.Keys, title);

        // When recovering, the old .next may be the only readable copy of a Never until the replacement is counted.
        var keepWaiting = newHome is not null || (startsOver && waiting);
        using var staged = _file.StageNext(next, covered => new RulesSeal(Seal(key, home, count + 1, covered), count + 1), startsOver, out var prepared, out problem);
        if (staged is null || (!keepWaiting && !_file.TryCommitNext(staged, out problem)))
        {
            return false;
        }

        var seal = prepared!.Seal!.Mac;
        _writing.Start(new RulesWrite.Kept(_file.Path, current, _ignored));

        try
        {
            var saved = _save(vault =>
                vault.WriteRecord(record, AcafIds.Agent, CountField, counted)
                | vault.WriteRecord(record, AcafIds.Agent, KeptField, KeptOf(count + 1, seal))
                | vault.WriteRecord(record, AcafIds.Agent, ConnectedField, AgentConnections.Recorded(next, key, home)));

            // A vault that cannot be read any more, locked meanwhile, may have counted them, so they wait for the next unlock.
            var now = Count(_vault(), title);
            var isCounted = now is null || (now == count + 1 && Kept(_vault(), title) == KeptOf(count + 1, seal));

            if (!isCounted && !keepWaiting)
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

            if ((newHome is not null && !_file.CanReplaceHomeId(out problem))
                || (keepWaiting && !_file.TryCommitNext(staged, out problem))
                || (newHome is not null && !_file.TryWriteHomeId(newHome, out problem)))
            {
                return false;
            }

            // Kept either way: rules that cannot take the file's place yet are read from beside it.
            var replacedFile = _file.TryTakeNext(out var delayed);

            if (_vault() is { } written)
            {
                _writing.Remember(written, _file.VaultKey, next.Sentences, _file.Stamp(next: !replacedFile));
                written.Types.Written(prepared.Rules.Records, prepared.Rules.RecordsFull);
            }

            _writing.Say(_file.VaultKey, next.Sentences.UntilLock);
            _runs.Keep(_file.VaultKey, next);
            _ignored = null;
            // The owner that installs a conversion is the one that reports it, including on a later unlock.
            if (rewriting && !replacedFile)
            {
                problem = delayed;
                return false;
            }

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
        if (!TryHome(out var home, out _))
        {
            return default;
        }

        _ = TrySettleIfFree(open, home, () => false, out _, out _);
        return Earlier(open, home)?.Earlier is { } earlier ? (earlier.Reset, earlier.HasBlocks) : default;
    }

    /// <inheritdoc/>
    /// <remarks>A file whose seal does not hold is left as it is, so it still says the defaults hold.</remarks>
    public bool TryRewriteEarlierForm(Func<bool> mayWrite, Func<IReadOnlyList<EarlierAgent>> agents, out int from, out string problem)
    {
        ArgumentNullException.ThrowIfNull(mayWrite);
        ArgumentNullException.ThrowIfNull(agents);

        from = AgentRulesUpgrade.FirstFormat;
        if (!TryHome(out var home, out problem))
        {
            return false;
        }

        var open = _vault();
        if (!TrySettleIfFree(open, home, mayWrite, out var converted, out problem))
        {
            return false;
        }

        if (converted is { } recovered)
        {
            // The log's ID was checked against the stamp of the file beside this one, which just moved.
            _ = TryRead(home, out _, out _, out _);
            from = recovered;
            return true;
        }

        var earlier = Earlier(open, home);
        from = earlier?.Format ?? AgentRulesUpgrade.FirstFormat;

        if (earlier is null && (!_file.TryReadFile(out var own, out _) || own.Present))
        {
            return false;
        }

        // Only the first form didn't say which agents were connected.
        var used = from == AgentRulesUpgrade.FirstFormat ? agents() : [];

        if ((earlier is null && used.Count == 0) || !_connections.Tells(earlier?.Rules) || !mayWrite())
        {
            return false;
        }

        return TryWrite(rules => _connections.Without(used.Aggregate(rules, Connecting)), out problem, rewriting: earlier is not null);

        AgentRules Connecting(AgentRules rules, EarlierAgent agent)
        {
            if (rules.Agents.Count >= AgentRules.MaximumAgents || open is null || (home ?? _file.HomeId()) is not { } id)
            {
                return rules;
            }

            var connected = rules.Connecting(agent.Name);
            var here = Here(id, open);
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
    /// <param name="covered">The rules as the file covers them.</param>
    /// <returns>The HMAC-SHA256, as lower-case hex.</returns>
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
