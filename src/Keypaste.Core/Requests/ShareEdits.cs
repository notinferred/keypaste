
using Keypaste.Core.Online;

namespace Keypaste.Core.Requests;

/// <summary><c>keypaste share open --add</c>: what a share link held, opened in the terminal, as a new item in No folder.</summary>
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

/// <summary>How a link a terminal asks for is sealed beyond its key.</summary>
public enum ShareSeal
{
    /// <summary>Six words the vault's holder generates and hands back.</summary>
    Generated = 0,

    /// <summary>The passphrase the terminal sent.</summary>
    Typed = 1,

    /// <summary>No passphrase: whoever holds the link can open it.</summary>
    None = 2,
}

/// <summary><c>keypaste share &lt;item&gt;</c>: one item's field as a link, which the vault's holder makes with its account and hands back.</summary>
/// <param name="Item">The item as typed: an entry path, a bare title, or a <c>kp://</c> reference.</param>
/// <param name="Field">The word typed for what the link carries, as <see cref="ShareContents.OfWord"/> reads it, a reference's own field included: one of <see cref="ShareService.FieldRule"/>.</param>
/// <param name="TtlSeconds">How long the link works, in seconds.</param>
/// <param name="Views">How many times it opens.</param>
/// <param name="Seal">How it is sealed beyond its key.</param>
/// <param name="Passphrase">The passphrase the terminal typed under <see cref="ShareSeal.Typed"/>, else null; never printed.</param>
/// <param name="Recipient">A label for the person's own list, or null.</param>
public sealed record CreateShare(string Item, string Field, int TtlSeconds, int Views, ShareSeal Seal, string? Passphrase, string? Recipient) : TerminalEdit
{
    /// <summary>How long the link works.</summary>
    public TimeSpan Ttl => TimeSpan.FromSeconds(TtlSeconds);

    /// <summary>
    /// Whether the terminal sends a receipt once it has the link, so the owner ends a link no receipt follows; false from a terminal
    /// older than receipts, whose link counts as received once its reply is written.
    /// </summary>
    public bool Receipt { get; init; }

    /// <inheritdoc/>
    public override EditAction Action => EditAction.CreateShare;

    /// <inheritdoc/>
    public override bool IsComplete => Seal != ShareSeal.Typed || Passphrase is not null;

    /// <inheritdoc/>
    public override bool TryValidate(out string reason)
    {
        reason = Item.Length == 0 ? "the item name cannot be empty"
            : !Enum.IsDefined(Seal) ? "the link's seal is not one keypaste makes"
            : (Seal == ShareSeal.Typed) != (Passphrase is not null) ? "a passphrase goes only with a link sealed by a typed one"
            : Passphrase is not null && !ShareService.IsValidPassphrase(Passphrase) ? ShareService.PassphraseLengthRule
            : ShareService.Validate(new ShareRequest(new EntryName(string.Empty, Item), ShareContents.OfWord(Field), Ttl, Views, null, Recipient)) ?? string.Empty;
        return reason.Length == 0;
    }
}
