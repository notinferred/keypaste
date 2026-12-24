using Keypaste.Core.Web;

namespace Keypaste.Core;

/// <summary>A host a service answers on, or below.</summary>
/// <param name="Host">The host, such as <c>github.com</c>.</param>
/// <param name="NewCredential">The service's own page for making a key, for an item on this host; null where that page is uncertain.</param>
internal sealed record KnownHost(string Host, Uri? NewCredential = null);

/// <summary>A kind of token its service documents a prefix for.</summary>
/// <param name="Name">What the person is shown, such as "GitHub token".</param>
/// <param name="Variable">The variable it is kept in.</param>
/// <param name="Prefixes">The prefixes.</param>
/// <param name="IsAwsKeyId">Whether it follows AWS's fixed form for an access key ID rather than an open-ended one.</param>
internal sealed record KnownToken(string Name, string Variable, IReadOnlyList<string> Prefixes, bool IsAwsKeyId = false);

/// <summary>A service that issues credentials.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Hosts">Where it answers.</param>
/// <param name="Tokens">Its tokens a prefix tells.</param>
/// <param name="Variables">The other variables its own documentation or tools read a credential from.</param>
internal sealed record KnownService(string Name, IReadOnlyList<KnownHost> Hosts, IReadOnlyList<KnownToken> Tokens, IReadOnlyList<string> Variables);

/// <summary>
/// The one list of services keypaste knows by a website or by a variable's exact name, which <see cref="Recommendations.NewCredentialPages"/>
/// and <see cref="Recommendations.TokenPrefixes"/> read too.
/// </summary>
/// <remarks>
/// It is small and conservative. A name counts only whole and in its own case, so a name somebody wrote into a vault is never read for
/// what it resembles.
/// </remarks>
public static class KnownServices
{
    private static readonly Uri _openAiKeys = new("https://platform.openai.com/api-keys");
    private static readonly Uri _anthropicKeys = new("https://console.anthropic.com/settings/keys");

    internal static IReadOnlyList<KnownService> All { get; } =
    [
        new(
            "GitHub",
            [new("github.com", new("https://github.com/settings/tokens"))],
            [new("GitHub token", "GITHUB_TOKEN", ["github_pat_", "ghp_", "gho_", "ghu_", "ghs_", "ghr_"])],
            ["GH_TOKEN"]),
        new(
            "GitLab",
            [new("gitlab.com", new("https://gitlab.com/-/user_settings/personal_access_tokens"))],
            [new("GitLab token", "GITLAB_TOKEN", ["glpat-"])],
            []),
        new(
            "Stripe",
            [new("stripe.com", new("https://dashboard.stripe.com/apikeys"))],
            [new("Stripe key", "STRIPE_SECRET_KEY", ["sk_live_", "sk_test_", "rk_live_", "rk_test_"])],
            ["STRIPE_API_KEY", "STRIPE_PUBLISHABLE_KEY", "STRIPE_WEBHOOK_SECRET"]),
        new(
            "Anthropic",
            [new("console.anthropic.com", _anthropicKeys), new("api.anthropic.com", _anthropicKeys), new("anthropic.com")],
            [new("Anthropic key", "ANTHROPIC_API_KEY", ["sk-ant-"])],
            []),
        new(
            "OpenAI",
            [new("platform.openai.com", _openAiKeys), new("api.openai.com", _openAiKeys), new("openai.com")],
            [new("OpenAI key", "OPENAI_API_KEY", ["sk-proj-", "sk-svcacct-", "sk-"])],
            []),
        new(
            "AWS",
            [new("aws.amazon.com", new("https://console.aws.amazon.com/iam/home#/security_credentials"))],
            [new("AWS access key ID", "AWS_ACCESS_KEY_ID", ["AKIA", "ASIA"], IsAwsKeyId: true)],
            ["AWS_SECRET_ACCESS_KEY", "AWS_SESSION_TOKEN"]),
        new(
            "Slack",
            [new("slack.com")],
            [new("Slack token", "SLACK_TOKEN", ["xoxb-", "xoxp-", "xoxa-", "xoxr-", "xoxs-"])],
            ["SLACK_BOT_TOKEN", "SLACK_SIGNING_SECRET"]),
        new(
            "npm",
            [new("npmjs.com")],
            [new("npm token", "NPM_TOKEN", ["npm_"])],
            []),
        new(
            "Cloudflare",
            [new("cloudflare.com", new("https://dash.cloudflare.com/profile/api-tokens"))],
            [],
            ["CLOUDFLARE_API_TOKEN", "CLOUDFLARE_API_KEY"]),
    ];

    private static readonly Dictionary<string, string> _byVariable = All
        .SelectMany(service => service.Tokens.Select(token => token.Variable).Concat(service.Variables), (service, variable) => (service.Name, variable))
        .ToDictionary(pair => pair.variable, pair => pair.Name, StringComparer.Ordinal);

    /// <summary>The service that issues the value of a variable of exactly this name, or null.</summary>
    /// <param name="variable">The variable's name.</param>
    /// <exception cref="ArgumentNullException"><paramref name="variable"/> is null.</exception>
    public static string? OfVariable(string variable)
    {
        ArgumentNullException.ThrowIfNull(variable);

        return _byVariable.GetValueOrDefault(variable);
    }

    /// <summary>The service an item is for, as the item is shown to whoever is told.</summary>
    /// <param name="entry">The item, narrowed to what may be shown.</param>
    /// <param name="variable">The field a search asked for by its exact name, or null.</param>
    /// <returns>
    /// The service of <paramref name="variable"/>, whatever the website; or else its website's service, or without a website the one
    /// service its fields' names agree on. Null when nothing says, as for a website no known service answers at, whose own address already
    /// says what it is.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="entry"/> is null.</exception>
    public static string? Of(IndexedEntry entry, string? variable = null)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (variable is not null && OfVariable(variable) is { } searched)
        {
            return searched;
        }

        // An address or a bare host names a computer, not a service.
        if (entry.Origin is { IsExactHost: false, Site: not null } origin)
        {
            return All.FirstOrDefault(service => service.Hosts.Any(known => Answers(known, origin)))?.Name;
        }

        return entry.Listing.Fields.Select(OfVariable).OfType<string>().Distinct(StringComparer.Ordinal).ToList() is [var only] ? only : null;
    }

    /// <summary>Whether an origin is a known host, or below it on the same registrable domain.</summary>
    internal static bool Answers(KnownHost known, WebOrigin origin) =>
        origin.Site is { } site
        && (origin.Host == known.Host || origin.Host.EndsWith("." + known.Host, StringComparison.Ordinal))
        && site == PublicSuffixList.RegistrableDomain(known.Host);
}
