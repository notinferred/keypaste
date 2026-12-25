using System.Text.Json;
using System.Text.Json.Serialization;

namespace Keypaste.Mcp.Tools;

/// <summary>Writes a schema without reflection, which trimming forbids.</summary>
[JsonSerializable(typeof(JsonElement))]
internal sealed partial class ToolSchemaContext : JsonSerializerContext;
