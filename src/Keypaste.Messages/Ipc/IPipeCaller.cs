namespace Keypaste.Messages.Ipc;

/// <summary>What the owner knows about the program connected to its pipe.</summary>
public interface IPipeCaller
{
    /// <summary>Whether the tool asking through the caller has been found, so there is no reason to look for it again.</summary>
    bool AskerFound { get; }

    /// <summary>Identifies the tool asking through the caller when it attaches as a bridge.</summary>
    /// <param name="request">The attachment.</param>
    /// <returns>The caller for requests on that attachment.</returns>
    IPipeCaller Through(AttachRequest request);

    /// <summary>Sets the caller for requests answered on this asynchronous flow.</summary>
    void SetCurrent();
}
