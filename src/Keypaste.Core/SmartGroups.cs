using System.Globalization;
using System.Text.Json;

namespace Keypaste.Core;

/// <summary>What one condition of a smart group asks of an item.</summary>
public enum SmartRule
{
    /// <summary>The item carries the tag, in any case.</summary>
    TagIs = 0,

    /// <summary>The item is of the kind, one of <see cref="SmartGroups.Kinds"/>.</summary>
    KindIs = 1,

    /// <summary>The item's URL contains the text, in any case.</summary>
    WebsiteContains = 2,

    /// <summary>The item has a field of that name holding something, in any case.</summary>
    HasField = 3,

    /// <summary>The item expires within that many days, or has expired.</summary>
    ExpiresWithin = 4,

    /// <summary>The search bar finds the item by the text, as <see cref="Vault.Search"/> does: a saved search.</summary>
    SearchFinds = 5,

    /// <summary>The item is in the folder, its group's path, or a folder inside it, in any case.</summary>
    FolderIs = 6,

    /// <summary>The item's title contains the text, in any case.</summary>
    TitleContains = 7,

    /// <summary>The item's username contains the text, in any case.</summary>
    UsernameContains = 8,

    /// <summary>The item changed within that many days.</summary>
    ChangedWithin = 9,

    /// <summary>The item has a one-time code; its value is unused.</summary>
    HasOneTimeCode = 10,

    /// <summary>The item has an attachment; its value is unused.</summary>
    HasAttachment = 11,
}

/// <summary>One condition of a smart group.</summary>
/// <param name="Rule">What it asks.</param>
/// <param name="Value">What it asks about: a tag, a kind, text, a field's name or a number of days; empty for a one-time code or an attachment.</param>
public sealed record SmartCondition(SmartRule Rule, string Value);

/// <summary>A saved rule listing the items that meet every one of its conditions.</summary>
/// <param name="Id">What tells it apart from the others, kept as it is renamed.</param>
/// <param name="Name">What the sidebar calls it.</param>
/// <param name="Conditions">What an item must meet, all of them.</param>
public sealed record SmartGroup(string Id, string Name, IReadOnlyList<SmartCondition> Conditions)
{
    /// <summary>Whether the other is the same group with the same name and conditions, in order.</summary>
    /// <param name="other">The other group.</param>
    /// <returns><see langword="true"/> when every part matches ordinally.</returns>
    public bool Equals(SmartGroup? other) =>
        other is not null
        && string.Equals(Id, other.Id, StringComparison.Ordinal)
        && string.Equals(Name, other.Name, StringComparison.Ordinal)
        && Conditions.SequenceEqual(other.Conditions);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Id, Name);

    /// <summary>When it was last saved changed, which decides a merge where two copies changed it; null for one written before keypaste kept it.</summary>
    /// <remarks>Not part of what makes two groups the same: it says when, not what.</remarks>
    public DateTimeOffset? Changed { get; init; }

    /// <summary>What the vault holds for it, whose parts this keypaste doesn't know are written back with the meaning they had; null for one not read from a vault.</summary>
    internal JsonElement? Stored { get; init; }

    /// <summary>Whether this keypaste can't read it, as when a newer one gave it a rule of its own: it is never listed, and is kept and merged whole.</summary>
    internal bool IsUnread { get; init; }
}

/// <summary>One item as a smart group's conditions read it: names, dates, whether it has a one-time code or an attachment, and what its page shows unmasked, never a hidden value.</summary>
/// <param name="Name">The item, with its UUID.</param>
/// <param name="Kind">Its kind, one of <see cref="SmartGroups.Kinds"/>.</param>
/// <param name="Tags">Its own tags.</param>
/// <param name="Url">Its URL.</param>
/// <param name="Fields">The names of its fields holding something.</param>
/// <param name="Expires">When it expires, or null.</param>
public sealed record SmartItem(EntryName Name, string Kind, IReadOnlyList<string> Tags, string Url, IReadOnlyList<string> Fields, DateTimeOffset? Expires)
{
    /// <summary>Its username, which a saved search reads as the search bar does.</summary>
    public string Username { get; init; } = string.Empty;

    /// <summary>When it last changed, or null when that was not read.</summary>
    public DateTimeOffset? Modified { get; init; }

    /// <summary>Whether it holds an attachment.</summary>
    public bool HasAttachment { get; init; }

    /// <summary>What else its page shows unmasked, which a saved search finds it by as the search bar does; empty unless <see cref="SmartGroups.ItemsOf"/> was asked for it.</summary>
    internal IReadOnlyList<SearchName> Shown { get; init; } = [];

    /// <summary>Whether it may have a one-time code, judged by which of its fields hold anything, as a listing names them.</summary>
    public bool HasOneTimeCode => Fields.Contains(CredentialFields.Totp, StringComparer.Ordinal);
}

/// <summary>
/// Smart groups: saved rules kept in the vault file, in its root group's custom data as keypaste's metadata, which KeePassXC
/// keeps and ignores. A group lists the items meeting every one of its conditions.
/// </summary>
public static class SmartGroups
{
    /// <summary>The root group's custom-data key holding the vault's smart groups as JSON.</summary>
    public const string CustomDataKey = "keypaste.smart-groups";

    /// <summary>The most smart groups one vault keeps by adding to them; a merge of two copies can hold more, and all of them stay.</summary>
    public const int MaximumGroups = 100;

    /// <summary>What a change is refused with when the vault keeps its smart groups in a shape this keypaste does not read.</summary>
    public const string CannotRead = "This keypaste can't read this vault's saved searches. Update keypaste to change them.";

    /// <summary>The most conditions one group has.</summary>
    public const int MaximumConditions = 10;

    /// <summary>The longest a group's name may be.</summary>
    public const int MaximumNameLength = 64;

    /// <summary>The longest a condition's value may be.</summary>
    public const int MaximumValueLength = 128;

    /// <summary>The most days an expiry condition looks ahead, ten years.</summary>
    public const int MaximumDays = 3650;

    /// <summary>The kinds a kind condition names, as the app names each item's kind, and <see cref="NoKind"/>.</summary>
    public static IReadOnlyList<string> Kinds { get; } =
        ["Login", "Note", "ApiKey", "Database", "Server", "Card", "Identity", "SshKey", "Wifi", "Project", NoKind];

    /// <summary>The kind condition's value for an item with no kind.</summary>
    public const string NoKind = "None";

    /// <summary>A kind as a kind condition names it.</summary>
    /// <param name="kind">The item's kind, by <see cref="ItemKinds"/>' rule.</param>
    /// <returns>One of <see cref="Kinds"/>.</returns>
    public static string KindName(ItemKind kind) => kind switch
    {
        ItemKind.None => NoKind,
        ItemKind.SecureNote => "Note",
        _ => kind.ToString(),
    };

    /// <summary>A new group with an id of its own.</summary>
    /// <param name="name">What it is called.</param>
    /// <param name="conditions">What an item must meet.</param>
    /// <returns>The group.</returns>
    public static SmartGroup New(string name, IReadOnlyList<SmartCondition> conditions)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(conditions);

        return new SmartGroup(Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture), name.Trim(), conditions);
    }

    /// <summary>Whether keypaste will save this group.</summary>
    /// <param name="group">The group.</param>
    /// <param name="error">What is wrong with it, or empty.</param>
    /// <returns><see langword="true"/> when it may be saved.</returns>
    public static bool IsValid(SmartGroup group, out string error)
    {
        ArgumentNullException.ThrowIfNull(group);

        error = group.Name.Trim().Length == 0 ? "A smart group needs a name."
            : group.Name.Length > MaximumNameLength ? $"A smart group's name is at most {MaximumNameLength} characters."
            : group.Name.Any(char.IsControl) ? "A smart group's name cannot hold a tab or another control character."
            : group.Conditions.Count == 0 ? "A smart group needs at least one condition."
            : group.Conditions.Count > MaximumConditions ? $"A smart group has at most {MaximumConditions} conditions."
            : group.Conditions.Select(Problem).FirstOrDefault(problem => problem.Length > 0) ?? string.Empty;

        return error.Length == 0;
    }

    /// <summary>What is wrong with one condition, or empty.</summary>
    private static string Problem(SmartCondition condition)
    {
        var value = condition.Value.Trim();

        return !Enum.IsDefined(condition.Rule) ? "That condition is not one keypaste knows."
            : TakesNoValue(condition.Rule) ? (condition.Value.Length > MaximumValueLength ? $"A condition's value is at most {MaximumValueLength} characters." : string.Empty)
            : value.Length == 0 ? "Each condition needs a value."
            : condition.Value.Length > MaximumValueLength ? $"A condition's value is at most {MaximumValueLength} characters."
            : condition.Value.Any(char.IsControl) ? "A condition's value cannot hold a tab or another control character."
            : condition.Rule == SmartRule.KindIs && !Kinds.Contains(value, StringComparer.OrdinalIgnoreCase) ? "Choose one of the kinds listed."
            : condition.Rule is SmartRule.ExpiresWithin or SmartRule.ChangedWithin && DaysOf(value) is null ? $"Type a number of days from 0 to {MaximumDays}."
            : string.Empty;
    }

    /// <summary>Whether a rule asks only whether an item has something, so its condition holds no value.</summary>
    /// <param name="rule">The rule.</param>
    /// <returns><see langword="true"/> for a one-time code or an attachment.</returns>
    public static bool TakesNoValue(SmartRule rule) => rule is SmartRule.HasOneTimeCode or SmartRule.HasAttachment;

    private static int? DaysOf(string value) =>
        int.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var days) && days <= MaximumDays ? days : null;

    /// <summary>Whether an item meets every condition of a group.</summary>
    /// <param name="group">The group.</param>
    /// <param name="item">The item.</param>
    /// <param name="now">The time an expiry or change condition counts from.</param>
    /// <param name="zone">The person's time zone, whose midnight a change today counts from.</param>
    /// <returns><see langword="true"/> when it meets them all; a group with none matches nothing.</returns>
    public static bool Matches(SmartGroup group, SmartItem item, DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(zone);

        return group.Conditions.Count > 0 && group.Conditions.All(condition => Meets(condition, item, now, zone));
    }

    /// <summary>Whether an item meets one condition.</summary>
    internal static bool Meets(SmartCondition condition, SmartItem item, DateTimeOffset now, TimeZoneInfo zone)
    {
        var value = condition.Value.Trim();

        return (value.Length > 0 || TakesNoValue(condition.Rule)) && condition.Rule switch
        {
            SmartRule.TagIs => item.Tags.Contains(value, StringComparer.OrdinalIgnoreCase),
            SmartRule.KindIs => string.Equals(item.Kind, value, StringComparison.OrdinalIgnoreCase),
            SmartRule.WebsiteContains => item.Url.Contains(value, StringComparison.OrdinalIgnoreCase),
            SmartRule.HasField => item.Fields.Contains(value, StringComparer.OrdinalIgnoreCase),
            SmartRule.ExpiresWithin => DaysOf(value) is { } days && item.Expires is { } expires && expires <= now.AddDays(days),
            SmartRule.SearchFinds => SearchQuery.Finds(value, item, now, zone),
            SmartRule.FolderIs => VaultFolders.Holds(value, item.Name.GroupPath, StringComparison.OrdinalIgnoreCase),
            SmartRule.TitleContains => item.Name.Title.Contains(value, StringComparison.OrdinalIgnoreCase),
            SmartRule.UsernameContains => item.Username.Contains(value, StringComparison.OrdinalIgnoreCase),
            SmartRule.ChangedWithin => DaysOf(value) is { } days && item.Modified is { } modified && modified >= ChangedSince(days, now, zone),
            SmartRule.HasOneTimeCode => item.HasOneTimeCode,
            SmartRule.HasAttachment => item.HasAttachment,
            _ => false,
        };
    }

    /// <summary>When a change within so many days starts: 0 days is today, from midnight in <paramref name="zone"/>, as the list's Today section counts.</summary>
    private static DateTimeOffset ChangedSince(int days, DateTimeOffset now, TimeZoneInfo zone) => days == 0 ? Midnight(now, zone) : now.AddDays(-days);

    /// <summary>The start of <paramref name="now"/>'s day in <paramref name="zone"/>, at the offset midnight had, which differs from now's on a daylight saving change day.</summary>
    private static DateTimeOffset Midnight(DateTimeOffset now, TimeZoneInfo zone)
    {
        var day = TimeZoneInfo.ConvertTime(now, zone).Date;

        return new DateTimeOffset(day, zone.GetUtcOffset(day));
    }

    /// <summary>Every item of an open vault as the conditions read it, keypaste's own and the recycle bin's left out; no hidden value is read.</summary>
    /// <param name="vault">The vault.</param>
    /// <param name="searched">Whether a <see cref="SmartRule.SearchFinds"/> condition will read them, which also needs what each item's page shows unmasked.</param>
    /// <returns>The items, in the order the vault lists them.</returns>
    public static IReadOnlyList<SmartItem> ItemsOf(Vault vault, bool searched = false)
    {
        ArgumentNullException.ThrowIfNull(vault);

        return vault.ReadSmartItems(searched);
    }

    /// <summary>Whether a group asks what a search finds, so its items are read with what their pages show.</summary>
    /// <param name="group">The group.</param>
    /// <returns><see langword="true"/> when one of its conditions is <see cref="SmartRule.SearchFinds"/>.</returns>
    public static bool Searches(SmartGroup group)
    {
        ArgumentNullException.ThrowIfNull(group);

        return group.Conditions.Any(condition => condition.Rule == SmartRule.SearchFinds);
    }

    /// <summary>The groups as the vault keeps them, JSON with stable property names.</summary>
    /// <param name="groups">The groups.</param>
    /// <returns>The JSON.</returns>
    public static string Write(IReadOnlyList<SmartGroup> groups)
    {
        ArgumentNullException.ThrowIfNull(groups);

        return Json(writer =>
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WritePropertyName("groups");
            WriteAll(writer, groups);
            writer.WriteEndObject();
        });
    }

    /// <summary>The record with these groups in place of its own, and what else it holds with the meaning it had, though not always the same bytes.</summary>
    /// <param name="groups">The groups, those this keypaste can't read among them.</param>
    /// <param name="stored">The record as the vault keeps it, in a shape <see cref="IsReadable"/> takes, or null for none.</param>
    /// <returns>The JSON, or null when nothing is left to keep.</returns>
    internal static string? Rewrite(IReadOnlyList<SmartGroup> groups, string? stored)
    {
        using var document = Parse(stored);

        if (groups.Count == 0 && (document is null || document.RootElement.EnumerateObject().All(property => property.Name is "version" or "groups")))
        {
            return null;
        }

        return document is null ? Write(groups) : Json(writer =>
        {
            writer.WriteStartObject();

            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (property.Name == "groups")
                {
                    writer.WritePropertyName(property.Name);
                    WriteAll(writer, groups);
                }
                else
                {
                    property.WriteTo(writer);
                }
            }

            writer.WriteEndObject();
        });
    }

    private static string Json(Action<Utf8JsonWriter> write)
    {
        using var buffer = new MemoryStream();

        using (var writer = new Utf8JsonWriter(buffer))
        {
            write(writer);
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static void WriteAll(Utf8JsonWriter writer, IReadOnlyList<SmartGroup> groups)
    {
        writer.WriteStartArray();

        foreach (var group in groups)
        {
            Write(writer, group);
        }

        writer.WriteEndArray();
    }

    private static void Write(Utf8JsonWriter writer, SmartGroup group)
    {
        if (group is { IsUnread: true, Stored: { } whole })
        {
            whole.WriteTo(writer);
            return;
        }

        writer.WriteStartObject();
        writer.WriteString("id", group.Id);
        writer.WriteString("name", group.Name);

        if (group.Changed is { } changed)
        {
            writer.WriteString("changed", changed.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        }

        writer.WriteStartArray("conditions");
        var kept = group.Stored?.GetProperty("conditions").EnumerateArray().ToList() ?? [];

        foreach (var condition in group.Conditions)
        {
            // One still as the vault holds it goes back with whatever else a newer keypaste gave it.
            if (kept.FindIndex(stored => ConditionOf(stored) == condition) is var at and >= 0)
            {
                kept[at].WriteTo(writer);
                kept.RemoveAt(at);
                continue;
            }

            writer.WriteStartObject();
            writer.WriteString("rule", RuleName(condition.Rule));
            writer.WriteString("value", condition.Value);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();

        if (group.Stored is { } stored)
        {
            // A date this keypaste can't read stays until a change here gives the group one of its own.
            var unreadDate = group.Changed is null && ChangedOf(stored) is null;

            foreach (var property in stored.EnumerateObject().Where(property => property.Name is not ("id" or "name" or "conditions") && (property.Name != "changed" || unreadDate)))
            {
                property.WriteTo(writer);
            }
        }

        writer.WriteEndObject();
    }

    /// <summary>The groups a vault keeps, skipping any that another program or a newer keypaste wrote in a shape this one does not read.</summary>
    /// <param name="json">The custom data's value, or null when the vault keeps none.</param>
    /// <returns>The valid groups, each id once.</returns>
    public static IReadOnlyList<SmartGroup> Read(string? json) => [.. ReadAll(json).Where(group => !group.IsUnread)];

    /// <summary><see cref="Read"/> with the groups this keypaste can't read in their places, so that writing or merging the list keeps them.</summary>
    /// <param name="json">The custom data's value, or null when the vault keeps none.</param>
    /// <returns>Every group, each id once; one without an id of its own, or that repeats one, goes by its whole text.</returns>
    internal static IReadOnlyList<SmartGroup> ReadAll(string? json)
    {
        using var document = Parse(json);

        if (document is null)
        {
            return [];
        }

        HashSet<string> ids = new(StringComparer.Ordinal);
        List<JsonElement> elements = [.. document.RootElement.GetProperty("groups").EnumerateArray().Select(element => element.Clone())];

        // The readable ones take their ids first, so one that can't be read never hides one that can.
        List<SmartGroup?> groups = [.. elements.Select(element => GroupOf(element) is { } group && IsValid(group, out _) && ids.Add(group.Id) ? group with { Stored = element } : null)];

        for (var at = 0; at < groups.Count; at++)
        {
            groups[at] ??= Unread(elements[at], ids);
        }

        return [.. groups.OfType<SmartGroup>()];
    }

    /// <summary>A group this keypaste can't read, or null when an equal one is listed already.</summary>
    private static SmartGroup? Unread(JsonElement element, HashSet<string> ids)
    {
        var isObject = element.ValueKind == JsonValueKind.Object;
        var id = isObject ? Text(element, "id") : null;
        var name = isObject ? Text(element, "name") : null;
        var key = id is { Length: > 0 } && ids.Add(id) ? id : element.GetRawText();

        return key != id && !ids.Add(key) ? null : new SmartGroup(key, name ?? id ?? string.Empty, [])
        {
            Changed = isObject ? ChangedOf(element) : null,
            Stored = element,
            IsUnread = true,
        };
    }

    /// <summary>Whether the vault keeps no record of smart groups or one this keypaste can read and write back.</summary>
    /// <param name="json">The custom data's value, or null when the vault keeps none.</param>
    /// <returns><see langword="false"/> for a record in another shape, which nothing here may replace.</returns>
    internal static bool IsReadable(string? json)
    {
        using var document = Parse(json);

        return document is not null || string.IsNullOrWhiteSpace(json);
    }

    /// <summary>The record when it is an object listing groups, or null.</summary>
    private static JsonDocument? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            var document = JsonDocument.Parse(json);

            if (IsText(document.RootElement)
                && document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("groups", out var listed)
                && listed.ValueKind == JsonValueKind.Array)
            {
                return document;
            }

            document.Dispose();
        }
        catch (JsonException)
        {
        }

        return null;
    }

    /// <summary>Whether every name and string in it is text, which a broken escape such as half a surrogate pair is not and which reading or writing one throws at.</summary>
    private static bool IsText(JsonElement element)
    {
        try
        {
            Read(element);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }

        static void Read(JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (var property in element.EnumerateObject())
                    {
                        _ = property.Name;
                        Read(property.Value);
                    }

                    break;
                case JsonValueKind.Array:
                    foreach (var item in element.EnumerateArray())
                    {
                        Read(item);
                    }

                    break;
                case JsonValueKind.String:
                    _ = element.GetString();
                    break;
            }
        }
    }

    private static SmartGroup? GroupOf(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object
            || Text(element, "id") is not { Length: > 0 } id
            || Text(element, "name") is not { } name
            || !element.TryGetProperty("conditions", out var conditions)
            || conditions.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        List<SmartCondition> read = [];

        foreach (var condition in conditions.EnumerateArray())
        {
            if (ConditionOf(condition) is not { } known)
            {
                return null;
            }

            read.Add(known);
        }

        return new SmartGroup(id, name, read) { Changed = ChangedOf(element) };
    }

    private static SmartCondition? ConditionOf(JsonElement element) =>
        element.ValueKind == JsonValueKind.Object && RuleOf(Text(element, "rule")) is { } rule && Text(element, "value") is { } value ? new SmartCondition(rule, value) : null;

    private static DateTimeOffset? ChangedOf(JsonElement element) =>
        DateTimeOffset.TryParse(Text(element, "changed"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var changed) ? changed : null;

    /// <summary>Compares groups by what a vault holds for them, which it writes out once for each group however often that one is compared.</summary>
    internal sealed class Comparison
    {
        private readonly Dictionary<SmartGroup, JsonElement> _undated = new(ReferenceEqualityComparer.Instance);

        /// <summary>Whether two copies hold the same group, what this keypaste doesn't know of it included, whenever each last changed it.</summary>
        internal bool Same(SmartGroup? one, SmartGroup? other) =>
            one is null || other is null ? one is null && other is null : JsonElement.DeepEquals(Undated(one), Undated(other));

        private JsonElement Undated(SmartGroup group)
        {
            if (!_undated.TryGetValue(group, out var undated))
            {
                undated = JsonElement.Parse(Json(writer => Write(writer, group with { Changed = null })));
                _undated.Add(group, undated);
            }

            return undated;
        }
    }

    /// <summary>The names of the groups that were added, changed or deleted between two reads of one copy.</summary>
    internal static IEnumerable<string> Changed(IReadOnlyList<SmartGroup> before, IReadOnlyList<SmartGroup> after)
    {
        var compared = new Comparison();
        var was = before.ToDictionary(group => group.Id, StringComparer.Ordinal);
        var ids = after.Select(group => group.Id).ToHashSet(StringComparer.Ordinal);

        return after.Where(group => !compared.Same(was.GetValueOrDefault(group.Id), group)).Concat(before.Where(group => !ids.Contains(group.Id))).Select(group => group.Name);
    }

    /// <summary>Whether a conflicted copy's record can go into the vault's without losing any of either.</summary>
    /// <param name="copy">The copy's record, or null for none.</param>
    /// <param name="vault">The vault's record, or null for none.</param>
    internal static bool CanMerge(string? copy, string? vault) =>
        string.IsNullOrWhiteSpace(copy) || string.IsNullOrWhiteSpace(vault) || string.Equals(copy, vault, StringComparison.Ordinal) || (IsReadable(copy) && IsReadable(vault));

    /// <summary>
    /// Merges two copies' smart groups one by one, from what both last shared: a group only one copy added, changed or deleted takes that
    /// copy's way; a change beats a deletion; where both changed one, the later change wins and the other's name is added to <paramref name="replaced"/>.
    /// </summary>
    /// <param name="shared">The groups both copies last shared, the merge's base.</param>
    /// <param name="mine">The open copy's groups.</param>
    /// <param name="theirs">The file's groups.</param>
    /// <param name="replaced">Gains the name of each version that lost.</param>
    /// <returns>The merged groups: the file's order, then what only the open copy added.</returns>
    internal static IReadOnlyList<SmartGroup> Merge(IReadOnlyList<SmartGroup> shared, IReadOnlyList<SmartGroup> mine, IReadOnlyList<SmartGroup> theirs, List<string> replaced)
    {
        var before = shared.ToDictionary(group => group.Id, StringComparer.Ordinal);
        var mineById = mine.ToDictionary(group => group.Id, StringComparer.Ordinal);
        var theirsById = theirs.ToDictionary(group => group.Id, StringComparer.Ordinal);
        var compared = new Comparison();
        List<SmartGroup> merged = [];

        foreach (var id in theirs.Select(group => group.Id).Concat(mine.Select(group => group.Id).Where(id => !theirsById.ContainsKey(id))))
        {
            before.TryGetValue(id, out var known);
            mineById.TryGetValue(id, out var my);
            theirsById.TryGetValue(id, out var their);

            var kept = (my, their) switch
            {
                ({ } both, { } other) when compared.Same(both, other) => other,
                ({ } changed, { } other) when compared.Same(other, known) => changed,
                ({ }, { } other) when compared.Same(my, known) => other,
                ({ } changed, { } other) => Later(changed, other, replaced),
                ({ } only, null) => compared.Same(only, known) ? null : only,
                (null, { } only) => compared.Same(only, known) ? null : only,
                _ => null,
            };

            if (kept is not null)
            {
                merged.Add(kept);
            }
        }

        return merged;
    }

    /// <summary>
    /// Merges a conflicted copy's smart groups with the vault's, which have no version both last shared to compare with. One only
    /// the vault holds stays, since losing a rule costs more than deleting it again. One only the copy holds comes in, unless both share a
    /// change later than it, which reads as the vault having deleted it. The later of two versions wins.
    /// </summary>
    /// <param name="mine">The copy's groups.</param>
    /// <param name="theirs">The vault's groups.</param>
    /// <param name="sharedUntil">When both sides last shared a change, to the second.</param>
    /// <param name="now">The date given to a group that comes in without one, so that a later deletion of it can be told.</param>
    /// <param name="replaced">Gains the name of each version that lost.</param>
    /// <param name="outcomes">Gains each group only one side held.</param>
    /// <returns>The merged groups: the vault's order, then what only the copy added.</returns>
    internal static IReadOnlyList<SmartGroup> MergeForked(
        IReadOnlyList<SmartGroup> mine,
        IReadOnlyList<SmartGroup> theirs,
        DateTimeOffset sharedUntil,
        DateTimeOffset now,
        List<string> replaced,
        List<MergeSmartGroup> outcomes)
    {
        var mineById = mine.ToDictionary(group => group.Id, StringComparer.Ordinal);
        var theirIds = theirs.Select(group => group.Id).ToHashSet(StringComparer.Ordinal);
        var compared = new Comparison();
        List<SmartGroup> merged = [];

        foreach (var their in theirs)
        {
            if (mineById.TryGetValue(their.Id, out var my))
            {
                merged.Add(compared.Same(my, their) ? their : Later(my, their, replaced));
            }
            else
            {
                merged.Add(their);
                outcomes.Add(new MergeSmartGroup(their.Name, MergeSmartGroupOutcome.Kept));
            }
        }

        foreach (var my in mine.Where(group => !theirIds.Contains(group.Id)))
        {
            if (Deleted(my))
            {
                outcomes.Add(new MergeSmartGroup(my.Name, MergeSmartGroupOutcome.LeftOut));
            }
            else
            {
                merged.Add(my with { Changed = my.Changed ?? now });
                outcomes.Add(new MergeSmartGroup(my.Name, MergeSmartGroupOutcome.Added));
            }
        }

        return merged;

        // Whole seconds, as the vault's other times are kept, and an equal second proves nothing.
        bool Deleted(SmartGroup group) => group.Changed is { } changed && changed.ToUnixTimeSeconds() < sharedUntil.ToUnixTimeSeconds();
    }

    /// <summary>The later of two changed versions, the file's on a tie, naming the other as replaced.</summary>
    private static SmartGroup Later(SmartGroup mine, SmartGroup theirs, List<string> replaced)
    {
        var mineWins = (mine.Changed ?? DateTimeOffset.MinValue) > (theirs.Changed ?? DateTimeOffset.MinValue);
        replaced.Add(mineWins ? theirs.Name : mine.Name);
        return mineWins ? mine : theirs;
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string RuleName(SmartRule rule) => rule switch
    {
        SmartRule.TagIs => "tag-is",
        SmartRule.KindIs => "kind-is",
        SmartRule.WebsiteContains => "website-contains",
        SmartRule.HasField => "has-field",
        SmartRule.ExpiresWithin => "expires-within-days",
        SmartRule.SearchFinds => "search-finds",
        SmartRule.FolderIs => "folder-is",
        SmartRule.TitleContains => "title-contains",
        SmartRule.UsernameContains => "username-contains",
        SmartRule.ChangedWithin => "changed-within-days",
        SmartRule.HasOneTimeCode => "has-one-time-code",
        SmartRule.HasAttachment => "has-attachment",
        _ => throw new ArgumentOutOfRangeException(nameof(rule)),
    };

    private static SmartRule? RuleOf(string? name) => name switch
    {
        "tag-is" => SmartRule.TagIs,
        "kind-is" => SmartRule.KindIs,
        "website-contains" => SmartRule.WebsiteContains,
        "has-field" => SmartRule.HasField,
        "expires-within-days" => SmartRule.ExpiresWithin,
        "search-finds" => SmartRule.SearchFinds,
        "folder-is" => SmartRule.FolderIs,
        "title-contains" => SmartRule.TitleContains,
        "username-contains" => SmartRule.UsernameContains,
        "changed-within-days" => SmartRule.ChangedWithin,
        "has-one-time-code" => SmartRule.HasOneTimeCode,
        "has-attachment" => SmartRule.HasAttachment,
        _ => null,
    };
}
