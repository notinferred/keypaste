using Keypaste.Core.Ownership;
using Keypaste.Local;
using Keypaste.Mcp.Tools;
using Keypaste.Messages.Ipc;

namespace Keypaste.Mcp;

/// <summary>One vault as the bridge reaches it: the vault, the link to its owner and what lists and searches it.</summary>
/// <param name="Vault">The vault, or null for the one route a bridge started without a vault has, whose every call is refused as naming none.</param>
/// <param name="Connection">The link to the vault's owner, which forwards each request to that owner alone.</param>
/// <param name="Names">What lists and searches the vault.</param>
internal sealed record VaultRoute(BridgeVault? Vault, ApproverConnection Connection, IEntryNameSource Names)
{
    /// <summary>The vault's identity key for an audit line, or null without a vault.</summary>
    internal string? Key => Vault?.Key;
}

/// <summary>One vault's answer to a search or listing that asked every vault it names.</summary>
/// <param name="Route">The vault asked.</param>
/// <param name="Listing">What it answered.</param>
internal sealed record VaultAnswer(VaultRoute Route, EntryNameListing Listing)
{
    /// <summary>The word a result gives this vault's state: <c>open</c> when it answered, otherwise why it did not.</summary>
    internal string State => Listing.Availability switch
    {
        VaultAvailability.Available => "open",
        VaultAvailability.Locked => "locked",
        VaultAvailability.Busy => "busy",
        VaultAvailability.Changed => "changed",
        VaultAvailability.Unrecorded => "not recorded",
        VaultAvailability.NoSession => "not reached",
        VaultAvailability.NotConnected => "not connected",
        _ => "not answering",
    };
}

/// <summary>Where a request goes, or why it goes nowhere.</summary>
/// <param name="Route">The vault the request goes to, or null when it is refused.</param>
/// <param name="Method">How a refusal is recorded.</param>
/// <param name="Reason">keypaste's sentence for the log.</param>
/// <param name="Refusal">What the agent is told.</param>
internal readonly record struct Routing(VaultRoute? Route, AuditMethod Method = AuditMethod.InvalidRequest, string Reason = "", string? Refusal = null);

/// <summary>
/// The vaults a bridge serves, each through its own owner's pipe, and which one a request goes to.
/// </summary>
/// <remarks>
/// <para>
/// Each vault's own owner decides each request for it, under that vault's rules and prompts, so a locked vault answers
/// as locked without holding up another. A request naming its vault goes there and only there, and one naming a vault
/// this bridge does not serve is refused before any owner hears of it (THREATS.md T-4).
/// </para>
/// <para>
/// A request that names no vault goes to the one vault holding the item it names: the one the bridge's own searches
/// and listings showed it in, or, when they showed it nowhere, the one a listing of every vault finds it in. An item
/// more than one vault could hold is refused rather than guessed at, as a path more than one item has is.
/// </para>
/// </remarks>
internal sealed class BridgeVaults : IAsyncDisposable
{
    private readonly Lock _seenLock = new();
    private readonly Dictionary<string, HashSet<VaultRoute>> _seen = new(StringComparer.Ordinal);
    private readonly HashSet<(VaultRoute Route, EnvReference Key)> _seenKeys = [];

    /// <param name="routes">At least one route: one per vault, or the one with no vault.</param>
    /// <param name="inputEnded">Cancelled once the client has closed the bridge's standard input.</param>
    internal BridgeVaults(IReadOnlyList<VaultRoute> routes, CancellationToken inputEnded = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(routes.Count);

        Routes = routes;
        InputEnded = inputEnded;
    }

    /// <summary>Every route, in the order the vaults were named.</summary>
    internal IReadOnlyList<VaultRoute> Routes { get; }

    /// <summary>Whether the bridge serves more than one vault, so that results and refusals name each one's.</summary>
    internal bool Several => Routes.Count > 1;

    /// <summary>Cancelled once the client has closed the bridge's standard input, which withdraws every exchange still in flight.</summary>
    internal CancellationToken InputEnded { get; }

    /// <summary>The vault key of a line about a call no vault was chosen for: the one vault's, or null for several.</summary>
    internal string? SoleKey => Several ? null : Routes[0].Key;

    /// <summary>A route to each vault <paramref name="options"/> names, or the one with no vault when it names none.</summary>
    /// <param name="options">The bridge's options.</param>
    /// <param name="inputEnded">Cancelled once the client has closed the bridge's standard input.</param>
    /// <param name="closedApp">Starts the app installed with the bridge when keypaste is closed, or null to start nothing.</param>
    /// <param name="identity">Who the client says it is, read on each attach for the owners' display alone (THREATS.md T-3), or null to say nothing.</param>
    /// <param name="asker">Reads who holds the other end of this bridge's input, or null to name nobody.</param>
    internal static BridgeVaults Connect(ServerOptions options, CancellationToken inputEnded, ClosedApp? closedApp = null, Func<AttachClient?>? identity = null, Func<InputPeer?>? asker = null)
    {
        ArgumentNullException.ThrowIfNull(options);

#pragma warning disable CA2000 // Each connection goes into its route, and DisposeAsync disposes every route's.
        VaultRoute Route(BridgeVault? vault)
        {
            var connection = new ApproverConnection(vault?.PipeName, vault?.Path ?? string.Empty) { InputEnded = inputEnded, LockedAppName = vault?.LockedAppName, Home = vault is null ? null : options.Home, ClosedApp = closedApp, Identity = identity, Asker = asker, Exposure = options.Exposure.Globs };
            return new VaultRoute(vault, connection, new ApproverEntryNameSource(connection, options, vault));
        }
#pragma warning restore CA2000

        return new BridgeVaults(options.Vaults.Count == 0 ? [Route(null)] : [.. options.Vaults.Select(Route)], inputEnded);
    }

    /// <summary>The routes a search or listing naming <paramref name="vault"/> reaches: that vault's, or every one when it names none.</summary>
    /// <returns>Null with <paramref name="refusal"/> when it names a vault this bridge does not serve.</returns>
    internal IReadOnlyList<VaultRoute>? Reached(string? vault, out Routing refusal)
    {
        refusal = default;

        if (string.IsNullOrEmpty(vault))
        {
            return Routes;
        }

        if (Named(vault) is { } route)
        {
            return [route];
        }

        refusal = NotServed();
        return null;
    }

    /// <summary>Asks each of <paramref name="routes"/> at once, so a vault that is slow or locked holds up no other's answer that came.</summary>
    /// <param name="routes">The vaults to ask.</param>
    /// <param name="ask">The listing or search, asked of one vault's names.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <param name="waits">Whether vaults locked in the app wait on their unlock screens, and vaults another program saved wait for their reload, where no vault can answer; a lookup to route a request waits for none.</param>
    /// <returns>Each vault's answer, in the order of <paramref name="routes"/>; one whose source threw is answered as failed, and still recorded as asked.</returns>
    internal async Task<IReadOnlyList<VaultAnswer>> EachAsync(
        IReadOnlyList<VaultRoute> routes,
        Func<VaultRoute, IEntryNameSource, ValueTask<EntryNameListing>> ask,
        CancellationToken cancellationToken,
        bool waits = true)
    {
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(ask);

        IEntryNameSource Waiting(VaultRoute route) => route.Names is ApproverEntryNameSource source ? source.Waiting() : route.Names;

        // One vault waits on its locked app's unlock screen, or for its reload, as any request does.
        if (waits && routes.Count == 1)
        {
            return [await OneAsync(routes[0], Waiting(routes[0]), ask).ConfigureAwait(false)];
        }

        var answers = await Task.WhenAll(routes.Select(route => OneAsync(route, route.Names, ask))).ConfigureAwait(false);
        // Discovery can read names from an open vault, but it must never create a wait on a locked one.
        if (!waits)
        {
            return answers;
        }

        var waitable = answers.Where(answer => answer.Listing.LockedInApp || answer.Listing.Availability == VaultAvailability.Changed).ToList();
        if (waitable.Count == 0)
        {
            return answers;
        }

        // A vault that answered is not held up by one locked in the app, which only learns that the agent asked.
        if (answers.Any(answer => answer.Listing.Availability == VaultAvailability.Available))
        {
            return await LockedApp.TellAsync(answers, cancellationToken, InputEnded).ConfigureAwait(false);
        }

        // No vault could answer, so those locked in the app wait on their unlock screens and those another program saved for their reload.
        var again = await Task.WhenAll(waitable.Select(answer => OneAsync(answer.Route, Waiting(answer.Route), ask))).ConfigureAwait(false);
        return [.. answers.Select(answer => again.FirstOrDefault(waited => waited.Route == answer.Route) ?? answer)];
    }

    private static async Task<VaultAnswer> OneAsync(VaultRoute route, IEntryNameSource names, Func<VaultRoute, IEntryNameSource, ValueTask<EntryNameListing>> ask)
    {
        try
        {
            return new VaultAnswer(route, await ask(route, names).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            return new VaultAnswer(route, new EntryNameListing(VaultAvailability.Cancelled, [], ToolText.Cancelled, true));
        }
        catch (Exception)
        {
            // Anything a source throws is still a call that was attempted, and is recorded as one.
            return new VaultAnswer(route, new EntryNameListing(VaultAvailability.Failed, [], ToolText.ApproverFailed, true));
        }
    }

    /// <summary>Check after recording each vault's answer, before sharing or remembering names from either lookup round.</summary>
    internal bool WithholdPartialResults(IReadOnlyList<VaultAnswer> answers, CancellationToken cancellationToken) =>
        answers.Count > 1 && (cancellationToken.IsCancellationRequested || InputEnded.IsCancellationRequested);

    /// <summary>Notes the items and projects a search or listing showed in a vault, so a request naming one of them finds its vault.</summary>
    internal void Saw(VaultRoute route, IEnumerable<EntryName> items, IEnumerable<string> projects)
    {
        ArgumentNullException.ThrowIfNull(route);

        lock (_seenLock)
        {
            foreach (var key in items.SelectMany(Keys).Concat(projects.Select(ProjectKey)))
            {
                if (!_seen.TryGetValue(key, out var routes))
                {
                    _seen[key] = routes = [];
                }

                routes.Add(route);
            }
        }
    }

    /// <summary>Remembers the keys a search showed, so a request for one is not taken for a mistyped name.</summary>
    /// <param name="route">The vault that holds them.</param>
    /// <param name="keys">The keys.</param>
    internal void SawKeys(VaultRoute route, IEnumerable<EnvReference> keys)
    {
        lock (_seenLock)
        {
            _seenKeys.UnionWith(keys.Select(key => (route, key)));
        }
    }

    /// <summary>Whether a search has shown this key of this vault.</summary>
    /// <param name="route">The vault.</param>
    /// <param name="key">The key.</param>
    /// <returns><see langword="true"/> if it has.</returns>
    internal bool HasSeen(VaultRoute route, EnvReference key)
    {
        lock (_seenLock)
        {
            return _seenKeys.Contains((route, key));
        }
    }

    /// <summary>The vault a request goes to.</summary>
    /// <param name="vault">The vault the agent named, or null.</param>
    /// <param name="entries">Each item the request names, by handle or path.</param>
    /// <param name="projects">Each project the request names.</param>
    /// <param name="isForNew">Whether it may name something no vault holds yet, which only its vault's name places.</param>
    /// <param name="cancellationToken">Cancelled when the call is no longer wanted.</param>
    internal async ValueTask<Routing> RouteAsync(
        string? vault,
        IReadOnlyList<string> entries,
        IReadOnlyList<string> projects,
        bool isForNew,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrEmpty(vault))
        {
            return Named(vault) is { } route ? new Routing(route) : NotServed();
        }

        if (!Several)
        {
            return new Routing(Routes[0]);
        }

        List<string> keys = [.. entries.Where(entry => entry.Length > 0), .. projects.Where(project => project.Length > 0).Select(ProjectKey)];

        if (keys.Count == 0)
        {
            return Ambiguous(Routes);
        }

        var holding = Holding(keys);
        List<VaultRoute> unread = [];
        var isAnyShort = false;

        if (holding.Count == 0)
        {
            (unread, isAnyShort) = await LookAsync(cancellationToken).ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested || InputEnded.IsCancellationRequested)
            {
                return new Routing(null, AuditMethod.Cancelled, "the agent withdrew the request", ToolText.Cancelled);
            }

            holding = Holding(keys);
        }

        if (holding.Count == 1)
        {
            return new Routing(holding[0]);
        }

        if (holding.Count > 1)
        {
            return Ambiguous(holding);
        }

        // Only a vault that could not be read whole may hold it, and its owner's answer says why it cannot be asked; with none
        // read, the first vault's does. Of several that read and left names out, the agent says which, since only an owner knows.
        if (unread.Count == 1 || (unread.Count == Routes.Count && !isAnyShort))
        {
            return new Routing(unread[0]);
        }

        return unread.Count > 1 ? Ambiguous(unread)
            : isForNew ? Ambiguous(Routes)
            : new Routing(null, AuditMethod.OutOfScope, "no vault this bridge serves holds the item within what it can see");
    }

    /// <summary>Tells each vault's app that this bridge is loaded, now and again as the app opens or unlocks, until the client goes.</summary>
    /// <param name="every">How long between two tries.</param>
    internal async Task AnnounceAsync(TimeSpan every)
    {
        try
        {
            while (!InputEnded.IsCancellationRequested)
            {
                foreach (var route in Routes)
                {
                    await route.Connection.AnnounceAsync(InputEnded).ConfigureAwait(false);
                }

                await Task.Delay(every, InputEnded).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException or UnauthorizedAccessException)
        {
            // It only tells the person more, so a failure costs no request.
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        foreach (var route in Routes)
        {
            await route.Connection.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Lists every vault, noting what each showed, and returns those that could not be read whole, and whether any is open and left names out, as one the agent isn't connected in does.</summary>
    private async Task<(List<VaultRoute> Unread, bool IsAnyShort)> LookAsync(CancellationToken cancellationToken)
    {
        var listings = await EachAsync(Routes, (_, names) => names.ListAsync(cancellationToken, locates: true), cancellationToken, waits: false).ConfigureAwait(false);

        foreach (var (route, listing) in listings.Where(each => each.Listing.Availability == VaultAvailability.Available))
        {
            Saw(
                route,
                listing.Names.Select(listed => listed.Name),
                listing.Names.SelectMany(listed => new IndexedEntry(listed, ItemKind.None, null, null).Projects));
        }

        return (
            [.. listings.Where(each => each.Listing is not { Availability: VaultAvailability.Available, Complete: true }).Select(each => each.Route)],
            listings.Any(each => each.Listing is { Availability: VaultAvailability.Available, Complete: false } or { Availability: VaultAvailability.NotConnected }));
    }

    /// <summary>The routes every key was seen in.</summary>
    private List<VaultRoute> Holding(List<string> keys)
    {
        lock (_seenLock)
        {
            return [.. Routes.Where(route => keys.All(key => _seen.TryGetValue(key, out var routes) && routes.Contains(route)))];
        }
    }

    private VaultRoute? Named(string vault) =>
        Routes.FirstOrDefault(route => string.Equals(route.Vault?.Name, vault, StringComparison.OrdinalIgnoreCase));

    private Routing NotServed() => new(
        null,
        AuditMethod.OutOfScope,
        "the request named a vault this bridge does not serve",
        ToolText.VaultNotServed(Routes.Select(route => route.Vault?.Name).OfType<string>()));

    private static Routing Ambiguous(IEnumerable<VaultRoute> routes) => new(
        null,
        AuditMethod.InvalidRequest,
        "more than one vault this bridge serves could hold the item",
        ToolText.VaultAmbiguous(routes.Select(route => route.Vault?.Name).OfType<string>()));

    /// <summary>How a request may name an item: by its handle, or by its path unless that is shaped like a handle and could pose as another item's.</summary>
    private static IEnumerable<string> Keys(EntryName name) =>
        PathOf(name) is var path && EntryHandle.Classify(path) == EntryAddressKind.Path ? [EntryHandle.For(name), path] : [EntryHandle.For(name)];

    /// <summary>An item's path as a request gives it: its group and title, or its title alone in the root group.</summary>
    internal static string PathOf(EntryName name) => name.GroupPath.Length == 0 ? name.Title : $"{name.GroupPath}/{name.Title}";

    private static string ProjectKey(string project) => "\0project\0" + project;
}
