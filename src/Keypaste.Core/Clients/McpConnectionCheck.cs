using System.Buffers;
using System.Diagnostics;
using System.Text.Json;

namespace Keypaste.Core.Clients;

/// <summary>An entry the bridge listed, as the check can ask for it.</summary>
/// <param name="Id">The id the request names: a project's key, or an item's handle and field.</param>
/// <param name="Name">What the bridge calls it, sanitized, for a person to read.</param>
/// <param name="Field">The field the check asks for: <c>password</c> when the item has one, otherwise the first it names, or the project's key.</param>
public sealed record McpListedEntry(string Id, string Name, string Field);

/// <summary>What the bridge's listing returned.</summary>
/// <param name="Entries">The exposed entries, empty when the listing was refused or failed.</param>
/// <param name="Problem">Why there is no listing: the bridge's refusal or what went wrong; null when it listed.</param>
public sealed record McpCheckListing(IReadOnlyList<McpListedEntry> Entries, string? Problem);

/// <summary>How the check's credential request ended.</summary>
public enum McpCheckOutcome
{
    /// <summary>The bridge released the field; the check discarded it unread.</summary>
    Granted,

    /// <summary>The bridge answered with a refusal, such as a person pressing Deny.</summary>
    Denied,

    /// <summary>No answer came back: the bridge exited, timed out or spoke something else.</summary>
    Failed,
}

/// <summary>The answer to the check's one credential request, never carrying the value.</summary>
/// <param name="Outcome">Granted, denied or failed.</param>
/// <param name="Said">The first line of the refusal or failure; empty on a grant.</param>
public sealed record McpCheckAnswer(McpCheckOutcome Outcome, string Said);

/// <summary>
/// Starts the bridge exactly as a client was told to, and asks it what a client would.
/// </summary>
/// <remarks>
/// <para>
/// A check that only opened the vault's endpoint would prove the endpoint, not the connection:
/// the bridge's arguments, its exposure, its audit log and the MCP handshake would all go
/// untested. So this starts <see cref="McpServerRegistration.CommandLine"/> as a child process with
/// this process's environment, which is what places its audit records and its endpoint beside the
/// app's, and speaks newline-delimited JSON-RPC over its standard streams.
/// </para>
/// <para>
/// Hand-written over <see cref="System.Text.Json"/> rather than the MCP SDK's client, so the
/// desktop takes no dependency the bridge alone was allowed. It speaks the three messages
/// a client needs and nothing else.
/// </para>
/// <para>
/// <b>The released value is never read.</b> A grant's reply is parsed in place from the bytes it
/// arrived in; only the error flag and the lifetime are taken from it, and the buffer is zeroed
/// before it is returned to the pool. No string ever holds the value.
/// </para>
/// </remarks>
public sealed class McpConnectionCheck : IAsyncDisposable
{
    /// <summary>What the check calls itself in <c>initialize</c>, and so in the prompt and the audit log.</summary>
    public const string ClientName = "keypaste-check";

    /// <summary>The reason the prompt shows the person for the check's request.</summary>
    public const string Reason = "Connection check from the keypaste app. The value is discarded unread.";

    /// <summary>How long the handshake and the listing may take.</summary>
    public static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(10);

    /// <summary>How long the credential request may wait: longer than the prompt window gives a person.</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(60);

    private const string _protocolVersion = "2025-11-25";
    private const int _maximumLine = 1024 * 1024;
    private const int _stderrKept = 4096;

    private readonly Stream _toServer;
    private readonly Stream _fromServer;
    private readonly Process? _process;
    private readonly Task<string> _stderr;
    private readonly TimeProvider _clock;
    private byte[] _buffer = ArrayPool<byte>.Shared.Rent(16 * 1024);
    private int _buffered;
    private int _nextId = 1;
    private bool _initialized;
    private bool _disposed;

    /// <summary>Speaks to a bridge over streams somebody else owns.</summary>
    /// <param name="toServer">What the bridge reads.</param>
    /// <param name="fromServer">What the bridge writes.</param>
    /// <param name="clock">What the deadlines are measured by; the system clock when null.</param>
    public McpConnectionCheck(Stream toServer, Stream fromServer, TimeProvider? clock = null)
        : this(toServer, fromServer, process: null, Task.FromResult(string.Empty), clock ?? TimeProvider.System)
    {
    }

    private McpConnectionCheck(Stream toServer, Stream fromServer, Process? process, Task<string> stderr, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(toServer);
        ArgumentNullException.ThrowIfNull(fromServer);

        _toServer = toServer;
        _fromServer = fromServer;
        _process = process;
        _stderr = stderr;
        _clock = clock;
    }

    /// <summary>Starts the bridge <paramref name="registration"/> describes.</summary>
    /// <returns>The check, or null when the executable could not be started.</returns>
    public static McpConnectionCheck? Start(McpServerRegistration registration)
    {
        ArgumentNullException.ThrowIfNull(registration);

        var line = registration.CommandLine();
        var info = new ProcessStartInfo(line[0])
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        foreach (var argument in line.Skip(1))
        {
            info.ArgumentList.Add(argument);
        }

        Process? process;
        try
        {
            process = Process.Start(info);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }

        return process is null
            ? null
            : new McpConnectionCheck(
                process.StandardInput.BaseStream,
                process.StandardOutput.BaseStream,
                process,
                KeepStart(process.StandardError),
                TimeProvider.System);
    }

    /// <summary>Introduces the check and asks the bridge for the names it may list.</summary>
    public async Task<McpCheckListing> ListAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        using var timeout = new CancellationTokenSource(StepTimeout, _clock);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);

        try
        {
            if (!_initialized)
            {
                using var hello = await CallAsync("initialize", Initialize, deadline.Token).ConfigureAwait(false);
                if (Failure(hello) is { } refused)
                {
                    return new McpCheckListing([], refused);
                }

                await SendAsync(writer =>
                {
                    writer.WriteString("jsonrpc", "2.0");
                    writer.WriteString("method", "notifications/initialized");
                }, deadline.Token).ConfigureAwait(false);
                _initialized = true;
            }

            var (overview, refusal) = await FindAsync(_ => { }, deadline.Token).ConfigureAwait(false);

            if (overview is null)
            {
                return new McpCheckListing([], refusal);
            }

            using (overview)
            {
                // An agent that sees only projects is shown no item of its own to ask for, so the check asks for a project's key.
                if (Items(overview.RootElement) is { Count: > 0 } items || FirstProject(overview.RootElement) is not { } project)
                {
                    return new McpCheckListing(Items(overview.RootElement), Problem: null);
                }

                var (keys, unread) = await FindAsync(writer => writer.WriteString("project", project), deadline.Token).ConfigureAwait(false);

                using (keys)
                {
                    return keys is null ? new McpCheckListing([], unread) : new McpCheckListing(Keys(keys.RootElement, project), Problem: null);
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new McpCheckListing([], Invariant($"keypaste mcp did not answer within {StepTimeout.TotalSeconds:0} seconds"));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            return new McpCheckListing([], await Broken(ex).ConfigureAwait(false));
        }
    }

    /// <summary>Asks for the listed field of <paramref name="entry"/>, which a person decides.</summary>
    public async Task<McpCheckAnswer> RequestAsync(McpListedEntry entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ObjectDisposedException.ThrowIf(_disposed, this);

        using var timeout = new CancellationTokenSource(RequestTimeout, _clock);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);

        try
        {
            var reply = await CallToolAsync(
                "ask",
                writer =>
                {
                    writer.WriteStartArray("ids");
                    writer.WriteStringValue(entry.Id);
                    writer.WriteEndArray();
                    writer.WriteString("reason", Reason);
                },
                deadline.Token).ConfigureAwait(false);

            using (reply)
            {
                if (Failure(reply) is { } failed)
                {
                    return new McpCheckAnswer(McpCheckOutcome.Failed, failed);
                }

                // Only what the answer says of itself, and on a refusal its words: any other answer's text could hold the value,
                // so it is never turned into a string.
                var result = reply.Document!.RootElement.GetProperty("result");
                var status = result.TryGetProperty("_meta", out var meta) ? Text(meta, McpCheckStatus.Key) : string.Empty;

                return status == McpCheckStatus.Allowed ? new McpCheckAnswer(McpCheckOutcome.Granted, string.Empty)
                    : status == McpCheckStatus.Denied || IsError(result) ? new McpCheckAnswer(McpCheckOutcome.Denied, ToolText(result))
                    : new McpCheckAnswer(McpCheckOutcome.Failed, "keypaste mcp answered without saying whether it was allowed");
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new McpCheckAnswer(
                McpCheckOutcome.Failed,
                Invariant($"no answer within {RequestTimeout.TotalSeconds:0} seconds"));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            return new McpCheckAnswer(McpCheckOutcome.Failed, await Broken(ex).ConfigureAwait(false));
        }
    }

    /// <summary>Ends the bridge: its input closes, and it is killed if it does not exit.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        try
        {
            await _toServer.DisposeAsync().ConfigureAwait(false);
        }
        catch (IOException)
        {
            // The bridge already went away.
        }

        if (_process is not null)
        {
            using var grace = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                await _process.WaitForExitAsync(grace.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    _process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                    // Exited between the wait and here.
                }
            }

            _process.Dispose();
        }

        CryptographicOperations.ZeroMemory(_buffer);
        ArrayPool<byte>.Shared.Return(_buffer);
        _buffer = [];
    }

    private static void Initialize(Utf8JsonWriter writer)
    {
        writer.WriteString("protocolVersion", _protocolVersion);
        writer.WriteStartObject("capabilities");
        writer.WriteEndObject();
        writer.WriteStartObject("clientInfo");
        writer.WriteString("name", ClientName);
        writer.WriteString("version", CoreInfo.Version);
        writer.WriteEndObject();
    }

    private Task<Reply> CallToolAsync(string tool, Action<Utf8JsonWriter> arguments, CancellationToken cancellationToken) =>
        CallAsync(
            "tools/call",
            writer =>
            {
                writer.WriteString("name", tool);
                writer.WriteStartObject("arguments");
                arguments(writer);
                writer.WriteEndObject();
            },
            cancellationToken);

    private async Task<Reply> CallAsync(string method, Action<Utf8JsonWriter> parameters, CancellationToken cancellationToken)
    {
        var id = _nextId++;

        await SendAsync(writer =>
        {
            writer.WriteString("jsonrpc", "2.0");
            writer.WriteNumber("id", id);
            writer.WriteString("method", method);
            writer.WriteStartObject("params");
            parameters(writer);
            writer.WriteEndObject();
        }, cancellationToken).ConfigureAwait(false);

        while (true)
        {
            if (await ReadLineAsync(cancellationToken).ConfigureAwait(false) is not var (line, length))
            {
                return new Reply(null, null, await Exited().ConfigureAwait(false));
            }

            if (length == 0)
            {
                ArrayPool<byte>.Shared.Return(line);
                continue;
            }

            var reply = Parse(line, length);
            if (reply.Document is null)
            {
                return reply;
            }

            if (reply.Document.RootElement.TryGetProperty("id", out var answered)
                && answered.ValueKind == JsonValueKind.Number
                && answered.TryGetInt32(out var number)
                && number == id)
            {
                return reply;
            }

            // A notification or a request of the server's own; the check answers none of them.
            reply.Dispose();
        }
    }

    private async Task SendAsync(Action<Utf8JsonWriter> message, CancellationToken cancellationToken)
    {
        var output = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(output))
        {
            writer.WriteStartObject();
            message(writer);
            writer.WriteEndObject();
        }

        output.Write("\n"u8);
        await _toServer.WriteAsync(output.WrittenMemory, cancellationToken).ConfigureAwait(false);
        await _toServer.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads one line into a pooled array the reply owns, or null at the end of the stream.</summary>
    private async Task<(byte[] Line, int Length)?> ReadLineAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            var newline = Array.IndexOf(_buffer, (byte)'\n', 0, _buffered);
            if (newline >= 0)
            {
                var line = ArrayPool<byte>.Shared.Rent(Math.Max(newline, 1));
                Array.Copy(_buffer, line, newline);

                var rest = _buffered - newline - 1;
                Array.Copy(_buffer, newline + 1, _buffer, 0, rest);
                CryptographicOperations.ZeroMemory(_buffer.AsSpan(rest, _buffered - rest));
                _buffered = rest;

                return (line, newline);
            }

            if (_buffered == _buffer.Length)
            {
                if (_buffer.Length >= _maximumLine)
                {
                    throw new InvalidDataException("keypaste mcp sent a line longer than the check reads");
                }

                var larger = ArrayPool<byte>.Shared.Rent(_buffer.Length * 2);
                Array.Copy(_buffer, larger, _buffered);
                CryptographicOperations.ZeroMemory(_buffer);
                ArrayPool<byte>.Shared.Return(_buffer);
                _buffer = larger;
            }

            var read = await _fromServer.ReadAsync(_buffer.AsMemory(_buffered), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return null;
            }

            _buffered += read;
        }
    }

    private static Reply Parse(byte[] line, int length)
    {
        try
        {
            return new Reply(JsonDocument.Parse(line.AsMemory(0, length)), line, Problem: null);
        }
        catch (JsonException)
        {
            CryptographicOperations.ZeroMemory(line);
            ArrayPool<byte>.Shared.Return(line);
            return new Reply(null, null, "keypaste mcp sent something that is not JSON-RPC");
        }
    }

    private static string? Failure(Reply reply)
    {
        if (reply.Document is null)
        {
            return reply.Problem;
        }

        var root = reply.Document.RootElement;
        if (root.TryGetProperty("error", out var error))
        {
            return error.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String
                ? FirstLine(message.GetString())
                : "keypaste mcp answered with an error";
        }

        return root.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.Object
            ? null
            : "keypaste mcp answered with no result";
    }

    private static bool IsError(JsonElement result) =>
        result.TryGetProperty("isError", out var flag) && flag.ValueKind == JsonValueKind.True;

    /// <summary>The first line of a refusal's text. Only ever called on a result that released nothing.</summary>
    private static string ToolText(JsonElement result) =>
        FirstLine(Said(result)) is { Length: > 0 } said ? said : "keypaste mcp refused without saying why";

    /// <summary>An answer's text. Only ever called on a lookup or a refusal, which hold no value.</summary>
    private static string Said(JsonElement result)
    {
        if (result.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
        {
            foreach (var block in content.EnumerateArray())
            {
                if (block.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
                {
                    return text.GetString() ?? string.Empty;
                }
            }
        }

        return string.Empty;
    }

    /// <summary>One lookup's answer, which is JSON in its text, or why there is none.</summary>
    private async Task<(JsonDocument? Answer, string? Problem)> FindAsync(Action<Utf8JsonWriter> arguments, CancellationToken cancellationToken)
    {
        using var reply = await CallToolAsync("find", arguments, cancellationToken).ConfigureAwait(false);

        if (Failure(reply) is { } failed)
        {
            return (null, failed);
        }

        var result = reply.Document!.RootElement.GetProperty("result");

        if (IsError(result))
        {
            return (null, ToolText(result));
        }

        try
        {
            return (JsonDocument.Parse(Said(result)), null);
        }
        catch (JsonException)
        {
            // Words in place of names: there is nothing this agent can see.
            return (JsonDocument.Parse("{}"), null);
        }
    }

    private static List<McpListedEntry> Items(JsonElement overview)
    {
        List<McpListedEntry> entries = [];

        foreach (var item in Elements(overview, "items"))
        {
            var (id, name) = (Text(item, "id"), Text(item, "name"));
            var fields = Strings(item, "fields");

            // An item with no field has nothing the check could ask for.
            if (id.Length > 0 && name.Length > 0 && fields.Count > 0)
            {
                var field = fields.Contains("password") ? "password" : fields[0];
                entries.Add(new McpListedEntry($"{id}#{field}", name, field));
            }
        }

        return entries;
    }

    private static string? FirstProject(JsonElement overview) =>
        Elements(overview, "projects").Select(project => Text(project, "name")).FirstOrDefault(name => name.Length > 0);

    private static List<McpListedEntry> Keys(JsonElement found, string project) =>
        [
            .. from environment in Elements(found, "environments")
               from key in Strings(environment, "keys")
               let name = Text(environment, "name")
               select new McpListedEntry(KpReferences.For(project, name, key), $"{project}/{name}/{key}", key),
        ];

    private static IEnumerable<JsonElement> Elements(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var listed) && listed.ValueKind == JsonValueKind.Array
            ? listed.EnumerateArray().Where(each => each.ValueKind == JsonValueKind.Object)
            : [];

    private static List<string> Strings(JsonElement element, string property) =>
        element.TryGetProperty(property, out var listed) && listed.ValueKind == JsonValueKind.Array
            ? [.. listed.EnumerateArray().Where(each => each.ValueKind == JsonValueKind.String).Select(each => each.GetString()!)]
            : [];

    private static string Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static string FirstLine(string? text) =>
        (text ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.Length > 0) ?? string.Empty;

    /// <summary>A write to a bridge that has gone, or a line too long to be an answer.</summary>
    private async Task<string> Broken(Exception ex) =>
        ex is InvalidDataException ? ex.Message : await Exited().ConfigureAwait(false);

    private async Task<string> Exited()
    {
        var said = FirstLine(await _stderr.ConfigureAwait(false));
        return said.Length > 0 ? $"keypaste mcp exited: {said}" : "keypaste mcp exited without answering";
    }

    /// <summary>Keeps the start of what the bridge writes to stderr, and drains the rest.</summary>
    private static async Task<string> KeepStart(StreamReader stderr)
    {
        var kept = new StringBuilder();
        var chunk = new char[1024];
        int read;
        while ((read = await stderr.ReadAsync(chunk).ConfigureAwait(false)) > 0)
        {
            if (kept.Length < _stderrKept)
            {
                kept.Append(chunk, 0, Math.Min(read, _stderrKept - kept.Length));
            }
        }

        return kept.ToString();
    }

    /// <summary>A parsed reply over the pooled line it was read into, zeroed when disposed.</summary>
    private sealed record Reply(JsonDocument? Document, byte[]? Line, string? Problem) : IDisposable
    {
        public void Dispose()
        {
            Document?.Dispose();
            if (Line is not null)
            {
                CryptographicOperations.ZeroMemory(Line);
                ArrayPool<byte>.Shared.Return(Line);
            }
        }
    }
}
