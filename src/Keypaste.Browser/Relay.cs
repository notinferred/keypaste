using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Browser;
using Keypaste.Core.Ipc;
using Keypaste.Core.Ownership;
using Keypaste.Core.Requests;
using Keypaste.Infrastructure;
using static Keypaste.Browser.ExtensionProtocol;

namespace Keypaste.Browser;

/// <summary>
/// keypaste as KeePassXC-Browser's native messaging host: it ends the extension's NaCl box session, answers itself whatever
/// keypaste refuses, and sends the vault's owner only typed requests over its pipe, as a browser's attachment. It never opens
/// the vault and writes no audit line.
/// </summary>
/// <remarks>
/// <para>
/// One message is answered at a time, and the browser's next is read only once the one before has its reply, so no reply
/// overtakes another and a signal never lands inside one.
/// </para>
/// <para>
/// Between messages the relay keeps its link to the owner with a read pending, so a lock, which ends the link, is told to the
/// extension as <c>database-locked</c> at once. The first request after the relay told the extension the vault was not open that
/// finds it unlocked is preceded by <c>database-unlocked</c>.
/// </para>
/// <para>
/// A released password passes through here in plaintext between the pipe and the box (THREATS.md T-48). The relay zeroes the
/// bytes it sealed; the strings it decoded stay until the collector takes them, as the bridge's do (T-18).
/// </para>
/// </remarks>
internal sealed class Relay : IAsyncDisposable
{
    private const int _longestEcho = 64;

    // Only the origin of the page a new login is for reaches the item, so a longer address is refused rather than carried.
    private const int _longestNewLoginUrl = 2048;

    private static readonly TimeSpan _connectTimeout = TimeSpan.FromMilliseconds(500);

    // The extension gives a status check 500 ms in all, however many vaults are locked; an owner that is up keeps a listener waiting, so it answers at once.
    private static readonly TimeSpan _statusConnectTimeout = TimeSpan.FromMilliseconds(50);
    // How often a request whose unlock is done looks for the unlocked vault's owner.
    private static readonly TimeSpan _unlockPoll = TimeSpan.FromMilliseconds(250);
    // A browser's request goes to the front of the waiting line, so at first it waits for the card on screen and its own; the owner's word on its place moves the bound as the line does.
    private static readonly TimeSpan _answerBound = LineWaits.For(1);
    private static readonly JsonDocumentOptions _strict = new() { AllowDuplicateProperties = false };

    private readonly RelayOptions _options;
    private readonly Stream _output;
    private readonly NonceLedger _nonces = new();
    private BoxKeyPair? _keys;
    private byte[]? _extensionKey;
    private BrowserLink? _link;
    private RelayVault? _reached;
    private Pairing? _paired;
    private string? _databaseHash;
    private IReadOnlyList<string> _features = [];
    private bool _toldLocked;

    private Relay(RelayOptions options, Stream output)
    {
        _options = options;
        _output = output;
    }

    /// <summary>The vault the link's owner was attached through, which each request names; empty before any was.</summary>
    private string VaultPath => _reached?.Path ?? string.Empty;

    /// <summary>Answers the browser until it closes standard input or <paramref name="stop"/> is cancelled.</summary>
    /// <param name="options">Who started the relay, and where the owner is.</param>
    /// <param name="input">The browser's messages, standard input.</param>
    /// <param name="output">Where the replies go, standard output, which carries nothing else.</param>
    /// <param name="error">Where a reason to stop is written, standard error.</param>
    /// <param name="stop">Cancelled when the browser sends SIGTERM.</param>
    /// <returns>0 once the browser is done, or 1 for a message too large to read.</returns>
    internal static async Task<int> RunAsync(RelayOptions options, Stream input, Stream output, TextWriter error, CancellationToken stop)
    {
        await using var relay = new Relay(options, output);

        return await relay.ServeAsync(input, error, stop).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        _keys?.Dispose();
        await DropLinkAsync().ConfigureAwait(false);
    }

    private async Task<int> ServeAsync(Stream input, TextWriter error, CancellationToken stop)
    {
        var stopped = Task.Delay(Timeout.Infinite, stop);
        var reading = NativeMessages.ReadAsync(input, stop);

        while (true)
        {
            var first = await Task.WhenAny(reading, stopped, _link?.Ended ?? stopped).ConfigureAwait(false);

            if (first == stopped)
            {
                return 0;
            }

            try
            {
                if (first != reading)
                {
                    await OwnerEndedAsync(stop).ConfigureAwait(false);
                    continue;
                }

                if (await reading.ConfigureAwait(false) is not { } message)
                {
                    return 0;
                }

                await SendAsync(await ReplyAsync(message, stop).ConfigureAwait(false), stop).ConfigureAwait(false);
            }
            catch (InvalidDataException ex)
            {
                await error.WriteLineAsync($"keypaste: {ex.Message}", CancellationToken.None).ConfigureAwait(false);
                return 1;
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
            {
                // The browser closed the pipes, or is stopping the relay.
                return 0;
            }

            reading = NativeMessages.ReadAsync(input, stop);
        }
    }

    private async Task<byte[]> ReplyAsync(byte[] message, CancellationToken stop)
    {
        if (Strings(message) is not { } outer)
        {
            return Error(string.Empty, ExtensionError.EmptyMessageReceived);
        }

        var action = outer.GetValueOrDefault("action") ?? string.Empty;

        if (action == ChangePublicKeys)
        {
            return ChangeKeys(outer);
        }

        if (Refused.TryGetValue(action, out var refused))
        {
            return Error(action, refused, outer.GetValueOrDefault("requestID"));
        }

        if (action is not (GetDatabaseHash or Associate or TestAssociate or GetLogins or GetLogin or OpenKeypaste or LockDatabase
            or GeneratePassword or SetLogin or GetTotp or HasCode or KeepDraft or DiscardDraft or UndoLogin or NeverSites))
        {
            return Error(action, ExtensionError.IncorrectAction);
        }

        if (_keys is null || _extensionKey is null)
        {
            return Error(action, ExtensionError.ClientPublicKeyNotReceived);
        }

        if (!TryOpen(outer, _keys, _extensionKey, out var replyNonce, out var inner, out var broken))
        {
            return Error(action, ExtensionError.CannotDecryptMessage);
        }

        if (inner.GetValueOrDefault("action") != action)
        {
            return Error(action, ExtensionError.IncorrectAction);
        }

        if (broken.Count > 0)
        {
            return action == SetLogin && broken.TrueForAll(name => name is "login" or "password")
                ? Error(action, ExtensionError.ActionCancelledOrDenied, words: BrowserSaveReply.NotStorable)
                : Error(action, ExtensionError.CannotDecryptMessage);
        }

        // Only the pick of one login may say that the page asks for an email, so no list or other request ever carries it.
        if (inner.ContainsKey("emailOnly") && action != GetLogin)
        {
            return Error(action, ExtensionError.ActionCancelledOrDenied);
        }

        var knock = outer.GetValueOrDefault("triggerUnlock") == True;

        return action switch
        {
            GetDatabaseHash => await DatabaseHashAsync(replyNonce, knock, stop).ConfigureAwait(false),
            Associate => await AssociateAsync(inner, replyNonce, knock, stop).ConfigureAwait(false),
            TestAssociate => await TestAssociateAsync(inner, replyNonce, knock, stop).ConfigureAwait(false),
            GetLogins => await GetLoginsAsync(inner, replyNonce, knock, stop).ConfigureAwait(false),
            GetLogin => await GetLoginAsync(inner, replyNonce, knock, stop).ConfigureAwait(false),
            OpenKeypaste => await OpenKeypasteAsync(inner, replyNonce, stop).ConfigureAwait(false),
            GeneratePassword => await GeneratePasswordAsync(inner, replyNonce, knock, outer.GetValueOrDefault("requestID"), stop).ConfigureAwait(false),
            SetLogin or KeepDraft or DiscardDraft or UndoLogin => await SetLoginAsync(action, inner, replyNonce, knock, stop).ConfigureAwait(false),
            NeverSites => await NeverSitesAsync(inner, replyNonce, stop).ConfigureAwait(false),
            GetTotp => await GetTotpAsync(inner, replyNonce, knock, stop).ConfigureAwait(false),
            HasCode => await HasCodeAsync(inner, replyNonce, stop).ConfigureAwait(false),
            _ => await LockAsync(replyNonce, stop).ConfigureAwait(false),
        };
    }

    /// <summary>A fresh host key pair at each key exchange, as KeePassXC makes one, which also forgets the pairing last checked.</summary>
    private byte[] ChangeKeys(Dictionary<string, string> outer)
    {
        if (!TryBase64(outer.GetValueOrDefault("publicKey"), NaclBox.KeyLength, out var extensionKey)
            || !TryBase64(outer.GetValueOrDefault("nonce"), NaclBox.NonceLength, out var nonce))
        {
            return Error(ChangePublicKeys, ExtensionError.ClientPublicKeyNotReceived);
        }

        if (!_nonces.TryTake(nonce, out var replyNonce))
        {
            return Error(ChangePublicKeys, ExtensionError.KeyChangeFailed);
        }

        var keys = NaclBox.NewKeyPair();
        _keys?.Dispose();
        _keys = keys;
        _extensionKey = extensionKey;
        _paired = null;

        return Json(writer =>
        {
            writer.WriteString("action", ChangePublicKeys);
            writer.WriteString("version", ReportedVersion);
            writer.WriteString("publicKey", Convert.ToBase64String(keys.PublicKey));
            writer.WriteString("nonce", Convert.ToBase64String(replyNonce));
            writer.WriteString("success", True);
        });
    }

    /// <summary>
    /// Opens a request's box, refusing a nonce the session has used or whose increment it has, and reads its string
    /// members; every other member, the extension's other pairings' keys among them, goes no further. The names of the members that
    /// hold no whole text, such as half an emoji from a page's field, come apart, so they are refused and never read as another text.
    /// </summary>
    private bool TryOpen(
        Dictionary<string, string> outer,
        BoxKeyPair keys,
        byte[] extensionKey,
        [NotNullWhen(true)] out byte[]? replyNonce,
        [NotNullWhen(true)] out Dictionary<string, string>? inner,
        out List<string> broken)
    {
        replyNonce = null;
        inner = null;
        broken = [];

        if (!TryBase64(outer.GetValueOrDefault("nonce"), NaclBox.NonceLength, out var nonce)
            || !TryBase64(outer.GetValueOrDefault("message"), null, out var box)
            || !_nonces.TryTake(nonce, out var next)
            || NaclBox.Open(box, nonce, extensionKey, keys.SecretKey) is not { } opened)
        {
            return false;
        }

        try
        {
            inner = Strings(opened, broken);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(opened);
        }

        replyNonce = next;
        return inner is not null;
    }

    /// <summary>
    /// The hash the owner told this attachment, which the extension files keypaste's pairing under, apart from KeePassXC's; an
    /// owner that pairs no browsers tells none, answered with error 2. No <c>oldHash</c> is ever sent.
    /// </summary>
    private async Task<byte[]> DatabaseHashAsync(byte[] replyNonce, bool knock, CancellationToken stop)
    {
        if (await AttachAsync(knock, _statusConnectTimeout, stop).ConfigureAwait(false) is null)
        {
            var state = await IsLockedAsync(stop).ConfigureAwait(false) ? "locked" : "not-running";
            return Error(GetDatabaseHash, ExtensionError.DatabaseNotOpened, extra: writer => writer.WriteString("keypaste", state));
        }

        return _databaseHash is { } hash
            ? Sealed(GetDatabaseHash, replyNonce, writer => writer.WriteString("hash", hash))
            : Error(GetDatabaseHash, ExtensionError.DatabaseHashNotReceived);
    }

    /// <summary>
    /// The hash and the pairing an answer to <c>associate</c> or <c>test-associate</c> carries, as KeePassXC's does, and the features
    /// the owner decides that this relay forwards, so the extension asks for no more.
    /// </summary>
    private void WritePaired(Utf8JsonWriter writer, string pairing)
    {
        if (_databaseHash is { } hash)
        {
            writer.WriteString("hash", hash);
        }

        writer.WriteString("id", pairing);
        writer.WriteStartArray("features");

        foreach (var feature in _features)
        {
            writer.WriteStringValue(feature);
        }

        writer.WriteEndArray();
    }

    /// <summary>
    /// The version a check names, forwarded only to an owner that decides it: as a manifest writes one, or empty when the extension
    /// sent none or anything else, so the owner tells an extension too old to report from a relay that forwards nothing. The
    /// extension sends it before it knows the features, so a check is never refused over it.
    /// </summary>
    private string? ReportedExtensionVersion(Dictionary<string, string> inner) =>
        !Decides(BrowserFeatures.Version) ? null
        : inner.GetValueOrDefault("version") is { } version && ExtensionVersions.TryParse(version, out _) ? version
        : string.Empty;

    /// <summary>Whether the owner this relay attached to last decides a feature, so a request member that needs it may be forwarded.</summary>
    private bool Decides(string feature) => _features.Contains(feature, StringComparer.Ordinal);

    private async Task<byte[]> AssociateAsync(Dictionary<string, string> inner, byte[] replyNonce, bool knock, CancellationToken stop)
    {
        // KeePassXC pairs only a request whose session key is the one the key exchange named.
        if (inner.GetValueOrDefault("idKey") is not { } identificationKey
            || !IsKey(identificationKey)
            || !TryBase64(inner.GetValueOrDefault("key"), NaclBox.KeyLength, out var sessionKey)
            || !sessionKey.AsSpan().SequenceEqual(_extensionKey))
        {
            return Error(Associate, ExtensionError.AssociationFailed);
        }

        if (await AttachAsync(knock, _connectTimeout, stop).ConfigureAwait(false) is not { } session)
        {
            return Error(Associate, ExtensionError.DatabaseNotOpened);
        }

        var request = new BrowserPairRequest(identificationKey) { Vault = VaultPath, Session = session };
        var reply = await ExchangeAsync((link, token) => link.PairAsync(request, token), stop).ConfigureAwait(false);

        if (reply is { Outcome: BrowserOutcome.Done, Pairing: { } pairing } && IsPairing(pairing))
        {
            _paired = new Pairing(pairing, identificationKey, session);
            return Sealed(Associate, replyNonce, writer => WritePaired(writer, pairing));
        }

        return Error(Associate, reply is null or { Outcome: BrowserOutcome.Locked }
            ? ExtensionError.DatabaseNotOpened
            : ExtensionError.ActionCancelledOrDenied);
    }

    private async Task<byte[]> TestAssociateAsync(Dictionary<string, string> inner, byte[] replyNonce, bool knock, CancellationToken stop)
    {
        // Whatever this check finds, no pairing stays proven but the one it proves.
        _paired = null;

        if (inner.GetValueOrDefault("id") is not { } pairing || !IsPairing(pairing) || inner.GetValueOrDefault("key") is not { } key || !IsKey(key))
        {
            return Error(TestAssociate, ExtensionError.AssociationFailed);
        }

        if (await AttachAsync(knock, _statusConnectTimeout, stop).ConfigureAwait(false) is not { } session)
        {
            return Error(TestAssociate, ExtensionError.DatabaseNotOpened);
        }

        var request = new BrowserCheckRequest(pairing, key) { ExtensionVersion = ReportedExtensionVersion(inner), Vault = VaultPath, Session = session };
        var reply = await ExchangeAsync((link, token) => link.CheckAsync(request, token), stop).ConfigureAwait(false);

        if (reply is { Outcome: BrowserOutcome.Done })
        {
            _paired = new Pairing(pairing, key, session);
            var checkForUpdate = reply.CheckForUpdate && Decides(BrowserFeatures.Version);
            var neverSites = Decides(BrowserFeatures.NeverSites) ? reply.NeverSites : null;
            return Sealed(TestAssociate, replyNonce, writer =>
            {
                WritePaired(writer, pairing);

                if (checkForUpdate)
                {
                    writer.WriteString("checkUpdate", True);
                }

                if (neverSites is not null)
                {
                    writer.WriteString("neverSites", neverSites);
                }
            });
        }

        return Error(TestAssociate, reply is null or { Outcome: BrowserOutcome.Locked }
            ? ExtensionError.DatabaseNotOpened
            : ExtensionError.AssociationFailed);
    }

    /// <summary>
    /// Asks for the names of a page's logins under the pairing the last check proved in this unlock, and that pairing alone,
    /// whatever the request's <c>id</c> and <c>keys</c> say. Each entry carries an empty password, as no password leaves keypaste
    /// before the person picks one; a list matching nothing is an answer, not KeePassXC's error 15, so the extension can still
    /// name the vaults that are locked.
    /// </summary>
    private async Task<byte[]> GetLoginsAsync(Dictionary<string, string> inner, byte[] replyNonce, bool knock, CancellationToken stop)
    {
        var (page, refusal) = await PageAsync(GetLogins, inner, knock, stop).ConfigureAwait(false);

        if (page is null)
        {
            return refusal!;
        }

        var request = new BrowserListRequest(page.Paired.Id, page.Paired.Key, page.Url)
        {
            SubmitUrl = page.SubmitUrl,
            TopUrl = page.TopUrl,
            // The extension's fill shortcut reaching into a frame says askTrust false, so an unknown frame is refused, never asked about.
            AsksTrust = inner.GetValueOrDefault("askTrust") != False,
            Vault = VaultPath,
            Session = page.Session,
        };

        if (ApproverProtocol.Encode(request).Length > MessageFramer.MaximumPayloadBytes)
        {
            return Error(GetLogins, ExtensionError.NoLoginsFound);
        }

        var reply = await ExchangeAsync((link, token) => link.ListAsync(request, token), stop).ConfigureAwait(false);

        switch (reply)
        {
            case { Outcome: BrowserOutcome.Done }:
                return Sealed(GetLogins, replyNonce, writer => WriteNames(writer, reply, page.Paired.Id, Decides(BrowserFeatures.Codes)));
            case { Outcome: BrowserOutcome.NotPaired }:
                _paired = null;
                return Error(GetLogins, ExtensionError.AssociationFailed);
            case null or { Outcome: BrowserOutcome.Locked }:
                return Error(GetLogins, ExtensionError.DatabaseNotOpened);
            default:
                return Error(GetLogins, ExtensionError.ActionCancelledOrDenied);
        }
    }

    /// <summary>
    /// Asks for the one login the person picked, which keypaste fills at once, or for the part of it the last fill in the tab left,
    /// with only the parts the page shows; a <c>fill</c> or <c>continued</c> the owner does not decide is refused, never dropped, so
    /// an older owner never releases more than the extension asked for.
    /// </summary>
    private async Task<byte[]> GetLoginAsync(Dictionary<string, string> inner, byte[] replyNonce, bool knock, CancellationToken stop)
    {
        if (inner.GetValueOrDefault("uuid") is not { } uuid || !IsPairing(uuid))
        {
            return Error(GetLogin, ExtensionError.NoLoginsFound);
        }

        BrowserFill? fill = inner.GetValueOrDefault("fill") switch
        {
            null or "both" => BrowserFill.Both,
            "username" => BrowserFill.Username,
            "password" => BrowserFill.Password,
            _ => null,
        };
        var continued = inner.GetValueOrDefault("continued") == True;
        var emailOnly = inner.GetValueOrDefault("emailOnly");

        if (fill is not { } parts)
        {
            return Error(GetLogin, ExtensionError.IncorrectAction);
        }

        var (page, refusal) = await PageAsync(GetLogin, inner, knock, stop).ConfigureAwait(false);

        if (page is null)
        {
            return refusal!;
        }

        if ((inner.ContainsKey("fill") && !Decides(BrowserFeatures.Fill))
            || (continued && !Decides(BrowserFeatures.Continued))
            || (emailOnly is not null && (emailOnly != True || !Decides(BrowserFeatures.FillEmail) || !BrowserReleaseRequest.MayBeEmailOnly(parts, continued))))
        {
            return Error(GetLogin, ExtensionError.ActionCancelledOrDenied);
        }

        var request = new BrowserReleaseRequest(page.Paired.Id, page.Paired.Key, page.Url, uuid)
        {
            SubmitUrl = page.SubmitUrl,
            TopUrl = page.TopUrl,
            Fill = parts,
            Continued = continued,
            EmailOnly = emailOnly is not null,
            Vault = VaultPath,
            Session = page.Session,
        };

        if (ApproverProtocol.Encode(request).Length > MessageFramer.MaximumPayloadBytes)
        {
            return Error(GetLogin, ExtensionError.NoLoginsFound);
        }

        var reply = await ExchangeAsync((link, token) => link.ReleaseAsync(request, token), stop).ConfigureAwait(false);

        switch (reply)
        {
            case { Outcome: BrowserOutcome.Done, Logins: [var login] }:
                return Sealed(GetLogin, replyNonce, writer => WriteFill(writer, reply, login, page.Paired.Id));
            case { Outcome: BrowserOutcome.Done }:
                return Error(GetLogin, ExtensionError.NoLoginsFound);
            case { Outcome: BrowserOutcome.NotPaired }:
                _paired = null;
                return Error(GetLogin, ExtensionError.AssociationFailed);
            case null or { Outcome: BrowserOutcome.Locked }:
                return Error(GetLogin, ExtensionError.DatabaseNotOpened);
            default:
                return Error(GetLogin, ExtensionError.ActionCancelledOrDenied);
        }
    }

    /// <summary>
    /// Asks for a new password at the person's click, sending the owner the tab's page and the field's <c>passwordrules</c>,
    /// <c>minlength</c>, <c>maxlength</c> and <c>pattern</c>, which keypaste's extension adds to KeePassXC's message as strings;
    /// answered with KeePassXC's <c>password</c> and keypaste's <c>generated</c>, the history's id a draft names.
    /// </summary>
    private async Task<byte[]> GeneratePasswordAsync(Dictionary<string, string> inner, byte[] replyNonce, bool knock, string? requestId, CancellationToken stop)
    {
        if (!TryLength(inner, "minlength", out var minimum) || !TryLength(inner, "maxlength", out var maximum))
        {
            return Error(GeneratePassword, ExtensionError.ActionCancelledOrDenied, requestId);
        }

        var settings = inner.GetValueOrDefault("settings");
        var used = inner.GetValueOrDefault("used");

        if ((settings is not null && used is not null) || settings?.Length > BrowserGeneratorSettings.LongestText || used?.Length > AttachClient.MaximumLength)
        {
            return Error(GeneratePassword, ExtensionError.ActionCancelledOrDenied, requestId);
        }

        var (page, refusal) = await PageAsync(GeneratePassword, inner, knock, stop).ConfigureAwait(false);

        if (page is null)
        {
            return refusal!;
        }

        // Asked of the owner this page was just checked with: one that doesn't know them would make a password the person didn't ask for,
        // or a second one where one was used.
        if ((settings is not null || used is not null) && !Decides(BrowserFeatures.Generator))
        {
            return Error(GeneratePassword, ExtensionError.ActionCancelledOrDenied, requestId);
        }

        var request = new BrowserGenerateRequest(page.Paired.Id, page.Paired.Key, page.Url)
        {
            PasswordRules = inner.GetValueOrDefault("passwordrules") ?? string.Empty,
            MinLength = minimum,
            MaxLength = maximum,
            Pattern = inner.GetValueOrDefault("pattern") ?? string.Empty,
            Settings = settings,
            Used = used,
            Vault = VaultPath,
            Session = page.Session,
        };

        if (request.PasswordRules.Length > ApproverWire.LongestPageRule || request.Pattern.Length > ApproverWire.LongestPageRule
            || ApproverProtocol.Encode(request).Length > MessageFramer.MaximumPayloadBytes)
        {
            return Error(GeneratePassword, ExtensionError.ActionCancelledOrDenied, requestId);
        }

        var reply = await ExchangeAsync((link, token) => link.GenerateAsync(request, token), stop).ConfigureAwait(false);

        return reply switch
        {
            { Outcome: BrowserOutcome.Done } => Sealed(GeneratePassword, replyNonce, writer =>
            {
                writer.WriteString("password", reply.Password);
                writer.WriteString("generated", reply.Generated);

                // As strings, since a message's members are read as strings on both sides.
                if (reply.Bits is { } bits)
                {
                    writer.WriteString("bits", bits.ToString(CultureInfo.InvariantCulture));
                }

                if (reply.Limits is { Length: > 0 } limits)
                {
                    writer.WriteString("limits", limits);
                }
            }),
            _ => Refusal(GeneratePassword, reply?.Outcome, requestId),
        };
    }

    /// <summary>
    /// Asks the owner to write a login the page's form held: KeePassXC's <c>set-login</c> with its <c>url</c>, <c>submitUrl</c>,
    /// <c>login</c>, <c>password</c>, <c>group</c> and <c>uuid</c>, and keypaste's <c>answer</c> (<c>save</c>, <c>update</c>,
    /// <c>choose</c> or <c>automatic</c>; without one, a <c>uuid</c> updates and none saves), or keypaste's own <c>keep-draft</c>,
    /// <c>discard-draft</c> and <c>undo-login</c>. Answered as KeePassXC answers <c>set-login</c>, with keypaste's
    /// <c>uuid</c> and <c>written</c>.
    /// </summary>
    private async Task<byte[]> SetLoginAsync(string action, Dictionary<string, string> inner, byte[] replyNonce, bool knock, CancellationToken stop)
    {
        var uuid = inner.GetValueOrDefault("uuid") ?? string.Empty;
        BrowserWrite? write = action switch
        {
            KeepDraft => BrowserWrite.Draft,
            DiscardDraft => BrowserWrite.Discard,
            UndoLogin => BrowserWrite.Undo,
            _ => inner.GetValueOrDefault("answer") switch
            {
                null => uuid.Length > 0 ? BrowserWrite.Update : BrowserWrite.Save,
                "save" => BrowserWrite.Save,
                "update" => BrowserWrite.Update,
                "choose" => BrowserWrite.Choose,
                "automatic" => BrowserWrite.Automatic,
                _ => null,
            },
        };

        if (write is not { } answered || uuid.Length > AttachClient.MaximumLength)
        {
            return Error(action, ExtensionError.IncorrectAction);
        }

        var (page, refusal) = await PageAsync(action, inner, knock, stop).ConfigureAwait(false);

        if (page is null)
        {
            return refusal!;
        }

        // An owner that doesn't know it would log a save the person never answered as their answer.
        if (answered == BrowserWrite.Automatic && !Decides(BrowserFeatures.Saves))
        {
            return Error(action, ExtensionError.ActionCancelledOrDenied);
        }

        var email = inner.GetValueOrDefault("email");

        // Refused, never dropped, so the extension learns that this owner keeps no email.
        if (email is not null && (!BrowserSaveRequest.MayCarryEmail(answered) || email.Length > BrowserSaveRequest.LongestEmail || !Decides(BrowserFeatures.Email)))
        {
            return Error(action, ExtensionError.ActionCancelledOrDenied);
        }

        var carriesLogin = answered is BrowserWrite.Save or BrowserWrite.Automatic or BrowserWrite.Update or BrowserWrite.Choose;
        var request = new BrowserSaveRequest(page.Paired.Id, page.Paired.Key, page.Url, answered)
        {
            SubmitUrl = page.SubmitUrl,
            Username = answered is BrowserWrite.Discard or BrowserWrite.Undo ? string.Empty : inner.GetValueOrDefault("login") ?? string.Empty,
            Email = email,
            Password = carriesLogin ? inner.GetValueOrDefault("password") ?? string.Empty : string.Empty,
            Uuid = uuid,
            Folder = carriesLogin ? inner.GetValueOrDefault("group") ?? string.Empty : string.Empty,
            Generated = answered == BrowserWrite.Draft ? inner.GetValueOrDefault("generated") ?? string.Empty : string.Empty,
            Vault = VaultPath,
            Session = page.Session,
        };

        if (request.Generated.Length > AttachClient.MaximumLength || ApproverProtocol.Encode(request).Length > MessageFramer.MaximumPayloadBytes)
        {
            return Error(action, ExtensionError.ActionCancelledOrDenied);
        }

        var reply = await ExchangeAsync((link, token) => link.SaveLoginAsync(request, token), stop).ConfigureAwait(false);

        return reply switch
        {
            { Outcome: BrowserOutcome.Done } => Sealed(action, replyNonce, writer =>
            {
                writer.WriteNull("count");
                writer.WriteNull("entries");
                writer.WriteString("error", string.Empty);

                if (_databaseHash is { } hash)
                {
                    writer.WriteString("hash", hash);
                }

                writer.WriteString("uuid", reply.Uuid);
                writer.WriteString("written", reply.Written.ToString().ToLowerInvariant());
            }),
            { Outcome: BrowserOutcome.Refused, Reason: BrowserSaveReply.NotPlainText or BrowserSaveReply.NotStorable } when action == SetLogin =>
                Error(action, ExtensionError.ActionCancelledOrDenied, words: reply.Reason),
            _ => Refusal(action, reply?.Outcome),
        };
    }

    /// <summary>
    /// Asks for the one-time code of the login the person picked, or of the login the last fill in the tab left it of, which keypaste
    /// fills at once; answered with KeePassXC's <c>totp</c> and where and for how long the next click may continue. A <c>continued</c>
    /// the owner does not decide is refused, never dropped, so an older owner never takes a continued code for a picked one.
    /// </summary>
    private async Task<byte[]> GetTotpAsync(Dictionary<string, string> inner, byte[] replyNonce, bool knock, CancellationToken stop)
    {
        if (inner.GetValueOrDefault("uuid") is not { } uuid || !IsPairing(uuid))
        {
            return Error(GetTotp, ExtensionError.NoLoginsFound);
        }

        var continued = inner.GetValueOrDefault("continued") == True;
        var (page, refusal) = await PageAsync(GetTotp, inner, knock, stop).ConfigureAwait(false);

        if (page is null)
        {
            return refusal!;
        }

        if (continued && !Decides(BrowserFeatures.Continued))
        {
            return Error(GetTotp, ExtensionError.ActionCancelledOrDenied);
        }

        var request = new BrowserCodeRequest(page.Paired.Id, page.Paired.Key, page.Url, uuid)
        {
            SubmitUrl = page.SubmitUrl,
            TopUrl = page.TopUrl,
            Continued = continued,
            Vault = VaultPath,
            Session = page.Session,
        };

        if (ApproverProtocol.Encode(request).Length > MessageFramer.MaximumPayloadBytes)
        {
            return Error(GetTotp, ExtensionError.NoLoginsFound);
        }

        var reply = await ExchangeAsync((link, token) => link.CodeAsync(request, token), stop).ConfigureAwait(false);

        return reply switch
        {
            { Outcome: BrowserOutcome.Done } => Sealed(GetTotp, replyNonce, writer =>
            {
                writer.WriteString("totp", reply.Code);
                writer.WriteString("continueSite", reply.ContinueSite);
                writer.WriteNumber("continueSeconds", reply.ContinueSeconds);
                writer.WriteString("id", page.Paired.Id);
            }),
            _ => Refusal(GetTotp, reply?.Outcome),
        };
    }

    /// <summary>
    /// Asks whether any login of the tab's own site has a one-time code, which no click of the person's stands behind: so it never
    /// unlocks, starts or knocks on keypaste, whatever the request says. <c>hasCode</c> is left out when keypaste can't say.
    /// </summary>
    private async Task<byte[]> HasCodeAsync(Dictionary<string, string> inner, byte[] replyNonce, CancellationToken stop)
    {
        var (page, refusal) = await PageAsync(HasCode, inner, knock: false, stop).ConfigureAwait(false);

        if (page is null)
        {
            return refusal!;
        }

        if (!Decides(BrowserFeatures.HasCode))
        {
            return Error(HasCode, ExtensionError.IncorrectAction);
        }

        var request = new BrowserHasCodeRequest(page.Paired.Id, page.Paired.Key, page.Url) { Vault = VaultPath, Session = page.Session };

        if (ApproverProtocol.Encode(request).Length > MessageFramer.MaximumPayloadBytes)
        {
            return Error(HasCode, ExtensionError.ActionCancelledOrDenied);
        }

        var reply = await ExchangeAsync((link, token) => link.HasCodeAsync(request, token), stop).ConfigureAwait(false);

        return reply is { Outcome: BrowserOutcome.Done }
            ? Sealed(HasCode, replyNonce, writer =>
            {
                if (reply.HasCode is { } hasCode)
                {
                    writer.WriteString("hasCode", hasCode ? True : False);
                }
            })
            : Refusal(HasCode, reply?.Outcome);
    }

    /// <summary>
    /// Asks for the sites where keypaste never offers to save, under the pairing the last check proved in this unlock, first adding the
    /// page whose scheme and host <c>url</c> names with <c>added</c>, when the person chose it in milliseconds since 1970. It never asks
    /// for an unlock: the extension keeps a choice until a check proves its pairing.
    /// </summary>
    private async Task<byte[]> NeverSitesAsync(Dictionary<string, string> inner, byte[] replyNonce, CancellationToken stop)
    {
        if (!TryNeverSiteChoice(inner, out var choice))
        {
            return Error(NeverSites, ExtensionError.ActionCancelledOrDenied);
        }

        if (_paired is not { } paired)
        {
            return Error(NeverSites, ExtensionError.AssociationFailed);
        }

        if (await AttachAsync(knock: false, _connectTimeout, stop).ConfigureAwait(false) is not { } session)
        {
            return Error(NeverSites, ExtensionError.DatabaseNotOpened);
        }

        if (session != paired.Session)
        {
            _paired = null;
            return Error(NeverSites, ExtensionError.AssociationFailed);
        }

        if (!Decides(BrowserFeatures.NeverSites))
        {
            return Error(NeverSites, ExtensionError.IncorrectAction);
        }

        var request = new BrowserNeverSitesRequest(paired.Id, paired.Key) { Add = choice, Vault = VaultPath, Session = session };
        var reply = await ExchangeAsync((link, token) => link.NeverSitesAsync(request, token), stop).ConfigureAwait(false);

        return reply is { Outcome: BrowserOutcome.Done }
            ? Sealed(NeverSites, replyNonce, writer =>
            {
                writer.WriteString("neverSites", reply.Fingerprint);
                writer.WriteStartArray("sites");

                foreach (var site in reply.Sites)
                {
                    writer.WriteStringValue(site);
                }

                writer.WriteEndArray();
            })
            : Refusal(NeverSites, reply?.Outcome);
    }

    /// <summary>The site a request adds, or none when it names neither an address nor a time; false for anything but a page's scheme and host with a time.</summary>
    private static bool TryNeverSiteChoice(Dictionary<string, string> inner, out NeverSiteChoice? choice)
    {
        choice = null;
        var url = inner.GetValueOrDefault("url");
        var added = inner.GetValueOrDefault("added");

        if (url is null && added is null)
        {
            return true;
        }

        if (url is null
            || !NeverSaveSites.TryReadSite(url, out _)
            || !long.TryParse(added, NumberStyles.None, CultureInfo.InvariantCulture, out var milliseconds)
            || milliseconds > NeverSiteChoice.LatestMilliseconds)
        {
            return false;
        }

        choice = new NeverSiteChoice(url, DateTimeOffset.FromUnixTimeMilliseconds(milliseconds));
        return true;
    }

    /// <summary>KeePassXC's error for a request the owner did not do: not paired, not open, or refused.</summary>
    private byte[] Refusal(string action, BrowserOutcome? outcome, string? requestId = null)
    {
        if (outcome == BrowserOutcome.NotPaired)
        {
            _paired = null;
            return Error(action, ExtensionError.AssociationFailed, requestId);
        }

        return Error(action, outcome is null or BrowserOutcome.Locked ? ExtensionError.DatabaseNotOpened : ExtensionError.ActionCancelledOrDenied, requestId);
    }

    /// <summary>A field length the extension sent as a decimal string, or none; false for anything else.</summary>
    private static bool TryLength(Dictionary<string, string> inner, string name, out int? length)
    {
        length = null;

        if (inner.GetValueOrDefault(name) is not { Length: > 0 } text)
        {
            return true;
        }

        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number is < 1 or > 4096)
        {
            return false;
        }

        length = number;
        return true;
    }

    /// <summary>
    /// Asks the owner to bring keypaste forward for what the person pressed in a page's list, under the pairing the last check proved; or,
    /// for <c>start</c>, which a browser not paired yet sends, starts the app.
    /// </summary>
    private async Task<byte[]> OpenKeypasteAsync(Dictionary<string, string> inner, byte[] replyNonce, CancellationToken stop)
    {
        if (inner.GetValueOrDefault("what") == "start")
        {
            return await StartAppAsync().ConfigureAwait(false)
                ? Sealed(OpenKeypaste, replyNonce)
                : Error(OpenKeypaste, ExtensionError.ActionCancelledOrDenied);
        }

        BrowserShow? what = inner.GetValueOrDefault("what") switch
        {
            "open" => BrowserShow.Open,
            "new-login" => BrowserShow.NewLogin,
            "unlock" => BrowserShow.Unlock,
            "login" => BrowserShow.Login,
            _ => null,
        };

        var vaultName = inner.GetValueOrDefault("vault") ?? string.Empty;
        var url = inner.GetValueOrDefault("url") ?? string.Empty;
        var uuid = what == BrowserShow.Login ? inner.GetValueOrDefault("uuid") ?? string.Empty : null;

        if (what is not { } shown || uuid is { Length: 0 or > AttachClient.MaximumLength } || vaultName.Length > AttachClient.MaximumLength || url.Length > _longestNewLoginUrl)
        {
            return Error(OpenKeypaste, ExtensionError.IncorrectAction);
        }

        if (_paired is not { } paired)
        {
            return Error(OpenKeypaste, ExtensionError.AssociationFailed);
        }

        if (await AttachAsync(knock: true, _connectTimeout, stop).ConfigureAwait(false) is not { } session || session != paired.Session)
        {
            return Error(OpenKeypaste, ExtensionError.DatabaseNotOpened);
        }

        if (shown == BrowserShow.Login && !Decides(BrowserFeatures.Saves))
        {
            return Error(OpenKeypaste, ExtensionError.ActionCancelledOrDenied);
        }

        var request = new BrowserShowRequest(shown) { VaultName = vaultName, Url = url, Uuid = uuid, Vault = VaultPath, Session = session };
        var reply = await ExchangeAsync((link, token) => link.ShowAsync(request, token), stop).ConfigureAwait(false);

        return reply is { Outcome: BrowserOutcome.Done }
            ? Sealed(OpenKeypaste, replyNonce)
            : Error(OpenKeypaste, ExtensionError.ActionCancelledOrDenied, words: reply?.Reason);
    }

    /// <summary>
    /// Starts the app installed with the relay, without waiting for it to open, so the extension's checks go on meanwhile. Nothing the
    /// extension sent reaches the start, and it is told neither why nothing started nor whether there is a vault (THREATS.md T-81).
    /// </summary>
    /// <returns>Whether keypaste runs, or a start is under way.</returns>
    private async Task<bool> StartAppAsync()
    {
        if (_options.ClosedApp is not { } closed)
        {
            return false;
        }

        var vaults = _options.Vaults();
        var (outcome, reason) = closed.StartWithoutWaiting(StartLimit(vaults), vaults is [var first, ..] ? first.Path : null);
        await LogAsync(reason).ConfigureAwait(false);

        // Not started for no reason is an app that already runs.
        return outcome == ClosedAppOutcome.Started || (outcome == ClosedAppOutcome.NotStarted && reason.Length == 0);
    }

    /// <summary>What a browser's starts are limited for: the first vault, whichever request starts the app, or keypaste with no vault yet.</summary>
    private static string StartLimit(IReadOnlyList<RelayVault> vaults) => $"{UnlockWaitKind.Browser}:{(vaults is [var first, ..] ? first.UnlockName : string.Empty)}";

    /// <summary>Writes why the app did not start to the browser's log of the relay, which the extension never sees.</summary>
    private static async Task LogAsync(string reason)
    {
        if (reason.Length > 0)
        {
            await Console.Error.WriteLineAsync($"keypaste: {reason}", CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// What a list or a pick names of the page: the pairing proven in this unlock, the session and the URLs; or the error to send.
    /// </summary>
    private async Task<(PageRequest? Page, byte[]? Refusal)> PageAsync(string action, Dictionary<string, string> inner, bool knock, CancellationToken stop)
    {
        if (_paired is null && knock && inner.GetValueOrDefault("id") is { } named && IsPairing(named) && inner.GetValueOrDefault("key") is { } key && IsKey(key))
        {
            var (proven, opened) = await ProveAfterUnlockAsync(action, named, key, inner.GetValueOrDefault("url") ?? string.Empty, stop).ConfigureAwait(false);

            if (proven is null)
            {
                return (null, Error(action, opened ? ExtensionError.AssociationFailed : ExtensionError.DatabaseNotOpened));
            }

            _paired = proven;
        }

        if (_paired is not { } paired)
        {
            return (null, Error(action, ExtensionError.AssociationFailed));
        }

        // HTTP authentication is refused before anything is sent.
        if (inner.GetValueOrDefault("httpAuth") == True)
        {
            return (null, Error(action, ExtensionError.NoLoginsFound));
        }

        if (inner.GetValueOrDefault("url") is not { Length: > 0 } url)
        {
            return (null, Error(action, ExtensionError.NoUrlProvided));
        }

        if (await AttachAsync(knock, _connectTimeout, stop).ConfigureAwait(false) is not { } session)
        {
            return (null, Error(action, ExtensionError.DatabaseNotOpened));
        }

        if (session != paired.Session)
        {
            _paired = null;
            return (null, Error(action, ExtensionError.AssociationFailed));
        }

        // A frame's own address with the tab's beside it, which an owner that does not decide frames would take for the tab's; only
        // a list and a fill are ever for a frame, so a write that names one is refused rather than written for the frame's site.
        var topUrl = inner.GetValueOrDefault("topUrl");

        if (topUrl is not null && (topUrl.Length == 0 || !Decides(BrowserFeatures.Frames) || action is not (GetLogins or GetLogin or GetTotp)))
        {
            return (null, Error(action, ExtensionError.ActionCancelledOrDenied));
        }

        return (new PageRequest(paired, session, url, inner.GetValueOrDefault("submitUrl")) { TopUrl = topUrl }, null);
    }

    /// <summary>
    /// Proves the pairing a page's request names, which keypaste's extension sends with a request that may unlock (THREATS.md T-69).
    /// With a vault unlocked it is checked at once. With every vault locked, the app locked on one is asked to hold this one request
    /// and put its unlock in front of the person; the relay then waits, reading nothing more from the browser, until a vault is
    /// unlocked, the app lets the request go, or <see cref="WaitingToUnlock.Expiry"/> passes, and only then checks the pairing. An
    /// app that holds no unlock for the request is knocked on as before.
    /// </summary>
    /// <returns>The pairing proven in the unlock, or null when it was not; and whether a vault was open to check it.</returns>
    private async Task<(Pairing? Proven, bool Opened)> ProveAfterUnlockAsync(string action, string pairing, string key, string url, CancellationToken stop)
    {
        var session = await AttachAsync(knock: false, _connectTimeout, stop).ConfigureAwait(false);

        if (session is null && await HoldUnlockAsync(new BrowserUnlockAsk(_options.Identity.Caller, pairing, key, url, action), stop).ConfigureAwait(false) is { } held)
        {
            session = await AwaitUnlockAsync(held.Name, held.Token, stop).ConfigureAwait(false);
        }

        if (session is null)
        {
            return (null, false);
        }

        var request = new BrowserCheckRequest(pairing, key) { Vault = VaultPath, Session = session };
        var reply = await ExchangeAsync((link, token) => link.CheckAsync(request, token), stop).ConfigureAwait(false);

        return reply is { Outcome: BrowserOutcome.Done } ? (new Pairing(pairing, key, session), true) : (null, reply is not null and not { Outcome: BrowserOutcome.Locked });
    }

    /// <summary>
    /// Asks each vault's locked app in turn to hold the request, knocking as before on one that won't; the app and token that hold it, or
    /// null. With keypaste closed, the person's click starts the app installed with the relay and asks it once it listens (S-0008c).
    /// </summary>
    private async Task<(string Name, string Token)?> HoldUnlockAsync(BrowserUnlockAsk ask, CancellationToken stop)
    {
        var (held, answered) = await AskToHoldAsync(ask, stop).ConfigureAwait(false);

        if (held is null && !answered && _options.ClosedApp is { } closed && _options.Vaults() is { Count: > 0 } vaults)
        {
            var (started, reason) = await closed.StartAsync([.. vaults.Select(vault => vault.UnlockName)], StartLimit(vaults), vaults[0].Path, stop).ConfigureAwait(false);

            // The extension is told the vault is not open, as with no app.
            await LogAsync(reason).ConfigureAwait(false);

            if (started == ClosedAppOutcome.Failed)
            {
                return null;
            }

            if (started == ClosedAppOutcome.Appeared)
            {
                (held, answered) = await AskToHoldAsync(ask, stop).ConfigureAwait(false);
            }
        }

        if (held is null && !answered)
        {
            await KnockAsync(_options.Vaults(), stop).ConfigureAwait(false);
        }

        return held;
    }

    /// <summary>The app and token that hold the request, or null; and whether an app answered at all, a refusal included.</summary>
    private async Task<((string Name, string Token)? Held, bool Answered)> AskToHoldAsync(BrowserUnlockAsk ask, CancellationToken stop)
    {
        foreach (var vault in _options.Vaults())
        {
            var (token, refusal) = await BrowserUnlockEndpoint.AskAsync(vault.UnlockName, ask, stop, _options.PassForeground).ConfigureAwait(false);

            if (token is not null)
            {
                return ((vault.UnlockName, token), true);
            }

            // An app that answered no is not knocked on: its refusal is the answer.
            if (refusal.Length > 0)
            {
                return (null, true);
            }
        }

        return (null, false);
    }

    /// <summary>
    /// Puts a row on the unlock screen of the first vault's locked app that answers, naming the browser: the person's click asked to
    /// unlock, but nothing proved its pairing, so the row wakes nothing (THREATS.md T-7, T-69), and the relay waits on none.
    /// </summary>
    private async Task KnockAsync(IReadOnlyList<RelayVault> vaults, CancellationToken stop)
    {
        foreach (var vault in vaults)
        {
            var (token, refusal) = await LockedAppEndpoint.WaitAsync(vault.LockedAppName, UnlockWaitKind.Agent, _options.Identity.Browser, "unlock keypaste", stop, connected: _options.PassForeground).ConfigureAwait(false);

            if (token is not null || refusal.Length > 0)
            {
                break;
            }
        }
    }

    /// <summary>
    /// Waits until the app says a vault was unlocked for the held request, and returns the session that holds it; null when the app
    /// let it go, is gone, or it expired. Only that answer lets the relay attach, so a vault unlocked for anything else, as
    /// after the person refused, finishes nothing.
    /// </summary>
    private async Task<string?> AwaitUnlockAsync(string name, string token, CancellationToken stop) =>
        await BrowserUnlockEndpoint.UnlockedAsync(name, token, _options.Clock, stop).ConfigureAwait(false)
            ? await AttachAfterUnlockAsync(stop).ConfigureAwait(false)
            : null;

    /// <summary>Attaches to the owner the unlock just started, which may take a moment to listen.</summary>
    private async Task<string?> AttachAfterUnlockAsync(CancellationToken stop)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            if (await AttachAsync(knock: false, _connectTimeout, stop).ConfigureAwait(false) is { } session)
            {
                return session;
            }

            await Task.Delay(_unlockPoll, _options.Clock, stop).ConfigureAwait(false);
        }

        return null;
    }

    /// <summary>Locks as <c>keypaste lock</c> does, asking nobody; the link's end then tells the extension it is locked.</summary>
    private async Task<byte[]> LockAsync(byte[] replyNonce, CancellationToken stop)
    {
        if (await AttachAsync(knock: false, _connectTimeout, stop).ConfigureAwait(false) is not { } session)
        {
            return Error(LockDatabase, ExtensionError.DatabaseNotOpened);
        }

        var request = new BrowserLockRequest { Vault = VaultPath, Session = session };
        var reply = await ExchangeAsync((link, token) => link.LockAsync(request, token), stop).ConfigureAwait(false);

        return reply switch
        {
            { Outcome: BrowserOutcome.Done } => Sealed(LockDatabase, replyNonce),
            null or { Outcome: BrowserOutcome.Locked } => Error(LockDatabase, ExtensionError.DatabaseNotOpened),
            _ => Error(LockDatabase, ExtensionError.ActionCancelledOrDenied),
        };
    }

    /// <summary>
    /// Attaches as a browser's attachment to a session holding one of the vaults, connecting when need be, and returns it; or,
    /// with nothing holding any of them unlocked, knocks on the locked app's pipe when the extension asked to unlock and
    /// returns null. Each vault's pipe is waited on for at most <paramref name="connectTimeout"/>.
    /// </summary>
    private async Task<string?> AttachAsync(bool knock, TimeSpan connectTimeout, CancellationToken stop)
    {
        if (_link is { IsSpent: true })
        {
            await OwnerEndedAsync(stop).ConfigureAwait(false);
        }

        var vaults = _options.Vaults();

        // The owner the link reached last is asked first, then each other vault's, so one locked vault leaves the relay
        // on another that is unlocked.
        foreach (var vault in vaults.OrderBy(vault => vault == _reached ? 0 : 1))
        {
            if (await AttachThroughAsync(vault, connectTimeout, stop).ConfigureAwait(false) is { } session)
            {
                return session;
            }
        }

        _toldLocked = true;

        if (knock)
        {
            await KnockAsync(vaults, stop).ConfigureAwait(false);
        }

        return null;
    }

    /// <summary>Attaches to the session holding <paramref name="vault"/>, connecting when need be, or returns null when its owner does not.</summary>
    private async Task<string?> AttachThroughAsync(RelayVault vault, TimeSpan connectTimeout, CancellationToken stop)
    {
        if (_link is not null && vault != _reached)
        {
            await DropLinkAsync().ConfigureAwait(false);
        }

        var request = new AttachRequest(vault.Path) { Browser = _options.Identity.Caller };

        for (var attempt = 0; attempt < 2; attempt++)
        {
            _link ??= await BrowserLink.TryConnectAsync(vault.PipeName, connectTimeout, stop).ConfigureAwait(false);

            if (_link is null)
            {
                return null;
            }

            _reached = vault;

            if (await _link.AttachAsync(request, stop).ConfigureAwait(false) is { Attached: true, Session: { } session } attached)
            {
                _databaseHash = attached.DatabaseHash;
                _features = [.. BrowserFeatures.All.Where(feature => attached.BrowserFeatures?.Contains(feature, StringComparer.Ordinal) == true)];

                if (_toldLocked)
                {
                    _toldLocked = false;
                    await SendAsync(Signal(DatabaseUnlocked), stop).ConfigureAwait(false);
                }

                return session;
            }

            // An owner that answered no is locked or holds another vault; only a link that had died is tried again.
            var answered = !_link.IsSpent;
            await DropLinkAsync().ConfigureAwait(false);

            if (answered)
            {
                return null;
            }
        }

        return null;
    }

    /// <summary>One exchange with the owner, bounded by the longest a person could take to answer; a link that fails it is dropped.</summary>
    private async Task<T?> ExchangeAsync<T>(Func<BrowserLink, CancellationToken, ValueTask<T?>> exchange, CancellationToken stop)
        where T : class
    {
        if (_link is not { } link)
        {
            return null;
        }

        using var bound = new CancellationTokenSource(_answerBound, _options.Clock);
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(stop, bound.Token);
        LineWaits.Extend(bound);

        var reply = await exchange(link, bounded.Token).ConfigureAwait(false);

        if (reply is null)
        {
            await DropLinkAsync().ConfigureAwait(false);
            _toldLocked = true;
        }

        return reply;
    }

    /// <summary>The owner ended the link, as its lock does: the extension is told the vault is locked.</summary>
    private async Task OwnerEndedAsync(CancellationToken stop)
    {
        await DropLinkAsync().ConfigureAwait(false);
        _toldLocked = true;
        await SendAsync(Signal(DatabaseLocked), stop).ConfigureAwait(false);
    }

    private async Task DropLinkAsync()
    {
        var link = _link;
        _link = null;
        _features = [];

        if (link is not null)
        {
            await link.DisposeAsync().ConfigureAwait(false);
        }
    }

    private Task SendAsync(byte[] message, CancellationToken stop) => NativeMessages.WriteAsync(_output, message, stop);

    /// <summary>
    /// A reply sealed to the extension under <paramref name="replyNonce"/>, the request's incremented, carrying KeePassXC's
    /// version, success and nonce and <paramref name="fields"/>; or error 7 when it cannot be sealed or would be over the most
    /// a browser accepts.
    /// </summary>
    private byte[] Sealed(string action, byte[] replyNonce, Action<Utf8JsonWriter>? fields = null)
    {
        var nonce = Convert.ToBase64String(replyNonce);
        var plain = Json(writer =>
        {
            writer.WriteString("version", ReportedVersion);
            writer.WriteString("success", True);
            writer.WriteString("nonce", nonce);
            fields?.Invoke(writer);
        });

        try
        {
            var box = NaclBox.Seal(plain, replyNonce, _extensionKey!, _keys!.SecretKey);
            var reply = Json(writer =>
            {
                writer.WriteString("action", action);
                writer.WriteString("message", Convert.ToBase64String(box));
                writer.WriteString("nonce", nonce);
            });

            return reply.Length <= NativeMessages.MaximumBytes ? reply : Error(action, ExtensionError.CannotEncryptMessage);
        }
        catch (CryptographicException)
        {
            return Error(action, ExtensionError.CannotEncryptMessage);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    /// <summary>
    /// A page's list as KeePassXC lists logins, each with its username, title and UUID, an empty password and, while several vaults
    /// are open, its vault; then the open vaults that are locked, the page's site and the warning the list shows before a pick, if there is one.
    /// </summary>
    private static void WriteNames(Utf8JsonWriter writer, BrowserListReply reply, string pairing, bool marksCodes)
    {
        writer.WriteNumber("count", reply.Names.Count);
        writer.WriteStartArray("entries");

        foreach (var name in reply.Names)
        {
            writer.WriteStartObject();
            writer.WriteString("login", name.Username);
            writer.WriteString("name", name.Title);
            writer.WriteString("password", string.Empty);
            writer.WriteString("uuid", name.Uuid);
            writer.WriteString("vault", name.Vault);

            // Left out when the owner doesn't say, which is not the same as none.
            if (marksCodes)
            {
                writer.WriteString("hasCode", name.HasCode ? True : False);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("lockedVaults");

        foreach (var vault in reply.LockedVaults)
        {
            writer.WriteStringValue(vault);
        }

        writer.WriteEndArray();
        writer.WriteString("site", reply.Site);
        writer.WriteString("warning", reply.Warning);
        writer.WriteString("id", pairing);
    }

    /// <summary>
    /// The one login as KeePassXC lists logins, with only its username, or its email in that one's place, title, password and UUID,
    /// never its group, a one-time code or another field; then where and for how long the next click may continue it.
    /// </summary>
    private static void WriteFill(Utf8JsonWriter writer, BrowserFillReply reply, BrowserLogin login, string pairing)
    {
        writer.WriteNumber("count", 1);
        writer.WriteStartArray("entries");
        writer.WriteStartObject();
        writer.WriteString("login", login.Login);
        writer.WriteString("name", login.Name);
        writer.WriteString("password", login.Password);
        writer.WriteString("uuid", login.Uuid);
        writer.WriteEndObject();
        writer.WriteEndArray();
        writer.WriteString("continueSite", reply.ContinueSite);
        writer.WriteNumber("continueSeconds", reply.ContinueSeconds);
        writer.WriteString("id", pairing);
    }

    /// <summary>KeePassXC's error reply: in plaintext and with no nonce, which is how the extension tells it from an answer.</summary>
    private static byte[] Error(string action, ExtensionError error, string? requestId = null, Action<Utf8JsonWriter>? extra = null, string? words = null) =>
        Json(writer =>
        {
            writer.WriteString("action", Echoed(action));
            writer.WriteString("errorCode", ((int)error).ToString(CultureInfo.InvariantCulture));
            writer.WriteString("error", words is { Length: > 0 } ? words : Words(error));

            if (requestId is not null)
            {
                writer.WriteString("requestID", Echoed(requestId));
            }

            extra?.Invoke(writer);
        });

    /// <summary>
    /// Whether an app is open with every vault locked, as each vault's browser-unlock endpoint says without asking anybody, so the
    /// extension tells locked apart from not running in keypaste's own <c>keypaste</c> member of error 1. An app with a vault unlocked
    /// that the relay could not attach to is not locked.
    /// </summary>
    private async Task<bool> IsLockedAsync(CancellationToken stop)
    {
        // Every vault at once: each closed vault's endpoint takes its whole connect wait, and in turn they outlasted the extension's timer.
        var answers = await Task.WhenAll(_options.Vaults().Select(vault => BrowserUnlockEndpoint.LockedAsync(vault.UnlockName, stop))).ConfigureAwait(false);

        return !answers.Contains(false) && answers.Contains(true);
    }

    /// <summary>A signal the relay sends unasked, in plaintext as KeePassXC sends it.</summary>
    private static byte[] Signal(string action) => Json(writer => writer.WriteString("action", action));

    /// <summary>What the extension sent, echoed only while it is short enough to be one of its own names.</summary>
    private static string Echoed(string sent) => sent.Length <= _longestEcho ? sent : string.Empty;

    private static byte[] Json(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>();

        try
        {
            using (var writer = new Utf8JsonWriter(buffer))
            {
                writer.WriteStartObject();
                write(writer);
                writer.WriteEndObject();
            }

            return buffer.WrittenSpan.ToArray();
        }
        finally
        {
            buffer.Clear();
        }
    }

    /// <summary>
    /// The string members of a JSON object, or null when the bytes are not one; a member named twice refuses it, and so does one that
    /// holds no whole text, unless <paramref name="broken"/> takes its name.
    /// </summary>
    private static Dictionary<string, string>? Strings(ReadOnlyMemory<byte> json, List<string>? broken = null)
    {
        try
        {
            using var document = JsonDocument.Parse(json, _strict);

            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var strings = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (var member in document.RootElement.EnumerateObject())
            {
                var name = member.Name;

                if (member.Value.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                try
                {
                    strings[name] = member.Value.GetString()!;
                }
                catch (InvalidOperationException) when (broken is not null)
                {
                    broken.Add(name);
                }
            }

            return strings;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static bool TryBase64(string? text, int? length, [NotNullWhen(true)] out byte[]? bytes)
    {
        bytes = null;

        if (text is null)
        {
            return false;
        }

        try
        {
            bytes = Convert.FromBase64String(text);
        }
        catch (FormatException)
        {
            return false;
        }

        if (length is { } exact && bytes.Length != exact)
        {
            bytes = null;
            return false;
        }

        return true;
    }

    /// <summary>A public key in base64, as the extension writes one.</summary>
    private static bool IsKey(string? text) => text?.Length <= AttachClient.MaximumLength && TryBase64(text, NaclBox.KeyLength, out _);

    /// <summary>A pairing's id the owner's pipe carries.</summary>
    private static bool IsPairing(string text) => text.Length is > 0 and <= AttachClient.MaximumLength;

    /// <summary>The pairing a check proved, in the unlock it was proved in.</summary>
    private sealed record Pairing(string Id, string Key, string Session);

    /// <summary>What a list or a pick names of the page, under the pairing proven in this unlock.</summary>
    private sealed record PageRequest(Pairing Paired, string Session, string Url, string? SubmitUrl)
    {
        /// <summary>The tab's address when <see cref="Url"/> is a frame's of another origin, or null.</summary>
        public string? TopUrl { get; init; }
    }
}
