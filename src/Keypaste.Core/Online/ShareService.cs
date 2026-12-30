#pragma warning disable RS0030 // The share service drives the share client.
using System.Buffers.Text;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;

namespace Keypaste.Core.Online;

/// <summary>What to share, for how long and how many times.</summary>
/// <param name="Entry">The entry.</param>
/// <param name="Contents">What of it.</param>
/// <param name="Ttl">How long the link opens for, <see cref="ShareService.MinimumTtl"/> to <see cref="ShareService.MaximumTtl"/>.</param>
/// <param name="Views">How many times it opens, 1 to <see cref="ShareService.MaximumViews"/>.</param>
/// <param name="Passphrase">A passphrase the recipient must also type, or null.</param>
/// <param name="Recipient">The person's own label for who it goes to, never sent to the server.</param>
public sealed record ShareRequest(EntryName Entry, ShareContents Contents, TimeSpan Ttl, int Views, SecretBuffer? Passphrase, string? Recipient);

/// <summary>What sharing or revoking did.</summary>
/// <param name="Ok">Whether it did what was asked.</param>
/// <param name="Link">The link, carrying the key, on a successful share.</param>
/// <param name="Info">The share's record.</param>
/// <param name="Failure">The server's failure, when there was one.</param>
/// <param name="Message">What went wrong, or empty.</param>
public sealed record ShareOutcome(bool Ok, string? Link, ShareInfo? Info, ShareFailure Failure, string Message)
{
    /// <summary>What ends the link at the service, on a successful share, so nobody reads it back from a vault a lock or a reload may have closed.</summary>
    public string? RevokeToken { get; init; }

    /// <inheritdoc/>
    public override string ToString() =>
        $"ShareOutcome {{ Ok = {Ok}, Link = {(Link is null ? "null" : "(redacted)")}, Info = {Info}, Failure = {Failure}, Message = {Message} }}";
}

/// <summary>What forgetting expired shares did.</summary>
/// <param name="Forgotten">How many links were forgotten.</param>
/// <param name="Failure">Why the command should fail, or null when every line was written.</param>
public sealed record ExpiredShares(int Forgotten, string? Failure);

/// <summary>
/// Shares one entry's fields, or the whole item, as an encrypted, expiring, view-limited link, and revokes it.
/// </summary>
/// <remarks>
/// Fail closed at every step after the upload: a record that cannot be saved, or an audit line that
/// cannot be written, withdraws the link from the server before anything is returned. The key lives
/// only in memory and in the returned link. A link on keypaste.com needs the keypaste account this
/// computer is signed in to, and is refused before the vault is read when there is none.
/// </remarks>
/// <param name="client">The share server.</param>
/// <param name="clock">What time it is.</param>
/// <param name="home">keypaste's home, from <see cref="KeypasteHome.Resolve"/>, whose audit lines name each vault by its key there.</param>
/// <param name="actor">Who shares and revokes, as the audit lines record it: the person in the app, or a terminal.</param>
/// <param name="openAudit">Opens the audit log, or returns null when it cannot; the service disposes it.</param>
public sealed class ShareService(ShareClient client, TimeProvider clock, string home, AuditActor actor, Func<AuditLog?> openAudit)
{
    /// <summary>The shortest a link may last.</summary>
    public static readonly TimeSpan MinimumTtl = TimeSpan.FromMinutes(5);

    /// <summary>The longest a link may last.</summary>
    public static readonly TimeSpan MaximumTtl = TimeSpan.FromDays(7);

    /// <summary>The most views a link may carry.</summary>
    public const int MaximumViews = 10;

    /// <summary>The shortest passphrase accepted.</summary>
    /// <remarks>
    /// Whoever holds the link and spends one of its views gets the envelope, and with it a passphrase check to test guesses
    /// against offline (T-33); only a long passphrase survives that.
    /// </remarks>
    public const int MinimumPassphraseLength = 20;

    /// <summary>A passphrase for a new share, six generated words, which the person sends apart from the link; the caller disposes it.</summary>
    public static SecretBuffer GeneratePassphrase()
    {
        var passphrase = new SecretBuffer();
        PasswordGenerator.Append(PassphraseRecipe.Default, passphrase);
        return passphrase;
    }

    /// <summary>The rule a refused passphrase is told, with the way to make one that passes.</summary>
    public static string PassphraseLengthRule { get; } =
        $"a passphrase has at least {MinimumPassphraseLength} characters; `keypaste generate --words 6` makes one";

    /// <summary>The longest recipient label kept.</summary>
    public const int MaximumRecipientLength = 128;

    /// <summary>The words a terminal shares by beside a custom field's name: the whole item, the standard fields and <c>login</c>, which is username, password and URL together.</summary>
    public static readonly IReadOnlyList<string> Fields = [ShareContents.WholeWord, "password", "username", "url", "notes", ShareContents.LoginWord];

    /// <summary>What a terminal may name, as the CLI's refusal says it.</summary>
    public const string FieldRule = "item, password, username, url, notes, login or a custom field named like an environment variable";

    /// <summary>Whether a terminal may name this: one of <see cref="Fields"/> or a custom field <see cref="CredentialFields.IsCustom"/> accepts.</summary>
    /// <param name="field">The word or the field's name.</param>
    /// <returns><see langword="true"/> when a share may seal it.</returns>
    public static bool IsShareable(string field)
    {
        ArgumentNullException.ThrowIfNull(field);

        return Fields.Contains(field, StringComparer.Ordinal) || CredentialFields.IsCustom(field);
    }

    /// <summary>
    /// Whether a link may name this field: a standard field's share name, or any custom field an item can
    /// hold except a one-time code's setup and KeePassXC's own.
    /// </summary>
    /// <param name="field">The field name, as <see cref="ShareField.Standard"/> or the item names it.</param>
    public static bool IsPickable(string field)
    {
        ArgumentNullException.ThrowIfNull(field);

        return ShareField.Standard.Contains(field, StringComparer.Ordinal)
            || (CredentialFields.IsHeldCustom(field) && !FieldNameRules.IsKeePassXcAttribute(field));
    }

    private const string _tool = "share";

    private readonly ShareClient _client = client ?? throw new ArgumentNullException(nameof(client));
    private readonly TimeProvider _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    private readonly string _home = home ?? throw new ArgumentNullException(nameof(home));
    private readonly Func<AuditLog?> _openAudit = openAudit ?? throw new ArgumentNullException(nameof(openAudit));

    /// <summary>
    /// Makes a change to the open vault and saves it, returning why it was not saved, or null; by default the change is made and
    /// the vault saved here, and the app, which can hold a newer copy of the vault by then, saves through its own write instead.
    /// </summary>
    public Func<Action<Vault>, string?>? Save { get; init; }

    /// <summary>Uploads a sealed share, records it and audits it, then returns its link.</summary>
    public async Task<ShareOutcome> CreateAsync(Vault vault, ShareRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(request);

        if (Validate(request) is { } invalid)
        {
            return Refused(invalid);
        }

        var accounts = new AccountStore(_home);
        string? accountToken = null;
        if (_client.IsDefaultEndpoint)
        {
            if (accounts.Read() is not { } account)
            {
                return new ShareOutcome(false, null, null, ShareFailure.AccountRequired, _client.Describe(ShareFailure.AccountRequired));
            }

            accountToken = account.Token;
        }

        var saved = vault.ReadSaved(out var entries);
        if (saved != SavedRead.Current)
        {
            return Refused(saved switch
            {
                SavedRead.ChangedOnDisk => "the vault changed on disk since it was opened; open it again first",
                SavedRead.Unsaved => "the vault holds changes that are not saved yet; save them first",
                _ => "the vault file could not be read",
            });
        }

        // Before the link is made, since its record is what ends it.
        if (vault.WriteBlock is { } block)
        {
            return Refused($"{VaultWriteBlocks.Why(block)}, so the link could not be kept in it and none was made");
        }

        if (ReservedGroups.IsReserved(request.Entry.GroupPath))
        {
            return Refused("keypaste's own records cannot be shared");
        }

        var what = EntryNameSanitizer.SanitizePath(Path(request.Entry)).Text;
        var matches = entries!
            .Where(entry => string.Equals(entry.GroupPath, request.Entry.GroupPath, StringComparison.Ordinal)
                            && string.Equals(entry.Title, request.Entry.Title, StringComparison.Ordinal)
                            && (request.Entry.Uuid is null || string.Equals(entry.Uuid, request.Entry.Uuid, StringComparison.Ordinal)))
            .Take(2)
            .ToList();
        if (matches.Count != 1)
        {
            return Refused(matches.Count == 0 ? $"no item '{what}'" : $"more than one item is called '{what}'");
        }

        var fields = Select(vault, request.Entry, matches[0], request.Contents, out var unfilled);
        if (unfilled is { } refusal)
        {
            return Refused($"the {refusal.Field} of '{what}' {refusal.Reason}");
        }

        if (fields is null)
        {
            return Refused("the vault changed on disk since it was opened; open it again first");
        }

        if (fields.Count == 0)
        {
            return Refused(NothingToShare(what, request.Contents));
        }

        var created = _clock.GetUtcNow();
        var payload = new SharePayload(matches[0].Title, fields, created);
        var passphrase = request.Passphrase is { Length: > 0 } given ? given.Value : ReadOnlySpan<char>.Empty;
        if (!ShareCrypto.AcceptsPassphrase(passphrase))
        {
            return Refused(ShareCrypto.PassphraseRule);
        }

        if (!ShareCrypto.Fits(payload))
        {
            return new ShareOutcome(false, null, null, ShareFailure.TooLarge, Invariant($"'{what}' is too large to share: a link holds {ShareCrypto.MaximumPlaintextBytes / 1024} KB and this is {ShareCrypto.Size(payload) / 1024.0:0.#} KB; share fewer fields, or move long notes or keys to an attachment"));
        }

        var sealedShare = ShareCrypto.Seal(payload, passphrase);
        var revokeToken = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var revokeHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(revokeToken)));

        var (accepted, failure, message) = await _client
            .CreateAsync(sealedShare.Envelope, request.Views, (int)request.Ttl.TotalSeconds, revokeHash, accountToken, ct)
            .ConfigureAwait(false);
        if (accepted is null)
        {
            // The service no longer takes this token, so this computer asks to be signed in again.
            if (failure == ShareFailure.AccountRequired)
            {
                accounts.Forget(accountToken);
            }

            return new ShareOutcome(false, null, null, failure, message);
        }

        var recipient = request.Recipient is { Length: > 0 } label
            ? EntryNameSanitizer.SanitizeProse(label, MaximumRecipientLength).Text
            : null;
        var info = new ShareInfo(
            accepted.Id,
            what,
            request.Contents.Text,
            recipient,
            accepted.ExpiresAt - request.Ttl,
            accepted.ExpiresAt,
            request.Views,
            sealedShare.HasPassphrase,
            _client.Origin,
            matches[0].Uuid);

        var store = new ShareStore(vault);
        if (!TryWrite(vault, open => new ShareStore(open).Add(info, revokeToken), out var unsaved))
        {
            var opens = await WithdrawAsync(info.Id, revokeToken).ConfigureAwait(false);
            TryForget(vault, store, info.Id, save: false);
            return Refused(opens is null
                ? $"the vault could not be saved ({unsaved}), so the link was withdrawn"
                : $"the vault could not be saved ({unsaved}) and the link could not be withdrawn ({opens}), so it stays open until it expires; nobody was given it");
        }

        if (!TryAudit(vault, AuditMethod.ShareCreated, info, ShareAuditReason.Created(info)))
        {
            if (await WithdrawAsync(info.Id, revokeToken).ConfigureAwait(false) is { } opens)
            {
                // The record stays, since only its revoke token can still end the link.
                return Refused($"the audit log could not be written and the link could not be withdrawn ({opens}), so it still opens; revoke it from your shared links");
            }

            TryForget(vault, store, info.Id, save: true);
            return Refused("the audit log could not be written, so the link was withdrawn");
        }

        return new ShareOutcome(true, _client.LinkTo(info.Id, sealedShare.Key), info, ShareFailure.None, string.Empty) { RevokeToken = revokeToken };
    }

    /// <summary>Ends a link just made that nobody was handed, leaving the vault's record as it is.</summary>
    /// <param name="id">The link's id.</param>
    /// <param name="revokeToken">What ends it.</param>
    /// <returns>Why the link still opens, or null once it does not.</returns>
    internal async Task<string?> WithdrawAsync(string id, string revokeToken)
    {
        var failure = await _client.RevokeAsync(id, revokeToken, CancellationToken.None).ConfigureAwait(false);
        return failure == ShareFailure.None ? null : _client.Describe(failure);
    }

    /// <summary>Revokes the one share whose id starts with <paramref name="idPrefix"/> and forgets it.</summary>
    /// <remarks>A share the server no longer has is forgotten too. One the server could not be asked about is kept.</remarks>
    public async Task<ShareOutcome> RevokeAsync(Vault vault, string idPrefix, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(idPrefix);

        var store = new ShareStore(vault);
        var info = store.Find(idPrefix, out var ambiguous);
        if (info is null)
        {
            return Refused(ambiguous ? $"more than one share starts with '{idPrefix}'" : $"no share starts with '{idPrefix}'");
        }

        if (!store.TryGetRevokeToken(info.Id, out var token) || !ShareEndpoint.TryParseRecorded(info.Endpoint, out var endpoint))
        {
            return Refused($"the record of share {info.Id} is incomplete, so it cannot be revoked from here");
        }

        var recorded = _client.WithEndpoint(endpoint);
        var failure = await recorded.RevokeAsync(info.Id, token, ct).ConfigureAwait(false);
        if (failure != ShareFailure.None)
        {
            return new ShareOutcome(false, null, info, failure, recorded.Describe(failure));
        }

        var kept = TryWrite(vault, open => new ShareStore(open).Remove(info.Id), out var unsaved) ? null : unsaved;

        if (!TryAudit(vault, AuditMethod.ShareRevoked, info, $"share {info.Id} revoked"))
        {
            return new ShareOutcome(false, null, info, ShareFailure.None, "the link was revoked, but the audit log could not be written");
        }

        if (kept is not null)
        {
            return new ShareOutcome(false, null, info, ShareFailure.None, $"the link was revoked and no longer opens, but it stays listed: the vault could not be saved ({kept})");
        }

        return new ShareOutcome(true, null, info, ShareFailure.None, string.Empty);
    }

    /// <summary>Forgets every share past its expiry, which the server has already withdrawn, recording each as a revoke does.</summary>
    /// <remarks>As for a revoke, what is done stands when a line cannot be written and the caller is told; each remaining line is still tried.</remarks>
    public ExpiredShares ForgetExpired(Vault vault)
    {
        ArgumentNullException.ThrowIfNull(vault);

        var store = new ShareStore(vault);
        var now = _clock.GetUtcNow();
        var expired = store.List().Where(info => info.Expires <= now).ToList();

        if (expired.Count == 0)
        {
            return new ExpiredShares(0, null);
        }

        List<ShareInfo> forgotten = [];

        if (!TryWrite(vault, open => forgotten.AddRange(expired.Where(info => new ShareStore(open).Remove(info.Id))), out var unsaved))
        {
            return new ExpiredShares(0, $"the expired links were not forgotten, because the vault could not be saved ({unsaved})");
        }

        var unrecorded = 0;

        foreach (var info in forgotten)
        {
            if (!TryAudit(vault, AuditMethod.ShareRevoked, info, $"share {info.Id} expired and forgotten"))
            {
                unrecorded++;
            }
        }

        return new ExpiredShares(
            forgotten.Count,
            unrecorded > 0 ? Invariant($"forgot {forgotten.Count} expired link{(forgotten.Count == 1 ? string.Empty : "s")}, but the audit log could not be written for {unrecorded} of them") : null);
    }

    /// <summary>Every recorded share with its status: <c>N views left</c>, <c>gone</c>, <c>expired</c> or <c>unknown</c>.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="online">Whether to ask the server; offline every live share is <c>unknown</c>.</param>
    /// <param name="ct">Cancels the requests.</param>
    public async Task<IReadOnlyList<(ShareInfo Info, string Status, int? ViewsLeft)>> ListAsync(Vault vault, bool online, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(vault);

        var now = _clock.GetUtcNow();
        List<(ShareInfo, string, int?)> rows = [];

        foreach (var info in new ShareStore(vault).List())
        {
            if (info.Expires <= now)
            {
                rows.Add((info, "expired", null));
                continue;
            }

            if (!online || !ShareEndpoint.TryParseRecorded(info.Endpoint, out var endpoint))
            {
                rows.Add((info, "unknown", null));
                continue;
            }

            var (status, failure) = await _client.WithEndpoint(endpoint).StatusAsync(info.Id, ct).ConfigureAwait(false);
            rows.Add(failure != ShareFailure.None || status is null ? (info, "unknown", null)
                : !status.Exists ? (info, "gone", null)
                : (info, status.ViewsLeft == 1 ? "1 view left" : Invariant($"{status.ViewsLeft} views left"), status.ViewsLeft));
        }

        return rows;
    }

    /// <summary>When a recorded share was opened and by whom, as its server keeps that for 30 days, or null where that is not known.</summary>
    /// <param name="vault">The open vault, which holds the share's revoke token.</param>
    /// <param name="info">The share.</param>
    /// <param name="ct">Cancels the request.</param>
    public async Task<IReadOnlyList<ShareOpenReceipt>?> ReceiptAsync(Vault vault, ShareInfo info, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(info);

        if (!new ShareStore(vault).TryGetRevokeToken(info.Id, out var token) || !ShareEndpoint.TryParseRecorded(info.Endpoint, out var endpoint))
        {
            return null;
        }

        var (opens, _) = await _client.WithEndpoint(endpoint).ReceiptAsync(info.Id, token, ct).ConfigureAwait(false);
        return opens;
    }

    /// <summary>Whether a link may last this long:<see cref="MinimumTtl"/> to <see cref="MaximumTtl"/>, in whole seconds, which is what the server is sent.</summary>
    /// <param name="ttl">How long the link would open for.</param>
    /// <returns><see langword="true"/> when a share may be made for that long.</returns>
    public static bool IsValidTtl(TimeSpan ttl) =>
        ttl >= MinimumTtl && ttl <= MaximumTtl && ttl.Ticks % TimeSpan.TicksPerSecond == 0;

    /// <summary>Whether a link may open this many times: 1 to <see cref="MaximumViews"/>.</summary>
    /// <param name="views">How many times it would open.</param>
    /// <returns><see langword="true"/> when a share may carry that many views.</returns>
    public static bool IsValidViews(int views) => views is >= 1 and <= MaximumViews;

    /// <summary>Whether a recipient label is short enough to keep: none, or at most <see cref="MaximumRecipientLength"/> characters.</summary>
    /// <param name="recipient">The label, or null.</param>
    /// <returns><see langword="true"/> when the label may be kept.</returns>
    public static bool IsValidRecipient(string? recipient) => recipient is not { Length: > MaximumRecipientLength };

    /// <summary>Whether a passphrase may seal a share: at least <see cref="MinimumPassphraseLength"/> characters that <see cref="ShareCrypto.AcceptsPassphrase"/> accepts.</summary>
    /// <param name="passphrase">The passphrase.</param>
    /// <returns><see langword="true"/> when a share may be sealed under it.</returns>
    public static bool IsValidPassphrase(ReadOnlySpan<char> passphrase) =>
        passphrase.Length >= MinimumPassphraseLength && ShareCrypto.AcceptsPassphrase(passphrase);

    /// <summary>What is wrong with a request before the vault is read, or null when nothing is.</summary>
    /// <param name="request">The request.</param>
    /// <returns>The reason it would be refused, or null.</returns>
    public static string? Validate(ShareRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var named = request.Contents.Fields;

        if (named.Count != named.Distinct(StringComparer.Ordinal).Count() || !named.All(IsPickable))
        {
            return $"'{EntryNameSanitizer.SanitizeProse(string.Join(", ", named), 64).Text}' is not a field that can be shared";
        }

        if (!IsValidViews(request.Views))
        {
            return $"a link opens 1 to {MaximumViews} times";
        }

        if (!IsValidTtl(request.Ttl))
        {
            return "a link lasts from 5 minutes to 7 days";
        }

        if (request.Passphrase is { Length: > 0 and < MinimumPassphraseLength })
        {
            return PassphraseLengthRule;
        }

        return IsValidRecipient(request.Recipient)
            ? null
            : $"a recipient label has at most {MaximumRecipientLength} characters";
    }

    /// <summary>Why an item has nothing of <paramref name="contents"/> to share, in the words a made link's refusal uses, or null when it has.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="name">The item, found already.</param>
    /// <param name="contents">What is shared.</param>
    /// <returns>The reason, or null.</returns>
    /// <remarks>Asked before a person is, so nobody allows a link that can't be made.</remarks>
    internal static string? Unshareable(Vault vault, EntryName name, ShareContents contents)
    {
        if (vault.Find(name) is not { } entry)
        {
            return $"no item '{WholeNames.Path(Path(name))}'";
        }

        var what = WholeNames.Path(Path(name));
        var fields = Select(vault, name, entry, contents, out var unfilled);

        return unfilled is { } refusal ? $"the {refusal.Field} of '{what}' {refusal.Reason}"
            : fields is null ? "the vault changed on disk since it was opened; open it again first"
            : fields.Count == 0 ? NothingToShare(what, contents)
            : null;
    }

    /// <summary>
    /// Why a terminal's word is refused for this item: it holds a custom field of that very name, and the word shares more than that
    /// field. Null when the word can only mean one thing.
    /// </summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="name">The item, found already.</param>
    /// <param name="word">What the terminal typed.</param>
    /// <returns>The reason, or null.</returns>
    public static string? Ambiguous(Vault vault, EntryName name, string word)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(word);

        return word is ShareContents.WholeWord or ShareContents.LoginWord && (vault.Fields(name) ?? []).Any(held => string.Equals(held.Name, word, StringComparison.Ordinal))
            ? $"'{WholeNames.Path(Path(name))}' has a field called {word}, and here {word} means {(word == ShareContents.WholeWord ? "the whole item" : "the username, password and URL")}; share either from the item in the app"
            : null;
    }

    /// <summary>Each field a share reads through a reference, with the permanent ID and field of every step to its source.</summary>
    internal static IReadOnlyList<string> ReadThrough(Vault vault, EntryName name, ShareContents contents) =>
    [
        .. Named(vault.Fields(name) ?? [], contents)
            .SelectMany(field => vault.FollowReference(name, field)?.Steps.Select(step => $"{field}={step.Item}#{step.Field}") ?? []),
    ];

    private static IEnumerable<string> Named(IReadOnlyList<EntryField> custom, ShareContents contents) =>
        contents.IsWhole ? [.. ShareField.Standard, .. custom.Select(held => held.Name).Where(IsPickable)] : contents.Fields;

    private static string NothingToShare(string what, ShareContents contents) =>
        contents.Fields is [var one] ? $"'{what}' has no {one} to share"
        : contents.Equals(ShareContents.Login) ? $"'{what}' has no {contents.Text} to share"
        : $"'{what}' holds nothing to share";

    /// <summary>
    /// The fields to seal, each under its name with its own entry's placeholders filled in, or null
    /// when a saved read found the vault changed or a field could not be filled in, which <paramref name="unfilled"/> then names.
    /// </summary>
    private static List<ShareField>? Select(Vault vault, EntryName name, VaultEntry entry, ShareContents contents, out (string Field, string Reason)? unfilled)
    {
        unfilled = null;
        List<(string Name, string Value, FieldType Type)> chosen = [];
        var custom = vault.Fields(name) ?? [];

        foreach (var named in Named(custom, contents))
        {
            switch (named)
            {
                case "username":
                    chosen.Add((named, entry.Username, ShareField.StandardType(named)));
                    break;
                case "password":
                    chosen.Add((named, entry.Password, ShareField.StandardType(named)));
                    break;
                case "url":
                    chosen.Add((named, entry.Url, ShareField.StandardType(named)));
                    break;
                case "notes":
                    chosen.Add((named, entry.Notes, ShareField.StandardType(named)));
                    break;
                default:
                    var type = vault.TypeOfCustom(name, named);

                    // A link outlives a current code, so only a value shared as stored is ever sealed; the whole item leaves the rest out.
                    if (type != FieldType.Reference && (!FieldRelease.Reaches(type) || FieldTypes.Of(type).Release != ReleaseForm.Value))
                    {
                        if (contents.IsWhole)
                        {
                            continue;
                        }

                        unfilled = (named, type == FieldType.OneTimeCode ? "is a one-time code, whose current code ends long before a link is opened" : FieldRelease.Refusal(type));
                        return null;
                    }

                    if (vault.ReadSavedField(name, named, out var value) != SavedRead.Current)
                    {
                        return null;
                    }

                    chosen.Add((named, value ?? string.Empty, type));
                    break;
            }
        }

        List<ShareField> fields = [];

        foreach (var (shown, stored, type) in chosen)
        {
            var value = stored;

            // A reference seals its source's value, which only a type shared as stored gives; never its own text.
            if (FieldReferences.IsReference(stored))
            {
                if (vault.FollowReference(name, shown) is not { } followed)
                {
                    return null;
                }

                if (followed.Source is not null && FieldTypes.Of(followed.Type).Release != ReleaseForm.Value)
                {
                    unfilled = (shown, $"is a reference to {followed.Shown}, which {(followed.Type == FieldType.OneTimeCode ? "is a one-time code, whose current code ends long before a link is opened" : FieldRelease.Refusal(followed.Type))}");
                    return null;
                }

                var through = EnvResolution.Through(followed, DateTimeOffset.UtcNow);

                if (through.Value is not { } given)
                {
                    unfilled = (shown, through.Refusal ?? string.Empty);
                    return null;
                }

                if (given.Length > 0)
                {
                    // The link declares the type its value has: the source's, never looser than the field's own.
                    fields.Add(new ShareField(shown, given, type == FieldType.Reference ? followed.Type : FieldTypes.Stricter(type, followed.Type)));
                }

                continue;
            }

            if (KeePassPlaceholders.Holds(stored))
            {
                if (vault.ReadSavedFill(name, shown, stored, out var fill) != SavedRead.Current || fill is null)
                {
                    return null;
                }

                if (fill.Value is not { } filled)
                {
                    unfilled = (shown, fill.Refusal ?? string.Empty);
                    return null;
                }

                value = filled;
            }

            if (value.Length > 0)
            {
                fields.Add(new ShareField(shown, value, type));
            }
        }

        return fields;
    }

    private static string Path(EntryName name) => name.GroupPath.Length == 0 ? name.Title : name.GroupPath + "/" + name.Title;

    /// <summary>Makes a change and saves it. A vault locked meanwhile is a failure like any other, so the caller still withdraws.</summary>
    private bool TryWrite(Vault vault, Action<Vault> change, out string error)
    {
        if (Save is { } save)
        {
            error = save(change) ?? string.Empty;
            return error.Length == 0;
        }

        if (vault.WriteBlock is { } block)
        {
            error = VaultWriteBlocks.Why(block);
            return false;
        }

        try
        {
            change(vault);
            vault.Save();
            error = string.Empty;
            return true;
        }
        catch (Exception ex) when (ex is VaultException or IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            error = ex switch
            {
                ObjectDisposedException => "the vault was locked",
                VaultNotSavedException unsaved => unsaved.Why,
                _ => ex.Message,
            };
            return false;
        }
    }

    private void TryForget(Vault vault, ShareStore store, string id, bool save)
    {
        if (save && Save is not null)
        {
            TryWrite(vault, open => new ShareStore(open).Remove(id), out _);
            return;
        }

        try
        {
            store.Remove(id);
            if (save)
            {
                vault.Save();
            }
        }
        catch (Exception ex) when (ex is VaultException or IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            // The server has already withdrawn it; a record left behind names a link that no longer opens.
        }
    }

    private bool TryAudit(Vault vault, AuditMethod method, ShareInfo info, string reason)
    {
        using var audit = _openAudit();

        return audit is not null && audit.TryAppend(
            new AuditRecord
            {
                Tool = _tool,
                Client = new AuditClient(actor, "keypaste share", CoreInfo.Version, null),
                Args = new AuditArgs { Entry = info.What, Item = info.Item, Field = info.Field },
                Decision = AuditDecision.Granted,
                Method = method,
                Reason = reason,
                Vault = VaultIdentity.Of(_home, vault.Path).Key,
            },
            out _);
    }

    private static ShareOutcome Refused(string message) => new(false, null, null, ShareFailure.Refused, message);
}
