namespace Keypaste.Core.Recommendations;

/// <summary>A kind of well-known token, and the field a moved one becomes.</summary>
/// <param name="Name">What the person is shown, such as "GitHub token".</param>
/// <param name="Field">The env-named field a moved token is written to.</param>
public sealed record TokenKind(string Name, string Field);

/// <summary>The short list of token prefixes the notes check recognises, from <see cref="KnownServices"/>.</summary>
/// <remarks>
/// Each prefix is one its service documents as its own, so a line that is exactly such a token is a
/// secret rather than a guess. A token counts only as a whole line: the prefix, then at least
/// sixteen characters of <c>[A-Za-z0-9_-]</c>, or for an AWS access key ID exactly sixteen of
/// <c>[A-Z0-9]</c>. The longest matching prefix names the kind.
/// </remarks>
public static class TokenPrefixes
{
    private const int _minimumBody = 16;
    private const int _awsBody = 16;

    private static readonly (string Prefix, TokenKind Kind, bool IsAwsKeyId)[] _prefixes =
    [
        .. KnownServices.All
            .SelectMany(service => service.Tokens)
            .Select(token => (token.Prefixes, Kind: new TokenKind(token.Name, token.Variable), token.IsAwsKeyId))
            .SelectMany(token => token.Prefixes.Select(prefix => (prefix, token.Kind, token.IsAwsKeyId)))
            .OrderByDescending(token => token.prefix.Length),
    ];

    /// <summary>Every recognised prefix and the kind it names, longest first.</summary>
    public static IReadOnlyList<(string Prefix, TokenKind Kind)> Known { get; } = [.. _prefixes.Select(token => (token.Prefix, token.Kind))];

    /// <summary>The kind of token a whole trimmed line is, or null.</summary>
    /// <param name="line">One line of notes, already trimmed.</param>
    /// <returns>The kind, or null when the line is not exactly one recognised token.</returns>
    public static TokenKind? Match(string line)
    {
        ArgumentNullException.ThrowIfNull(line);

        foreach (var (prefix, kind, isAwsKeyId) in _prefixes)
        {
            if (!line.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            var body = line.AsSpan(prefix.Length);
            var whole = isAwsKeyId ? IsAwsBody(body) : IsBody(body);
            return whole ? kind : null;
        }

        return null;
    }

    private static bool IsBody(ReadOnlySpan<char> body)
    {
        if (body.Length < _minimumBody)
        {
            return false;
        }

        foreach (var c in body)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c is not '_' and not '-')
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsAwsBody(ReadOnlySpan<char> body)
    {
        if (body.Length != _awsBody)
        {
            return false;
        }

        foreach (var c in body)
        {
            if (!char.IsAsciiLetterUpper(c) && !char.IsAsciiDigit(c))
            {
                return false;
            }
        }

        return true;
    }
}
