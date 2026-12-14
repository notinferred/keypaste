#pragma warning disable RS0030 // Opening a share drives the share client.
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Keypaste.Core.Online;

/// <summary>Where a share link points: the service that holds its envelope, its id and the key only the link carries.</summary>
/// <param name="Endpoint">The service to fetch the envelope from.</param>
/// <param name="Id">The share's id.</param>
/// <param name="Key">The link's key, base64url.</param>
public sealed record ShareAddress(Uri Endpoint, string Id, string Key)
{
    /// <summary>Whether the link names a host other than keypaste's own service, which a front end then names.</summary>
    public bool IsElsewhere => !ShareEndpoint.IsDefault(Endpoint);

    /// <inheritdoc/>
    public override string ToString() => $"ShareAddress {{ Endpoint = {Endpoint}, Id = {Id}, Key = (redacted) }}";

    /// <summary>What a link that is not a share link is told.</summary>
    public const string LinkRule = "that is not a keypaste share link; it looks like https://share.keypaste.com/#… and holds its key after the #";

    /// <summary>
    /// Reads a share link: <c>https://share.keypaste.com/#&lt;id&gt;.&lt;key&gt;</c>, the <c>keypaste://share?link=…</c> its page
    /// hands to keypaste carrying it, or a link made on another <c>https</c> service or a local development server, which
    /// serves its API where its page is. Such a host is fetched from only once the person agrees, which
    /// <see cref="IsElsewhere"/> tells a front end to ask.
    /// </summary>
    /// <param name="link">The link as given.</param>
    /// <param name="address">Where it points, on success.</param>
    public static bool TryRead(string link, [NotNullWhen(true)] out ShareAddress? address)
    {
        ArgumentNullException.ThrowIfNull(link);

        address = null;
        var text = link.Trim();

        if (HandedLink.TryParse(text, out var handed))
        {
            if (handed.Kind != HandedLinkKind.Share)
            {
                return false;
            }

            text = handed.Secret;
        }

        if (!ShareLink.TryParse(text, out var id, out var key)
            || !Uri.TryCreate(text, UriKind.Absolute, out var uri)
            || uri.UserInfo.Length > 0
            || !ShareEndpoint.TryParseRecorded(uri.GetLeftPart(UriPartial.Authority), out var origin))
        {
            return false;
        }

        // keypaste's page is not its API; a page anywhere else serves the API beside itself.
        var endpoint = string.Equals(origin.Host, ShareEndpoint.DefaultPage.Host, StringComparison.OrdinalIgnoreCase) && origin.Scheme == Uri.UriSchemeHttps
            ? ShareEndpoint.Default
            : origin;

        address = new ShareAddress(endpoint, id, key);
        return true;
    }
}

/// <summary>How opening a share ended.</summary>
public enum ShareOpenEnd
{
    /// <summary>It opened: one of its views is spent and its fields are in hand.</summary>
    Opened = 0,

    /// <summary>
    /// It needs its passphrase. Where the service sent its check, as for a link keypaste 1.0.0 made, no view is spent;
    /// otherwise its view is spent and its envelope is in <see cref="ShareOpened.Held"/>, so the passphrase is tried without another.
    /// </summary>
    NeedsPassphrase = 1,

    /// <summary>
    /// The passphrase does not open it. Where the service sent its check, no view is spent; otherwise its view is spent and
    /// its envelope is in <see cref="ShareOpened.Held"/>, so another is tried without another view.
    /// </summary>
    WrongPassphrase = 2,

    /// <summary>It no longer opens: opened as many times as it allows, expired or revoked.</summary>
    Gone = 3,

    /// <summary>The service could not be asked, or what it sent does not open with the link's key.</summary>
    Failed = 4,

    /// <summary>
    /// The service no longer takes this computer's keypaste sign-in, so nothing opened and no view is spent. It is never
    /// opened without the sign-in in its place, since the person was told it would open as their account.
    /// </summary>
    SignInExpired = 5,
}

/// <summary>Whether asking for a share spent one of its views, which a front end says when what it fetched does not show.</summary>
public enum ShareViewSpent
{
    /// <summary>Nothing was spent: the service was only asked whether it opens, or refused before opening it.</summary>
    No = 0,

    /// <summary>The service spent a view and answered.</summary>
    Yes = 1,

    /// <summary>The open was sent and no answer came back, so the service may have spent a view.</summary>
    Maybe = 2,
}

/// <summary>How opening a share ended, and what it holds when it opened.</summary>
/// <param name="End">How it ended.</param>
/// <param name="Payload">The title and fields, when it opened.</param>
/// <param name="ViewsLeft">How many more times it opens, as the service last said, or null.</param>
/// <param name="Message">Why it did not open, or empty.</param>
public sealed record ShareOpened(ShareOpenEnd End, SharePayload? Payload, int? ViewsLeft, string Message)
{
    /// <summary>When the service stops serving it, as its status said, or null.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }

    /// <summary>Whether this ask spent a view.</summary>
    public ShareViewSpent Spent { get; init; }

    /// <summary>The sender's keypaste account address, as keypaste's server attests it, or null where it is not known.</summary>
    public string? SharedBy { get; init; }

    /// <summary>The keypaste account an open sends, which tells the sender who opened it, or null where it opens without one.</summary>
    public SignedInAccount? OpensAs { get; init; }

    /// <summary>The envelope a spent view fetched, while it waits for its passphrase, for <see cref="ShareOpener.Unseal"/>; null otherwise.</summary>
    public ShareHeld? Held { get; init; }

    /// <inheritdoc/>
    public override string ToString() => $"ShareOpened {{ End = {End}, Payload = {Payload}, ViewsLeft = {ViewsLeft}, ExpiresAt = {ExpiresAt}, Spent = {Spent}, SharedBy = {SharedBy}, OpensAs = {OpensAs?.Email}, Held = {Held is not null}, Message = {Message} }}";
}

/// <summary>
/// An envelope an open fetched, kept on this computer with the link's key so its passphrase can be tried again without
/// spending another view. It is never written anywhere.
/// </summary>
public sealed class ShareHeld
{
    internal ShareHeld(string envelope, string key, int? viewsLeft, string? sharedBy, SignedInAccount? opensAs)
    {
        Envelope = envelope;
        Key = key;
        ViewsLeft = viewsLeft;
        SharedBy = sharedBy;
        OpensAs = opensAs;
    }

    internal string Envelope { get; }

    internal string Key { get; }

    internal int? ViewsLeft { get; }

    internal string? SharedBy { get; }

    internal SignedInAccount? OpensAs { get; }

    /// <inheritdoc/>
    public override string ToString() => "ShareHeld { (redacted) }";
}

/// <summary>
/// Opens a share link on this computer: asks the service whether it still opens, then spends a view, fetches the envelope
/// and decrypts it here. For a link this app made the service sends the passphrase check only with the envelope (THREATS
/// T-33), so a passphrase is checked once the view is spent, and one mistyped is tried again from the envelope held,
/// spending no more; a link keypaste 1.0.0 made still has its check in the free check, which is used before any view is
/// spent. Nothing in it needs a vault, and nothing it reads is written anywhere.
/// </summary>
/// <remarks>
/// Given the keypaste sign-in, a link on keypaste's own service opens as that account, which its sender is then shown; a
/// front end says so before Open, from <see cref="ShareOpened.OpensAs"/>, and hands that same account back to
/// <see cref="OpenAsync"/>, so an open never names someone the person was not told it would.
/// </remarks>
/// <param name="client">The share service the link's own endpoint is reached through.</param>
/// <param name="accounts">The keypaste sign-in to open as, or null to open every link without one.</param>
public sealed class ShareOpener(ShareClient client, AccountStore? accounts = null)
{
    private readonly ShareClient _client = client ?? throw new ArgumentNullException(nameof(client));

    /// <summary>Whether the share still opens, how often and until when, and who it would open as, spending no view.</summary>
    /// <remarks>
    /// Whether it needs a passphrase is known now only for a link whose check the service still sends, as for one keypaste
    /// 1.0.0 made; a link this app made says so once opened.
    /// </remarks>
    public async Task<ShareOpened> PeekAsync(ShareAddress address, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(address);

        var at = _client.WithEndpoint(address.Endpoint);
        var (status, failure) = await at.StatusAsync(address.Id, ct).ConfigureAwait(false);

        return failure != ShareFailure.None || status is null ? new ShareOpened(ShareOpenEnd.Failed, null, null, at.Describe(failure))
            : !status.Exists ? new ShareOpened(ShareOpenEnd.Gone, null, null, ShareClient.GoneMessage)
            : new ShareOpened(status.NeedsPassphrase ? ShareOpenEnd.NeedsPassphrase : ShareOpenEnd.Opened, null, status.ViewsLeft, status.NeedsPassphrase ? _needsBeforeOpen : string.Empty)
            {
                ExpiresAt = status.ExpiresAt,
                OpensAs = address.IsElsewhere ? null : accounts?.Read(),
            };
    }

    /// <summary>Opens the share, spending one of its views, and decrypts it with the passphrase given, if any.</summary>
    /// <param name="address">The link.</param>
    /// <param name="passphrase">The passphrase its sender gave, or empty, which a link that needs one then asks for from <see cref="ShareOpened.Held"/>.</param>
    /// <param name="opensAs">The account the person was told it opens as, from <see cref="PeekAsync"/>, or null to open it without one.</param>
    /// <param name="ct">Cancels the request.</param>
    public async Task<ShareOpened> OpenAsync(ShareAddress address, ReadOnlyMemory<char> passphrase, SignedInAccount? opensAs, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(address);

        var at = _client.WithEndpoint(address.Endpoint);

        // The free check first, so a service that cannot be reached, or a link that is gone, is told with no view spent.
        var (status, failure) = await at.StatusAsync(address.Id, ct).ConfigureAwait(false);
        if (failure != ShareFailure.None || status is null)
        {
            return new ShareOpened(ShareOpenEnd.Failed, null, null, at.Describe(failure) + _noViewUsed);
        }

        if (!status.Exists)
        {
            return new ShareOpened(ShareOpenEnd.Gone, null, null, ShareClient.GoneMessage);
        }

        // A link whose check the service still sends, as one keypaste 1.0.0 made, is checked before its view is spent.
        if (status.Check is { } check)
        {
            if (status.NeedsPassphrase && passphrase.IsEmpty)
            {
                return new ShareOpened(ShareOpenEnd.NeedsPassphrase, null, status.ViewsLeft, _needsBeforeOpen);
            }

            if (!ShareCrypto.TryCheck(check, address.Key, passphrase.Span, out _))
            {
                return status.NeedsPassphrase
                    ? new ShareOpened(ShareOpenEnd.WrongPassphrase, null, status.ViewsLeft, "that passphrase does not open this link" + _noViewUsed)
                    : new ShareOpened(ShareOpenEnd.Failed, null, status.ViewsLeft, "the link's key does not open this share; it may have been copied incompletely" + _noViewUsed);
            }
        }

        var token = address.IsElsewhere ? null : opensAs?.Token;
        var (envelope, opened) = await at.OpenAsync(address.Id, token, ct).ConfigureAwait(false);
        if (envelope is null)
        {
            // The service no longer takes this token, so this computer asks to be signed in again, as making a link does.
            if (opened == ShareFailure.AccountRequired && token is not null)
            {
                accounts?.Forget(token);
                return new ShareOpened(ShareOpenEnd.SignInExpired, null, null, SignInExpiredMessage);
            }

            // An open sent with no answer back may have been spent on the service; one it answered with a refusal was not.
            return opened switch
            {
                ShareFailure.Gone => new ShareOpened(ShareOpenEnd.Gone, null, null, ShareClient.GoneMessage),
                ShareFailure.Network or ShareFailure.Protocol => new ShareOpened(
                    ShareOpenEnd.Failed, null, null, at.Describe(opened) + " while the link was opening, so one of its views may have been used")
                { Spent = ShareViewSpent.Maybe },
                _ => new ShareOpened(ShareOpenEnd.Failed, null, null, at.Describe(opened) + _noViewUsed),
            };
        }

        var left = envelope.ViewsLeft ?? Math.Max(0, status.ViewsLeft - 1);
        return Unseal(new ShareHeld(envelope.Envelope, address.Key, left, envelope.SharedBy, token is null ? null : opensAs), passphrase.Span) with { ExpiresAt = status.ExpiresAt };
    }

    /// <summary>Decrypts an envelope an open already fetched with a passphrase, on this computer, spending no view; a passphrase's key derivation is slow, so a front end calls it off its UI thread.</summary>
    /// <param name="held">The envelope, from <see cref="ShareOpened.Held"/>.</param>
    /// <param name="passphrase">The passphrase its sender gave, or empty.</param>
    public static ShareOpened Unseal(ShareHeld held, ReadOnlySpan<char> passphrase)
    {
        ArgumentNullException.ThrowIfNull(held);

        var left = held.ViewsLeft;
        if (ShareCrypto.TryOpen(held.Envelope, held.Key, passphrase, out var payload, out var error, out var checkRefused))
        {
            return new ShareOpened(ShareOpenEnd.Opened, payload, left, string.Empty) { Spent = ShareViewSpent.Yes, SharedBy = held.SharedBy, OpensAs = held.OpensAs };
        }

        // A passphrase the check refuses is one mistyped, or a link copied incompletely; one it takes means the envelope was altered.
        if (ShareCrypto.NeedsPassphrase(held.Envelope) && (passphrase.IsEmpty || checkRefused))
        {
            return passphrase.IsEmpty
                ? new ShareOpened(ShareOpenEnd.NeedsPassphrase, null, left, NeedsPassphraseMessage) { Spent = ShareViewSpent.Yes, SharedBy = held.SharedBy, Held = held }
                : new ShareOpened(ShareOpenEnd.WrongPassphrase, null, left, WrongPassphraseMessage) { Spent = ShareViewSpent.Yes, SharedBy = held.SharedBy, Held = held };
        }

        return new ShareOpened(ShareOpenEnd.Failed, null, left, error + (left == 0 ? "; opening it used its last view, so the link won't open again" : "; opening it used one of its views"))
        { Spent = ShareViewSpent.Yes, SharedBy = held.SharedBy };
    }

    /// <summary>What a front end says when the service no longer takes the sign-in a link was to open as.</summary>
    public const string SignInExpiredMessage = "your keypaste sign-in has expired, so the link did not open; sign in again to open it as you; no view was used";

    /// <summary>What a front end says once an open fetched a link that needs its passphrase.</summary>
    public const string NeedsPassphraseMessage = "this link needs the passphrase its sender gave you; opening it used a view, and typing the passphrase uses no more";

    /// <summary>What a front end says when the passphrase does not open what an open fetched.</summary>
    public const string WrongPassphraseMessage = "that passphrase does not open this link; try it again, which uses no more views";

    private const string _noViewUsed = "; no view was used";

    private const string _needsBeforeOpen = "this link needs the passphrase its sender gave you";
}

/// <summary>What adding a received share to a vault left out.</summary>
/// <param name="Name">The item it was written as.</param>
/// <param name="Skipped">The shared fields' names that no item here can hold, such as a field KeePassXC keeps for itself.</param>
public sealed record ShareReceived(EntryName Name, IReadOnlyList<string> Skipped);

/// <summary>Writes a share that was opened into a vault, as a new item or into one field of an item there. None of these save.</summary>
public static class ShareReceipt
{
    /// <summary>The tag a new item made from a share carries, which lists it under Shared with me and which KeePassXC shows.</summary>
    public const string SharedTag = "shared";

    /// <summary>
    /// The share's fields as a new item at the vault's top level, as New makes one, under <paramref name="title"/>, tagged
    /// <see cref="SharedTag"/> and with a last line in its notes saying who shared it and when.
    /// </summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="payload">What the share held.</param>
    /// <param name="title">The new item's title, which no item at the top level may have.</param>
    /// <param name="sharedBy">The sender's address as keypaste's server attested it, or null where it is not known.</param>
    /// <exception cref="VaultException">The title is taken or refused. Nothing is changed.</exception>
    public static ShareReceived AddItem(Vault vault, SharePayload payload, string title, string? sharedBy)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(title);

        string Standard(string name) => payload.Fields.FirstOrDefault(field => field.Name == name)?.Value ?? string.Empty;

        List<FieldWrite> custom = [];
        List<string> skipped = [];
        foreach (var field in payload.Fields.Where(field => !field.IsStandard))
        {
            if (FieldNameRules.IsWritable(field.Name, out _) && custom.All(kept => kept.Name != field.Name))
            {
                // Someone else chose the type, so it stays a guess until the person confirms it here.
                custom.Add(new FieldWrite(field.Name, field.Value, field.Protected, field.Type, TypeGuessed: true));
            }
            else
            {
                skipped.Add(field.Name);
            }
        }

        var entry = new VaultEntry
        {
            Title = title.Trim(),
            Username = Standard("username"),
            Password = Standard("password"),
            Url = Standard("url"),
            Notes = WithSharedLine(Standard("notes"), sharedBy, payload.Created),
        };
        vault.CreateEntry(entry, custom, [SharedTag]);
        return new ShareReceived(EntryName.Of(entry), skipped);
    }

    /// <summary>
    /// The notes with one line after them: "Shared by alice@example.com on 29 Nov 2026", or "Shared on 29 Nov 2026" where the
    /// sender is not known. The day is this computer's, of when the share was made; it is the item's own text, so it is not translated.
    /// </summary>
    public static string WithSharedLine(string notes, string? sharedBy, DateTimeOffset sharedAt)
    {
        ArgumentNullException.ThrowIfNull(notes);

        var day = sharedAt.ToLocalTime().ToString("d MMM yyyy", CultureInfo.InvariantCulture);
        var line = sharedBy is null ? $"Shared on {day}" : $"Shared by {sharedBy} on {day}";
        return notes.Length == 0 ? line : notes.TrimEnd() + "\n\n" + line;
    }

    /// <summary>The share's title, or the first free variant of it at the vault's top level: <c>Title (2)</c>, <c>Title (3)</c>.</summary>
    public static string FreeTitle(Vault vault, string title)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(title);

        var wanted = title.Trim().Length > 0 ? title.Trim() : "Shared item";
        var taken = vault.ReadEntries()
            .Where(entry => entry.GroupPath.Length == 0)
            .Select(entry => entry.Title)
            .ToHashSet(StringComparer.Ordinal);

        if (!taken.Contains(wanted))
        {
            return wanted;
        }

        for (var n = 2; ; n++)
        {
            var next = Invariant($"{wanted} ({n})");
            if (!taken.Contains(next))
            {
                return next;
            }
        }
    }

    /// <summary>
    /// Writes one shared field into the field of the same name on an item, replacing what it held; the old value stays in the
    /// item's history, which is how the change is undone.
    /// </summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="item">The item.</param>
    /// <param name="field">The shared field.</param>
    /// <returns>Whether the item was found and written.</returns>
    /// <exception cref="VaultException">The field is one no item here can hold, or more than one item answers to the name. Nothing is changed.</exception>
    public static bool AddToField(Vault vault, EntryName item, ShareField field)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(field);

        if (!field.IsStandard)
        {
            return vault.SetFields(item, [new FieldWrite(field.Name, field.Value, Type: field.Type, TypeGuessed: true)]);
        }

        if (vault.Find(item) is not { } current)
        {
            return false;
        }

        return vault.UpdateEntry(item, field.Name switch
        {
            "username" => current with { Username = field.Value },
            "password" => current with { Password = field.Value },
            "url" => current with { Url = field.Value },
            _ => current with { Notes = field.Value },
        });
    }

    /// <summary>Whether the item already holds a value in the field of that name, which adding the shared one replaces.</summary>
    public static bool Replaces(Vault vault, EntryName item, ShareField field)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(field);

        if (!field.IsStandard)
        {
            return vault.Fields(item)?.Any(held => held.Name == field.Name) == true;
        }

        return vault.Find(item) is { } current && (field.Name switch
        {
            "username" => current.Username,
            "password" => current.Password,
            "url" => current.Url,
            _ => current.Notes,
        }).Length > 0;
    }
}
