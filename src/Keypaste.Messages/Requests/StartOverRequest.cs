namespace Keypaste.Messages.Requests;

/// <summary>Asks the owner to start the vault's agent rules over while keypaste isn't using them, keeping the old file, once the person there confirms it.</summary>
/// <param name="Vault">The vault this connection attached to.</param>
/// <param name="Session">The session this connection attached to.</param>
public sealed record StartOverRequest(string Vault, string Session);
