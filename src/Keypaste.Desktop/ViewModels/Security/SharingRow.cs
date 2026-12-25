using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Security;

/// <summary>
/// One share link in the Sharing screen's list: names and limits, never a key or a value.
/// <c>Opens</c> is whether the link may still open, so revoking it means something.
/// </summary>
/// <param name="Id">The link's id, which a revoke names.</param>
/// <param name="What">The item shared, by path.</param>
/// <param name="Title">What the link carries: the item, or its one field.</param>
/// <param name="Detail">Under it, which part of the item that is, who it was made for, and that it has no passphrase where it has none.</param>
/// <param name="State">What the share server last said of it, or how many views it allows before anything was asked.</param>
/// <param name="When">When it expires or did, or empty where the state leaves that open.</param>
/// <param name="Opens">Whether it may still open.</param>
internal sealed record SharingRow(string Id, string What, string Title, string Detail, string State, string When, bool Opens)
{
    /// <summary>A link that may still open is revoked; one that cannot is only forgotten.</summary>
    internal string RevokeLabel => Opens ? Strings.RevokeEllipsis : Strings.Remove;

    /// <summary>Whether the row is asking to confirm its revoke, which cannot be undone.</summary>
    internal bool IsConfirming { get; init; }

    internal string ConfirmText => $"Revoke the link to {(Title == What ? What : $"{Title} of {What}")}? It stops working for good.";

    /// <summary>
    /// Who opened it and when, one open a line, as the share server attests it to the sender; empty before the server was
    /// asked, where it keeps no receipt, or for an open link nobody opened.
    /// </summary>
    internal string Receipt { get; init; } = string.Empty;
}
