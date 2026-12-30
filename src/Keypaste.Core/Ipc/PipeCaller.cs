using System.IO.Pipes;
using Keypaste.Core.Audit;
using Keypaste.Local;

namespace Keypaste.Core.Ipc;

/// <summary>Which program is on the other end of an owner's pipe, read once as its connection is accepted.</summary>
/// <remarks>
/// The processes above the caller are read by id from <see cref="SystemProcessTree"/> on every system, each kept only when
/// it started no later than the one below it (<see cref="PeerLineage"/>).
/// </remarks>
internal static class PipeCaller
{
    private static readonly AsyncLocal<AuditCaller?> _current = new();
    private static readonly AsyncLocal<PeerLineage?> _lineage = new();

    private static readonly ICodeSignatures? _signatures =
        OperatingSystem.IsWindows() ? new WindowsCodeSignatures()
        : OperatingSystem.IsMacOS() ? new MacCodeSignatures()
        : null;

    /// <summary>The program on the connection whose request is being answered, which <see cref="ApproverListener"/> sets for all its requests run; null outside one.</summary>
    internal static AuditCaller? Current
    {
        get => _current.Value;
        set => _current.Value = value;
    }

    /// <summary>
    /// The lineage of the program on the connection whose request is being answered, which <see cref="ApproverListener"/>
    /// sets beside <see cref="Current"/>; null outside one. A prompt's requester line is checked against it.
    /// </summary>
    internal static PeerLineage? Lineage
    {
        get => _lineage.Value;
        set => _lineage.Value = value;
    }

    /// <summary>The program connected to <paramref name="pipe"/>, as far as the system says; never throws.</summary>
    /// <param name="pipe">A connected server end.</param>
    /// <returns>The caller, its signature <see cref="CallerSignature.Unknown"/> where it could not be checked.</returns>
    internal static AuditCaller Of(NamedPipeServerStream pipe) => Of(pipe, _signatures);

    /// <summary>The same, checking signatures with <paramref name="signatures"/>, or with none where the system has no code signing.</summary>
    internal static AuditCaller Of(NamedPipeServerStream pipe, ICodeSignatures? signatures) => Identify(pipe, signatures, tree: null, binaries: null).Caller;

    /// <summary>The program connected to <paramref name="pipe"/> for its lines, and its lineage for its prompts; never throws.</summary>
    internal static (AuditCaller Caller, PeerLineage Lineage) Identify(NamedPipeServerStream pipe) =>
        Identify(pipe, _signatures, SystemProcessTree.Instance, KeypasteBinaries.ForThisProcess);

    private static (AuditCaller Caller, PeerLineage Lineage) Identify(
        NamedPipeServerStream pipe,
        ICodeSignatures? signatures,
        IProcessTree? tree,
        KeypasteBinaries? binaries)
    {
        var peer = PipePeer.Of(pipe);
        var lineage = tree is null || binaries is null ? PeerLineage.Unknown : PeerLineage.Read(peer.Pid, peer.Path, tree, binaries.Holds);

        return (Signed(peer.Pid, peer.Path, peer.Token, signatures), lineage);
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
            return AuditCaller.Of(pid, path, StateOf(state), signer);
        }
        catch (Exception)
        {
            return AuditCaller.Of(pid, path, CallerSignature.Unknown, null);
        }
    }

    private static CallerSignature StateOf(SignatureState state) => state switch
    {
        SignatureState.NotSigned => CallerSignature.NotSigned,
        SignatureState.AdHoc => CallerSignature.AdHoc,
        SignatureState.Invalid => CallerSignature.Invalid,
        SignatureState.Valid => CallerSignature.Valid,
        _ => CallerSignature.Unknown,
    };
}
