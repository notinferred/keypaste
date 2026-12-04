using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Keypaste.Core.Browser;

namespace Keypaste.Core;

/// <summary>
/// The password rules Apple's password-manager-resources records for sites whose sign-up pages don't state them, bundled
/// with keypaste and never fetched.
/// </summary>
/// <remarks>
/// <para>
/// <c>quirks/password-rules.json</c>, vendored verbatim at the commit third_party/apple-password-rules/UPSTREAM.md
/// names and pinned by its SHA-256 here, checked at first use as the word list is, so no recipe is preset from a file
/// nobody reviewed. An update is reviewed and vendored by hand; nothing reaches the network for it.
/// </para>
/// <para>
/// A host is looked up as written and then by each parent domain down to its registrable domain, so
/// <c>signin.example.com</c> finds rules filed under <c>example.com</c> and never those of <c>com</c>.
/// </para>
/// </remarks>
public static class SitePasswordRules
{
    /// <summary>SHA-256 of the vendored file, lowercase hex. The only place this pin is written.</summary>
    internal const string Digest = "4f1d6c0c589a33acee9fc84f4389da2e17346abed7f2f8ef9c2c290f19e42901";

    private const string _resource = "Keypaste.Core.password-rules.json";

    private static readonly Lazy<IReadOnlyDictionary<string, string>> _rules = new(Load, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>Every domain the file has rules for, with its rules as written.</summary>
    public static IReadOnlyDictionary<string, string> All => _rules.Value;

    /// <summary>The rules recorded for a site.</summary>
    /// <param name="site">A host such as <c>accounts.example.com</c>, or a web address holding one.</param>
    /// <param name="domain">The domain the rules are filed under.</param>
    /// <param name="rules">The rules as written.</param>
    /// <returns>Whether the file has rules for the site.</returns>
    public static bool TryFind(string site, [NotNullWhen(true)] out string? domain, [NotNullWhen(true)] out string? rules)
    {
        ArgumentNullException.ThrowIfNull(site);

        domain = null;
        rules = null;

        var host = HostOf(site);
        if (host.Length == 0)
        {
            return false;
        }

        var registrable = PublicSuffixList.RegistrableDomain(host);

        for (var candidate = host; ; candidate = candidate[(candidate.IndexOf('.', StringComparison.Ordinal) + 1)..])
        {
            if (_rules.Value.TryGetValue(candidate, out rules))
            {
                domain = candidate;
                return true;
            }

            if (registrable is null || candidate.Length <= registrable.Length || !candidate.Contains('.', StringComparison.Ordinal))
            {
                return false;
            }
        }
    }

    private static string HostOf(string site)
    {
        var trimmed = site.Trim();

        if (trimmed.Contains("://", StringComparison.Ordinal))
        {
            return Uri.TryCreate(trimmed, UriKind.Absolute, out var address) ? address.Host.TrimEnd('.').ToLowerInvariant() : string.Empty;
        }

        return trimmed.TrimEnd('.').ToLowerInvariant();
    }

    private static Dictionary<string, string> Load()
    {
        using var stream = typeof(SitePasswordRules).Assembly.GetManifestResourceStream(_resource)
            ?? throw new InvalidOperationException($"{_resource} is not embedded in Keypaste.Core");
        using var held = new MemoryStream();
        stream.CopyTo(held);

        var bytes = held.ToArray();
        var actual = Convert.ToHexStringLower(SHA256.HashData(bytes));

        if (!string.Equals(actual, Digest, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"the bundled password rules are not the pinned file: expected {Digest}, found {actual}");
        }

        using var document = JsonDocument.Parse(bytes);
        var rules = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var site in document.RootElement.EnumerateObject())
        {
            if (site.Value.TryGetProperty("password-rules", out var text) && text.ValueKind == JsonValueKind.String)
            {
                rules[site.Name.ToLowerInvariant()] = text.GetString()!;
            }
        }

        return rules;
    }
}
