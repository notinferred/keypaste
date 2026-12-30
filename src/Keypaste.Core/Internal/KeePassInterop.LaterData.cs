extern alias KeePass;

using KeePass::KeePassLib;
using KeePass::KeePassLib.Collections;
using Keypaste.Core.Projects;
using Keypaste.Core.Upgrades;

namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    private const string _ownPrefix = "keypaste.";

    // Every key this version writes in an entry's or a group's custom data; any other under the prefix is a later keypaste's.
    private static readonly HashSet<string> _knownData = new(StringComparer.Ordinal)
    {
        ItemKinds.CustomDataKey, ItemIdentity.CustomDataKey, SmartGroups.CustomDataKey, VaultFormat.Key,
        _fieldLayout, _address, _hiddenNotes, _formerNames, _typedFor, _suppliedBy, _agentCreated, _importRecord, _saveCountKey,
        _anyPageOnDomain, _browserDraft, _generatorSettings, _generatedFor, _generatedField, _generatedForBrowser,
        PwEntry.KeptVersionKey, PwEntry.LegacyKeptVersionKey,
    };

    /// <summary>What a later keypaste keeps in custom data under keypaste's prefix, by its key: never read here, only kept.</summary>
    private static Dictionary<string, string> LaterDataOf(StringDictionaryEx data) =>
        data.Where(item => item.Key.StartsWith(_ownPrefix, StringComparison.Ordinal) && !_knownData.Contains(item.Key)).ToDictionary(StringComparer.Ordinal);

    private static void SetLaterData(StringDictionaryEx data, IReadOnlyDictionary<string, string> later)
    {
        foreach (string gone in LaterDataOf(data).Keys.Where(key => !later.ContainsKey(key)))
        {
            data.Remove(gone);
        }

        foreach ((string key, string value) in later.Where(item => !string.Equals(data.Get(item.Key), item.Value, StringComparison.Ordinal)))
        {
            data.Set(key, value);
        }
    }

    private const string _dataPlace = "";
    private static readonly LaterOwner _data = new(_dataPlace, string.Empty);
    private static readonly LaterOwner _identity = new(ItemIdentity.CustomDataKey, string.Empty);

    private static LaterOwner FieldOwner(string name) => new(_fieldLayout, name);

    private static LaterOwner LinkOwner(ItemLink link) => new(ItemIdentity.CustomDataKey, $"{link.Project}/{link.Stage}/{link.Tag}");

    /// <summary>Every unknown part an entry or a version of it holds.</summary>
    /// <param name="entry">The entry or version.</param>
    /// <param name="isRecord">Whether it is a project's record, whose own fields are read as one.</param>
    private static LaterHeld LaterHeldBy(PwEntry entry, bool isRecord)
    {
        LaterHeld held = new();
        held.Add(_data, LaterDataOf(entry.CustomData));
        List<StoredField> stored = ReadStored(entry) ?? [];

        foreach (string name in entry.Strings.Select(field => field.Key).Where(name => !PwDefs.IsStandardField(name)))
        {
            held.Add(FieldOwner(name), LaterParts.Read(RecordOf(stored, name)?.Later));
        }

        if (ReadIdentity(entry) is { } links)
        {
            held.Add(_identity, LaterParts.Read(links.Later));

            foreach (ItemLink link in links.Links)
            {
                held.Add(LinkOwner(link), LaterParts.Read(link.Later));
            }
        }

        foreach (string field in isRecord ? ProjectRecords.FieldsWithParts : [])
        {
            foreach ((string key, string? later) in ProjectRecords.PartsIn(field, entry.Strings.Get(field)?.ReadString()))
            {
                held.Add(new LaterOwner(field, key), LaterParts.Read(later));
            }
        }

        return held;
    }

    /// <summary>What an entry keeps in records longer than the bound, the only ones reading can have cut.</summary>
    private static List<string> LongRecordsOf(PwEntry entry, bool isRecord) =>
    [
        .. new[] { entry.CustomData.Get(_fieldLayout), entry.CustomData.Get(ItemIdentity.CustomDataKey) }
            .Concat(isRecord ? ProjectRecords.FieldsWithParts.Select(field => entry.Strings.Get(field)?.ReadString()) : [])
            .OfType<string>().Where(text => text.Length > LaterParts.MaxLength),
    ];

    /// <summary>Gives an entry these unknown parts in place of its own, each only where what it belongs to is still there. Everything known stays as it is, the fields' order too.</summary>
    private static void WriteLater(PwEntry entry, LaterHeld later)
    {
        if (later.Of(_data) is { } data)
        {
            SetLaterData(entry.CustomData, data);
        }

        List<StoredField> stored = ReadStored(entry) ?? [];
        List<StoredField> records =
        [
            .. stored.Where(field => !IsHeld(entry, field.Name)),
            .. FieldsOf(entry).Select(field => RecordOf(stored, field.Name) ?? new StoredField(field.Name, null, null, null))
                .Select(field => later.Of(FieldOwner(field.Name)) is { } parts ? field with { Later = LaterParts.TextOf(parts) } : field),
        ];

        if (records.Exists(field => !string.Equals(field.Later, RecordOf(stored, field.Name)?.Later, StringComparison.Ordinal)))
        {
            WriteStored(entry, records);
        }

        if (ReadIdentity(entry) is { } links)
        {
            ItemIdentity given = links with
            {
                Later = LaterTextOf(_identity, links.Later),
                Links = [.. links.Links.Select(link => link with { Later = LaterTextOf(LinkOwner(link), link.Later) })],
            };

            if (!ItemIdentity.Same(given, links))
            {
                WriteIdentity(entry, given);
            }
        }

        foreach (string field in ProjectRecords.FieldsWithParts)
        {
            if (ProjectRecords.WithParts(field, entry.Strings.Get(field)?.ReadString(), key => later.Of(new LaterOwner(field, key))) is { } written)
            {
                entry.Strings.Set(field, new(false, written));
            }
        }

        string? LaterTextOf(LaterOwner owner, string? own) => later.Of(owner) is { } parts ? LaterParts.TextOf(parts) : own;
    }

    /// <summary>
    /// What tells the custom data of a version one entry keeps: the version, or, where KeePassXC kept it without any, the next one with
    /// some, since KeePassXC's edit after it left the item's own as it was. Null when none has.
    /// </summary>
    private static PwEntry? DataOf(PwEntry version, PwEntry of, Predicate<PwEntry> holdsNone) =>
        of.History.Append(of).SkipWhile(each => !ReferenceEquals(each, version)).FirstOrDefault(each => !holdsNone(each));

    private sealed partial class Merger
    {
        /// <summary>Two copies' unknown data on a group, where only what the last merge or save read tells what was there before.</summary>
        private LaterMerge MergedLater(PwGroup later, PwGroup earlier, BaseGroup? known)
        {
            return LaterHeld.Merged(Held(later), Held(earlier), WasShared, _ => true);

            static LaterHeld Held(PwGroup group)
            {
                LaterHeld held = new();
                held.Add(_data, LaterDataOf(group.CustomData));
                return held;
            }

            bool? WasShared(LaterPart part, string? value) =>
                _sharedUntil is not null || known is null ? null
                    : known.LaterData.TryGetValue(part.Name, out byte[]? before) ? value is not null && Same(before, _digests.Of(value))
                    : value is null;
        }

        /// <summary>Two versions' unknown data on an entry, or null when neither holds any.</summary>
        /// <param name="later">The version changed later.</param>
        /// <param name="earlier">The other one.</param>
        /// <param name="isRecord">Whether they are a project's record.</param>
        /// <param name="isBase">Whether the earlier is the version the last merge or save read, so all the later one lacks but links it took away.</param>
        /// <param name="stays">Whether the merged entry still holds what a part belongs to.</param>
        private LaterMerge? MergedLater(PwEntry later, PwEntry earlier, bool isRecord, bool isBase, Func<LaterOwner, bool> stays)
        {
            LaterHeld last = LaterHeldBy(later, isRecord);
            LaterHeld other = LaterHeldBy(earlier, isRecord);
            List<string> records = isBase ? [] : LongRecordsOf(earlier, isRecord);

            if (last.IsEmpty && other.IsEmpty && records.Count == 0)
            {
                return null;
            }

            var versions = VersionsBefore(later, earlier);
            var before = versions.ConvertAll(held => (
                Fields: LaterHeldBy(held.Version, isRecord),
                Data: HeldBy(DataOf(held.Version, held.Of, HoldsNoCustomData)),
                Links: HeldBy(DataOf(held.Version, held.Of, version => HoldsNoCustomData(version) && ReadIdentity(version) is null))));

            // One record past the bound was cut as it was read, so what it held more is left out too, unless it is no news to the later copy.
            bool isCut = records.Except(versions.Select(held => held.Version).Append(later).SelectMany(version => LongRecordsOf(version, isRecord)), StringComparer.Ordinal).Any();
            LaterMerge merged = LaterHeld.Merged(last, other, WasShared, stays);
            return isCut ? merged with { LeftOut = true } : merged;

            // What the copies' own records of the version they share tell apart was changed without a version, so it tells nothing.
            bool? WasShared(LaterPart part, string? value)
            {
                bool isLink = part.Owner.Place == ItemIdentity.CustomDataKey;
                IEnumerable<LaterHeld?> telling = isLink ? before.Select(version => version.Links)
                    : isBase ? [other]
                    : before.Select(version => ProjectRecords.FieldsWithParts.Contains(part.Owner.Place) ? version.Fields : version.Data);
                return telling.OfType<LaterHeld>().Select(version => version.ValueOf(part)).Distinct(StringComparer.Ordinal).ToList() is [var only] ? string.Equals(only, value, StringComparison.Ordinal) : null;
            }

            LaterHeld? HeldBy(PwEntry? version) => version is null ? null : LaterHeldBy(version, isRecord);
        }

        /// <summary>
        /// The latest version both of an entry's versions come from, as each copy keeps it: the older one itself and as the newer's history
        /// holds it, or else the latest in both histories.
        /// </summary>
        private List<(PwEntry Version, PwEntry Of)> VersionsBefore(PwEntry newer, PwEntry older)
        {
            var versions = HeldIn(newer, _digests.OfHistoryCopy(older));

            if (versions.Count > 0)
            {
                return [.. versions, (older, older)];
            }

            if (LatestSharedVersion(newer, older) is not { } shared)
            {
                return [];
            }

            byte[] digest = HistoryCopyDigestOfVersion(shared);
            return [.. HeldIn(newer, digest), .. HeldIn(older, digest)];

            List<(PwEntry Version, PwEntry Of)> HeldIn(PwEntry entry, byte[] wanted) => HeldAs(entry, wanted).ConvertAll(version => (version, entry));
        }

        /// <summary>A version as each of these entries keeps it in its history, matched without custom data, which KeePassXC leaves out of those it keeps.</summary>
        private List<PwEntry> HeldAs(IEnumerable<PwEntry> entries, PwEntry version)
        {
            byte[] digest = HistoryCopyDigestOfVersion(version);
            return [.. entries.SelectMany(entry => HeldAs(entry, digest))];
        }

        private List<PwEntry> HeldAs(PwEntry entry, byte[] digest) => [.. entry.History.Where(version => Same(HistoryCopyDigestOfVersion(version), digest))];

        /// <summary>Whether two copies' entries are a project's record, where keypaste keeps those; an item's own fields can have a record's names.</summary>
        private bool IsProjectRecord(PwEntry mine, PwEntry theirs) =>
            (mine.Strings.Exists(ProjectRecords.IdField) || theirs.Strings.Exists(ProjectRecords.IdField))
            && (_open.IsNamedGroup(mine.ParentGroup, ReservedGroups.Projects) || _file.IsNamedGroup(theirs.ParentGroup, ReservedGroups.Projects));
    }
}
