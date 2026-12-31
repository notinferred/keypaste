using System.Buffers;
using System.Globalization;
using System.Text.Json;

namespace Keypaste.Projects;

/// <summary>The fields of a project record and how their text is read and written.</summary>
internal static class ProjectRecordText
{
    /// <summary>The prefix of every field keypaste reads on a record.</summary>
    internal const string FieldPrefix = "keypaste.";

    /// <summary>The project's ID; an entry holding it is a record.</summary>
    internal const string IdField = "keypaste.project";

    /// <summary>The project's name.</summary>
    internal const string NameField = "keypaste.name";

    /// <summary>The stages as JSON, <c>[{"id":"…","name":"dev","formerly":["…"]}]</c>, the former names only where there are some.</summary>
    internal const string StagesField = "keypaste.stages";

    /// <summary>The variables as JSON, <c>[{"id":"…","item":"&lt;UUID&gt;","field":"KEY"}]</c>.</summary>
    internal const string VariablesField = "keypaste.variables";

    /// <summary>The IDs of variables removed from the project, as a JSON list of strings.</summary>
    internal const string RemovedField = "keypaste.removed";

    /// <summary>The project's former names, as a JSON list of strings.</summary>
    internal const string FormerlyField = "keypaste.formerly";

    /// <summary>Other IDs of the project and its stages as JSON, <c>[{"id":"…","is":"…"}]</c>.</summary>
    internal const string SameField = "keypaste.same";

    /// <summary>IDs the project and its stages no longer go by as JSON, <c>[{"id":"…","is":"…"}]</c>, an empty <c>is</c> for one deleted.</summary>
    internal const string EarlierField = "keypaste.earlier";

    /// <summary>The person's picks as JSON, <c>[{"stage":"&lt;stage ID&gt;","variable":"&lt;variable ID&gt;","at":"…"}]</c>.</summary>
    internal const string PicksField = "keypaste.picks";

    /// <summary>The keys the person marked "not secret" as JSON, <c>[{"key":"PORT","seen":["…"],"off":["…"]}]</c>, <c>seen</c> only on a marked one.</summary>
    internal const string NotSecretField = "keypaste.not-secret";

    /// <summary>The key keypaste 1.0 sealed a project's <c>.env.keypaste</c> with, protected: kept as it is, never read.</summary>
    internal const string SealKeyField = "keypaste.seal-key";

    /// <summary>That key's ID, kept as it is.</summary>
    internal const string SealKeyIdField = "keypaste.seal-key-id";

    /// <summary>Whether a record's field is one a later keypaste wrote, which this one keeps without reading.</summary>
    internal static bool IsUnread(string field) => field.StartsWith(FieldPrefix, StringComparison.Ordinal)
        && field is not (IdField or NameField or StagesField or VariablesField or RemovedField or FormerlyField or SameField or EarlierField or PicksField or NotSecretField
            or SealKeyField or SealKeyIdField);

    private static readonly string[] _stageParts = ["id", "name", "formerly"];
    private static readonly string[] _variableParts = ["id", "item", "field"];
    private static readonly string[] _pickParts = ["stage", "variable", "at"];

    private const string _time = "yyyy-MM-dd'T'HH:mm:ss'Z'";

    /// <summary>
    /// The marks of two changed copies of one record, as <see cref="NotSecretField"/> keeps them. When the copies share no version, a key only
    /// one of them marks is hidden, since nothing tells whether the other took its mark off. Null with no mark in either.
    /// </summary>
    internal static string? JoinedMarks(string? one, string? other, bool shareAVersion)
    {
        var first = Marks(one);
        var second = Marks(other);
        var joined = ProjectKeyMark.Join(first.Concat(second));

        // The same ID whichever copy merges the other, so two copies that merged each other agree.
        List<ProjectKeyMark> kept = [.. joined.Select(mark => !shareAVersion && mark.Seen is not null && !(IsMarked(first, mark.Key) && IsMarked(second, mark.Key))
            ? mark.TakenOff(ProjectIds.CalculatedMark(mark.Key, mark.Seen))
            : mark)];

        return kept.Count == 0 ? null : JsonOf(kept);

        static bool IsMarked(IReadOnlyList<ProjectKeyMark> marks, string key) => marks.Any(mark => mark.IsNotSecret && string.Equals(mark.Key, key, StringComparison.Ordinal));
    }

    /// <summary>The fields whose elements can hold parts a later keypaste added.</summary>
    internal static readonly string[] FieldsWithParts = [StagesField, VariablesField, PicksField];

    /// <summary>Each element of one of <see cref="FieldsWithParts"/> as a merge tells it apart, a stage and a variable by its ID and a pick by what was picked when, with its unknown parts.</summary>
    /// <param name="field">The field.</param>
    /// <param name="json">Its text, or null.</param>
    internal static List<(string Key, string? Later)> PartsIn(string field, string? json) =>
        Elements(json, JsonValueKind.Object, element => (KeyOf(field, element), LaterParts.Of(element, KnownIn(field))));

    /// <summary>One of <see cref="FieldsWithParts"/> with its elements' unknown parts replaced, or null when it stays as it is.</summary>
    /// <param name="field">The field.</param>
    /// <param name="json">Its text, or null.</param>
    /// <param name="partsOf">The parts of an element by its key, or null to leave them.</param>
    internal static string? WithParts(string field, string? json, Func<string, IReadOnlyDictionary<string, string>?> partsOf)
    {
        var known = KnownIn(field);
        var changed = false;
        var items = Elements(json, JsonValueKind.Object, element =>
        {
            var own = LaterParts.Of(element, known);
            var later = partsOf(KeyOf(field, element)) is { } parts ? LaterParts.TextOf(parts) : own;
            changed |= !string.Equals(own, later, StringComparison.Ordinal);
            return (Known: element.EnumerateObject().Where(member => known.Contains(LaterParts.NameOf(member), StringComparer.Ordinal)).Select(member => (member.Name, Text: member.Value.GetRawText())).ToList(), Later: later);
        });

        // Written only once every item was read, so one that can't be never leaves the list short.
        return !changed || items.Count == 0 ? null : Json(writer => items.ForEach(item =>
        {
            writer.WriteStartObject();

            foreach (var (name, text) in item.Known)
            {
                writer.WritePropertyName(name);
                writer.WriteRawValue(text);
            }

            LaterParts.Write(writer, item.Later);
            writer.WriteEndObject();
        }));
    }

    private static string[] KnownIn(string field) => field switch { StagesField => _stageParts, VariablesField => _variableParts, _ => _pickParts };

    private static string KeyOf(string field, JsonElement element)
    {
        return field == PicksField ? $"{Text("stage")}/{Text("variable")}/{Text("at")}" : Text("id");

        string Text(string part) => element.TryGetProperty(part, out var held) && held.ValueKind == JsonValueKind.String ? held.GetString()! : string.Empty;
    }

    /// <summary>The records the vault holds, read, oldest first, then by UUID so every copy orders them alike.</summary>
    internal static IReadOnlyList<ProjectRecord> Parse(IReadOnlyList<StoredProjectRecord> stored) =>
    [
        .. stored.Select(Decode).OfType<ProjectRecord>().OrderBy(record => record.Created).ThenBy(record => record.Entry),
    ];

    internal static ProjectRecord? Decode(StoredProjectRecord stored)
    {
        if (!stored.Fields.TryGetValue(IdField, out var id) || !ProjectIds.IsValid(id)
            || !stored.Fields.TryGetValue(NameField, out var name) || name.Length == 0)
        {
            return null;
        }

        List<ProjectStageId> stages = [];
        List<ProjectVariableId> variables = [];

        foreach (var (item, later) in Objects(stored.Fields.GetValueOrDefault(StagesField), _stageParts))
        {
            if (Text(item, "id") is { } stageId && ProjectIds.IsValid(stageId) && Text(item, "name") is { Length: > 0 } stage)
            {
                stages.Add(new ProjectStageId(stageId, stage) { Later = later });
            }
        }

        var formerNames = FormerStageNames(stored.Fields.GetValueOrDefault(StagesField));
        stages = stages.ConvertAll(stage => formerNames.GetValueOrDefault(stage.Id) is { Count: > 0 } former ? stage with { Formerly = [.. former.Where(name => !string.Equals(name, stage.Name, StringComparison.Ordinal))] } : stage);

        foreach (var (item, later) in Objects(stored.Fields.GetValueOrDefault(VariablesField), _variableParts))
        {
            if (Text(item, "id") is { } variableId && ProjectIds.IsValid(variableId)
                && Text(item, "item") is { Length: > 0 } uuid && Text(item, "field") is { Length: > 0 } field)
            {
                variables.Add(new ProjectVariableId(variableId, uuid, field) { Later = later });
            }
        }

        return new ProjectRecord(id, name, stages, variables)
        {
            Entry = stored.Entry,
            Created = stored.Created,
            Removed = [.. Strings(stored.Fields.GetValueOrDefault(RemovedField)).Where(ProjectIds.IsValid).Distinct(StringComparer.Ordinal)],
            Formerly = [.. Strings(stored.Fields.GetValueOrDefault(FormerlyField)).Where(former => former.Length > 0 && !string.Equals(former, name, StringComparison.Ordinal)).Distinct(StringComparer.Ordinal)],
            Picks = [.. Objects(stored.Fields.GetValueOrDefault(PicksField), _pickParts)
                .Where(each => each.Members is var item && Text(item, "stage") is { } stage && ProjectIds.IsValid(stage) && Text(item, "variable") is { } variable && ProjectIds.IsValid(variable))
                .Select(each => new ProjectPick(each.Members["stage"], each.Members["variable"]) { At = Time(Text(each.Members, "at")), Later = each.Later })
                .Distinct()],
            Marks = Marks(stored.Fields.GetValueOrDefault(NotSecretField)),
            Modified = stored.Modified,
            Same = Aliases(SameField, deleted: false),
            Earlier = Aliases(EarlierField, deleted: true),
        };

        static DateTimeOffset? Time(string? text) =>
            DateTimeOffset.TryParseExact(text, _time, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;

        IReadOnlyList<ProjectAlias> Aliases(string field, bool deleted) =>
        [
            .. Objects(stored.Fields.GetValueOrDefault(field), []).Select(each => each.Members)
                .Where(item => ProjectIds.IsValid(Text(item, "id")) && (ProjectIds.IsValid(Text(item, "is")) || (deleted && Text(item, "is") is "")))
                .Select(item => new ProjectAlias(item["id"], item["is"]))
                .Distinct(),
        ];
    }

    /// <summary>Each object of a JSON list, as a dictionary of its string members and the members that are not <paramref name="known"/>; nothing for text that is not one.</summary>
    private static List<(Dictionary<string, string> Members, string? Later)> Objects(string? json, string[] known) =>
        Elements(json, JsonValueKind.Object, element => (element.EnumerateObject()
            .Where(member => member.Value.ValueKind == JsonValueKind.String)
            .DistinctBy(member => member.Name, StringComparer.Ordinal)
            .ToDictionary(member => member.Name, member => member.Value.GetString()!, StringComparer.Ordinal), LaterParts.Of(element, known)));

    /// <summary>Each string of a JSON list; nothing for text that is not one.</summary>
    /// <summary>Each stage's former names by its ID, read from the stages' JSON.</summary>
    private static Dictionary<string, List<string>> FormerStageNames(string? json) =>
        Elements(json, JsonValueKind.Object, stage => (
                Id: stage.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String ? id.GetString()! : string.Empty,
                Names: stage.TryGetProperty("formerly", out var names) && names.ValueKind == JsonValueKind.Array
                    ? names.EnumerateArray().Where(name => name.ValueKind == JsonValueKind.String).Select(name => name.GetString()!).Where(name => name.Length > 0).Distinct(StringComparer.Ordinal).ToList()
                    : []))
            .GroupBy(stage => stage.Id, StringComparer.Ordinal).ToDictionary(same => same.Key, same => same.First().Names, StringComparer.Ordinal);

    private static List<string> Strings(string? json) => Elements(json, JsonValueKind.String, element => element.GetString()!);

    /// <summary>Each element of one kind in a JSON list, read; nothing for text that is not a list.</summary>
    private static List<T> Elements<T>(string? json, JsonValueKind kind, Func<JsonElement, T> read)
    {
        List<T> found = [];

        if (json is null)
        {
            return found;
        }

        try
        {
            using var document = JsonDocument.Parse(json);

            if (document.RootElement.ValueKind == JsonValueKind.Array)
            {
                found.AddRange(document.RootElement.EnumerateArray().Where(element => element.ValueKind == kind).Select(read));
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            // A text that is none, such as half a character, is the InvalidOperationException.
            found.Clear();
        }

        return found;
    }

    private static string? Text(Dictionary<string, string> item, string name) => item.GetValueOrDefault(name);

    internal static Dictionary<string, string> Encode(ProjectRecord record)
    {
        var fields = Fields(record);

        // Written only once there is a pick, so a record keypaste 1.0.1 never picked in reads as it did.
        if (record.Picks.Count > 0)
        {
            fields[PicksField] = Json(writer =>
            {
                foreach (var pick in record.Picks)
                {
                    writer.WriteStartObject();
                    writer.WriteString("stage", pick.Stage);
                    writer.WriteString("variable", pick.Variable);
                    WriteTime(writer, pick.At);
                    LaterParts.Write(writer, pick.Later);
                    writer.WriteEndObject();
                }
            });
        }

        if (record.Marks.Count > 0)
        {
            fields[NotSecretField] = JsonOf(record.Marks);
        }

        WriteAliases(SameField, record.Same);
        WriteAliases(EarlierField, record.Earlier);
        return fields;

        static void WriteTime(Utf8JsonWriter writer, DateTimeOffset? at)
        {
            if (at is { } time)
            {
                writer.WriteString("at", time.UtcDateTime.ToString(_time, CultureInfo.InvariantCulture));
            }
        }

        void WriteAliases(string field, IReadOnlyList<ProjectAlias> aliases)
        {
            if (aliases.Count == 0)
            {
                return;
            }

            fields[field] = Json(writer =>
            {
                foreach (var alias in aliases.OrderBy(alias => alias.Id, StringComparer.Ordinal).ThenBy(alias => alias.Is, StringComparer.Ordinal))
                {
                    writer.WriteStartObject();
                    writer.WriteString("id", alias.Id);
                    writer.WriteString("is", alias.Is);
                    writer.WriteEndObject();
                }
            });
        }
    }

    private static Dictionary<string, string> Fields(ProjectRecord record) => new(StringComparer.Ordinal)
    {
        [IdField] = record.Id,
        [NameField] = record.Name,
        [StagesField] = Json(writer =>
        {
            foreach (var stage in record.Stages)
            {
                writer.WriteStartObject();
                writer.WriteString("id", stage.Id);
                writer.WriteString("name", stage.Name);

                if (stage.Formerly.Count > 0)
                {
                    writer.WriteStartArray("formerly");
                    Each(writer, stage.Formerly);
                    writer.WriteEndArray();
                }

                LaterParts.Write(writer, stage.Later);
                writer.WriteEndObject();
            }
        }),
        [VariablesField] = Json(writer =>
        {
            foreach (var variable in record.Variables)
            {
                writer.WriteStartObject();
                writer.WriteString("id", variable.Id);
                writer.WriteString("item", variable.Item);
                writer.WriteString("field", variable.Field);
                LaterParts.Write(writer, variable.Later);
                writer.WriteEndObject();
            }
        }),
        [RemovedField] = Json(writer => Each(writer, record.Removed)),
        [FormerlyField] = Json(writer => Each(writer, record.Formerly)),
    };

    private static void Each(Utf8JsonWriter writer, IReadOnlyList<string> texts)
    {
        foreach (var text in texts)
        {
            writer.WriteStringValue(text);
        }
    }

    private static IReadOnlyList<ProjectKeyMark> Marks(string? json)
    {
        return ProjectKeyMark.Join(Elements(json, JsonValueKind.Object, Mark).OfType<ProjectKeyMark>());

        static ProjectKeyMark? Mark(JsonElement item) =>
            item.TryGetProperty("key", out var key) && key.ValueKind == JsonValueKind.String && key.GetString() is { Length: > 0 } name
                ? new ProjectKeyMark(name, Ids(item, "off") ?? [], Ids(item, "seen"))
                : null;

        static IReadOnlyList<string>? Ids(JsonElement item, string member) =>
            item.TryGetProperty(member, out var ids) && ids.ValueKind == JsonValueKind.Array
                ? [.. ids.EnumerateArray().Where(id => id.ValueKind == JsonValueKind.String).Select(id => id.GetString()!).Where(ProjectIds.IsValid).Distinct(StringComparer.Ordinal)]
                : null;
    }

    private static string JsonOf(IReadOnlyList<ProjectKeyMark> marks)
    {
        return Json(writer =>
        {
            foreach (var mark in marks)
            {
                writer.WriteStartObject();
                writer.WriteString("key", mark.Key);
                WriteIds(writer, "seen", mark.Seen);
                WriteIds(writer, "off", mark.Off);
                writer.WriteEndObject();
            }
        });

        static void WriteIds(Utf8JsonWriter writer, string member, IReadOnlyList<string>? ids)
        {
            if (ids is null)
            {
                return;
            }

            writer.WriteStartArray(member);

            foreach (var id in ids)
            {
                writer.WriteStringValue(id);
            }

            writer.WriteEndArray();
        }
    }

    private static string Json(Action<Utf8JsonWriter> items)
    {
        ArrayBufferWriter<byte> buffer = new();

        using (Utf8JsonWriter writer = new(buffer))
        {
            writer.WriteStartArray();
            items(writer);
            writer.WriteEndArray();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
