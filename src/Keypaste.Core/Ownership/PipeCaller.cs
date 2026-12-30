using System.IO.Pipes;
using Keypaste.Core.Audit;
using Keypaste.Local;
using Keypaste.Messages.Ipc;

namespace Keypaste.Core.Ownership;

/// <summary>Which program is on the other end of an owner's pipe, read once as its connection is accepted.</summary>
/// <remarks>
/// The AI tool that asks is another program, at the other end of the bridge's input: on macOS the owner finds it itself, elsewhere the
/// bridge says which it is, and <see cref="Through"/> reads that program. The bridge's parent stands for nobody, since a program chooses it on Windows.
/// </remarks>
/// <param name="Caller">The program on the connection.</param>
/// <param name="IsKeypaste">Whether it runs keypaste's own code.</param>
/// <param name="Found">On macOS, the one AI tool found at its input, or null while none has been found.</param>
internal sealed record PipeCaller(AuditCaller Caller, bool IsKeypaste, InputPeer? Found) : IPipeCaller
{
    private static readonly AsyncLocal<AuditCaller?> _current = new();

    /// <summary>The connection's peer, kept so the tool at a keypaste bridge's input can be looked for again on macOS while none has been found.</summary>
    internal PipePeer? Bridge { get; init; }

    // On macOS a tool found is kept, so a later look never swaps in another; while none is found (two held the input for a moment as the
    // tool started, say) the empty asker must not pass for one, or the connection would stay unknown for life.
    bool IPipeCaller.AskerFound => OperatingSystem.IsMacOS() ? Found is not null : Caller.Asker is not null;

    IPipeCaller IPipeCaller.Through(AttachRequest request)
    {
        var found = OperatingSystem.IsMacOS() && Found is null && IsKeypaste && request.Client is not null && Bridge is { } bridge
            ? MacAsker(bridge)
            : Found;

        return this with { Caller = Through(Caller, IsKeypaste, request, found), Found = found };
    }

    void IPipeCaller.SetCurrent() => Current = Caller;

    /// <summary>The program on the connection whose request is being answered, with the AI tool that asks through it, which <see cref="ApproverListener"/> sets for all its requests run; null outside one.</summary>
    internal static AuditCaller? Current
    {
        get => _current.Value;
        set => _current.Value = value;
    }

    /// <summary>The program connected to <paramref name="pipe"/>, as far as the system says; never throws.</summary>
    /// <param name="pipe">A connected server end.</param>
    /// <returns>The caller, its signature <see cref="CallerSignature.Unknown"/> where it could not be checked.</returns>
    internal static AuditCaller Of(NamedPipeServerStream pipe) => Of(pipe, CodeSignatures.System);

    /// <summary>The same, checking signatures with <paramref name="signatures"/>, or with none where the system has no code signing.</summary>
    internal static AuditCaller Of(NamedPipeServerStream pipe, ICodeSignatures? signatures)
    {
        var peer = PipePeer.Of(pipe);
        return Signed(peer.Pid, peer.Path, peer.Token, signatures);
    }

    /// <summary>The program connected to <paramref name="pipe"/>, whether it is keypaste's own, and on macOS the AI tool the system says holds that bridge's input; never throws.</summary>
    internal static PipeCaller Identify(NamedPipeServerStream pipe)
    {
        var peer = PipePeer.Of(pipe);
        var isKeypaste = KeypasteBinaries.ForThisProcess.Runs(peer);
        return new PipeCaller(Signed(peer.Pid, peer.Path, peer.Token, CodeSignatures.System), isKeypaste, isKeypaste ? MacAsker(peer) : null) { Bridge = peer };
    }

    /// <summary>The caller with the AI tool that asks through it, once it attaches as a bridge.</summary>
    /// <param name="caller">The program on the connection.</param>
    /// <param name="isKeypaste">Whether it is keypaste's own, whose word on its input is taken only where the system cannot be asked directly.</param>
    /// <param name="request">Its attachment.</param>
    /// <param name="found">On macOS, the AI tool the app itself found at the bridge's input (<see cref="Identify"/>); null off macOS, where the bridge's own word is used.</param>
    /// <returns>The caller, its asker with nothing read when it could not be found or checked, and none for what is no bridge.</returns>
    internal static AuditCaller Through(AuditCaller caller, bool isKeypaste, AttachRequest request, InputPeer? found)
    {
        if (request.Client is null)
        {
            return caller with { Asker = null };
        }

        // On macOS the asker is whoever the system says holds the bridge's input, not what the bridge said, so a program that
        // execs keypaste or shares its socket with a keypaste child cannot name a tool it does not actually speak through.
        var source = OperatingSystem.IsMacOS() ? found : isKeypaste ? request.Asker : null;
        return caller with { Asker = AuditCaller.AskerOf(source) };
    }

    /// <summary>The single holder of the other end of a keypaste bridge's own standard input, confirmed to be the same unexeced keypaste after the read; null off macOS and whenever it cannot be told.</summary>
    private static InputPeer? MacAsker(PipePeer bridge)
    {
        if (!OperatingSystem.IsMacOS() || bridge is not { Pid: { } pid, Token: not null })
        {
            return null;
        }

        var holder = InputPeer.HolderOfInput(pid);

        // The bridge is read again against its pinned token: an exec in between changes the audit token's generation, so the
        // pinned token no longer names the running code and this reads false. Still the same run and still keypaste, or nobody.
        return holder is not null && KeypasteBinaries.ForThisProcess.Runs(bridge) ? holder : null;
    }

    private static AuditCaller Signed(int? pid, string? path, MacAuditToken? token, ICodeSignatures? signatures)
    {
        if (signatures is null)
        {
            return AuditCaller.Of(pid, path, null, null);
        }

        if (path is null)
        {
            return AuditCaller.Of(pid, null, CallerSignature.Unknown, null);
        }

        try
        {
            var (state, signer) = signatures.Check(path, token);
            return AuditCaller.Of(pid, path, AuditCaller.StateOf(state), signer);
        }
        catch (Exception)
        {
            return AuditCaller.Of(pid, path, CallerSignature.Unknown, null);
        }
    }
}
