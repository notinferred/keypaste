using System.Buffers;
using System.Text.Json;

namespace Keypaste.Core.Upgrades;

/// <summary>
/// The kind names keypaste 1.0.0 wrote, which the vault upgrade rewrites: <c>environment</c> kept as an item's kind, and
/// <c>Password</c> and <c>Environment</c> in a smart group's kind condition; nothing else reads them.
/// </summary>
internal static class KindNameUpgrade
{
    /// <summary>What keypaste 1.0.0 kept as a project item's kind.</summary>
    internal const string FormerProject = "environment";

    /// <summary>A kind condition's value as today's name: <c>Password</c> was no kind and <c>Environment</c> a project's items.</summary>
    internal static string CurrentCondition(string value) =>
        value.Trim() switch
        {
            var named when named.Equals("Password", StringComparison.OrdinalIgnoreCase) => SmartGroups.NoKind,
            var named when named.Equals("Environment", StringComparison.OrdinalIgnoreCase) => SmartGroups.KindName(ItemKind.Project),
            _ => value,
        };

    /// <summary>The stored smart groups with every former kind name rewritten, or null when none needs it or they don't read as JSON.</summary>
    /// <param name="stored">The root group's <see cref="SmartGroups.CustomDataKey"/>.</param>
    /// <returns>The rewritten JSON, or null.</returns>
    internal static string? RewriteSmartGroups(string? stored)
    {
        if (stored is null)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(stored);
            var changed = false;
            ArrayBufferWriter<byte> buffer = new();

            using (Utf8JsonWriter writer = new(buffer))
            {
                Write(document.RootElement, writer, ref changed);
            }

            return changed ? Encoding.UTF8.GetString(buffer.WrittenSpan) : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static void Write(JsonElement element, Utf8JsonWriter writer, ref bool changed)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var kind = element.TryGetProperty("rule", out var rule) && rule.ValueKind == JsonValueKind.String && rule.GetString() == "kind-is";
                writer.WriteStartObject();

                foreach (var property in element.EnumerateObject())
                {
                    writer.WritePropertyName(property.Name);

                    if (kind && property.Name == "value" && property.Value.ValueKind == JsonValueKind.String
                        && CurrentCondition(property.Value.GetString()!) is var current && !string.Equals(current, property.Value.GetString(), StringComparison.Ordinal))
                    {
                        writer.WriteStringValue(current);
                        changed = true;
                    }
                    else
                    {
                        Write(property.Value, writer, ref changed);
                    }
                }

                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();

                foreach (var item in element.EnumerateArray())
                {
                    Write(item, writer, ref changed);
                }

                writer.WriteEndArray();
                break;
            default:
                element.WriteTo(writer);
                break;
        }
    }
}
