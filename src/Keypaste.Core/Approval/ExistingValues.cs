using Keypaste.Core.Requests;
using Keypaste.Core.Web;

namespace Keypaste.Core.Approval;

/// <summary>A value the vault holds under another name that a request for a missing value may mean, as the person's prompt suggests it.</summary>
/// <param name="Item">The item's UUID as hex, which Use this releases it by, so a rename or a second item of that name never redirects it.</param>
/// <param name="Path">The item's path.</param>
/// <param name="Field">The field: <c>password</c>, or a custom field's name.</param>
/// <param name="Title">The item's title, sanitized.</param>
/// <param name="Place">Its groups, sanitized.</param>
/// <param name="Login">For a login the request names by its site, that site's host, or the login's title when it has no website, sanitized; empty otherwise.</param>
public sealed record ValueSuggestion(string Item, string Path, string Field, string Title, string Place, string Login)
{
    /// <summary>What the field records of its origin, as a release's prompt says it, such as <c>supplied by claude-code; a model has seen it</c>; empty for none.</summary>
    public string Mark { get; init; } = string.Empty;

    /// <summary>Whether it is a login's password that the request names by its site.</summary>
    public bool IsLogin => Login.Length > 0;

    /// <summary>The field as the prompt names it, sanitized.</summary>
    public string FieldShown => EntryNameSanitizer.Sanitize(Field, CredentialFields.MaximumFieldLength).Text;
}

/// <summary>
/// Finds the values the vault holds under other names that a request for a missing value likely means, for the person's prompt only:
/// GITHUB_TOKEN finds the field <c>token</c> of an item titled GitHub, and a login whose site the variable names comes first.
/// </summary>
/// <remarks>
/// <para>
/// A site is named by a word of the variable, such as GITHUB in GITHUB_TOKEN, never by the agent's words, which would let it choose what
/// the person is shown first; it matches an
/// item whose website's host, the label before its public suffix, or a word of its title is that word. A field matches when it has
/// the variable's exact name, or a word of the variable, such as <c>token</c>, on an item that matches the site. A login's password
/// matches when the first word of its title or its website names the site, which also warns that an agent may have named a variable
/// after a real login to collect its password (OWASP's agentic top ten, ASI09). Only a field an agent may ever be given is offered: never
/// a TOTP seed, which a release turns into the current code, nor a passkey's (<see cref="IsOffered"/>).
/// </para>
/// <para>
/// What is found is shown only to the person, never to the requester, and the work done is the same whether anything matches: every
/// item is read once, so a match costs no extra time an agent could measure (THREATS.md T-77).
/// </para>
/// </remarks>
public static class ExistingValues
{
    /// <summary>The most suggestions a prompt shows.</summary>
    public const int MaximumShown = 3;

    // Shorter words, such as KEY, API and URL, name no site.
    private const int _shortestSiteWord = 4;

    // Words that name what a value is or where it is used, not whose it is.
    private static readonly HashSet<string> _generic = new(StringComparer.Ordinal)
    {
        "access", "account", "admin", "auth", "bucket", "client", "database", "email", "endpoint", "host", "live", "local", "login",
        "pass", "password", "port", "private", "prod", "production", "project", "public", "region", "secret", "server", "service",
        "session", "signing", "stage", "staging", "test", "token", "user", "username", "value", "webhook",
    };

    /// <summary>The values the vault holds that the request likely means, a login its words name first, at most <see cref="MaximumShown"/>.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="variable">The variable or field asked for.</param>
    /// <param name="mayOffer">Whether an item's field may be offered to this requester: what it may see, never a blocked category or a protected stage's item.</param>
    /// <returns>The suggestions, in the order the prompt lists them.</returns>
    public static IReadOnlyList<ValueSuggestion> Matching(Vault vault, string variable, Func<EntryName, string, bool> mayOffer)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(variable);
        ArgumentNullException.ThrowIfNull(mayOffer);

        var variableWords = Words(variable).ToHashSet(StringComparer.Ordinal);
        var named = variableWords.Where(IsSiteWord).ToHashSet(StringComparer.Ordinal);
        var kinds = variableWords.Where(word => !IsSiteWord(word)).ToHashSet(StringComparer.Ordinal);
        List<(int Rank, int Order, ValueSuggestion Suggestion)> found = [];
        var order = 0;

        foreach (var entry in vault.ReadEntries())
        {
            order++;

            if (ReservedGroups.IsReserved(entry.GroupPath) || entry.Uuid is not { } item)
            {
                continue;
            }

            var name = new EntryName(entry.GroupPath, entry.Title);
            var host = HostOf(entry.Url);
            var site = host.Length > 0 ? SiteLabel(host) : string.Empty;
            var titleWords = Words(entry.Title).ToList();
            var namesSite = (host.Length > 0 && named.Contains(host)) || (IsSiteWord(site) && named.Contains(site)) || titleWords.Any(word => IsSiteWord(word) && named.Contains(word));
            var isLogin = entry.Password.Length > 0
                && ((host.Length > 0 && named.Contains(host)) || (IsSiteWord(site) && named.Contains(site)) || (titleWords.FirstOrDefault() is { } first && IsSiteWord(first) && named.Contains(first)));
            IReadOnlyList<EntryField> fields;

            try
            {
                fields = vault.Fields(name) ?? [];
            }
            catch (VaultException)
            {
                // Two items under one path: neither can be offered by its name.
                continue;
            }

            // Only a value released as stored is suggested: never a one-time code, whose code ends, nor a type that never leaves.
            bool GivesValue(string field) =>
                string.Equals(field, SaveRequestRules.Password, StringComparison.Ordinal)
                || (vault.TypeOfCustom(name, field) is var type
                    && FieldRelease.Reaches(type)
                    && FieldTypes.Of(type).Release == ReleaseForm.Value);

            void Offer(int rank, string field, string login)
            {
                if (IsOffered(field) && GivesValue(field) && mayOffer(name, field))
                {
                    found.Add((rank, order, new ValueSuggestion(
                        item,
                        TerminalEdit.PathOf(name),
                        field,
                        EntryNameSanitizer.Sanitize(entry.Title).Text,
                        PlaceOf(name),
                        login.Length > 0 ? EntryNameSanitizer.Sanitize(login).Text : string.Empty)
                    {
                        Mark = MarkOf(vault, name, field),
                    }));
                }
            }

            if (isLogin)
            {
                Offer(0, SaveRequestRules.Password, host.Length > 0 ? host : entry.Title);
            }

            foreach (var field in fields)
            {
                if (string.Equals(field.Name, variable, StringComparison.Ordinal))
                {
                    Offer(1, field.Name, string.Empty);
                }
                else if (namesSite && Words(field.Name).Any(kinds.Contains))
                {
                    Offer(2, field.Name, string.Empty);
                }
            }
        }

        return [.. found.OrderBy(match => match.Rank).ThenBy(match => match.Order).Select(match => match.Suggestion).Take(MaximumShown)];
    }

    /// <summary>
    /// Whether a field may be offered at all by its name: one an agent may name, never a TOTP seed nor a passkey's field, never the request
    /// word <c>totp</c> or an attachment; its type decides the rest.
    /// </summary>
    /// <param name="field">The field's name.</param>
    /// <returns>True for the password or a custom field an agent may be given.</returns>
    public static bool IsOffered(string field)
    {
        ArgumentNullException.ThrowIfNull(field);

        return CredentialFields.IsRequestable(field)
            && !CredentialFields.IsPasskey(field)
            && !string.Equals(field, CredentialFields.Totp, StringComparison.Ordinal)
            && !string.Equals(field, CredentialFields.Attachment, StringComparison.Ordinal);
    }

    /// <summary>
    /// Reads a suggestion the person chose in a terminal with no app, as a release reads a field: by the item's ID, only a field that may be
    /// offered, never a protected stage's item, from the saved file, with placeholders filled.
    /// </summary>
    /// <param name="source">The vault opened here, as a release reads it.</param>
    /// <param name="chosen">The suggestion.</param>
    /// <param name="refusal">Why nothing was read, or empty.</param>
    /// <returns>The value, for the caller to dispose, or null.</returns>
    public static ReleasedField? Read(ICredentialSource source, ValueSuggestion chosen, out string refusal)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(chosen);

        if (!IsOffered(chosen.Field))
        {
            refusal = "that field is never given to a command";
            return null;
        }

        if (source.ItemNamed(chosen.Item) is not { } name)
        {
            refusal = "the item is no longer in the vault, or no longer one item";
            return null;
        }

        if (source.RequiresLiveApproval(name))
        {
            refusal = "the item is now in a protected stage, which is asked about only in its own prompt";
            return null;
        }

        var custom = !CredentialFields.IsStandard(chosen.Field);
        var type = FieldTypes.OfRequest(chosen.Field, source.Kind(name), custom ? source.StoredType(name, chosen.Field) : null, custom && source.IsProtected(name, chosen.Field));
        var release = FieldTypes.Of(custom ? source.EffectiveType(name, chosen.Field, type) : type).Release;

        if (!source.TryRead(name, chosen.Field, release, out var value, out var failure, out _))
        {
            refusal = $"its field could not be read: {failure}";
            return null;
        }

        refusal = string.Empty;
        return value;
    }

    /// <summary>The origin the field records, as the row shows it: typed for an agent, or supplied by one; empty for none.</summary>
    private static string MarkOf(Vault vault, EntryName name, string field)
    {
        try
        {
            return vault.SuppliedBy(name, field) is { } supplied ? SuppliedValuePrompt.OriginOf(EntryNameSanitizer.Sanitize(supplied.Agent.Length > 0 ? supplied.Agent : supplied.Client).Text)
                : vault.TypedFor(name, field) is { } typed ? $"you typed this for {EntryNameSanitizer.Sanitize(typed.Client).Text} on {typed.On.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture)}"
                : string.Empty;
        }
        catch (VaultException)
        {
            return string.Empty;
        }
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

    private static string PlaceOf(EntryName name) =>
        name.GroupPath.Length == 0 ? "the vault's top" : EntryNameSanitizer.SanitizePath(name.GroupPath).Text.Replace("/", " › ", StringComparison.Ordinal);
}
