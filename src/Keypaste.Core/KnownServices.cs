using Keypaste.Core.Web;

namespace Keypaste.Core;

/// <summary>Where the value of a variable comes from, as far as its exact name says.</summary>
public enum VariableOrigin
{
    /// <summary>keypaste doesn't know the name, so a random value may be useless in it: a person says what belongs there.</summary>
    Unknown = 0,

    /// <summary>A service issues the value, so one made here would look saved and fail when used.</summary>
    Issued = 1,

    /// <summary>The program that reads it accepts any long random value, so keypaste may make one.</summary>
    Generated = 2,
}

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
/// and <see cref="Recommendations.TokenPrefixes"/> read too, and the names it may make a random value for.
/// </summary>
/// <remarks>
/// It is small and conservative. A name counts only whole and in its own case, so a name somebody wrote into a vault is never read for
/// what it resembles, and a name in neither list is unknown rather than safe.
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

    // Each is one its framework's documentation tells the reader to fill with a long random value.
    private static readonly HashSet<string> _generated = new(StringComparer.Ordinal)
    {
        "AUTH_SECRET", "JWT_SECRET", "NEXTAUTH_SECRET", "SECRET_KEY_BASE", "SESSION_SECRET",
    };

    /// <summary>Whether a service issues the value a variable holds, keypaste may make it, or its name says neither.</summary>
    /// <param name="variable">The variable's name, compared whole and in its own case.</param>
    /// <returns><see cref="VariableOrigin.Unknown"/> for every name in neither list, whatever it resembles.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="variable"/> is null.</exception>
    public static VariableOrigin OriginOf(string variable) =>
        OfVariable(variable) is not null ? VariableOrigin.Issued
        : _generated.Contains(variable) ? VariableOrigin.Generated
        : VariableOrigin.Unknown;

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
    /// Its website's service, or that website's site when no known service answers there; without a website, the service of
    /// <paramref name="variable"/>, or else the one service its fields' names agree on; null when nothing says.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="entry"/> is null.</exception>
    public static string? Of(IndexedEntry entry, string? variable = null)
    {
        ArgumentNullException.ThrowIfNull(entry);

        // An address or a bare host names a computer, not a service.
        if (entry.Origin is { IsExactHost: false, Site: { } site } origin)
        {
            return All.FirstOrDefault(service => service.Hosts.Any(known => Answers(known, origin)))?.Name ?? site;
        }

        return variable is not null
            ? OfVariable(variable)
            : entry.Listing.Fields.Select(OfVariable).OfType<string>().Distinct(StringComparer.Ordinal).ToList() is [var only] ? only : null;
    }

    /// <summary>Whether an origin is a known host, or below it on the same registrable domain.</summary>
    internal static bool Answers(KnownHost known, WebOrigin origin) =>
        origin.Site is { } site
        && (origin.Host == known.Host || origin.Host.EndsWith("." + known.Host, StringComparison.Ordinal))
        && site == PublicSuffixList.RegistrableDomain(known.Host);
}
