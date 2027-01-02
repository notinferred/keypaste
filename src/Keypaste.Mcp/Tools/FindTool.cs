using System.Text.Json;
using Keypaste.Core;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Keypaste.Mcp.Tools;

/// <summary>
/// The tool an agent finds names with, and never a value: one project's keys, the items that match some words, or an overview of
/// everything it can see.
/// </summary>
/// <remarks>
/// What it shows is the vault's text, written by whoever can edit the vault, so every name is sanitized and travels as a JSON string that
/// nothing in it can end (THREATS.md T-2). The owner records what it shows before it is shown, or the bridge does (law 3).
/// </remarks>
/// <param name="vaults">The vaults this bridge serves.</param>
/// <param name="overview">Where the overview reads names from.</param>
/// <param name="options">What this bridge was started with.</param>
/// <param name="audit">The bridge's audit log.</param>
internal sealed class FindTool(BridgeVaults vaults, BridgeVaults overview, ServerOptions options, AuditLog audit) : McpServerTool
{
    /// <summary>How many items an overview names beside the projects; the rest are counted.</summary>
    internal const int MaximumListed = 25;

    /// <inheritdoc/>
    public override IReadOnlyList<object> Metadata => [];

    /// <inheritdoc/>
    public override Tool ProtocolTool { get; } = new()
    {
        Name = ToolText.FindToolName,
        Title = "Find keys and items",
        Description = ToolText.FindDescription,
        InputSchema = ToolSchemas.Find(vaults.Several),

        // All four are set, since the specification reads a missing destructiveHint and openWorldHint as true.
        Annotations = new ToolAnnotations { ReadOnlyHint = true, DestructiveHint = false, IdempotentHint = true, OpenWorldHint = false },
    };

    /// <inheritdoc/>
    public override async ValueTask<CallToolResult> InvokeAsync(
        RequestContext<CallToolRequestParams> request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var arguments = new ToolArguments(request);
        var (initialized, client, declared) = await McpAudit.CallerAsync(request, options, cancellationToken).ConfigureAwait(false);
        McpAudit.Calling = declared;
        var query = new AccessQuery(arguments.Text("text"), Project: arguments.Text("project"));
        var (vault, after) = (arguments.Text("vault"), arguments.Text("after"));

        CallToolResult Refused(AuditMethod method, string reason, string refusal, string? vaultKey) =>
            Recorded(query.IsEmpty
                ? RequestRecords.Listing(client, AuditDecision.Denied, method, reason, options.Exposure.Globs, null, vaultKey)
                : RequestRecords.Finding(client, query, AuditDecision.Denied, method, reason, options.Exposure.Globs, null, vaultKey))
                ? ToolResults.Refuse(refusal)
                : ToolResults.Refuse(ToolText.AuditUnavailable);

        CallToolResult Invalid(string argument, string rule) =>
            Refused(AuditMethod.InvalidRequest, "the request did not satisfy the tool's schema", ToolText.Invalid(argument, rule), vaults.SoleKey);

        if (!initialized)
        {
            return Refused(AuditMethod.NotInitialized, "the agent called a tool before the initialize handshake completed", ToolText.NotInitialized, vaults.SoleKey);
        }

        if (arguments.Malformed is { } malformed)
        {
            return Invalid(malformed, arguments.Problem("must be a string"));
        }

        foreach (var (name, value, bound) in new[] { ("text", query.Text, AccessQuery.MaximumPartLength), ("project", query.Project, AccessQuery.MaximumPartLength), ("vault", vault, AccessQuery.MaximumPartLength), ("after", after, FoundPage.MaximumAfterLength) })
        {
            if (value?.Length > bound)
            {
                return Invalid(name, $"is longer than {bound} characters");
            }
        }

        if ((query.IsEmpty ? overview : vaults).Reached(vault, out var unserved) is not { } routes)
        {
            return Refused(unserved.Method, unserved.Reason, unserved.Refusal ?? ToolText.Refusal(unserved.Method), null);
        }

        if (query.IsEmpty)
        {
            return await OverviewAsync(client, routes, cancellationToken).ConfigureAwait(false);
        }

        // A web address is looked for as a site first, which also finds an item kept under another host of it.
        if (query is { Text: { } text, Project: null } && after is null && text.Contains('.', StringComparison.Ordinal) && WebOrigin.TryReadItem(text.Trim(), out var origin) && origin.Site is not null
            && await SearchAsync(client, new AccessQuery(Host: text.Trim()), routes, null, cancellationToken).ConfigureAwait(false) is { IsEmpty: false } bySite)
        {
            return bySite.Answer;
        }

        return (await SearchAsync(client, query, routes, after, cancellationToken).ConfigureAwait(false)).Answer;
    }

    /// <summary>Everything this agent can see: each project with its environments, then the items that are not only a project's keys.</summary>
    private async ValueTask<CallToolResult> OverviewAsync(AuditClient client, IReadOnlyList<VaultRoute> routes, CancellationToken cancellationToken)
    {
        // Still recorded when the client stops waiting or a source throws: a listing nobody collected was attempted all the same (law 3).
        var answers = await vaults.EachAsync(routes, (_, names) => names.ListAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
        List<(VaultRoute Route, List<ListedEntry> Entries, bool Complete)> shown = [];

        foreach (var (route, listing) in answers)
        {
            if (listing.Availability != VaultAvailability.Available)
            {
                if (!IsSettled(listing, (method, reason) => RequestRecords.Listing(client, AuditDecision.Denied, method, reason, options.Exposure.Globs, listing.Session, route.Key)))
                {
                    return ToolResults.Refuse(ToolText.AuditUnavailable);
                }

                continue;
            }

            if (!listing.Recorded && !Recorded(RequestRecords.Listed(client, listing.Names.Count, options.Exposure.Globs, listing.Session, route.Key)))
            {
                return ToolResults.Refuse(ToolText.AuditUnavailable);
            }

            vaults.Saw(route, listing.Names.Select(entry => entry.Name), listing.Names.SelectMany(entry => ProjectTag.ProjectsOf(entry.Tags)));
            shown.Add((route, [.. listing.Names], listing.Complete));
        }

        if (Unread(answers, shown.Count, cancellationToken) is { } unread)
        {
            return unread;
        }

        if (shown.All(each => each.Entries.Count == 0) && WhyNothing(answers) is { } why)
        {
            return ToolResults.Said(why);
        }

        if (shown.All(each => each.Entries.Count == 0))
        {
            return ToolResults.Said(shown.All(each => each.Complete) ? ToolText.NothingExposed : ToolText.SearchByWord);
        }

        var projects = shown
            .SelectMany(each => each.Entries.SelectMany(entry => ProjectTag.ProjectsOf(entry.Tags).SelectMany(project => VaultNames.Environments(entry, project).Select(environment => (each.Route, Project: project, Environment: environment)))))
            .GroupBy(each => (each.Route, each.Project))
            .OrderBy(group => group.Key.Project, StringComparer.Ordinal)
            .ToList();
        var items = shown
            .SelectMany(each => each.Entries.Where(HasMoreThanKeys).Select(entry => (each.Route, Entry: entry)))
            .OrderBy(each => BridgeVaults.PathOf(each.Entry.Name), StringComparer.Ordinal)
            .ToList();

        return ToolResults.Said(ToolResults.Json(writer =>
        {
            WriteUnanswered(writer, answers);
            writer.WriteStartArray("projects");

            foreach (var project in projects)
            {
                writer.WriteStartObject();
                writer.WriteString("name", project.Key.Project);
                WriteVault(writer, project.Key.Route);
                WriteNames(writer, "environments", project.Select(each => each.Environment).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteStartArray("items");

            foreach (var (route, entry) in items.Take(MaximumListed))
            {
                writer.WriteStartObject();
                WriteItem(writer, entry, route);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();

            // What a reply could not carry is not counted anywhere, so it is said as it is known.
            if (shown.Any(each => !each.Complete))
            {
                writer.WriteString("more", "there may be more, such as items outside projects; search with text for a word or website");
            }
            else if (items.Count > MaximumListed)
            {
                writer.WriteNumber("more", items.Count - MaximumListed);
            }
        }));
    }

    private async ValueTask<(bool IsEmpty, CallToolResult Answer)> SearchAsync(
        AuditClient client, AccessQuery query, IReadOnlyList<VaultRoute> routes, string? after, CancellationToken cancellationToken)
    {
        (bool IsEmpty, CallToolResult Answer) Refused(string refusal) => (false, ToolResults.Refuse(refusal));

        AuditRecord Denial(AuditMethod method, string reason, string? vaultKey, string? session) =>
            RequestRecords.Finding(client, query, AuditDecision.Denied, method, reason, options.Exposure.Globs, session, vaultKey);

        List<string> names = [.. routes.Select(route => route.Vault?.Name ?? string.Empty)];

        if (FoundPage.Read(after, query, names) is not { } from)
        {
            return Refused(Recorded(Denial(AuditMethod.InvalidRequest, "the request did not satisfy the tool's schema", vaults.SoleKey, null))
                ? ToolText.Invalid("after", "is not one the same search gave")
                : ToolText.AuditUnavailable);
        }

        // A project is asked for to see its keys, so its page holds as many items as one reply may.
        var isProject = string.IsNullOrWhiteSpace(query.Text) && query.Host is null;
        var limit = isProject ? AccessQuery.MaximumResults : AccessIndex.MaximumShown;

        // Each vault goes on from its own place, since a page can take more from one than from another.
        var places = routes.Select((route, at) => (route, at)).ToDictionary(each => each.route, each => from[each.at]);
        var matcher = new AccessMatcher(query);
        var answers = await vaults.EachAsync(
            routes,
            (route, source) => source.FindAsync(query with { Skip = places[route].Position, After = places[route].Handle }, limit, cancellationToken, confirms: routes.Count > 1),
            cancellationToken).ConfigureAwait(false);
        List<VaultFinds> finds = [];

        foreach (var (route, search) in answers)
        {
            if (search.Availability != VaultAvailability.Available)
            {
                if (!IsSettled(search, (method, reason) => Denial(method, reason, route.Key, search.Session)))
                {
                    return Refused(ToolText.AuditUnavailable);
                }

                continue;
            }

            if (!search.Recorded && !Recorded(RequestRecords.Found(client, query, search.Found, options.Exposure.Globs, search.Session, route.Key)))
            {
                return Refused(ToolText.AuditUnavailable);
            }

            finds.Add(new VaultFinds(
                route,
                [.. search.Found.Select(item => new FoundItem(item, item.IsTooLarge ? null : matcher.Match(item.Entry)))],
                places[route],
                search.Passed,
                search.Matched));
        }

        if (Unread(answers, finds.Count, cancellationToken) is { } unread)
        {
            return (false, unread);
        }

        var page = new FoundPage(finds, limit);

        // One vault's owner recorded exactly what is shown; of several, each learns here which of its items the best of them all left in.
        if (routes.Count > 1 && await UnrecordedAsync(answers, page, cancellationToken).ConfigureAwait(false) is { Count: > 0 } unrecorded)
        {
            foreach (var (route, search) in unrecorded)
            {
                _ = Recorded(Denial(AuditMethod.Failed, McpAudit.Unrecorded, route.Key, search.Session));
            }

            return Refused(ToolText.AuditUnavailable);
        }

        foreach (var vault in page.Shown.GroupBy(row => row.Vault.Route))
        {
            var entries = vault.Select(row => row.Item.Access.Entry).ToList();
            vaults.Saw(vault.Key, entries.Select(entry => entry.Listing.Name), entries.SelectMany(entry => entry.Projects));
            vaults.SawKeys(vault.Key, entries.SelectMany(entry => AccessIndex.KeysOf(entry.Listing)));
        }

        // A vault that did not answer keeps its place, so the next page asks it from where it was.
        for (var at = 0; at < finds.Count; at++)
        {
            places[finds[at].Route] = page.PlaceIn(at);
        }

        if (page.Shown.Count == 0)
        {
            return (true, ToolResults.Said(WhyNothing(answers) ?? ToolText.NoMatch));
        }

        return (false, ToolResults.Said(ToolResults.Json(writer =>
        {
            WriteUnanswered(writer, answers);

            if (isProject)
            {
                WriteProject(writer, query.Project!.Trim(), page);
            }
            else
            {
                WriteMatches(writer, page);
            }

            if (page.Remaining > 0)
            {
                writer.WriteNumber("more", page.Remaining);
                writer.WriteString("after", FoundPage.Write(query, names, routes.Select(route => places[route])));
            }
        })));
    }

    /// <summary>Why a vault that was read shows this program nothing, in its owner's words, or null when none says.</summary>
    private static string? WhyNothing(IReadOnlyList<VaultAnswer> answers) =>
        answers.Select(each => each.Listing).FirstOrDefault(listing => listing is { Availability: VaultAvailability.Available, Reason.Length: > 0 }) is { } said
            ? DisplayTextSanitizer.Sanitize(said.Reason).Text
            : null;

    /// <summary>One project: each environment's keys, those that hold nothing apart, then its items' other fields.</summary>
    private void WriteProject(Utf8JsonWriter writer, string project, FoundPage page)
    {
        var environments = page.Shown
            .Where(row => !row.Item.Access.IsTooLarge)
            .SelectMany(row => VaultNames.Environments(row.Item.Access.Entry.Listing, project).Select(environment => (row.Vault.Route, Environment: environment, row.Item.Access.Entry.Listing)))
            .GroupBy(each => (each.Route, each.Environment))
            .OrderBy(group => group.Key.Environment, StringComparer.Ordinal);

        writer.WriteStartArray("environments");

        foreach (var environment in environments)
        {
            var keys = environment.SelectMany(each => each.Listing.Fields).Where(VaultNames.IsKey).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            var empty = environment.SelectMany(each => each.Listing.WithoutValue).Where(VaultNames.IsKey).Distinct(StringComparer.Ordinal).Except(keys, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

            writer.WriteStartObject();
            writer.WriteString("name", environment.Key.Environment);
            WriteVault(writer, environment.Key.Route);
            WriteNames(writer, "keys", keys);

            if (empty.Count > 0)
            {
                WriteNames(writer, "without_value", empty);
            }

            if (environment.Where(each => HasExpired(each.Listing)).SelectMany(each => each.Listing.Fields).Where(VaultNames.IsKey).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList() is { Count: > 0 } expired)
            {
                WriteNames(writer, "expired", expired);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();

        if (page.Shown.Where(row => row.Item.Access.IsTooLarge || HasMoreThanKeys(row.Item.Access.Entry.Listing)).ToList() is { Count: > 0 } others)
        {
            writer.WriteStartArray("items");

            foreach (var (vault, item) in others)
            {
                writer.WriteStartObject();
                WriteFound(writer, item, vault.Route);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }
    }

    /// <summary>What matched some words: a project's key by its own id, and anything else as its item.</summary>
    private void WriteMatches(Utf8JsonWriter writer, FoundPage page)
    {
        // An owner of an earlier version doesn't say which keys are shared, so what this page shows counts too.
        var shared = page.Shown.SelectMany(row => IdsOf(row.Item).Select(id => (row.Vault.Route, Id: id))).GroupBy(each => each).Where(group => group.Count() > 1).Select(group => group.Key)
            .Concat(page.Shown.SelectMany(row => row.Item.Access.SharedKeys.Select(id => (row.Vault.Route, Id: id)))).ToHashSet();

        writer.WriteStartArray("items");

        foreach (var (vault, item) in page.Shown)
        {
            var listing = item.Access.Entry.Listing;
            var ids = IdsOf(item);

            foreach (var id in ids)
            {
                writer.WriteStartObject();
                writer.WriteString("id", id);
                WriteVault(writer, vault.Route);

                if (shared.Contains((vault.Route, id)))
                {
                    writer.WriteString("name", PathOf(listing));
                }

                if (item.Match!.Reason == AccessMatchReason.EmptyVariable)
                {
                    writer.WriteBoolean("has_value", false);
                }

                WriteExpired(writer, listing);
                writer.WriteString("why", "exact name");
                writer.WriteEndObject();
            }

            if (ids.Count == 0)
            {
                writer.WriteStartObject();
                WriteFound(writer, item, vault.Route);
                writer.WriteEndObject();
            }
        }

        writer.WriteEndArray();

        if (shared.Count > 0)
        {
            writer.WriteString("note", ToolText.SameKey);
        }
    }

    // The ids of the project key a search named; none for anything else, which goes by its item's.
    private static List<string> IdsOf(FoundItem item) =>
        item.Match?.Variable is { } variable ? [.. AccessIndex.KeysOf(item.Access.Entry.Listing).Where(key => key.Key == variable).Select(key => key.ToString())] : [];

    private static string PathOf(ListedEntry entry)
    {
        var group = EntryNameSanitizer.SanitizePath(entry.Name.GroupPath).Text;
        var title = EntryNameSanitizer.Sanitize(entry.Name.Title).Text;
        return group.Length == 0 ? title : $"{group}/{title}";
    }

    private void WriteFound(Utf8JsonWriter writer, FoundItem found, VaultRoute route)
    {
        var entry = found.Access.Entry;

        if (found.Access.IsTooLarge)
        {
            writer.WriteString("id", EntryHandle.For(entry.Listing.Name));
            WriteVault(writer, route);
            writer.WriteString("note", ToolText.TooLarge);
            return;
        }

        WriteItem(writer, entry.Listing, route);

        if (entry.Origin is { } origin)
        {
            writer.WriteString("site", DisplayTextSanitizer.Sanitize(origin.ToString()).Text);
        }

        if (entry.Username is { } username)
        {
            writer.WriteString("username", EntryNameSanitizer.Sanitize(username).Text);
        }

        if (found.Match is { Reason: not AccessMatchReason.Listed } match)
        {
            writer.WriteString("why", match.Why);
        }
    }

    private void WriteItem(Utf8JsonWriter writer, ListedEntry entry, VaultRoute route)
    {
        writer.WriteString("id", EntryHandle.For(entry.Name));
        WriteVault(writer, route);
        writer.WriteString("name", PathOf(entry));
        WriteNames(writer, "fields", entry.Fields);

        if (entry.WithoutValue.Count > 0)
        {
            WriteNames(writer, "without_value", entry.WithoutValue);
        }

        WriteExpired(writer, entry);
    }

    private static bool HasExpired(ListedEntry entry) => entry.Expires <= TimeProvider.System.GetUtcNow();

    // Said, not refused: an expired key can still be asked for, and may only need replacing.
    private static void WriteExpired(Utf8JsonWriter writer, ListedEntry entry)
    {
        if (HasExpired(entry))
        {
            writer.WriteBoolean("expired", true);
        }
    }

    private void WriteVault(Utf8JsonWriter writer, VaultRoute route)
    {
        if (vaults.Several && route.Vault is { } vault)
        {
            writer.WriteString("vault", vault.Name);
        }
    }

    /// <summary>The vaults that gave nothing, so that what is missing is never taken for what does not exist.</summary>
    private static void WriteUnanswered(Utf8JsonWriter writer, IReadOnlyList<VaultAnswer> answers)
    {
        if (answers.Where(answer => answer.Listing.Availability != VaultAvailability.Available).ToList() is not { Count: > 0 } silent)
        {
            return;
        }

        writer.WriteStartObject("not_searched");

        foreach (var answer in silent)
        {
            writer.WriteString(answer.Route.Vault?.Name ?? string.Empty, answer.State);
        }

        writer.WriteEndObject();
    }

    private static void WriteNames(Utf8JsonWriter writer, string property, IEnumerable<string> names)
    {
        writer.WriteStartArray(property);

        foreach (var name in names)
        {
            writer.WriteStringValue(EntryNameSanitizer.Sanitize(name).Text);
        }

        writer.WriteEndArray();
    }

    /// <summary>Whether an item has something its projects' keys don't already say.</summary>
    private static bool HasMoreThanKeys(ListedEntry entry) =>
        ProjectTag.ProjectsOf(entry.Tags).Count == 0 || entry.Fields.Any(field => !VaultNames.IsKey(field) || CredentialFields.All.Contains(field, StringComparer.Ordinal));

    /// <summary>Why nothing is shown when no vault answered, or when the agent left before several did; null when there is something to show.</summary>
    private CallToolResult? Unread(IReadOnlyList<VaultAnswer> answers, int read, CancellationToken cancellationToken) =>
        read == 0
            ? ToolResults.Refuse(vaults.Several && answers.Count > 0
                ? string.Join("\n", answers.Select(answer => ToolText.InVault(answer.Route.Vault!.Name, answer.Listing.Reason)))
                : answers[0].Listing.Reason)
        : vaults.WithholdPartialResults(answers, cancellationToken) ? ToolResults.Refuse(ToolText.LookupWithdrawn)
        : null;

    /// <summary>Whether a vault that gave nothing has its line, written here when no owner wrote it.</summary>
    private bool IsSettled(EntryNameListing listing, Func<AuditMethod, string, AuditRecord> denial) =>
        listing.Availability == VaultAvailability.Unrecorded ? Recorded(denial(AuditMethod.Failed, McpAudit.Unrecorded))
        : listing.Recorded || listing.Recording || Recorded(denial(listing.RefusalMethod, listing.AuditReason ?? listing.Reason));

    private bool Recorded(AuditRecord record) => McpAudit.Append(audit, record);

    /// <summary>Tells each vault's owner which of its items were shown, and returns the vaults that did not record it.</summary>
    private static async Task<List<VaultAnswer>> UnrecordedAsync(IReadOnlyList<VaultAnswer> answers, FoundPage page, CancellationToken cancellationToken)
    {
        async Task<bool> RecordsAsync(VaultAnswer answer)
        {
            List<string> handles = [.. page.Shown.Where(row => row.Vault.Route == answer.Route).Select(row => EntryHandle.For(row.Item.Access.Entry.Listing.Name)).Distinct(StringComparer.Ordinal)];

            return answer.Listing.Request is { } request && await answer.Route.Names.ShownAsync(request, handles, cancellationToken).ConfigureAwait(false);
        }

        List<VaultAnswer> sent = [.. answers.Where(answer => answer.Listing is { Availability: VaultAvailability.Available, Found.Count: > 0 })];
        var recorded = await Task.WhenAll(sent.Select(RecordsAsync)).ConfigureAwait(false);

        return [.. sent.Where((_, at) => !recorded[at])];
    }
}
