using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Keypaste.Core.Audit;
using Keypaste.Core.Clients;
using Keypaste.Core.Launch;
using Keypaste.Core.Requests;
using ModelContextProtocol.Protocol;

namespace Keypaste.Mcp.Tools;

/// <summary>One value the person or their rules allowed.</summary>
/// <param name="Address">The id it was asked for by.</param>
/// <param name="Value">The value, or an attachment's bytes as base64.</param>
/// <param name="CodeSeconds">How long a one-time code stays current; zero for anything else.</param>
internal sealed record GivenValue(KeyAddress Address, string Value, int CodeSeconds)
{
    public override string ToString() => $"GivenValue {{ Address = {Address.Id}, Value = <redacted> }}";
}

/// <summary>
/// Every answer a tool gives, each as text alone. Some clients give their model only an answer's text and some only its structured
/// part, so an answer sent as text once reaches them all and costs the conversation once.
/// </summary>
internal static class ToolResults
{
    // Names and values are sanitized or the person's own, and the answer is never put in a page, so other alphabets stay readable.
    private static readonly JsonWriterOptions _written = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>A change that was made.</summary>
    internal static CallToolResult Done => Said("""{"status":"done"}""");

    internal static CallToolResult Refuse(string explanation) => Said(explanation, isError: true);

    /// <summary>A denial: the person's own no is an answer, their silence so far may still become one, and anything else is an error the client can show as one.</summary>
    internal static CallToolResult Denied(Verdict verdict, string explanation)
    {
        var answer = Said(explanation, isError: verdict.Method != AuditMethod.Prompt && !verdict.AwaitsPerson);
        answer.Meta = Status(McpCheckStatus.Denied);
        return answer;
    }

    /// <summary>Values the agent may read, each under its key's or field's name, or under its id where two share a name.</summary>
    internal static CallToolResult Allowed(IReadOnlyList<GivenValue> values)
    {
        var names = values.Select(given => given.Address.Attachment ?? given.Address.Field).ToList();
        var isUnique = names.Distinct(StringComparer.Ordinal).Count() == names.Count;

        var answer = Said(Json(writer =>
        {
            writer.WriteString("status", "allowed");
            writer.WriteStartObject("values");

            for (var at = 0; at < values.Count; at++)
            {
                writer.WriteString(isUnique ? names[at] : values[at].Address.Id, values[at].Value);
            }

            writer.WriteEndObject();

            if (values.Any(given => given.Address.Attachment is not null))
            {
                writer.WriteString("encoding", "base64");
            }

            if (values.FirstOrDefault(given => given.CodeSeconds > 0) is { } code)
            {
                writer.WriteNumber("code_expires_in", code.CodeSeconds);
            }
        }));

        // Beside the answer, where no model reads it, so the app's connection check never has to read a value to learn it was given one.
        answer.Meta = Status(McpCheckStatus.Allowed);
        return answer;
    }

    /// <summary>A value the vault now holds, by where it is and the id to use it by; never the value.</summary>
    internal static CallToolResult Saved(string? where, string? reference) => Said(Json(writer =>
    {
        writer.WriteString("status", "saved");

        if (reference is { Length: > 0 })
        {
            writer.WriteString("id", reference);
        }
        else
        {
            writer.WriteString("where", where);
        }
    }));

    /// <summary>A value the person typed for one run, which the agent was not given.</summary>
    internal static CallToolResult TypedForOneRun(string next) => Said(Json(writer =>
    {
        writer.WriteString("status", "typed for one run");
        writer.WriteString("next", next);
    }));

    /// <summary>A command's result: how it ended and what it used, then what it printed, which is never keypaste's own words.</summary>
    internal static CallToolResult Ran(RunReply run, int? exitCode, int timeoutSeconds, ScrubbedText stdout, ScrubbedText stderr)
    {
        var text = new StringBuilder(Json(writer =>
        {
            if (exitCode is { } code)
            {
                writer.WriteNumber("exit", code);
            }
            else
            {
                writer.WriteNumber("stopped_after_seconds", timeoutSeconds);
            }

            writer.WriteStartArray("used");

            foreach (var name in run.Set.Keys)
            {
                writer.WriteStringValue(name);
            }

            writer.WriteEndArray();

            if (run.LeftOut.Count > 0)
            {
                writer.WriteStartArray("left_out");
                run.LeftOut.ToList().ForEach(writer.WriteStringValue);
                writer.WriteEndArray();
                writer.WriteString("why", ToolText.LeftOut);
            }

            if (run.Expired.Count > 0)
            {
                writer.WriteStartArray("expired");
                run.Expired.ToList().ForEach(writer.WriteStringValue);
                writer.WriteEndArray();
            }

            if (stdout.Replacements + stderr.Replacements is > 0 and var hidden)
            {
                writer.WriteNumber("hidden", hidden);
            }
        }));

        text.Append('\n').Append(ToolText.OutputFollows).Append('\n').Append(stdout.Text);

        if (stderr.Text.Length > 0)
        {
            text.Append("\n--- stderr ---\n").Append(stderr.Text);
        }

        return Said(text.ToString());
    }

    internal static CallToolResult Said(string text, bool isError = false) => new()
    {
        IsError = isError,
        Content = [new TextContentBlock { Text = text }],
    };

    internal static string Json(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>(256);

        using (var writer = new Utf8JsonWriter(buffer, _written))
        {
            writer.WriteStartObject();
            write(writer);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static JsonObject Status(string status) => new() { [McpCheckStatus.Key] = status };
}
