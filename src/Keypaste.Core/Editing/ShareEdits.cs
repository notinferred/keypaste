using Keypaste.Core.Sharing;

namespace Keypaste.Core.Editing;

/// <summary><c>keypaste share open --add</c>: what a share link held, opened in the terminal, as a new item at the vault's top level.</summary>
/// <param name="Title">The title <c>--title</c> gave, or null for the shared title or its first free variant.</param>
/// <param name="Payload">What the link held, which the edit carries whole and never prints.</param>
/// <param name="SharedBy">The sender as the share service attested it, or null where it is not known.</param>
public sealed record AddSharedItem(string? Title, SharePayload Payload, string? SharedBy) : TerminalEdit
{
    /// <inheritdoc/>
    public override EditAction Action => EditAction.AddShared;

    /// <inheritdoc/>
    public override bool IsComplete => true;

    /// <inheritdoc/>
    public override bool TryValidate(out string reason)
    {
        reason = Title is { } title && title.Trim().Length == 0 ? "the item name cannot be empty"
            : Payload.Fields.Count == 0 ? "the link held nothing to add"
            : !ShareCrypto.Fits(Payload) ? "the link held more than a share link holds"
            : string.Empty;
        return reason.Length == 0;
    }
}

/// <summary><c>keypaste share revoke &lt;id&gt;</c>: one share link this vault recorded, ended on its service and forgotten.</summary>
/// <param name="Id">The share's id, or at least its first 6 characters.</param>
/// <remarks>The vault's holder ends it with the record it keeps, since the record holds the token that ends it.</remarks>
public sealed record RevokeShare(string Id) : TerminalEdit
{
    /// <summary>The fewest characters of an id that name a share.</summary>
    public const int MinimumIdLength = 6;

    /// <inheritdoc/>
    public override EditAction Action => EditAction.RevokeShare;

    /// <inheritdoc/>
    public override bool IsComplete => true;

    /// <inheritdoc/>
    public override bool TryValidate(out string reason)
    {
        reason = Id.Length < MinimumIdLength ? "give at least the first 6 characters of the id" : string.Empty;
        return reason.Length == 0;
    }
}

/// <summary><c>keypaste share revoke --expired</c>: every share link past its expiry, which its service already ended, forgotten.</summary>
public sealed record ForgetExpiredShares : TerminalEdit
{
    /// <inheritdoc/>
    public override EditAction Action => EditAction.ForgetExpiredShares;

    /// <inheritdoc/>
    public override bool IsComplete => true;

    /// <inheritdoc/>
    public override bool TryValidate(out string reason)
    {
        reason = string.Empty;
        return true;
    }
}
