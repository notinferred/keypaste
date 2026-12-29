using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Keypaste.Core.Browser;
using Keypaste.Core.Requests;

using static Keypaste.Core.Ipc.ApproverWire;

namespace Keypaste.Core.Ipc;

// A browser's requests that generate a password, write a login or release a one-time code, and their replies.
public static partial class ApproverProtocol
{
    /// <summary>Encodes a browser's request for a new password.</summary>
    /// <param name="request">The pairing, its key, the page and its field's rules, and the attachment it is made under.</param>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
    public static byte[] Encode(BrowserGenerateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return JsonSerializer.SerializeToUtf8Bytes(new BrowserGenerateRequestFrame(request), Wire.BrowserGenerateRequestFrame);
    }

    /// <summary>Encodes the answer to a request for a new password.</summary>
    /// <param name="reply">The password, or why none.</param>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="reply"/> is null.</exception>
    private static byte[] Encode(BrowserGenerateReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);

        return JsonSerializer.SerializeToUtf8Bytes(new BrowserGenerateReplyFrame(reply), Wire.BrowserGenerateReplyFrame);
    }

    /// <summary>Encodes a browser's write of a login.</summary>
    /// <param name="request">The pairing, its key, the page, the answer and the login, and the attachment it is made under.</param>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
    /// <exception cref="ArgumentException">The login or its email holds half of an emoji's two units, which the writer would replace with another character.</exception>
    public static byte[] Encode(BrowserSaveRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!IsWhole(request.Username) || !IsWhole(request.Password) || !IsWhole(request.Email))
        {
            throw new ArgumentException("the login holds text that isn't whole", nameof(request));
        }

        return JsonSerializer.SerializeToUtf8Bytes(new BrowserSaveRequestFrame(request), Wire.BrowserSaveRequestFrame);
    }

    /// <summary>Encodes the answer to a browser's write.</summary>
    /// <param name="reply">What was written, or why nothing was.</param>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="reply"/> is null.</exception>
    public static byte[] Encode(BrowserSaveReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);

        return JsonSerializer.SerializeToUtf8Bytes(new BrowserSaveReplyFrame(reply), Wire.BrowserSaveReplyFrame);
    }

    /// <summary>Encodes a browser's request for a picked login's one-time code.</summary>
    /// <param name="request">The pairing, its key, the page and the item, and the attachment it is made under.</param>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
    public static byte[] Encode(BrowserCodeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return JsonSerializer.SerializeToUtf8Bytes(new BrowserCodeRequestFrame(request), Wire.BrowserCodeRequestFrame);
    }

    /// <summary>Encodes the answer to a code fill.</summary>
    /// <param name="reply">The code, or why none.</param>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="reply"/> is null.</exception>
    private static byte[] Encode(BrowserCodeReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);

        return JsonSerializer.SerializeToUtf8Bytes(new BrowserCodeReplyFrame(reply), Wire.BrowserCodeReplyFrame);
    }

    /// <summary>Encodes a browser's question whether any login of a page has a one-time code.</summary>
    /// <param name="request">The pairing, its key and the page, and the attachment it is made under.</param>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
    public static byte[] Encode(BrowserHasCodeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return JsonSerializer.SerializeToUtf8Bytes(new BrowserHasCodeRequestFrame(request), Wire.BrowserHasCodeRequestFrame);
    }

    /// <summary>Encodes the answer to whether any login of a page has a one-time code.</summary>
    /// <param name="reply">The answer, or why none.</param>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="reply"/> is null.</exception>
    public static byte[] Encode(BrowserHasCodeReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);

        return JsonSerializer.SerializeToUtf8Bytes(new BrowserHasCodeReplyFrame(reply), Wire.BrowserHasCodeReplyFrame);
    }

    /// <summary>Decodes a browser's request for a new password.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="request">The decoded request.</param>
    /// <returns><see langword="true"/> when the frame was a well-formed request whose rules are short enough to read.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out BrowserGenerateRequest? request)
    {
        request = null;

        if (!TryAttached(frame, BrowserGenerateKind, out var vault, out var session, out var root)
            || !TryBrowserField(root, "pairing", out var pairing)
            || !TryBrowserField(root, "identification_key", out var key)
            || !TryString(root, "url", out var url)
            || !TryString(root, "password_rules", out var rules)
            || rules.Length > LongestPageRule
            || !TryString(root, "pattern", out var pattern)
            || pattern.Length > LongestPageRule
            || !TryOptionalLength(root, "min_length", out var minimum)
            || !TryOptionalLength(root, "max_length", out var maximum)
            || !TryOptionalText(root, "settings", BrowserGeneratorSettings.LongestText, out var settings)
            || !TryOptionalText(root, "used", AttachClient.MaximumLength, out var used)
            || (settings is not null && used is not null))
        {
            return false;
        }

        request = new BrowserGenerateRequest(pairing, key, url)
        {
            PasswordRules = rules,
            MinLength = minimum,
            MaxLength = maximum,
            Pattern = pattern,
            Settings = settings,
            Used = used,
            Vault = vault,
            Session = session,
        };
        return true;
    }

    /// <summary>Decodes the answer to a request for a new password.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="reply">The decoded reply.</param>
    /// <returns><see langword="true"/> when the frame was a well-formed reply, carrying a password only when it says it was done.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out BrowserGenerateReply? reply)
    {
        reply = null;

        if (!TryParse(frame, out var document))
        {
            return false;
        }

        using (document)
        {
            var root = document.RootElement;

            if (!IsKind(root, BrowserGenerateKind)
                || !TryOutcome(root, out var outcome)
                || !TryString(root, "reason", out var reason)
                || !TryString(root, "password", out var password)
                || !TryString(root, "generated", out var generated)
                || (outcome != BrowserOutcome.Done && (password.Length > 0 || generated.Length > 0))
                || !TryOptionalLength(root, "bits", out var bits)
                || !TryOptionalText(root, "limits", BrowserGeneratorSettings.LongestText, out var limits))
            {
                return false;
            }

            reply = new BrowserGenerateReply(outcome, reason) { Password = password, Generated = generated, Bits = (uint?)bits, Limits = limits };
            return true;
        }
    }

    /// <summary>Decodes a browser's write of a login.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="request">The decoded request.</param>
    /// <returns><see langword="true"/> when the frame was a well-formed write naming an answer this version knows.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out BrowserSaveRequest? request)
    {
        request = null;

        if (!TryAttached(frame, BrowserSaveKind, out var vault, out var session, out var root)
            || !TryBrowserField(root, "pairing", out var pairing)
            || !TryBrowserField(root, "identification_key", out var key)
            || !TryString(root, "url", out var url)
            || !TrySubmitUrl(root)
            || !TryInteger(root, "write", out var write)
            || !Enum.IsDefined((BrowserWrite)write)
            || !TryString(root, "username", out var username)
            || !TryString(root, "password", out var password)
            || !TryString(root, "uuid", out var uuid)
            || uuid.Length > AttachClient.MaximumLength
            || !TryString(root, "folder", out var folder)
            || !TryString(root, "generated", out var generated)
            || generated.Length > AttachClient.MaximumLength
            || !TryOptionalText(root, "email", BrowserSaveRequest.LongestEmail, out var email)
            || (email is not null && !BrowserSaveRequest.MayCarryEmail((BrowserWrite)write)))
        {
            return false;
        }

        request = new BrowserSaveRequest(pairing, key, url, (BrowserWrite)write)
        {
            SubmitUrl = Optional(root, "submit_url"),
            Username = username,
            Password = password,
            Uuid = uuid,
            Folder = folder,
            Generated = generated,
            Email = email,
            Vault = vault,
            Session = session,
        };
        return true;
    }

    /// <summary>Decodes the answer to a browser's write.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="reply">The decoded reply.</param>
    /// <returns><see langword="true"/> when the frame was a well-formed reply naming what this version knows.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out BrowserSaveReply? reply)
    {
        reply = null;

        if (!TryParse(frame, out var document))
        {
            return false;
        }

        using (document)
        {
            var root = document.RootElement;

            if (!IsKind(root, BrowserSaveKind)
                || !TryOutcome(root, out var outcome)
                || !TryString(root, "reason", out var reason)
                || !TryInteger(root, "written", out var written)
                || !Enum.IsDefined((BrowserWritten)written)
                || !TryString(root, "uuid", out var uuid))
            {
                return false;
            }

            reply = new BrowserSaveReply(outcome, reason) { Written = (BrowserWritten)written, Uuid = uuid };
            return true;
        }
    }

    /// <summary>Decodes a browser's request for a picked login's one-time code.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="request">The decoded request.</param>
    /// <returns><see langword="true"/> when the frame was a well-formed code request.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out BrowserCodeRequest? request)
    {
        request = null;

        if (!TryAttached(frame, BrowserCodeKind, out var vault, out var session, out var root)
            || !TryBrowserField(root, "pairing", out var pairing)
            || !TryBrowserField(root, "identification_key", out var key)
            || !TryString(root, "url", out var url)
            || !TryBrowserField(root, "uuid", out var uuid)
            || !TrySubmitUrl(root)
            || !TryTopUrl(root)
            || !TryContinued(root, out var continued))
        {
            return false;
        }

        request = new BrowserCodeRequest(pairing, key, url, uuid)
        {
            SubmitUrl = Optional(root, "submit_url"),
            TopUrl = Optional(root, "top_url"),
            Continued = continued,
            Vault = vault,
            Session = session,
        };
        return true;
    }

    /// <summary>Decodes the answer to a code fill.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="reply">The decoded reply.</param>
    /// <returns><see langword="true"/> when the frame was a well-formed reply, carrying a code only when it says it was done.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out BrowserCodeReply? reply)
    {
        reply = null;

        if (!TryParse(frame, out var document))
        {
            return false;
        }

        using (document)
        {
            var root = document.RootElement;

            if (!IsKind(root, BrowserCodeKind)
                || !TryOutcome(root, out var outcome)
                || !TryString(root, "reason", out var reason)
                || !TryString(root, "code", out var code)
                || (outcome != BrowserOutcome.Done && code.Length > 0)
                || !TryContinuation(root, out var continueSite, out var continueSeconds))
            {
                return false;
            }

            reply = new BrowserCodeReply(outcome, reason) { Code = code, ContinueSite = continueSite, ContinueSeconds = continueSeconds };
            return true;
        }
    }

    /// <summary>Decodes a browser's question whether any login of a page has a one-time code.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="request">The decoded request.</param>
    /// <returns><see langword="true"/> when the frame was a well-formed question.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out BrowserHasCodeRequest? request)
    {
        request = TryAttached(frame, BrowserHasCodeKind, out var vault, out var session, out var root)
            && TryBrowserField(root, "pairing", out var pairing)
            && TryBrowserField(root, "identification_key", out var key)
            && TryString(root, "url", out var url)
                ? new BrowserHasCodeRequest(pairing, key, url) { Vault = vault, Session = session }
                : null;

        return request is not null;
    }

    /// <summary>Decodes the answer to whether any login of a page has a one-time code.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="reply">The decoded reply.</param>
    /// <returns><see langword="true"/> when the frame was a well-formed reply, answering only when it says it was done.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out BrowserHasCodeReply? reply)
    {
        reply = null;

        if (!TryParse(frame, out var document))
        {
            return false;
        }

        using (document)
        {
            var root = document.RootElement;

            if (!IsKind(root, BrowserHasCodeKind) || !TryOutcome(root, out var outcome) || !TryString(root, "reason", out var reason))
            {
                return false;
            }

            bool? hasCode = null;

            if (root.TryGetProperty("has_code", out var element) && element.ValueKind != JsonValueKind.Null)
            {
                if (outcome != BrowserOutcome.Done || element.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    return false;
                }

                hasCode = element.GetBoolean();
            }

            reply = new BrowserHasCodeReply(outcome, reason) { HasCode = hasCode };
            return true;
        }
    }

    /// <summary>Encodes a browser's request for the never-save list, or to add a site to it.</summary>
    /// <param name="request">The pairing, its key and the site to add, and the attachment it is made under.</param>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
    public static byte[] Encode(BrowserNeverSitesRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return JsonSerializer.SerializeToUtf8Bytes(new BrowserNeverSitesRequestFrame(request), Wire.BrowserNeverSitesRequestFrame);
    }

    /// <summary>Encodes the answer with the never-save list.</summary>
    /// <param name="reply">The sites, or why none.</param>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="reply"/> is null.</exception>
    public static byte[] Encode(BrowserNeverSitesReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);

        return JsonSerializer.SerializeToUtf8Bytes(new BrowserNeverSitesReplyFrame(reply), Wire.BrowserNeverSitesReplyFrame);
    }

    /// <summary>Decodes a browser's request for the never-save list, or to add a site to it.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="request">The decoded request.</param>
    /// <returns><see langword="true"/> when the frame was well formed, naming a page's scheme and host and when it was chosen, or neither.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out BrowserNeverSitesRequest? request)
    {
        request = null;

        if (!TryAttached(frame, BrowserNeverSitesKind, out var vault, out var session, out var root)
            || !TryBrowserField(root, "pairing", out var pairing)
            || !TryBrowserField(root, "identification_key", out var key)
            || !TryNeverSiteChoice(root, out var choice))
        {
            return false;
        }

        request = new BrowserNeverSitesRequest(pairing, key) { Add = choice, Vault = vault, Session = session };
        return true;
    }

    /// <summary>Decodes the answer with the never-save list.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="reply">The decoded reply.</param>
    /// <returns><see langword="true"/> when the frame was a well-formed reply, carrying sites and their fingerprint only when it says it was done.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out BrowserNeverSitesReply? reply)
    {
        reply = null;

        if (!TryParse(frame, out var document))
        {
            return false;
        }

        using (document)
        {
            var root = document.RootElement;

            if (!IsKind(root, BrowserNeverSitesKind)
                || !TryOutcome(root, out var outcome)
                || !TryString(root, "reason", out var reason)
                || !TryString(root, "fingerprint", out var fingerprint)
                || !TryStrings(root, "sites", out var sites)
                || sites.Count > NeverSaveSites.MaximumCount
                || (outcome == BrowserOutcome.Done ? !NeverSaveList.IsFingerprint(fingerprint) : fingerprint.Length + sites.Count > 0))
            {
                return false;
            }

            reply = new BrowserNeverSitesReply(outcome, reason) { Fingerprint = fingerprint, Sites = sites };
            return true;
        }
    }

    /// <summary>The site a request adds: a page's scheme and host with when it was chosen, or neither.</summary>
    private static bool TryNeverSiteChoice(JsonElement root, out NeverSiteChoice? choice)
    {
        choice = null;
        var hasUrl = root.TryGetProperty("url", out _);
        var hasAdded = root.TryGetProperty("added", out var added);

        if (!hasUrl && !hasAdded)
        {
            return true;
        }

        if (!TryString(root, "url", out var url)
            || !NeverSaveSites.TryReadSite(url, out _)
            || !hasAdded || added.ValueKind != JsonValueKind.Number || !added.TryGetInt64(out var milliseconds)
            || milliseconds is < 0 or > NeverSiteChoice.LatestMilliseconds)
        {
            return false;
        }

        choice = new NeverSiteChoice(url, DateTimeOffset.FromUnixTimeMilliseconds(milliseconds));
        return true;
    }

    /// <summary>Whether a text is whole UTF-16, with no half of a pair by itself.</summary>
    internal static bool IsWhole(string? text)
    {
        for (var i = 0; i < text?.Length; i++)
        {
            if (char.IsSurrogate(text[i]) && !(i + 1 < text.Length && char.IsSurrogatePair(text[i], text[++i])))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>A text that may be left out: absent or null for none, otherwise at most <paramref name="longest"/> characters.</summary>
    private static bool TryOptionalText(JsonElement root, string name, int longest, out string? text)
    {
        text = null;

        if (!root.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        return TryString(root, name, out text) && text.Length <= longest;
    }

    /// <summary>A length a page's field may state: absent or null for none, otherwise a number from 1 to 4096.</summary>
    private static bool TryOptionalLength(JsonElement root, string name, out int? length)
    {
        length = null;

        if (!root.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out var number) || number is < 1 or > 4096)
        {
            return false;
        }

        length = number;
        return true;
    }
}
