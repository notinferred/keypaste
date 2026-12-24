using System.CommandLine;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Ownership;

namespace Keypaste.Cli;

/// <summary>Reaches the process holding a vault unlocked, for the verb that acts on its session: <c>lock</c>.</summary>
/// <remarks>
/// The endpoint is found exactly as <c>keypaste run --session</c> finds it, over the per-user pipe the
/// operating system authenticates (THREATS.md T-10). Nothing here opens the vault or reads a password.
/// </remarks>
internal static class SessionPipe
{
    private static readonly TimeSpan _connectTimeout = TimeSpan.FromMilliseconds(500);

    /// <summary>The pipe the owner of <paramref name="vaultPath"/> listens on.</summary>
    internal static bool TryResolve(ParseResult line, string vaultPath, CliContext context, out string pipe, out string error)
    {
        try
        {
            var home = KeypasteHome.Resolve(context.Environment.Get(KeypasteHome.EnvironmentVariable));
            pipe = ApproverEndpoint.Resolve(
                line.GetValue(CliOptions.Approver),
                context.Environment.Get(ApproverEndpoint.EnvironmentVariable),
                VaultIdentity.Of(home, vaultPath))!;
            error = string.Empty;
            return true;
        }
        catch (ArgumentException ex)
        {
            pipe = string.Empty;
            error = $"{CliOptions.Approver.Name}: {ex.Message}";
            return false;
        }
    }

    /// <summary>Connects and attaches to the session holding the vault.</summary>
    /// <returns>
    /// The attachment; <see cref="SessionAttachment.Nobody"/> when nothing listens or the vault is
    /// locked, which both mean nothing holds it unlocked, and with <see cref="SessionAttachment.OutOfReach"/> when an app is there
    /// that this process could not reach, whose vault may be open.
    /// </returns>
    internal static Task<SessionAttachment> AttachAsync(string pipe, string vaultPath, CliContext context, CancellationToken cancellationToken) =>
        AttachAsync(pipe, vaultPath, KeypasteHome.Resolve(context.Environment.Get(KeypasteHome.EnvironmentVariable)), cancellationToken);

    /// <summary>Connects and attaches as <see cref="AttachAsync(string, string, CliContext, CancellationToken)"/> does.</summary>
    /// <param name="pipe">The pipe.</param>
    /// <param name="vaultPath">The vault.</param>
    /// <param name="home">keypaste's home, whose claim on the vault is asked where nothing answers; null asks none.</param>
    /// <param name="cancellationToken">Ends the exchange.</param>
    internal static async Task<SessionAttachment> AttachAsync(string pipe, string vaultPath, string? home, CancellationToken cancellationToken)
    {
        var (client, outOfReach) = await VaultConnection.ConnectAsync(pipe, home, vaultPath, _connectTimeout, cancellationToken);

        if (client is null)
        {
            return ApproverEndpoint.SocketPathProblem(pipe) is { } problem
                ? new SessionAttachment(null, null, $"keypaste {ApproverEndpoint.OutOfReach}: {problem}")
                : SessionAttachment.Nobody with { OutOfReach = outOfReach };
        }

        var attached = await client.AttachAsync(new AttachRequest(vaultPath), cancellationToken);

        if (attached is { Attached: true, Session: { } session })
        {
            return new SessionAttachment(client, session, Refusal: null) { OwnerVersion = attached.OwnerVersion, Edits = attached.Edits };
        }

        await client.DisposeAsync();

        return attached?.Refusal == AuditMethod.VaultLocked
            ? SessionAttachment.Nobody with { Answered = true }
            : new SessionAttachment(null, null, attached?.Reason ?? "the keypaste app did not answer");
    }
}

/// <summary>A connection attached to the session holding a vault, or why there is none.</summary>
/// <param name="Client">The attached connection, or null.</param>
/// <param name="Session">The session it attached to, or null.</param>
/// <param name="Refusal">Why an owner refused to attach, or null when it attached or nothing holds the vault.</param>
internal sealed record SessionAttachment(ApproverClient? Client, string? Session, string? Refusal) : IAsyncDisposable
{
    /// <summary>The version the attached owner reported, or null from one older than that field or when nothing attached.</summary>
    internal string? OwnerVersion { get; init; }

    /// <summary>The terminal edits the owner said it takes, or null from one older than that list.</summary>
    internal IReadOnlyList<string>? Edits { get; init; }

    /// <summary>Whether the owner said it takes an edit, by its wire word; an owner that sent no list takes none of the edits added with it.</summary>
    internal bool Takes(string edit) => Edits?.Contains(edit, StringComparer.Ordinal) == true;

    /// <summary>Whether an app is there that this process could not reach, so whether it holds the vault unlocked is unknown.</summary>
    internal bool OutOfReach { get; init; }

    /// <summary>Whether an app answered that it has the vault locked.</summary>
    internal bool Answered { get; init; }

    /// <summary>Nothing holds the vault unlocked.</summary>
    internal static SessionAttachment Nobody { get; } = new(null, null, null);

    /// <inheritdoc/>
    public ValueTask DisposeAsync() => Client?.DisposeAsync() ?? ValueTask.CompletedTask;
}
