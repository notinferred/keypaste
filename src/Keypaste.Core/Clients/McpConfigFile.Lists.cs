using System.Text.Json;
using System.Text.Json.Nodes;

namespace Keypaste.Core.Clients;

/// <summary>The edits to a list of strings inside an object of a settings file, such as Claude Code's allowed tools.</summary>
public static partial class McpConfigFile
{
    /// <summary>Whether the list holds every one of <paramref name="values"/>; false for a file that can't be read as settings.</summary>
    internal static bool ListHolds(ReadOnlySpan<byte> text, string owner, string list, IReadOnlyList<string> values)
    {
        var body = text[MarkLength(text)..];

        return !IsBlank(body) && TryList(body, owner, list, out var place, out _) && values.All(value => place.Items.Any(item => item.Value == value));
    }

    /// <summary>Puts <paramref name="values"/> in the list, or takes them out, and changes nothing else in the file.</summary>
    /// <param name="original">The file's bytes, empty when there is none.</param>
    /// <param name="owner">The top-level object holding the list.</param>
    /// <param name="list">The list's name.</param>
    /// <param name="values">The values.</param>
    /// <param name="adds">Whether they go in or out.</param>
    /// <param name="edited">The new bytes, when this returns true.</param>
    /// <param name="error">Why not, completing a sentence that starts with the file's path.</param>
    /// <returns>Whether the file can be edited so.</returns>
    internal static bool TryEditList(ReadOnlySpan<byte> original, string owner, string list, IReadOnlyList<string> values, bool adds, out byte[] edited, out string error)
    {
        var mark = MarkLength(original);
        var body = original[mark..].ToArray();
        edited = [];
        error = string.Empty;

        if (IsBlank(body))
        {
            edited = adds
                ? Encoding.UTF8.GetBytes(Rendered(new JsonObject { [owner] = new JsonObject { [list] = Values(values) } }, string.Empty, _defaultUnit, "\n") + "\n")
                : original.ToArray();
            return true;
        }

        var now = body;

        // Added last to first, since each goes before the first element.
        foreach (var value in adds ? values.Reverse() : values)
        {
            while (true)
            {
                if (!TryList(now, owner, list, out var place, out error))
                {
                    return false;
                }

                var at = place.Items.FindIndex(item => item.Value == value);

                if (adds && at < 0)
                {
                    now = WithValue(now, owner, list, place, value);
                }
                else if (!adds && at >= 0)
                {
                    now = Without(now, [.. place.Items.Select(item => (item.Start, item.End, item.Next))], at, place.Comments);
                    continue;
                }

                break;
            }
        }

        if (!KeepsAllBut(body, now, owner, list, values, adds))
        {
            error = "could not be edited without changing more than keypaste's part";
            return false;
        }

        edited = [.. original[..mark], .. now];
        return true;
    }

    private static JsonArray Values(IEnumerable<string> values) => [.. values.Select(value => (JsonNode)value)];

    private static byte[] WithValue(ReadOnlySpan<byte> body, string owner, string list, ListPlace place, string value)
    {
        var newLine = NewLineOf(body);
        var unit = UnitOf(body, place.Root) ?? _defaultUnit;
        var pretty = place.Root.Members.Count > 0 ? IndentIfFirstOnLine(body, place.Root.Members[0].Start) is not null : body.Contains((byte)'\n');

        if (place.Owner is not { } holder)
        {
            return Inserted(body, place.Root, owner, new JsonObject { [list] = Values([value]) }, unit, newLine, pretty);
        }

        if (place.Open < 0)
        {
            return Inserted(body, holder, list, Values([value]), unit, newLine, pretty);
        }

        var text = OneLine(JsonValue.Create(value));

        if (place.Items.Count == 0)
        {
            return Spliced(body, place.Open + 1, place.Open + 1, text);
        }

        var first = place.Items[0].Start;

        return Spliced(body, first, first, text + "," + (IndentIfFirstOnLine(body, first) is { } indent ? newLine + indent : " "));
    }

    private static bool TryList(ReadOnlySpan<byte> body, string owner, string list, out ListPlace place, out string error)
    {
        place = default!;

        if (!TryTokens(body, out var tokens, out var comments, out var root, out error))
        {
            return false;
        }

        var closes = Closes(tokens);

        if (HoldsAKeyTwice(tokens, closes))
        {
            error = "holds a key twice";
            return false;
        }

        if (root.Members.Find(member => member.Name == owner) is not { } holder)
        {
            place = new ListPlace(root, null, -1, [], comments);
            return true;
        }

        if (holder.ValueType != JsonTokenType.StartObject)
        {
            error = $"has a \"{owner}\" that is not an object";
            return false;
        }

        var inner = ObjectAt(tokens, closes, holder.ValueToken);

        if (inner.Members.Find(member => member.Name == list) is not { } held)
        {
            place = new ListPlace(root, inner, -1, [], comments);
            return true;
        }

        if (held.ValueType != JsonTokenType.StartArray)
        {
            error = $"has a \"{list}\" that is not a list";
            return false;
        }

        List<ListItem> items = [];
        var close = closes[held.ValueToken];

        for (var at = held.ValueToken + 1; at < close;)
        {
            var last = closes[at] >= 0 ? closes[at] : at;
            var value = tokens[at].Type == JsonTokenType.String ? Parsed(body[tokens[at].Start..tokens[at].End])!.GetValue<string>() : null;
            items.Add(new ListItem(value, tokens[at].Start, tokens[last].End, tokens[last + 1].Start));
            at = last + 1;
        }

        place = new ListPlace(root, inner, tokens[held.ValueToken].Start, items, comments);
        return true;
    }

    // Both files with keypaste's values taken out of the list say the same, and the new one holds them or doesn't.
    private static bool KeepsAllBut(ReadOnlySpan<byte> before, ReadOnlySpan<byte> after, string owner, string list, IReadOnlyList<string> values, bool adds)
    {
        if (Parsed(before) is not JsonObject old || Parsed(after) is not JsonObject now || (IsStrict(before) && !IsStrict(after))
            || (adds ? !ListHolds(after, owner, list, values) : ListOf(now)?.Any(IsOurs) == true))
        {
            return false;
        }

        // The object and the list keypaste made for its values go with them before comparing.
        var (madeOwner, madeList) = (!old.ContainsKey(owner), old[owner] is not JsonObject had || !had.ContainsKey(list));
        Strip(old);
        Strip(now);

        if (madeList && ListOf(now) is { Count: 0 })
        {
            ((JsonObject)now[owner]!).Remove(list);
        }

        if (madeOwner && now[owner] is JsonObject { Count: 0 })
        {
            now.Remove(owner);
        }

        return JsonNode.DeepEquals(old, now);

        JsonArray? ListOf(JsonObject root) => root[owner] is JsonObject holder ? holder[list] as JsonArray : null;

        bool IsOurs(JsonNode? item) => item is JsonValue value && value.TryGetValue<string>(out var text) && values.Contains(text, StringComparer.Ordinal);

        void Strip(JsonObject root)
        {
            if (ListOf(root) is { } held)
            {
                foreach (var item in held.Where(IsOurs).ToList())
                {
                    held.Remove(item);
                }
            }
        }
    }

    /// <summary>One element of a list: its text when it is a string, and where it stands.</summary>
    private sealed record ListItem(string? Value, int Start, int End, int Next);

    /// <summary>Where a list is: its owner is null, or its opening bracket -1, when the file has none.</summary>
    private sealed record ListPlace(ObjectSpan Root, ObjectSpan? Owner, int Open, List<ListItem> Items, List<(int Start, int End)> Comments);
}
