using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Keypaste.Mcp.Tools;

/// <summary>One call's arguments, read by name; the first that is not the type asked for is kept as <see cref="Malformed"/>.</summary>
/// <param name="call">The call. One that asked for something that can't be read is malformed whatever else it says.</param>
internal sealed class ToolArguments(RequestContext<CallToolRequestParams> call)
{
    private readonly IDictionary<string, JsonElement>? _arguments = call.Params?.Arguments;
    private readonly bool _isUnreadable = ReadableRequests.IsUnreadable(call);

    /// <summary>The first argument read that was not the type its schema gives, or null.</summary>
    internal string? Malformed { get => _isUnreadable ? "arguments" : field; private set; }

    /// <summary>What is wrong with <see cref="Malformed"/>, given what a tool says of a wrong type.</summary>
    internal string Problem(string wrongType) => _isUnreadable ? "can't be read" : wrongType;

    internal string? Text(string name) => Read(name, JsonValueKind.String)?.GetString();

    /// <summary>The argument under its name, or under the one an earlier version gave it.</summary>
    internal string? Text(string name, string earlier) => Text(name) ?? Text(earlier);

    internal IReadOnlyList<string>? Texts(string name) =>
        Read(name, JsonValueKind.Array) is not { } element ? null
        : element.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String) ? [.. element.EnumerateArray().Select(item => item.GetString()!)]
        : Wrong<IReadOnlyList<string>>(name);

    internal IReadOnlyList<KeyValuePair<string, string>>? Map(string name) =>
        Read(name, JsonValueKind.Object) is not { } element ? null
        : element.EnumerateObject().All(property => property.Value.ValueKind == JsonValueKind.String) ? [.. element.EnumerateObject().Select(property => KeyValuePair.Create(property.Name, property.Value.GetString()!))]
        : Wrong<IReadOnlyList<KeyValuePair<string, string>>>(name);

    internal bool? Flag(string name)
    {
        if (_arguments is null || !_arguments.TryGetValue(name, out var element))
        {
            return null;
        }

        if (element.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            return element.GetBoolean();
        }

        Malformed ??= name;
        return null;
    }

    /// <summary>A whole number, or -1, which no bound admits, for a number that is not one.</summary>
    internal int? Number(string name) =>
        Read(name, JsonValueKind.Number) is not { } element ? null : element.TryGetInt32(out var number) ? number : -1;

    private JsonElement? Read(string name, JsonValueKind kind)
    {
        if (_arguments is null || !_arguments.TryGetValue(name, out var element))
        {
            return null;
        }

        if (element.ValueKind == kind)
        {
            return element;
        }

        Malformed ??= name;
        return null;
    }

    private T? Wrong<T>(string name)
        where T : class
    {
        Malformed ??= name;
        return null;
    }
}
