using System.CommandLine;
using System.Diagnostics;
using Keypaste.Cli.Styling;
using Keypaste.Core;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Ownership;

namespace Keypaste.Cli.Commands;

/// <summary><c>keypaste lock</c>: asks the process holding the vault unlocked to lock now.</summary>
/// <remarks>
/// The owner answers once its lock has ended the session the verb attached to, so "locked" is never
/// printed about a vault that is still being served, and the verb asks nothing more on a connection the
/// lock is closing. With the vault locked in the app, the verb also ends an unlock of it under way, whose key is
/// being checked or whose Windows Hello or Touch ID question waits, which would otherwise open it a moment later.
/// An app the verb cannot reach is a failure, never "nothing to lock", since its vault may be open: one that refuses the connection, or
/// one that holds the vault's claim and is not listening where the verb looks.
/// </remarks>
internal static class LockCommand
{
    private static readonly TimeSpan _answerBound = TimeSpan.FromSeconds(10);

    // The app gives the claim back a moment after it locks, once the times each login was used are saved.
    private static readonly TimeSpan _claimWait = TimeSpan.FromSeconds(3);

    internal static CliVerb Command { get; } = new(
        "lock",
        "lock now and pause all agents\n\n"
            + "asks the keypaste app to lock the vault now. what waits is refused "
            + "and every agent is refused until somebody unlocks it again.",
        Execute)
    {
        CliOptions.Vault, CliOptions.Approver,
    };

    private static int Execute(ParseResult line, CliContext context)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(context);

        if (!VaultLocator.TryResolve(line, context.Environment, out var vault, out var locateError))
        {
            context.Refuse($"keypaste lock: {locateError}");
            return ExitCode.UsageError;
        }

        if (!SessionPipe.TryResolve(line, vault, context, out var pipe, out var pipeError))
        {
            context.Refuse($"keypaste lock: {pipeError}");
            return ExitCode.UsageError;
        }

        return LockAsync(vault, pipe, context).GetAwaiter().GetResult();
    }

    private static async Task<int> LockAsync(string vault, string pipe, CliContext context)
    {
        using var bound = new CancellationTokenSource(_answerBound);

        // Asked before the owner is looked for, so an unlock answered between the two is found open.
        var outOfReach = false;
        var ended = await LockedVault.EndUnlockAsync(vault, context, () => outOfReach = true, bound.Token);

        if (ended == true)
        {
            return Locked(vault, context);
        }

        // No claim is looked at yet: an app that has just locked still holds it a moment, which AppKeepsAsync waits out.
        await using var attachment = await SessionPipe.AttachAsync(pipe, vault, home: null, bound.Token);

        if (attachment is not { Client: { } client, Session: { } session })
        {
            if (attachment.Refusal is { } refusal)
            {
                context.Refuse($"keypaste lock: {Shown(refusal)}");
                return ExitCode.InternalError;
            }

            var said = attachment.Answered;

            if (attachment.OutOfReach)
            {
                // From an administrator terminal, an app the same person opened normally takes this one request.
                var (reached, attached, answer) = await ApproverClient.LockOnPersonsPipeAsync(pipe, vault, SessionPipe.ConnectTimeout, bound.Token);

                if (!reached)
                {
                    return MayBeOpen(context);
                }

                if (attached?.Refusal != AuditMethod.VaultLocked)
                {
                    return Answered(answer, attached is { Attached: false } refused ? refused.Reason : null, vault, context);
                }

                said = true;
            }

            if (outOfReach)
            {
                return MayBeOpen(context);
            }

            if (ended is null)
            {
                context.Refuse("keypaste lock: the keypaste app did not answer");
                return ExitCode.InternalError;
            }

            if (await AppKeepsAsync(vault, context, bound.Token))
            {
                if (!said && !await LockedVault.AppAnswersAsync(vault, context, bound.Token))
                {
                    return MayBeOpen(context);
                }

                context.Refuse("keypaste lock: the keypaste app still has this vault, so it may still be open; check it in the app");
                return ExitCode.InternalError;
            }

            context.Stderr.WriteLine($"  nothing to lock: {KeypasteHome.NoApp(context.Environment.Get(KeypasteHome.EnvironmentVariable), $"{vault} unlocked")}");
            return ExitCode.Success;
        }

        return Answered(await client.LockAsync(new LockRequest { Vault = vault, Session = session }, bound.Token), refusal: null, vault, context);
    }

    private static int Answered(LockReply? reply, string? refusal, string vault, CliContext context)
    {
        if (reply is { Locked: true })
        {
            return Locked(vault, context);
        }

        context.Refuse((reply?.Reason ?? refusal) is { } reason
            ? $"keypaste lock: {Shown(reason)}"
            : "keypaste lock: the keypaste app did not answer; it may be older than this keypaste");
        return ExitCode.InternalError;
    }

    /// <summary>Whether the app holds the vault's claim and doesn't let go of it within <see cref="_claimWait"/>.</summary>
    private static async Task<bool> AppKeepsAsync(string vault, CliContext context, CancellationToken cancellationToken)
    {
        var home = KeypasteHome.Resolve(context.Environment.Get(KeypasteHome.EnvironmentVariable));
        var asked = Stopwatch.GetTimestamp();

        while (VaultClaim.AppMayHold(home, vault))
        {
            if (cancellationToken.IsCancellationRequested || Stopwatch.GetElapsedTime(asked) >= _claimWait)
            {
                return true;
            }

            await Task.Delay(50, CancellationToken.None);
        }

        return false;
    }

    private static int MayBeOpen(CliContext context)
    {
        context.Refuse($"keypaste lock: {ApproverEndpoint.OutOfReach}, so the vault may still be open; lock it in the app");
        return ExitCode.InternalError;
    }

    private static int Locked(string vault, CliContext context)
    {
        var style = context.ConsoleStyle;
        var done = style.Paint(context.Stderr, Tone.Success, style.Glyph(context.Stderr, Mark.Done));
        context.Stderr.WriteLine($"  {done} locked {vault} {style.Glyph(context.Stderr, Mark.Dot)} agents paused");
        return ExitCode.Success;
    }

    /// <summary>Another process's words, made safe for this terminal.</summary>
    private static string Shown(string text) => EntryNameSanitizer.SanitizeProse(text, 512).Text;
}
