namespace Keypaste.Messages.Ipc;

/// <summary>What the owner knows about the program connected to its pipe.</summary>
public interface IPipeCaller
{
    /// <summary>Identifies the tool asking through the caller, each time it attaches as a bridge, which it does before every request.</summary>
    /// <param name="request">The attachment.</param>
    /// <returns>The caller for requests on that attachment.</returns>
    IPipeCaller Through(AttachRequest request);

    /// <summary>Sets the caller for requests answered on this asynchronous flow.</summary>
    void SetCurrent();
}
