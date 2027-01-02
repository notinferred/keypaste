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
/// <param name="Found">On macOS, the one AI tool found at its input before the last request, or null.</param>
internal sealed record PipeCaller(AuditCaller Caller, bool IsKeypaste, InputPeer? Found) : IPipeCaller
{
    private static readonly AsyncLocal<AuditCaller?> _current = new();
    private static readonly AsyncLocal<InputPeer?> _currentRun = new();
    private static readonly AsyncLocal<PipePeer?> _currentBridge = new();

    // How often the bridge's input is read before it is taken to have no single holder: a tool that starts a program shares it for a moment.
    private const int _looks = 3;

    private static readonly TimeSpan _betweenLooks = TimeSpan.FromMilliseconds(20);

    /// <summary>The connection's peer, whose input is read again on macOS before every request.</summary>
    internal PipePeer? Bridge { get; init; }

    /// <summary>What keypaste's own program is known by.</summary>
    internal KeypasteBinaries Binaries { get; init; } = KeypasteBinaries.ForThisProcess;

    /// <summary>What the bridge last said is at its input, off macOS.</summary>
    internal InputPeer? Said { get; init; }

    // Another program can take the end over between two requests, so none keeps the last one's asker. The tool's file is read once for each.
    IPipeCaller IPipeCaller.Through(AttachRequest request)
    {
        var found = OperatingSystem.IsMacOS() && IsKeypaste && request.Client is not null && Bridge is { } bridge ? MacAsker(bridge) : null;
        var isSame = OperatingSystem.IsMacOS() ? found is not null && found == Found : request.Asker == Said;

        return isSame && Caller.Asker is not null && request.Client is not null
            ? this
            : this with { Caller = Through(Caller, IsKeypaste, request, found), Found = found, Said = request.Asker };
    }

    void IPipeCaller.SetCurrent() => (Current, CurrentRun, CurrentBridge) = (Caller, Run, Bridge);

    /// <summary>The run of the AI tool that asks, from the same place its program was read from.</summary>
    internal InputPeer? Run => OperatingSystem.IsMacOS() ? Found : IsKeypaste ? Said : null;

    /// <summary>The program on the connection whose request is being answered, with the AI tool that asks through it, which <see cref="ApproverListener"/> sets for all its requests run; null outside one.</summary>
    internal static AuditCaller? Current
    {
        get => _current.Value;
        set => _current.Value = value;
    }

    /// <summary>The run of that AI tool, or null where the system didn't say.</summary>
    internal static InputPeer? CurrentRun
    {
        get => _currentRun.Value;
        set => _currentRun.Value = value;
    }

    /// <summary>The process on the connection, as the system says, or null outside a request.</summary>
    internal static PipePeer? CurrentBridge
    {
        get => _currentBridge.Value;
        set => _currentBridge.Value = value;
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

    /// <summary>The program connected to <paramref name="pipe"/>, and whether it is keypaste's own; never throws.</summary>
    internal static PipeCaller Identify(NamedPipeServerStream pipe)
    {
        var peer = PipePeer.Of(pipe);
        var isKeypaste = KeypasteBinaries.ForThisProcess.Runs(peer);
        return new PipeCaller(Signed(peer.Pid, peer.Path, peer.Token, CodeSignatures.System), isKeypaste, null) { Bridge = peer };
    }

    /// <summary>The caller with the AI tool that asks through it, once it attaches as a bridge.</summary>
    /// <param name="caller">The program on the connection.</param>
    /// <param name="isKeypaste">Whether it is keypaste's own, whose word on its input is taken only where the system cannot be asked directly.</param>
    /// <param name="request">Its attachment.</param>
    /// <param name="found">On macOS, the AI tool the app itself found at the bridge's input; null off macOS, where the bridge's own word is used.</param>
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
    private InputPeer? MacAsker(PipePeer bridge)
    {
        if (!OperatingSystem.IsMacOS() || bridge is not { Pid: { } pid, Token: not null })
        {
            return null;
        }

        var holder = InputPeer.HolderOfInput(pid);

        for (var look = 1; holder is null && look < _looks; look++)
        {
            Thread.Sleep(_betweenLooks);
            holder = InputPeer.HolderOfInput(pid);
        }

        // The bridge is read again against its pinned token: an exec in between changes the audit token's generation, so the
        // pinned token no longer names the running code and this reads false. Still the same run and still keypaste, or nobody.
        return holder is not null && Binaries.Runs(bridge) ? holder : null;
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
