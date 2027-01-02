using Keypaste.Core;
using Keypaste.Mcp.Tools;

namespace Keypaste.Mcp;

/// <summary>
/// The questions a request answers from a vault's names before or after it asks: which keys are close to a mistyped one, which item holds a
/// key, and where the item under a handle is now. Each reads the names the vault's owner shows this agent and never a value.
/// </summary>
internal static class VaultNames
{
    /// <summary>The visible keys close to one its project's environment does not have, as ids; empty when it has it, or nothing is close.</summary>
    internal static async ValueTask<(IReadOnlyList<string> Near, Verdict? Refusal)> NearestAsync(
        this BridgeVaults vaults, VaultRoute route, EnvReference key, CancellationToken cancellationToken)
    {
        // A key find has just shown needs no second look.
        if (vaults.HasSeen(route, key))
        {
            return ([], null);
        }

        var (entries, _, refusal) = await ReadAsync(route, cancellationToken).ConfigureAwait(false);

        return entries is null ? ([], refusal) : (Near(key, entries), null);
    }

    /// <summary>What to tell an agent whose command could not run for want of a key: the closest names, or that the person can type one it sees without a value; null for any other, which reads the one refusal.</summary>
    internal static async ValueTask<string?> MissingAsync(
        VaultRoute route, IReadOnlyList<EnvReference> keys, CancellationToken cancellationToken)
    {
        if (keys.Count == 0 || (await ReadAsync(route, cancellationToken).ConfigureAwait(false)).Entries is not { } entries)
        {
            return null;
        }

        return keys.FirstOrDefault(key => Holders(key, entries).Count == 0) is not { } missing ? null
            : Near(missing, entries) is { Count: > 0 } near ? ToolText.Nearest(missing, near)
            : Shown(missing, entries) ? ToolText.NoValueYet(missing) : null;
    }

    /// <summary>The handle of the one item that holds each key, without a key the owner's names leave out, which it finds itself; or why the keys cannot be asked for together.</summary>
    internal static async ValueTask<(IReadOnlyDictionary<EnvReference, string> Handles, Verdict? Refusal)> HoldersAsync(
        VaultRoute route, IReadOnlyList<EnvReference> keys, CancellationToken cancellationToken)
    {
        Dictionary<EnvReference, string> handles = [];
        var (entries, areAll, refusal) = await ReadAsync(route, cancellationToken).ConfigureAwait(false);

        if (entries is null)
        {
            return (handles, refusal);
        }

        foreach (var key in keys)
        {
            var holders = Holders(key, entries);

            if (holders is [var only])
            {
                handles[key] = EntryHandle.For(only.Name);
                continue;
            }

            if (holders.Count == 0 && !areAll)
            {
                continue;
            }

            var problem = $"{key.Project}/{key.Profile} has no single value for {key.Key}, so the set could not be asked for";

            return (handles, Near(key, entries) is { Count: > 0 } near ? new Verdict(AuditMethod.InvalidRequest, problem, ToolText.Nearest(key, near))
                : Shown(key, entries) ? new Verdict(AuditMethod.InvalidRequest, problem, ToolText.AskAlone(key))
                : new Verdict(AuditMethod.OutOfScope, problem));
        }

        return (handles, null);
    }

    /// <summary>What the item under each handle is called now, so that a rename since the search never sends a request to another item. One the owner's names leave out is missing, for the owner to find.</summary>
    internal static async ValueTask<(IReadOnlyDictionary<string, EntryName> Names, Verdict? Refusal)> NamesAsync(
        VaultRoute route, IReadOnlyList<string> handles, CancellationToken cancellationToken)
    {
        var (entries, areAll, refusal) = await ReadAsync(route, cancellationToken).ConfigureAwait(false);
        Dictionary<string, EntryName> names = new(StringComparer.Ordinal);

        if (entries is null)
        {
            return (names, refusal);
        }

        foreach (var entry in entries.Where(entry => handles.Contains(EntryHandle.For(entry.Name), StringComparer.Ordinal)))
        {
            names[EntryHandle.For(entry.Name)] = entry.Name;
        }

        return names.Count == handles.Count || !areAll
            ? (names, null)
            : (names, new Verdict(AuditMethod.OutOfScope, "a handle names no item this agent can see through this bridge"));
    }

    /// <summary>The environments of one project an item belongs to.</summary>
    internal static IEnumerable<string> Environments(ListedEntry entry, string project) =>
        entry.Tags.Select(ProjectTag.Read)
            .Where(tag => tag.Kind == ProjectTagKind.Member && string.Equals(tag.Project, project, StringComparison.Ordinal))
            .Select(tag => tag.Environment)
            .OfType<string>()
            .Distinct(StringComparer.Ordinal);

    internal static bool IsKey(string field) => EnvConvention.IsValidKey(field, out _);

    private static List<ListedEntry> Holders(EnvReference key, IReadOnlyList<ListedEntry> entries) =>
        [.. entries.Where(entry => entry.Fields.Contains(key.Key, StringComparer.Ordinal) && Environments(entry, key.Project).Contains(key.Profile, StringComparer.Ordinal))];

    /// <summary>Whether the agent sees the key, with a value or without one.</summary>
    private static bool Shown(EnvReference key, IReadOnlyList<ListedEntry> entries) => KeysOf(key.Project, key.Profile, entries).Contains(key.Key, StringComparer.Ordinal);

    private static List<string> KeysOf(string project, string environment, IReadOnlyList<ListedEntry> entries) =>
        [.. entries.Where(entry => Environments(entry, project).Contains(environment, StringComparer.Ordinal)).SelectMany(entry => entry.Fields.Concat(entry.WithoutValue)).Where(IsKey)];

    private static IReadOnlyList<string> Near(EnvReference key, IReadOnlyList<ListedEntry> entries)
    {
        List<string> projects = [.. entries.SelectMany(entry => ProjectTag.ProjectsOf(entry.Tags)).Distinct(StringComparer.Ordinal)];

        if (projects.Contains(key.Project, StringComparer.Ordinal))
        {
            var keys = KeysOf(key.Project, key.Profile, entries);

            return keys.Contains(key.Key, StringComparer.Ordinal) ? [] : [.. NearNames.Of(key.Key, keys).Select(near => KpReferences.For(key.Project, key.Profile, near))];
        }

        // A project the agent named slightly wrong still says which key was meant.
        return
        [
            .. NearNames.Of(key.Project, projects)
                .SelectMany(project => NearNames.Of(key.Key, KeysOf(project, key.Profile, entries)).Select(near => KpReferences.For(project, key.Profile, near)))
                .Take(NearNames.Maximum),
        ];
    }

    private static async ValueTask<(IReadOnlyList<ListedEntry>? Entries, bool AreAll, Verdict? Refusal)> ReadAsync(VaultRoute route, CancellationToken cancellationToken)
    {
        var names = route.Names is ApproverEntryNameSource source ? source.Waiting() : route.Names;
        var listing = await names.ListAsync(cancellationToken, locates: true).ConfigureAwait(false);

        // An agent nobody connected is told no names and can still ask for what it names.
        if (listing.Availability == VaultAvailability.NotConnected)
        {
            return ([], false, null);
        }

        if (listing.Availability != VaultAvailability.Available)
        {
            return (null, false, listing.Availability == VaultAvailability.Unrecorded
                ? new Verdict(AuditMethod.Failed, McpAudit.Unrecorded, ToolText.AuditUnavailable, listing.Session)
                : new Verdict(listing.RefusalMethod, listing.AuditReason ?? listing.Reason, listing.Reason, listing.Session) { AppOwnsLine = listing.Recorded || listing.Recording });
        }

        return (listing.Names, listing.Complete, null);
    }
}
