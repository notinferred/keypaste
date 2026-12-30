using Keypaste.Core.AuditRecords;
using Keypaste.Messages.Requests;

namespace Keypaste.Core.Browser;

/// <summary>
/// What decides a browser's pairing, pairing check, list, release and show once the vault's owner has admitted them on a
/// browser's attachment to its live session; an owner given none refuses each.
/// </summary>
public interface IBrowserRequests
{
    /// <summary>The database hash the extension files this computer's pairing under, which a browser's attachment is told, or null while locked.</summary>
    /// <returns>The hash in lowercase hex, or null.</returns>
    string? DatabaseHash();

    /// <summary>The vault whose reload a browser's request waits for, or null for the vault it is attached to.</summary>
    /// <param name="act">What the request does.</param>
    /// <param name="uuid">The item it names, which another open vault may hold, or empty.</param>
    /// <returns>That vault's open copy, or null.</returns>
    Vault? Awaited(BrowserAct act, string uuid) => null;

    /// <summary>Decides a pairing.</summary>
    /// <param name="request">The extension's identification key.</param>
    /// <param name="browser">The build the connection attached as.</param>
    /// <param name="connectionId">The connection it came on.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes, or a lock or reload withdraws the request.</param>
    /// <returns>The pairing, or why there is none.</returns>
    ValueTask<BrowserReply> PairAsync(BrowserPairRequest request, BrowserIdentity browser, string connectionId, CancellationToken cancellationToken);

    /// <summary>Decides whether a pairing the extension holds is this browser's.</summary>
    /// <param name="request">The pairing and its key.</param>
    /// <param name="browser">The build the connection attached as.</param>
    /// <param name="connectionId">The connection it came on.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes, or a lock or reload withdraws the request.</param>
    /// <returns>The pairing, or why it is not this browser's.</returns>
    ValueTask<BrowserReply> CheckAsync(BrowserCheckRequest request, BrowserIdentity browser, string connectionId, CancellationToken cancellationToken);

    /// <summary>Lists the names of a page's logins in every vault open here, never a password.</summary>
    /// <param name="request">The pairing, its key and the page.</param>
    /// <param name="browser">The build the connection attached as.</param>
    /// <param name="connectionId">The connection it came on.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes, or a lock or reload withdraws the request.</param>
    /// <returns>The names, or why none.</returns>
    ValueTask<BrowserListReply> ListAsync(BrowserListRequest request, BrowserIdentity browser, string connectionId, CancellationToken cancellationToken);

    /// <summary>Decides whether the one login the person picked in a page's list is filled.</summary>
    /// <param name="request">The pairing, its key, the page and the item.</param>
    /// <param name="browser">The build the connection attached as.</param>
    /// <param name="connectionId">The connection it came on.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes, or a lock or reload withdraws the request.</param>
    /// <returns>The login, or why none.</returns>
    ValueTask<BrowserFillReply> ReleaseAsync(BrowserReleaseRequest request, BrowserIdentity browser, string connectionId, CancellationToken cancellationToken);

    /// <summary>Brings keypaste forward for what the person pressed in a page's list, releasing nothing.</summary>
    /// <param name="request">What to show.</param>
    /// <param name="browser">The build the connection attached as.</param>
    /// <param name="connectionId">The connection it came on.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes.</param>
    /// <returns>Whether keypaste was brought forward, and why not.</returns>
    ValueTask<BrowserReply> ShowAsync(BrowserShowRequest request, BrowserIdentity browser, string connectionId, CancellationToken cancellationToken);

    /// <summary>Opens the generator window at the person's click, and gives the page what they apply there.</summary>
    /// <param name="request">The pairing, its key, the page and its field's rules.</param>
    /// <param name="browser">The build the connection attached as.</param>
    /// <param name="connectionId">The connection it came on.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes, or a lock or reload withdraws the request.</param>
    /// <returns>That the window waits, the password, or why none.</returns>
    ValueTask<BrowserGenerateReply> GenerateAsync(BrowserGenerateRequest request, BrowserIdentity browser, string connectionId, CancellationToken cancellationToken);

    /// <summary>Writes a login a page's form held, as the person answered, recorded before the vault is saved.</summary>
    /// <param name="request">The pairing, its key, the page, the answer and the login.</param>
    /// <param name="browser">The build the connection attached as.</param>
    /// <param name="connectionId">The connection it came on.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes, or a lock or reload withdraws the request.</param>
    /// <returns>What was written, or why nothing was.</returns>
    ValueTask<BrowserSaveReply> SaveAsync(BrowserSaveRequest request, BrowserIdentity browser, string connectionId, CancellationToken cancellationToken);

    /// <summary>Fills the one-time code of the login the person picked in a page's list, and nothing else of it.</summary>
    /// <param name="request">The pairing, its key, the page and the item.</param>
    /// <param name="browser">The build the connection attached as.</param>
    /// <param name="connectionId">The connection it came on.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes, or a lock or reload withdraws the request.</param>
    /// <returns>The code, or why none.</returns>
    ValueTask<BrowserCodeReply> CodeAsync(BrowserCodeRequest request, BrowserIdentity browser, string connectionId, CancellationToken cancellationToken);

    /// <summary>Says whether any login of a page may have a one-time code, asking nobody, releasing nothing and recording no answer.</summary>
    /// <param name="request">The pairing, its key and the page.</param>
    /// <param name="browser">The build the connection attached as.</param>
    /// <param name="connectionId">The connection it came on.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes, or a lock or reload withdraws the request.</param>
    /// <returns>The answer, or why none.</returns>
    ValueTask<BrowserHasCodeReply> HasCodeAsync(BrowserHasCodeRequest request, BrowserIdentity browser, string connectionId, CancellationToken cancellationToken);

    /// <summary>Gives the sites where keypaste never offers to save, adding the one the person chose first when the request names one.</summary>
    /// <param name="request">The pairing, its key and the site to add.</param>
    /// <param name="browser">The build the connection attached as.</param>
    /// <param name="connectionId">The connection it came on.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes, or a lock or reload withdraws the request.</param>
    /// <returns>The sites, or why none.</returns>
    ValueTask<BrowserNeverSitesReply> NeverSitesAsync(BrowserNeverSitesRequest request, BrowserIdentity browser, string connectionId, CancellationToken cancellationToken);
}
