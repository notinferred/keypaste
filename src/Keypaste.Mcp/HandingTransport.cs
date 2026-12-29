using System.Text.Json;
using System.Threading.Channels;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace Keypaste.Mcp;

/// <summary>
/// Writes the bridge's messages to its agent, one at a time, and asks the vault's owner about a value once it is that answer's turn, so
/// nothing is waited for between the owner's yes and the write.
/// </summary>
/// <param name="inner">What writes and reads the messages, which whoever made it disposes.</param>
/// <param name="handOvers">The answers that give a value.</param>
internal sealed class HandingTransport(ITransport inner, HandOvers handOvers) : ITransport
{
    private readonly SemaphoreSlim _turn = new(1, 1);

    /// <inheritdoc/>
    public string? SessionId => inner.SessionId;

    /// <inheritdoc/>
    public ChannelReader<JsonRpcMessage> MessageReader => inner.MessageReader;

    /// <inheritdoc/>
    public async Task SendMessageAsync(JsonRpcMessage message, CancellationToken cancellationToken = default)
    {
        await _turn.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            if (message is JsonRpcResponse response && await SettledAsync(response).ConfigureAwait(false) is { } settled)
            {
                message = settled;
            }

            await inner.SendMessageAsync(message, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _turn.Release();
        }
    }

    /// <summary>The response with its value in place, or with why there is none; null leaves the refusal the library queued.</summary>
    private async ValueTask<JsonRpcResponse?> SettledAsync(JsonRpcResponse response)
    {
        try
        {
            return await handOvers.TakeAsync(response.Id).ConfigureAwait(false) is { } answer
                ? new JsonRpcResponse
                {
                    Id = response.Id,
                    Result = JsonSerializer.SerializeToNode(answer, McpJsonUtilities.DefaultOptions.GetTypeInfo<CallToolResult>()),
                    Context = response.Context,
                }
                : null;
        }
        catch (Exception)
        {
            // No yes is a no (law 7).
            return null;
        }
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        _turn.Dispose();
        return ValueTask.CompletedTask;
    }
}
