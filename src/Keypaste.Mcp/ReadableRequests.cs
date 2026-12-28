using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Keypaste.Mcp;

/// <summary>
/// Lets a tool answer a call the SDK can't read, which it would otherwise end before any tool runs, and so without the line every
/// request for a value leaves (docs/security-model.md law 3).
/// </summary>
/// <remarks>
/// What the caller says of itself, in <c>_meta</c>, is left out where it can't be read. What it asks for is never mended: the call is
/// marked, and its tool refuses it whatever else it says.
/// </remarks>
internal static class ReadableRequests
{
    private const string _meta = "_meta";
    private const string _arguments = "arguments";
    private const string _unreadable = "keypaste.unreadable";

    /// <summary>Passes each message on, a tool call once it is readable.</summary>
    internal static McpMessageHandler Filter(McpMessageHandler next) => (context, cancellationToken) =>
    {
        if (context.JsonRpcMessage is JsonRpcRequest { Method: RequestMethods.ToolsCall, Params: JsonObject call } request && Readable(call) is { } readable)
        {
            request.Params = readable.Call;

            if (!readable.IsWhole)
            {
                context.Items[_unreadable] = true;
            }
        }

        return next(context, cancellationToken);
    };

    /// <summary>Whether something the call asks for could not be read, so that it must be refused.</summary>
    internal static bool IsUnreadable(MessageContext call) => call.Items.ContainsKey(_unreadable);

    /// <summary>The call with only what can be read, and whether that is all it asked for; null for one to pass on as it is.</summary>
    private static (JsonObject Call, bool IsWhole)? Readable(JsonObject call)
    {
        if (Properties(call, out var isWhole) is not { } said)
        {
            return null;
        }

        JsonObject readable = [];

        foreach (var (name, value) in said)
        {
            if (name == _meta)
            {
                readable[name] = value is null ? null : Own(value);
            }
            else if (name == _arguments && value is not null)
            {
                readable[name] = Asked(value, out var isRead);
                isWhole &= isRead;
            }
            else if (IsReadable(value))
            {
                readable[name] = value?.DeepClone();
            }
            else
            {
                isWhole = false;
            }
        }

        return (readable, isWhole);
    }

    /// <summary>What a call says, by name, each once; null when a name in it can't be read, which hides them all.</summary>
    private static IReadOnlyList<KeyValuePair<string, JsonNode?>>? Properties(JsonObject call, out bool isWhole)
    {
        isWhole = true;

        if (IsNamed(call))
        {
            return [.. call];
        }

        if (!IsReadable(call))
        {
            return null;
        }

        using var sent = JsonDocument.Parse(call.ToJsonString());
        var named = sent.RootElement.EnumerateObject().GroupBy(property => property.Name).ToList();
        isWhole = named.All(each => each.Key == _meta || each.Count() == 1);

        // A tool is still named by a name given twice, so that the call leaves its line; the call is refused.
        return [.. named.Where(each => each.Key != _meta || each.Count() == 1).Select(each => KeyValuePair.Create(each.Key, JsonNode.Parse(each.Last().Value.GetRawText())))];
    }

    /// <summary>What a caller says of itself that can be read; a name in it given twice says nothing, since neither can be told to be the one meant.</summary>
    private static JsonObject Own(JsonNode meta) =>
        meta is JsonObject said && IsNamed(said)
            ? new JsonObject(said.Where(each => IsReadable(each.Value, namesToo: true)).Select(each => KeyValuePair.Create(each.Key, each.Value?.DeepClone())))
            : [];

    /// <summary>The arguments that can be read, for the refusal's line.</summary>
    private static JsonObject Asked(JsonNode arguments, out bool isRead)
    {
        if (arguments is not JsonObject said || !IsNamed(said))
        {
            isRead = false;
            return [];
        }

        isRead = said.All(each => IsReadable(each.Value));
        return new JsonObject(said.Where(each => IsReadable(each.Value)).Select(each => KeyValuePair.Create(each.Key, each.Value?.DeepClone())));
    }

    // A name given twice, or with half a character in it, hides every one beside it.
    private static bool IsNamed(JsonObject said) => Reads(() => said.Count);

    // Half a character ends the writing of a value.
    private static bool IsReadable(JsonNode? value, bool namesToo = false) =>
        value is null || (Reads(() => value.ToJsonString().Length) && (!namesToo || value is not JsonObject said || IsNamed(said)));

    private static bool Reads(Func<int> read)
    {
        try
        {
            _ = read();
            return true;
        }
        catch (Exception unreadable) when (unreadable is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }
}
