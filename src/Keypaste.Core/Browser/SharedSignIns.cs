using System.Text.Json;

namespace Keypaste.Core.Browser;

/// <summary>
/// The sites that share one sign-in, as Apple's password-manager-resources records them, bundled with keypaste and never
/// fetched: a login saved for one is listed on the others it groups (THREATS.md T-70).
/// </summary>
/// <remarks>
/// <para>
/// <c>quirks/shared-credentials.json</c>, vendored verbatim beside the password rules at the commit
/// third_party/apple-password-rules/UPSTREAM.md names and pinned by its SHA-256 here, checked at first use, so no login is
/// listed on a site because of a file nobody reviewed.
/// </para>
/// <para>
/// A <c>shared</c> group joins its domains both ways. A <c>from</c> and <c>to</c> pair carries a login saved for a
/// <c>from</c> domain to the <c>to</c> domains only, as when a site moved. A domain covers itself and its subdomains, as an
/// item's own host does.
/// </para>
/// </remarks>
public static class SharedSignIns
{
    /// <summary>SHA-256 of the vendored file, lowercase hex. The only place this pin is written.</summary>
    internal const string Digest = "7c99259b3ab07df082e6f881455f34b8409d96e6146db428af8cbab221027c16";

    private const string _resource = "Keypaste.Core.shared-credentials.json";

    private static readonly Lazy<IReadOnlyList<Group>> _groups = new(Load, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>How many groups the file records, shared and one-way together.</summary>
    public static int Count => _groups.Value.Count;

    /// <summary>The library's domain under which a login saved for <paramref name="itemHost"/> is offered on <paramref name="pageHost"/>, or null when no group joins them.</summary>
    /// <param name="itemHost">The host of the item's website, lowercase.</param>
    /// <param name="pageHost">The page's host, lowercase.</param>
    /// <returns>The domain the page's host falls under in the group, which the list names; null for none.</returns>
    public static string? Joining(string itemHost, string pageHost)
    {
        ArgumentNullException.ThrowIfNull(itemHost);
        ArgumentNullException.ThrowIfNull(pageHost);

        foreach (var group in _groups.Value)
        {
            if (group.From.Any(domain => Covers(domain, itemHost)) && group.To.FirstOrDefault(domain => Covers(domain, pageHost)) is { } joined)
            {
                return joined;
            }
        }

        return null;
    }

    /// <summary>Whether a host is the domain or one of its subdomains.</summary>
    private static bool Covers(string domain, string host) =>
        host == domain || (host.Length > domain.Length && host.EndsWith(domain, StringComparison.Ordinal) && host[host.Length - domain.Length - 1] == '.');

    private static List<Group> Load()
    {
        using var stream = typeof(SharedSignIns).Assembly.GetManifestResourceStream(_resource)
            ?? throw new InvalidOperationException($"{_resource} is not embedded in Keypaste.Core");
        using var held = new MemoryStream();
        stream.CopyTo(held);

        var bytes = held.ToArray();
        var actual = Convert.ToHexStringLower(SHA256.HashData(bytes));

        if (!string.Equals(actual, Digest, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"the bundled shared sign-ins are not the pinned file: expected {Digest}, found {actual}");
        }

        using var document = JsonDocument.Parse(bytes);
        List<Group> groups = [];

        foreach (var entry in document.RootElement.EnumerateArray())
        {
            if (Domains(entry, "shared") is { Count: > 1 } shared)
            {
                groups.Add(new Group(shared, shared));
            }
            else if (Domains(entry, "from") is { Count: > 0 } from && Domains(entry, "to") is { Count: > 0 } to)
            {
                groups.Add(new Group(from, to));
            }
        }

        return groups;
    }

    private static List<string>? Domains(JsonElement entry, string name) =>
        entry.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
            ? [.. list.EnumerateArray().Where(domain => domain.ValueKind == JsonValueKind.String).Select(domain => domain.GetString()!.Trim().TrimEnd('.').ToLowerInvariant()).Where(domain => domain.Length > 0)]
            : null;

    /// <summary>One group: a login saved under a <paramref name="From"/> domain is offered on the <paramref name="To"/> domains.</summary>
    private sealed record Group(IReadOnlyList<string> From, IReadOnlyList<string> To);
}
