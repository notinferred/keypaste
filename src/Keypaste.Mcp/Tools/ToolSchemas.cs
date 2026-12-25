using System.Text.Json;

namespace Keypaste.Mcp.Tools;

/// <summary>
/// The agent-facing input contracts, written out rather than generated from a method's signature, so that a contract changes only when
/// somebody edits it, under review.
/// </summary>
/// <remarks>
/// A client reads these into its conversation, so a description is there only where the name does not say enough. They are advisory, since
/// no client has to validate against them: every bound is checked again by the bridge and by the vault's owner.
/// </remarks>
internal static class ToolSchemas
{
    private const string _reason = """
        "reason":{"type":"string","description":"Shown to the person: what it's for."}
        """;

    private const string _vault = """
        ,"vault":{"type":"string","description":"The vault's name, when more than one could hold it."}
        """;

    internal static JsonElement Find(bool several) => Of("""
        "text":{"type":"string","description":"A key's name, a host, or words from an item's name."},
        "project":{"type":"string"},
        "after":{"type":"string","description":"From a result that had more."}
        """, several);

    internal static JsonElement Run(bool several) => Of($$"""
        "command":{"type":"array","items":{"type":"string"},"description":"The program, then each argument."},
        "directory":{"type":"string","description":"Absolute path."},
        "project":{"type":"string"},
        "environment":{"type":"string","description":"Defaults to dev."},
        "keys":{"type":"array","items":{"type":"string"},"description":"Only these; all when left out."},
        "env":{"type":"object","additionalProperties":{"type":"string"},"description":"Variable name to id, instead of project."},
        "timeout":{"type":"integer","description":"Seconds, up to 600. Defaults to 120."},
        {{_reason}}
        """, several, "command", "directory", "reason");

    internal static JsonElement Ask(bool several) => Of($$"""
        "ids":{"type":"array","items":{"type":"string"},"minItems":1,"maxItems":4,"description":"Ids from find."},
        {{_reason}}
        """, several, "ids", "reason");

    internal static JsonElement Save(bool several) => Of($$"""
        "project":{"type":"string"},
        "environment":{"type":"string","description":"Defaults to dev."},
        "key":{"type":"string"},
        "item":{"type":"string","description":"Instead of project: the item's path, such as work/github."},
        "field":{"type":"string"},
        "value":{"type":"string"},
        {{_reason}}
        """, several, "reason");

    internal static JsonElement Change(bool several) => Of($$"""
        "id":{"type":"string"},
        "do":{"enum":["trash","expire","delete","needs-update","clear"]},
        "on":{"type":"string","description":"With expire: yyyy-MM-dd. Today when left out."},
        {{_reason}}
        """, several, "id", "do", "reason");

    private static JsonElement Of(string properties, bool several, params string[] required)
    {
        var needed = required.Length == 0 ? string.Empty : $",\"required\":[{string.Join(',', required.Select(name => $"\"{name}\""))}]";

        using var document = JsonDocument.Parse($"{{\"type\":\"object\",\"properties\":{{{properties}{(several ? _vault : string.Empty)}}}{needed},\"additionalProperties\":false}}");

        // Written again without the source's line breaks, which every connection would otherwise pay for.
        using var compact = JsonDocument.Parse(JsonSerializer.Serialize(document.RootElement, ToolSchemaContext.Default.JsonElement));
        return compact.RootElement.Clone();
    }
}
