using System.Globalization;

namespace Keypaste.Core;

/// <summary>One environment's variables as a listing reads them, unjudged.</summary>
/// <param name="Outcome"><see cref="EnvOutcome.Resolved"/>, or <see cref="EnvOutcome.NoProject"/> or <see cref="EnvOutcome.NoProfile"/> when it is not there.</param>
/// <param name="Variables">Its variables, ordinal by key; a key two entries hold is listed twice.</param>
/// <param name="Sources">Where each lives, in <see cref="Variables"/> order.</param>
public sealed record EnvListing(EnvOutcome Outcome, IReadOnlyList<EnvVariable> Variables, IReadOnlyList<EnvSource> Sources)
{
    /// <summary>Which name is on more than one item, and the items, so a file with one line for each name cannot be written; null when none is.</summary>
    public string? RepeatedKey =>
        Sources.GroupBy(source => source.Key, StringComparer.Ordinal).FirstOrDefault(key => key.Count() > 1) is { } repeated
            ? $"{EntryNameSanitizer.Sanitize(repeated.Key).Text} is on more than one item ({string.Join(", ", repeated.Select(source => EntryName.Shown(source.Entry)))})"
            : null;
}

/// <summary>One variable an environment holds before anything is judged, with the entry it came from.</summary>
/// <param name="Key">The variable's name, which is its field's.</param>
/// <param name="Held">Its value, made text only where it is used.</param>
/// <param name="Entry">The entry holding it.</param>
/// <param name="Field">The field holding it (<see cref="EnvSource.Field"/>), or for a File variable its attachment's <see cref="RequestSubject.Key"/>.</param>
internal sealed record EnvMember(string Key, HeldValue Held, EnvEntry Entry, string Field)
{
    /// <summary><see cref="Held"/> as text.</summary>
    public string Value => Held.Text();

    /// <summary>Whether it is a File variable, whose value is its content as base64.</summary>
    public bool IsFile { get; init; }

    /// <summary>A File variable's length in bytes.</summary>
    public long Size { get; init; }

    /// <summary>Where it lives, without its value.</summary>
    public EnvSource Source => new(Key, Entry.Name, Field) { Item = Entry.Uuid };

    /// <summary>Its key only, so a log line or a debugger never shows its value.</summary>
    /// <returns>The key.</returns>
    public override string ToString() => Key;
}

/// <summary>
/// Resolves a project's environment for release, whole or not at all. The set is the variable
/// fields of every entry whose own tag puts it in the environment; no entry belongs to a
/// project by its group.
/// </summary>
/// <remarks>
/// <para>
/// Reading stays permissive elsewhere (<see cref="List"/>) so KeePassXC's view of the file
/// is never hidden; this is the moment a value leaves the vault, where a silently incomplete set
/// becomes a program running with the wrong credentials. A deleted entry is not in the set at all:
/// the recycle bin is outside every traversal, and keypaste's own groups hold no project.
/// </para>
/// <para>
/// Each value leaves with the KeePass placeholders naming its own entry's fields filled in
/// (<see cref="KeePassPlaceholders"/>). A refusal names each variable, why and the entries
/// concerned, never a value: a key on two entries, an expired entry, a custom field named like a
/// standard one in another case, two keys differing only in case, which a project's own items can hold since a
/// variable there may be lower case (<see cref="EnvConvention.IsVariableField"/>), and a value holding a placeholder
/// keypaste cannot fill in.
/// </para>
/// </remarks>
public static class EnvResolution
{
    private const string _notInSet = "is not in this stage's set";

    /// <summary>How a sentence says a key is on more than one item.</summary>
    public const string OnSeveralItems = "is on more than one item";

    /// <summary>Resolves a project's default profile from the vault as its file holds it.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project name.</param>
    /// <param name="clock">What expiry is judged against.</param>
    /// <returns>The set, or why it cannot be released.</returns>
    public static EnvResolved Resolve(Vault vault, string project, TimeProvider clock) =>
        Resolve(vault, project, EnvProfileNames.Default, clock);

    /// <summary>Resolves one profile of a project from the vault as its file holds it.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project name.</param>
    /// <param name="profile">The profile name.</param>
    /// <param name="clock">What expiry is judged against.</param>
    /// <returns>The set, or why it cannot be released.</returns>
    public static EnvResolved Resolve(Vault vault, string project, string profile, TimeProvider clock) =>
        Resolve(vault, project, profile, keys: null, clock);

    /// <summary>Resolves one profile of a project, or only some of its keys, from the vault as its file holds it.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project name.</param>
    /// <param name="profile">The profile name.</param>
    /// <param name="keys">The keys to release, in the order they come out, or null for the whole set.</param>
    /// <param name="clock">What expiry is judged against.</param>
    /// <param name="usesExpired">Whether an expired variable is released, its source saying since when, for a caller that shows a person that date first.</param>
    /// <param name="picked">The holder this one run takes a variable from where its project says none, or null.</param>
    /// <param name="isAsked">Whether this only asks about the set, so a value given as it is held stays unread and comes out empty.</param>
    /// <returns>The set, or why it cannot be released.</returns>
    public static EnvResolved Resolve(Vault vault, string project, string profile, IReadOnlyList<string>? keys, TimeProvider clock, bool usesExpired = false, Func<EnvClash, EnvHolder?>? picked = null, bool isAsked = false)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(clock);

        var state = vault.ReadSavedEnv(out var snapshot);

        return state switch
        {
            SavedRead.Current => Resolve(snapshot!, project, profile, keys, clock.GetUtcNow(), usesExpired, picked, isAsked),
            SavedRead.Unsaved => EnvResolved.Refused(project, EnvOutcome.Unsaved, profile: profile),
            SavedRead.ChangedOnDisk => EnvResolved.Refused(project, EnvOutcome.ChangedOnDisk, profile: profile),
            _ => EnvResolved.Refused(project, EnvOutcome.Unreadable, profile: profile),
        };
    }

    /// <summary>Resolves one profile of a project, or only some of its keys, from one read of a vault.</summary>
    /// <param name="snapshot">The vault's entries, tags and group paths, read together.</param>
    /// <param name="project">The project name.</param>
    /// <param name="profile">The profile name.</param>
    /// <param name="keys">The keys to release, in the order they come out, or null for the whole set.</param>
    /// <param name="now">What expiry is judged against.</param>
    /// <param name="usesExpired">Whether an expired variable is released, its source saying since when.</param>
    /// <param name="picked">The holder this one run takes a variable from where its project says none, or null.</param>
    /// <param name="isAsked">Whether this only asks about the set, so a value given as it is held stays unread and comes out empty.</param>
    /// <returns>The set, or why it cannot be released.</returns>
    /// <remarks>A key subset is taken before any entry is judged, so an unusable key nobody asked for refuses nothing.</remarks>
    internal static EnvResolved Resolve(EnvSnapshot snapshot, string project, string profile, IReadOnlyList<string>? keys, DateTimeOffset now, bool usesExpired = false, Func<EnvClash, EnvHolder?>? picked = null, bool isAsked = false) =>
        Resolve(snapshot, project, profile, keys, now, out _, usesExpired, picked, isAsked);

    /// <summary><see cref="Resolve(EnvSnapshot, string, string, IReadOnlyList{string}?, DateTimeOffset, bool, Func{EnvClash, EnvHolder}, bool)"/>, handing back the members it judged.</summary>
    /// <param name="snapshot">The vault's entries, tags and group paths, read together.</param>
    /// <param name="project">The project name.</param>
    /// <param name="profile">The profile name.</param>
    /// <param name="keys">The keys to release, in the order they come out, or null for the whole set.</param>
    /// <param name="now">What expiry is judged against.</param>
    /// <param name="filled">
    /// Each member of the profile, or of the key subset, in the vault's order, its value filled in where its
    /// placeholders could be and as stored where they could not; a key two entries hold is there twice.
    /// </param>
    /// <param name="usesExpired">Whether an expired variable is released, its source saying since when.</param>
    /// <param name="picked">The holder this one run takes a variable from where its project says none, or null.</param>
    /// <param name="isAsked">Whether this only asks about the set, so a value given as it is held stays unread and comes out empty.</param>
    /// <returns>The set, or why it cannot be released.</returns>
    internal static EnvResolved Resolve(EnvSnapshot snapshot, string project, string profile, IReadOnlyList<string>? keys, DateTimeOffset now, out IReadOnlyList<EnvMember> filled, bool usesExpired = false, Func<EnvClash, EnvHolder?>? picked = null, bool isAsked = false)
    {
        var members = Members(snapshot, project, profile, out var exists, files: true);
        filled = members;

        if (!exists)
        {
            var absent = EnvResolved.Refused(project, ProjectExists(snapshot, project) ? EnvOutcome.NoProfile : EnvOutcome.NoProject, profile: profile);

            // A stage with nothing in it yet lacks every key asked of it; a project with none does not, since its name could be anything.
            return absent.Outcome == EnvOutcome.NoProfile && keys is not null
                ? absent.WithMissing([.. keys.Distinct(StringComparer.Ordinal).Select(key => new EnvMissing(key, project, profile, key))])
                : absent;
        }

        List<EnvMissing> gaps = [];
        var problems = new SortedSet<EnvProblem>(Comparer<EnvProblem>.Create(static (a, b) =>
            string.CompareOrdinal(a.Key, b.Key) is var byKey and not 0 ? byKey : string.CompareOrdinal(a.Reason, b.Reason)));

        if (keys is not null)
        {
            members = [.. members.Where(member => keys.Contains(member.Key, StringComparer.Ordinal))];
            filled = members;

            foreach (var missing in keys.Where(key => !members.Any(member => string.Equals(member.Key, key, StringComparison.Ordinal))))
            {
                problems.Add(new EnvProblem(missing, _notInSet));
                gaps.Add(new EnvMissing(missing, project, profile, missing));
            }
        }

        // A key on more than one item answers from one of them when their values are equal or the person picked one (S-0001j).
        List<EnvClash> clashes = [];
        List<EnvSettled> settled = [];
        members = Settle(snapshot, project, profile, members, clashes, settled, picked);
        filled = members;

        // A released set holds each key once, so its filled-in texts are kept by key.
        var parts = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

        for (var i = 0; i < members.Count; i++)
        {
            var member = members[i];
            var fill = Fill(member, now, isAsked);

            if (fill.Value is { } value)
            {
                members[i] = member with { Held = HeldValue.Of(value) };
                parts[member.Key] = fill.Parts;
            }
            else
            {
                problems.Add(Unfilled(member, fill));
            }
        }

        foreach (var problem in Judge(members, now).Where(problem => !usesExpired || problem.Kind != EnvProblemKind.Expired))
        {
            problems.Add(problem);
        }

        if (problems.Count > 0)
        {
            return EnvResolved.Refused(project, EnvOutcome.Unusable, [.. problems], profile).WithMissing(gaps).WithSettling(clashes, settled);
        }

        if (keys is null)
        {
            // A sorted copy, so the members handed back keep the vault's order.
            members = [.. members.OrderBy(member => member.Key, StringComparer.Ordinal)];
        }
        else
        {
            members = [.. keys.Distinct(StringComparer.Ordinal)
                .Select(key => members.Single(member => string.Equals(member.Key, key, StringComparison.Ordinal)))];
        }

        return EnvResolved.Released(
            project,
            [.. members.Select(member => new EnvVariable(member.Key, member.Value) { IsFile = member.IsFile })],
            profile,
            [.. members.Select(member => member.Source with { Expired = member.Entry.ExpiredAt(now) })],
            EnvProfileNames.IsProtected(profile) || members.Any(member => member.Entry.RequiresLiveApproval),
            [.. members.SelectMany(member => parts[member.Key].Select(part => new EnvVariable(member.Key, part)))]).WithSettling([], settled);
    }

    /// <summary>One environment's variables as the vault holds them now, saved or not, unjudged: what a listing or an export shows, KeePassXC's view never hidden.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project name.</param>
    /// <param name="profile">The environment's name.</param>
    /// <returns>Its variables ordinal by key, then by entry, each with its source; or why there are none.</returns>
    /// <remarks>Each value is the stored text, its placeholders as written.</remarks>
    public static EnvListing List(Vault vault, string project, string profile)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(profile);

        return Listing(Listed(vault.ReadEnvSnapshot(), project, profile, out var outcome), outcome);
    }

    /// <summary>Where a run takes each variable of a stage from: where several items hold one, the item that answers for it, as <see cref="Settle"/> finds it.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project name.</param>
    /// <param name="profile">The environment's name.</param>
    /// <returns>One source for each variable, in the vault's order; none for one whose items differ and nobody picked, or one an attached file gives.</returns>
    public static IReadOnlyList<EnvSource> Answering(Vault vault, string project, string profile)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(profile);

        var snapshot = vault.ReadEnvSnapshot();
        List<EnvClash> clashes = [];
        var members = Settle(snapshot, project, profile, Members(snapshot, project, profile, out _, files: true), clashes, []);

        return [.. members.Where(member => !member.IsFile && !clashes.Any(clash => string.Equals(clash.Key, member.Key, StringComparison.Ordinal))).Select(member => member.Source)];
    }

    /// <summary>Every place a run could take a stage's variables from, files included: a variable several items hold with different values is there once for each.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project name.</param>
    /// <param name="profile">The environment's name.</param>
    /// <returns>The sources, in the vault's order, unjudged.</returns>
    internal static IReadOnlyList<EnvSource> SourcesOf(Vault vault, string project, string profile)
    {
        var snapshot = vault.ReadEnvSnapshot();
        return [.. Settle(snapshot, project, profile, Members(snapshot, project, profile, out _, files: true), [], []).Select(member => member.Source)];
    }

    /// <summary>The first place <see cref="List"/> gives a variable from, or null for none; no value is made text.</summary>
    internal static EnvSource? SourceHolding(Vault vault, string project, string profile, string key) =>
        Listed(vault.ReadEnvSnapshot(), project, profile, out _).Find(member => string.Equals(member.Key, key, StringComparison.Ordinal))?.Source;

    /// <summary>
    /// <see cref="List"/> with each value as it leaves keypaste, its own entry's placeholders filled in
    ///: what a plaintext export writes, which refuses an expired entry as a run does.
    /// </summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project name.</param>
    /// <param name="profile">The environment's name.</param>
    /// <param name="clock">What expiry is judged against.</param>
    /// <param name="refused">
    /// Each variable that cannot leave and why, naming its entry and never a value, ordinal by key: one whose entry
    /// expired at or before now, and one whose value cannot be filled in. Each is left out of the listing.
    /// </param>
    /// <returns>Its variables ordinal by key, then by entry, each with its source; or why there are none.</returns>
    public static EnvListing ListFilled(Vault vault, string project, string profile, TimeProvider clock, out IReadOnlyList<EnvProblem> refused)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(clock);

        var now = clock.GetUtcNow();
        var members = Listed(vault.ReadEnvSnapshot(), project, profile, out var outcome);
        List<EnvMember> filled = [];
        List<EnvProblem> problems = [];

        foreach (var member in members)
        {
            if (Expired(member, now) is { } expired)
            {
                problems.Add(expired);
                continue;
            }

            var fill = Fill(member, now);

            if (fill.Value is { } value)
            {
                filled.Add(member with { Held = HeldValue.Of(value) });
            }
            else
            {
                problems.Add(Unfilled(member, fill));
            }
        }

        refused = problems;
        return Listing(filled, outcome);
    }

    /// <summary>Every variable one environment holds, unjudged, and whether the environment exists at all.</summary>
    /// <param name="snapshot">The vault's entries, tags and group paths.</param>
    /// <param name="project">The project name.</param>
    /// <param name="profile">The environment's name.</param>
    /// <param name="exists">Whether an entry is tagged into it, even with no variables.</param>
    /// <param name="files">Whether its File variables are members too, after each entry's fields: only a run is served them.</param>
    /// <returns>Each tagged entry's variable fields, in the vault's order.</returns>
    internal static List<EnvMember> Members(EnvSnapshot snapshot, string project, string profile, out bool exists, bool files = false)
    {
        var tagged = snapshot.Entries
            .Where(entry => !entry.IsInReservedGroup && entry.IsTaggedInto(project, profile))
            .ToList();

        exists = tagged.Count > 0;
        return [.. tagged.SelectMany(entry => entry.VariableFields(project)
            .Select(field => new EnvMember(field.Key, field.Value, entry, field.Key))
            .Concat(files
                ? entry.VariableFiles(project).Select(file => new EnvMember(file.Name, file.Base64, entry, RequestSubject.OfAttachment(file.Name).Key) { IsFile = true, Size = file.Size })
                : []))];
    }

    /// <summary>
    /// Every stage of any project a change to one variable's value can change: each its item is in, and each with a variable whose
    /// reference passes through it, however many references that takes and whether or not it leads anywhere now.
    /// </summary>
    /// <param name="vault">The vault.</param>
    /// <param name="item">The item holding the value; with its UUID, that item alone when another shares its name.</param>
    /// <param name="field">The field holding it.</param>
    /// <returns>The stages, in the order <see cref="ProjectCatalog.Stages"/> gives.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public static IReadOnlyList<ProjectMembership> StagesReading(Vault vault, EntryName item, string field)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(field);

        var snapshot = vault.ReadEnvSnapshot();
        var catalog = ProjectCatalog.Read(snapshot);
        var held = snapshot.Entries
            .Where(entry => entry.Name == item && (item.Uuid is null || string.Equals(entry.Uuid, item.Uuid, StringComparison.Ordinal)))
            .Select(entry => entry.Uuid)
            .ToHashSet(StringComparer.Ordinal);
        var own = catalog.EnvironmentsOf(item).ToHashSet();

        return
        [
            .. catalog.Stages.Where(stage => own.Contains(stage)
                || Members(snapshot, stage.Project, stage.Environment, out _).Exists(member =>
                    member.Entry.References.GetValueOrDefault(member.Field) is { } followed && PassesThrough(followed, held, field))),
        ];
    }

    /// <summary>Whether a reference reads this field on its way, or fills in from it where its source's value holds a placeholder.</summary>
    private static bool PassesThrough(FollowedReference followed, HashSet<string?> items, string field) =>
        followed.Steps.Any(step => items.Contains(step.Item) && string.Equals(step.Field, field, StringComparison.Ordinal))
        || (followed.Source is { } source && items.Contains(source.Uuid)
            && followed.Held.HoldsPlaceholder()
            && KeePassPlaceholders.Reads(followed.Value, () => followed.Fields!, followed.Field).Contains(field));

    /// <summary>
    /// Each key once where the items holding it agree: one item when what they give is equal, or the item the project's record
    /// says the person picked for this stage; every holder of a key whose values differ and nobody picked, named in <paramref name="clashes"/>.
    /// </summary>
    /// <param name="snapshot">The vault read, its records with it.</param>
    /// <param name="project">The project.</param>
    /// <param name="stage">The stage.</param>
    /// <param name="members">The stage's members, in the vault's order.</param>
    /// <param name="clashes">Gains each key whose holders differ with no pick.</param>
    /// <param name="settled">Gains each key on more than one item that resolved to one.</param>
    /// <param name="pickedForRun">The holder one run takes a key from where the record says none, or null.</param>
    /// <returns>The members, a settled key's chosen holder alone, in the vault's order.</returns>
    internal static List<EnvMember> Settle(EnvSnapshot snapshot, string project, string stage, List<EnvMember> members, List<EnvClash> clashes, List<EnvSettled> settled, Func<EnvClash, EnvHolder?>? pickedForRun = null)
    {
        var dropped = new HashSet<EnvMember>(ReferenceEqualityComparer.Instance);
        IReadOnlyList<ProjectRecord>? records = null;

        foreach (var same in members.GroupBy(member => member.Key, StringComparer.Ordinal).Where(group => group.Count() > 1))
        {
            var holders = same.ToList();
            EnvMember? chosen = null;
            var picked = false;

            if (Agree(holders))
            {
                chosen = holders[0];
            }
            else
            {
                records ??= ProjectRecordText.Parse(snapshot.Records);

                if (Projects.ProjectRecords.Picked(records, project, stage, same.Key) is { } pick)
                {
                    chosen = holders.FirstOrDefault(holder => string.Equals(holder.Entry.Uuid, pick.Item, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(holder.Field, pick.Field, StringComparison.Ordinal));
                    picked = chosen is not null;
                }
            }

            if (chosen is null)
            {
                EnvClash clash = new(project, stage, same.Key, [.. holders.Select(Holder)]);

                if (pickedForRun?.Invoke(clash) is not { } forRun || holders[clash.Holders.ToList().IndexOf(forRun)] is not { } taken)
                {
                    clashes.Add(clash);
                    continue;
                }

                (chosen, picked) = (taken, true);
            }

            dropped.UnionWith(holders.Where(holder => !ReferenceEquals(holder, chosen)));
            settled.Add(new EnvSettled(same.Key, Holder(chosen), [.. holders.Where(holder => !ReferenceEquals(holder, chosen)).Select(Holder)], picked));
        }

        return dropped.Count == 0 ? members : [.. members.Where(member => !dropped.Contains(member))];

        // The same text on two items gives two values where it fills in from each item's own fields.
        static bool Agree(List<EnvMember> holders) =>
            holders.TrueForAll(holder => holder.Held.Is(holders[0].Held))
            && (holders[0].IsFile || !holders[0].Held.HoldsPlaceholder() || holders.Select(Given).Distinct(StringComparer.Ordinal).Count() == 1);

        static string? Given(EnvMember member) => KeePassPlaceholders.Fill(member.Value, () => member.Entry.Placeholders, field: member.Field).Value;

        static EnvHolder Holder(EnvMember member) => new(member.Source, member.Entry.Uuid ?? string.Empty);
    }

    /// <summary>Whether a vault holds a project: an entry tagged into any of its environments.</summary>
    internal static bool ProjectExists(EnvSnapshot snapshot, string project) =>
        snapshot.Entries.Any(entry => !entry.IsInReservedGroup && entry.IsTaggedInto(project));

    /// <summary>Whether a variable is a custom field named like a standard one in another case, which keypaste never releases.</summary>
    /// <param name="source">Where the variable lives.</param>
    /// <returns><see langword="true"/> for such a field.</returns>
    public static bool IsNamedLikeStandard(EnvSource source)
    {
        ArgumentNullException.ThrowIfNull(source);

        return FieldNameRules.IsStandard(source.Key);
    }

    /// <summary>Every reason each variable cannot be released, naming the entries concerned.</summary>
    internal static IEnumerable<EnvProblem> Judge(IReadOnlyList<EnvMember> members, DateTimeOffset now)
    {
        foreach (var member in members)
        {
            var at = Where([member]);

            if (IsNamedLikeStandard(member.Source))
            {
                yield return new EnvProblem(member.Key, $"is a custom field named like a standard one, which keypaste never releases ({at})");
            }

            if (Expired(member, now) is { } expired)
            {
                yield return expired;
            }
        }

        foreach (var same in members.GroupBy(member => member.Key, StringComparer.Ordinal).Where(group => group.Count() > 1))
        {
            yield return new EnvProblem(same.Key, $"{OnSeveralItems} with different values ({Where([.. same])}); the person picks the one this stage uses") { Kind = EnvProblemKind.OnSeveralItems };
        }

        // Windows holds one variable where Linux holds two, so a set with names differing only in case means different things.
        foreach (var alike in members.GroupBy(member => member.Key, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Select(member => member.Key).Distinct(StringComparer.Ordinal).Count() > 1))
        {
            foreach (var member in alike)
            {
                var others = alike.Select(other => other.Key).Where(key => !string.Equals(key, member.Key, StringComparison.Ordinal)).Distinct(StringComparer.Ordinal);
                yield return new EnvProblem(member.Key, $"differs only in case from {string.Join(", ", others)} ({Where([member])})");
            }
        }
    }

    /// <summary>
    /// A member's value as it leaves: its placeholders filled in, then in its type's environment form, a one-time code as its current code
    /// (<see cref="FieldRelease.TryGiveToEnvironment"/>).
    /// </summary>
    private static PlaceholderFill Fill(EnvMember member, DateTimeOffset now, bool isAsked = false)
    {
        if (member.IsFile)
        {
            return FileFill(member, isAsked);
        }

        if (member.Entry.References.GetValueOrDefault(member.Field) is { } followed)
        {
            return isAsked && followed.Refusal is null && IsGivenAsHeld(followed.Type, followed.Held) ? PlaceholderFill.Filled(string.Empty, []) : Through(followed, now, forEnvironment: true);
        }

        return isAsked && IsGivenAsHeld(member.Entry.TypeOf(member.Field), member.Held) ? PlaceholderFill.Filled(string.Empty, []) : Own(member.Entry.TypeOf(member.Field), member.Field, member.Value, () => member.Entry.Placeholders, now, forEnvironment: true);
    }

    /// <summary>Whether a run's environment gets a value exactly as it is held, told without making it text: nothing in it is filled in, and its type writes it no other way.</summary>
    /// <param name="type">The field's type.</param>
    /// <param name="held">The value.</param>
    internal static bool IsGivenAsHeld(FieldType type, HeldValue held) =>
        FieldRelease.GivesStored(type) && type is not (FieldType.Checkbox or FieldType.Date) && !held.Meets(value => value.Contains('{'));

    /// <summary>What a value that is no reference gives on a path no agent rule decides, as its type releases it, its item's placeholders filled in; or why nothing.</summary>
    /// <param name="type">The field's type.</param>
    /// <param name="field">The field.</param>
    /// <param name="stored">The value as stored.</param>
    /// <param name="placeholders">What its placeholders fill in from.</param>
    /// <param name="now">The moment a current code is computed for.</param>
    /// <param name="forEnvironment">Whether it goes into a run's environment, in its type's environment form (<see cref="FieldRelease.TryGiveToEnvironment"/>).</param>
    /// <returns>The value, or the refusal.</returns>
    internal static PlaceholderFill Own(FieldType type, string field, string stored, Func<PlaceholderFields> placeholders, DateTimeOffset now, bool forEnvironment)
    {
        if (!FieldRelease.Reaches(type))
        {
            return PlaceholderFill.Refused(FieldRelease.Refusal(type));
        }

        var fill = KeePassPlaceholders.Fill(stored, placeholders, field: field);

        if (fill.Value is not { } value)
        {
            return fill;
        }

        if (!(forEnvironment
            ? FieldRelease.TryGiveToEnvironment(type, field, value, now, out var given, out var refusal)
            : FieldRelease.TryGive(type, field, value, now, out given, out refusal)))
        {
            return PlaceholderFill.Refused(refusal);
        }

        return string.Equals(given, value, StringComparison.Ordinal) ? fill
            : FieldTypes.Of(type).Release == ReleaseForm.CurrentCode ? PlaceholderFill.Filled(given, [given])
            : PlaceholderFill.Filled(given, fill.Parts);
    }

    /// <summary>
    /// What a value whose whole text is a reference gives on a path no agent rule decides: its source's value as the source's type releases
    /// it, a one-time code its current code, the source's own placeholders filled in; or why nothing, never the reference's text.
    /// </summary>
    /// <param name="followed">Where the reference led.</param>
    /// <param name="now">The moment a current code is computed for.</param>
    /// <param name="forEnvironment">Whether it goes into a run's environment, in its source type's environment form (<see cref="FieldRelease.TryGiveToEnvironment"/>).</param>
    /// <returns>The value, or the refusal.</returns>
    internal static PlaceholderFill Through(FollowedReference followed, DateTimeOffset now, bool forEnvironment = false)
    {
        if (followed.Refusal is { } refusal)
        {
            return PlaceholderFill.Refused(refusal);
        }

        if (!(forEnvironment
            ? FieldRelease.TryGiveToEnvironment(followed.Type, followed.Field, followed.Value, now, out var given, out var why)
            : FieldRelease.TryGive(followed.Type, followed.Field, followed.Value, now, out given, out why)))
        {
            return PlaceholderFill.Refused($"is a reference to {followed.Shown}, which {why}");
        }

        return FieldTypes.Of(followed.Type).Release == ReleaseForm.CurrentCode
            ? PlaceholderFill.Filled(given, [given])
            : KeePassPlaceholders.Fill(given, () => followed.Fields!, field: followed.Field);
    }

    /// <summary>
    /// A File variable as it leaves for a run: its content as base64, which the run serves from memory, and the content as text where it
    /// reads as text, so what the run prints is scrubbed of it.
    /// </summary>
    private static PlaceholderFill FileFill(EnvMember member, bool isAsked)
    {
        if (member.Size == 0)
        {
            return PlaceholderFill.Refused("is an empty file");
        }

        if (member.Size > EntryAttachment.MaximumSize)
        {
            return PlaceholderFill.Refused("is a file larger than 5 MiB, the most keypaste serves to a run");
        }

        // Read for no release, so judged by its size alone; nothing serves an empty value (ServedFiles).
        if (isAsked || member.Held.IsEmpty)
        {
            return PlaceholderFill.Filled(string.Empty, []);
        }

        var base64 = member.Value;
        var bytes = Convert.FromBase64String(base64);

        try
        {
            var text = _strictText.GetString(bytes).Trim();
            return PlaceholderFill.Filled(base64, text.Length > 0 ? [text] : []);
        }
        catch (DecoderFallbackException)
        {
            return PlaceholderFill.Filled(base64, []);
        }
        finally
        {
            Array.Clear(bytes);
        }
    }

    private static readonly UTF8Encoding _strictText = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Why a member's value cannot leave, naming its entry and never a value.</summary>
    private static EnvProblem Unfilled(EnvMember member, PlaceholderFill fill) =>
        new(member.Key, $"{fill.Refusal} ({Where([member])})")
        {
            Kind = fill.IsPlaceholder ? EnvProblemKind.Placeholder
                : !member.IsFile && member.Entry.References.ContainsKey(member.Field) ? EnvProblemKind.Reference
                : EnvProblemKind.Other,
        };

    /// <summary>That a member's entry expired at or before now, naming it, or null when it has not.</summary>
    private static EnvProblem? Expired(EnvMember member, DateTimeOffset now) =>
        member.Entry.ExpiredAt(now) is { } expires
            ? new EnvProblem(member.Key, $"expired {expires.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss'Z'", CultureInfo.InvariantCulture)} ({Where([member])})") { Kind = EnvProblemKind.Expired }
            : null;

    /// <summary>Every variable one environment holds, ordinal by key and then by entry, and whether the environment is there.</summary>
    private static List<EnvMember> Listed(EnvSnapshot snapshot, string project, string profile, out EnvOutcome outcome)
    {
        var members = Members(snapshot, project, profile, out var exists);
        outcome = exists ? EnvOutcome.Resolved : ProjectExists(snapshot, project) ? EnvOutcome.NoProfile : EnvOutcome.NoProject;

        return [.. members
            .OrderBy(member => member.Key, StringComparer.Ordinal)
            .ThenBy(member => EntryName.Shown(member.Entry.Name), StringComparer.Ordinal)];
    }

    private static EnvListing Listing(List<EnvMember> members, EnvOutcome outcome) =>
        new(outcome, [.. members.Select(member => new EnvVariable(member.Key, member.Value))], [.. members.Select(member => member.Source)]);

    /// <summary>The entries holding some members, as a prompt shows them, in ordinal order; two entries sharing a path are both named.</summary>
    private static string Where(IReadOnlyList<EnvMember> members) =>
        string.Join(", ", members.Select(member => EntryName.Shown(member.Entry.Name)).Order(StringComparer.Ordinal));
}
