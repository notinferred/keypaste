using Keypaste.Core.Browser;

namespace Keypaste.Core.Approval;

/// <summary>
/// Finds a login the vault already holds for the site a request for a value names, so the prompt can say the request is for a new
/// value and not that login (OWASP's agentic top ten, ASI09: an agent naming a variable after a real login to collect its password).
/// </summary>
/// <remarks>
/// A site is named by a word of the variable or field, such as STRIPE in STRIPE_KEY, or by a word or host in the agent's words; it
/// matches a login whose website's host, the label before its public suffix, or the first word of its title is that word. What is
/// found is shown only to the person, never to the requester.
/// </remarks>
public static class ExistingLogins
{
    // Shorter words, such as KEY, API and URL, name no site.
    private const int _shortestSiteWord = 4;

    // Words that name what a value is or where it is used, not whose it is.
    private static readonly HashSet<string> _generic = new(StringComparer.Ordinal)
    {
        "access", "account", "admin", "auth", "bucket", "client", "database", "email", "endpoint", "host", "live", "local", "login",
        "pass", "password", "port", "private", "prod", "production", "project", "public", "region", "secret", "server", "service",
        "session", "signing", "stage", "staging", "test", "token", "user", "username", "value", "webhook",
    };

    /// <summary>The site of a login the vault holds that the request names, sanitized, or empty when it names none.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="variable">The variable or field asked for.</param>
    /// <param name="reason">The agent's words, or empty for a run or the hook.</param>
    /// <returns>The login's website host, or its title when it has no website.</returns>
    public static string Matching(Vault vault, string variable, string reason)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(variable);
        ArgumentNullException.ThrowIfNull(reason);

        var named = Words(variable).Concat(Words(reason)).Where(IsSiteWord).ToHashSet(StringComparer.Ordinal);

        if (named.Count == 0)
        {
            return string.Empty;
        }

        foreach (var entry in vault.ReadEntries())
        {
            if (entry.Password.Length == 0
                || ReservedGroups.IsReserved(entry.GroupPath)
                || entry.GroupPath == EnvConvention.RootGroup
                || entry.GroupPath.StartsWith(EnvConvention.RootGroup + "/", StringComparison.Ordinal))
            {
                continue;
            }

            var host = HostOf(entry.Url);
            var site = host.Length > 0 ? SiteLabel(host) : string.Empty;
            var title = Words(entry.Title).FirstOrDefault() ?? string.Empty;

            if ((host.Length > 0 && named.Contains(host)) || (IsSiteWord(site) && named.Contains(site)) || (IsSiteWord(title) && named.Contains(title)))
            {
                return host.Length > 0 ? EntryNameSanitizer.Sanitize(host).Text : EntryNameSanitizer.Sanitize(entry.Title).Text;
            }
        }

        return string.Empty;
    }

    private static bool IsSiteWord(string word) => word.Length >= _shortestSiteWord && !_generic.Contains(word);

    /// <summary>The words of a name or a sentence in lower case: runs of letters and digits, and hosts with their dots kept whole.</summary>
    private static IEnumerable<string> Words(string text)
    {
        foreach (var token in text.ToLowerInvariant().Split((char[])[' ', '\t', '\n', '\r', '_', '-', ',', ';', ':', '(', ')', '"', '\'', '/', '!', '?'], StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = token.Trim('.');

            if (trimmed.Contains('.', StringComparison.Ordinal))
            {
                yield return trimmed;

                if (SiteLabel(trimmed) is { Length: > 0 } label)
                {
                    yield return label;
                }

                continue;
            }

            if (trimmed.Length > 0 && trimmed.All(char.IsAsciiLetterOrDigit))
            {
                yield return trimmed;
            }
        }
    }

    /// <summary>The label before a host's public suffix, such as <c>stripe</c> for <c>dashboard.stripe.com</c>, or empty.</summary>
    private static string SiteLabel(string host) =>
        PublicSuffixList.RegistrableDomain(host) is { } registrable ? registrable.Split('.')[0] : string.Empty;

    private static string HostOf(string url)
    {
        var trimmed = url.Trim();

        if (trimmed.Length == 0)
        {
            return string.Empty;
        }

        var address = trimmed.Contains("://", StringComparison.Ordinal) ? trimmed : "https://" + trimmed;
        return Uri.TryCreate(address, UriKind.Absolute, out var parsed) && parsed.Host.Length > 0 ? parsed.Host.TrimEnd('.').ToLowerInvariant() : string.Empty;
    }
}
