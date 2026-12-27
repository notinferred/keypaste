using System.Diagnostics.CodeAnalysis;

namespace Keypaste.Core.Online;

/// <summary>What a <c>keypaste:</c> link the system handed the app asks for.</summary>
public enum HandedLinkKind
{
    /// <summary>Finish a sign-in this computer asked for: <c>keypaste://account/confirm?l=&lt;id&gt;&amp;c=&lt;secret&gt;</c>.</summary>
    SignIn = 0,

    /// <summary>Open a share link, the share page's own link percent-encoded in <c>link</c>: <c>keypaste://share?link=https%3A%2F%2Fshare.keypaste.com%2F%23&lt;id&gt;.&lt;key&gt;</c>.</summary>
    Share = 1,
}

/// <summary>A <c>keypaste:</c> link, read as far as its shape and no further.</summary>
/// <param name="Kind">What it asks for.</param>
/// <param name="Id">The sign-in's or the share's id.</param>
/// <param name="Secret">The sign-in link's secret, or the whole share link, whose fragment holds its key.</param>
public sealed record HandedLink(HandedLinkKind Kind, string Id, string Secret)
{
    /// <summary>The scheme keypaste registers with each operating system.</summary>
    public const string Scheme = "keypaste";

    /// <summary>The longest link read, which no link keypaste.com makes comes near.</summary>
    public const int MaximumLength = 512;

    /// <summary>The prefix of a link that finishes a sign-in.</summary>
    public const string SignInPrefix = "keypaste://account/confirm?";

    /// <summary>The prefix of a link that opens a share, before the share link it carries, percent-encoded.</summary>
    public const string SharePrefix = "keypaste://share?link=";

    /// <summary>
    /// Reads a link any web page or program could have sent: a sign-in link or a share link, one a later keypaste makes too, exactly, or nothing. It is
    /// untrusted input that can at most ask keypaste to confirm a sign-in this computer started, or to open a share in a
    /// sheet the person reads (THREATS T-29, T-62).
    /// </summary>
    public static bool TryParse(string? text, [NotNullWhen(true)] out HandedLink? link)
    {
        link = null;

        if (text is not { Length: > 0 and <= MaximumLength } || text.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)))
        {
            return false;
        }

        if (text.StartsWith(SharePrefix, StringComparison.OrdinalIgnoreCase))
        {
            var encoded = text[SharePrefix.Length..];
            if (encoded.Contains('&', StringComparison.Ordinal) || encoded.Contains('#', StringComparison.Ordinal))
            {
                return false;
            }

            var carried = Uri.UnescapeDataString(encoded);
            if (carried.Any(c => char.IsControl(c) || char.IsWhiteSpace(c))
                || !carried.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                || !ShareLink.TryParse(carried, out var id, out _, out _))
            {
                return false;
            }

            link = new HandedLink(HandedLinkKind.Share, id, carried);
            return true;
        }

        if (!text.StartsWith(SignInPrefix, StringComparison.OrdinalIgnoreCase) || text.Contains('#', StringComparison.Ordinal))
        {
            return false;
        }

        string? signIn = null;
        string? secret = null;
        foreach (var pair in text[SignInPrefix.Length..].Split('&'))
        {
            var (name, value) = pair.IndexOf('=', StringComparison.Ordinal) is var at and >= 0 ? (pair[..at], pair[(at + 1)..]) : (pair, string.Empty);
            switch (name)
            {
                case "l" when signIn is null:
                    signIn = value;
                    break;
                case "c" when secret is null:
                    secret = value;
                    break;
                default:
                    return false;
            }
        }

        if (signIn is null || secret is null || !AccountStore.IsServiceValue(signIn) || !AccountStore.IsServiceValue(secret))
        {
            return false;
        }

        link = new HandedLink(HandedLinkKind.SignIn, signIn, secret);
        return true;
    }

    /// <summary>The link a start's arguments name: its first argument that is not a flag, when that is a <c>keypaste:</c> link.</summary>
    public static HandedLink? FromArguments(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        return args.FirstOrDefault(arg => !arg.StartsWith('-', StringComparison.Ordinal)) is { } named && TryParse(named, out var link) ? link : null;
    }

    /// <summary>Whether text is a <c>keypaste:</c> link of any shape, which is never a file to open.</summary>
    public static bool IsScheme(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return text.StartsWith(Scheme + ":", StringComparison.OrdinalIgnoreCase);
    }

    /// <inheritdoc/>
    public override string ToString() => $"HandedLink {{ Kind = {Kind}, Id = {Id}, Secret = (redacted) }}";

    /// <summary>The link as keypaste writes it, for a second start to hand to the running app; it carries the secret.</summary>
    public string Text() => Kind == HandedLinkKind.Share
        ? SharePrefix + Uri.EscapeDataString(Secret)
        : SignInPrefix + "l=" + Id + "&c=" + Secret;
}
