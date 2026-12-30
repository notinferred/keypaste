using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.Principal;

namespace Keypaste.Messages.Ipc;

/// <summary>
/// Whether a Windows pipe belongs to the account of the person running this process, which <c>keypaste lock</c> alone accepts where
/// <see cref="PipeOptions.CurrentUserOnly"/> refuses.
/// </summary>
/// <remarks>
/// <c>CurrentUserOnly</c> compares the pipe's owner with the owner this process gives what it makes. In an administrator terminal that is
/// the Administrators group, so an app the same person opened normally, whose pipe is their own, is refused. A pipe the Administrators
/// group owns names no person, so it is never accepted here.
/// </remarks>
internal static class PersonsPipe
{
    /// <summary>Whether a pipe's owner is the person's own account, each as a SID's text.</summary>
    /// <param name="owner">The pipe's owner, or null when it has none.</param>
    /// <param name="person">The account this process runs as, or null when it can't be read.</param>
    internal static bool IsOwn(string? owner, string? person) =>
        owner is { Length: > 0 } && string.Equals(owner, person, StringComparison.Ordinal);

    /// <summary>Refuses a connected pipe that is not the person's own.</summary>
    /// <param name="pipe">The pipe, connected and with nothing sent.</param>
    /// <exception cref="UnauthorizedAccessException">Someone else owns the pipe, or its owner can't be read.</exception>
    [SupportedOSPlatform("windows")]
    internal static void Check(NamedPipeClientStream pipe)
    {
        using var person = WindowsIdentity.GetCurrent();

        if (!IsOwn(pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier))?.Value, person.User?.Value))
        {
            throw new UnauthorizedAccessException("the pipe belongs to another account");
        }
    }
}
