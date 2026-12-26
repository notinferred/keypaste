namespace Keypaste.Core.Browser;

/// <summary>Whether what a browser sends as a new login's email is one, so nothing else is kept in its Email field.</summary>
internal static class LoginEmail
{
    /// <summary>
    /// Whether a text reads <c>name@site.end</c>: one <c>@</c>, with a dot inside what follows it, no space or control character, and
    /// nothing that would make it a placeholder, a reference or another value (<see cref="KeePassPlaceholders.StandsForAnotherValue"/>).
    /// </summary>
    internal static bool IsAddress(string text)
    {
        return !text.Any(character => char.IsWhiteSpace(character) || char.IsControl(character) || character is '{' or '}')
            && !text.StartsWith(KpReferences.Scheme, StringComparison.OrdinalIgnoreCase)
            && text.Split('@') is [{ Length: > 0 }, { Length: > 2 } site]
            && site[1..^1].Contains('.', StringComparison.Ordinal)
            && !KeePassPlaceholders.StandsForAnotherValue(text);
    }
}
