using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Ownership;

namespace Keypaste.Core.Health;

/// <summary>What asking the vault's pipe found.</summary>
public enum OwnerAnswer
{
    /// <summary>No vault is named or chosen, so nothing was asked.</summary>
    NoVault,

    /// <summary><c>KEYPASTE_APPROVER</c> is not a pipe name keypaste accepts.</summary>
    InvalidPipe,

    /// <summary>Nothing listens on the vault's pipe.</summary>
    NothingListening,

    /// <summary>An app is there and this process could not reach it, so whether it holds the vault open is unknown.</summary>
    OutOfReach,

    /// <summary>The owner attached the connection: it holds the vault unlocked.</summary>
    Unlocked,

    /// <summary>The owner holds the vault locked.</summary>
    Locked,

    /// <summary>The process that answered holds another vault.</summary>
    OtherVault,

    /// <summary>Something listens, and gave no answer this keypaste reads.</summary>
    NoAnswer,
}

/// <summary>Whether the keypaste app has the vault open and answers, and its version.</summary>
/// <param name="Answer">What the pipe found.</param>
/// <param name="Kind">Who holds the vault, as its claim names it, for display only; null when none is named.</param>
/// <param name="Version">The version the owner gave, or null when it gave none or nothing answered.</param>
/// <param name="Finding">What doctor says of it.</param>
/// <remarks>
/// The owner is attached to as <c>lock</c> does, with no AI tool's name, so it counts no agent; nothing
/// else is asked. The pipe a locked app listens on for agents is never reached.
/// </remarks>
public sealed record OwnerReading(OwnerAnswer Answer, OwnerKind? Kind, string? Version, HealthFinding Finding)
{
    private const string _subject = "owner";

    private static readonly TimeSpan _connectWait = TimeSpan.FromMilliseconds(500);

    private static readonly TimeSpan _answerWait = TimeSpan.FromSeconds(10);

    /// <summary>Asks the process holding <paramref name="vault"/> whether it answers, attaching and nothing more.</summary>
    /// <param name="scope">What to look at.</param>
    /// <param name="vault">The vault's full path, or null when none is named or chosen.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <returns>What the pipe found.</returns>
    /// <exception cref="OperationCanceledException">The wait was cancelled.</exception>
    public static async Task<OwnerReading> AskAsync(HealthScope scope, string? vault, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);

        if (vault is null)
        {
            return new OwnerReading(OwnerAnswer.NoVault, Kind: null, Version: null, Said(HealthStatus.Note, "no vault to ask about", fix: null));
        }

        var home = KeypasteHome.Resolve(scope.Home);
        var kind = VaultClaim.HolderOf(home, vault)?.Kind;
        var named = scope.Environment(ApproverEndpoint.EnvironmentVariable);
        var elsewhere = $"unset {ApproverEndpoint.EnvironmentVariable}, or point it at the keypaste app with {vault} open";

        if (named is { Length: > 0 } && !ApproverEndpoint.IsValidName(named, out var error))
        {
            return Found(OwnerAnswer.InvalidPipe, version: null, HealthStatus.Fix, $"{ApproverEndpoint.EnvironmentVariable} is not a pipe name keypaste accepts: {error}", elsewhere);
        }

        var pipe = ApproverEndpoint.Resolve(null, named, VaultIdentity.Of(home, vault))!;
        var (connected, outOfReach) = await VaultConnection.ConnectAsync(pipe, home, vault, _connectWait, cancellationToken).ConfigureAwait(false);
        await using var client = connected;

        if (client is null && ApproverEndpoint.SocketPathProblem(pipe) is { } problem)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Found(OwnerAnswer.OutOfReach, version: null, HealthStatus.Fix, $"keypaste {ApproverEndpoint.OutOfReach} with the vault open: {problem}", fix: null);
        }

        if (outOfReach)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Found(OwnerAnswer.OutOfReach, version: null, HealthStatus.Fix, $"{ApproverEndpoint.OutOfReach}, which may have the vault open", named is { Length: > 0 } ? elsewhere : ReachAgain(OperatingSystem.IsWindows() && Environment.IsPrivilegedProcess));
        }

        if (client is null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Found(OwnerAnswer.NothingListening, version: null, HealthStatus.Note, KeypasteHome.Using(scope.Home) is { } used
                    ? $"no keypaste app {used} has the vault open; agents that use it are refused"
                    : "no keypaste app has the vault open; agents are refused",
                "open the keypaste app and unlock it");
        }

        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        bounded.CancelAfter(_answerWait);

        var reply = await client.AttachAsync(new AttachRequest(vault), bounded.Token).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        return reply switch
        {
            { Attached: true } => Found(OwnerAnswer.Unlocked, reply.OwnerVersion, HealthStatus.Ok, $"{Holder(kind)} has the vault unlocked and answers", fix: null),
            { Refusal: AuditMethod.VaultLocked } => Found(OwnerAnswer.Locked, reply.OwnerVersion, HealthStatus.Note, $"{Holder(kind)} has the vault open, locked; agents are refused", "unlock it in the keypaste app"),
            { Refusal: AuditMethod.NoSession } => Found(OwnerAnswer.OtherVault, reply.OwnerVersion, HealthStatus.Fix, "the keypaste process that answered has a different vault open", elsewhere),
            { Older: OlderSide.Caller } => Found(OwnerAnswer.NoAnswer, version: null, HealthStatus.Fix, $"{Holding(kind)} is newer than this keypaste", "update this keypaste"),
            { Older: OlderSide.App } => Found(OwnerAnswer.NoAnswer, version: null, HealthStatus.Fix, $"{Holding(kind)} is older than this keypaste", _updateOrRestart),
            _ => Found(OwnerAnswer.NoAnswer, version: null, HealthStatus.Fix, $"{Holding(kind)} did not answer; it may be older than this keypaste", _updateOrRestart),
        };

        OwnerReading Found(OwnerAnswer answer, string? version, HealthStatus status, string says, string? fix) =>
            new(answer, kind, version, Said(status, says, fix));
    }

    /// <summary>The process with the vault open, as a sentence names it.</summary>
    internal static string Holding(OwnerKind? kind) => kind switch
    {
        OwnerKind.DesktopApp => "the keypaste app with the vault open",
        _ => "the keypaste process with the vault open",
    };

    /// <summary>What to do about an app out of reach. On Windows an administrator terminal is refused by an app opened normally, however often either is opened again.</summary>
    /// <param name="fromAdministrator">Whether this terminal runs as administrator on Windows.</param>
    internal static string ReachAgain(bool fromAdministrator) => fromAdministrator
        ? $"open a terminal that isn't run as administrator; if that doesn't help, {Restart}"
        : $"{Restart}; if that doesn't help, open a new terminal";

    private const string _updateOrRestart = $"update it, or {Restart} if you already did";

    /// <summary>How to start the process with the vault open again.</summary>
    internal const string Restart = "quit the keypaste app and open it again";

    /// <summary>Who has the vault open, as a short name: the keypaste app or a keypaste process.</summary>
    /// <param name="kind">Who has it open, as its claim names it, or null when none is named.</param>
    /// <returns>The name.</returns>
    public static string Holder(OwnerKind? kind) => kind switch
    {
        OwnerKind.DesktopApp => "the keypaste app",
        _ => "a keypaste process",
    };

    private static HealthFinding Said(HealthStatus status, string says, string? fix) =>
        new(HealthArea.Owner, _subject, status, says) { Fix = fix };
}
