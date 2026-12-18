using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Security;

/// <summary>
/// One share link in the Sharing screen's list: names and limits, never a key or a value.
/// <c>Opens</c> is whether the link may still open, so revoking it means something.
/// </summary>
/// <param name="Id">The link's id, which a revoke names.</param>
/// <param name="What">The item shared, by path.</param>
/// <param name="Detail">The second line, who it went to and its limits in words: For sam@acme.dev · 1 view · 1 hour · needs a passphrase.</param>
/// <param name="Status">What the share server last said of it, or empty before anything was asked.</param>
/// <param name="StatusTone">How its status dot is drawn.</param>
/// <param name="Opens">Whether it may still open.</param>
internal sealed record SharingRow(string Id, string What, string Detail, string Status, ShareStatusTone StatusTone, bool Opens)
{
    internal bool IsOk => StatusTone == ShareStatusTone.Ok;

    internal bool IsInfo => StatusTone == ShareStatusTone.Info;

    /// <summary>A link that may still open is revoked; one that cannot is only forgotten.</summary>
    internal string RevokeLabel => Opens ? Strings.RevokeEllipsis : Strings.Remove;

    /// <summary>Whether the row is asking to confirm its revoke, which cannot be undone.</summary>
    internal bool IsConfirming { get; init; }

    internal string ConfirmText => $"Revoke the link to {What}? It stops working for good.";

    /// <summary>
    /// Who opened it and when, one open a line, as the share server attests it to the sender; empty before the server was
    /// asked, where it keeps no receipt, or where the line would only repeat <see cref="Status"/>.
    /// </summary>
    internal string Receipt { get; init; } = string.Empty;
}
