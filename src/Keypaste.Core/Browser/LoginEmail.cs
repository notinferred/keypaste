namespace Keypaste.Core.Browser;

/// <summary>What counts as a login's email: one a browser sends to keep in its Email field, and the one a box that asks only for an email gets.</summary>
internal static class LoginEmail
{
    /// <summary>
    /// The email a box that asks only for one gets in the username's place: the one address the login's Email fields hold. Null, so the
    /// username goes there, when that is an email itself, or when they hold none, several, or anything that isn't an address.
    /// </summary>
    internal static string? InPlaceOfUsername(SavedLogin login)
    {
        if (login.Username.Value is not { } username || IsAddress(username.Trim()))
        {
            return null;
        }

        return login.Emails.Select(held => held.Trim()).Where(held => held.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList() is [var email] && IsAddress(email)
            ? email
            : null;
    }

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
