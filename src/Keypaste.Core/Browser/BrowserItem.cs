namespace Keypaste.Core.Browser;

/// <summary>An item a page's request for logins may match, as the vault holds it, with no password.</summary>
/// <param name="Name">Its group and title, with its UUID.</param>
/// <param name="Username">Its username as stored, placeholders unfilled.</param>
/// <param name="Url">Its URL.</param>
/// <param name="Expires">When it expires, or null when it does not.</param>
internal sealed record BrowserItem(EntryName Name, string Username, string Url, DateTimeOffset? Expires)
{
    /// <summary>Its custom fields holding more web addresses, as <see cref="LoginLookup.IsMoreAddressField"/> names them, by name and value.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Addresses { get; init; } = [];

    /// <summary>What its Email field holds, named so in any case, as stored.</summary>
    public IReadOnlyList<string> Emails { get; init; } = [];

    /// <summary>What KeePassXC's browser settings on the item or its groups keep it from.</summary>
    public BrowserNarrowing Narrowing { get; init; }

    /// <summary>The hosts KeePassXC's own access dialog was told to deny it to, from its <c>KeePassXC-Browser Settings</c>.</summary>
    public IReadOnlyList<string> DeniedHosts { get; init; } = [];

    /// <summary>Whether its switch lists it on any page of its registrable domain, from keypaste's custom data on it.</summary>
    public bool AnyPageOnDomain { get; init; }

    /// <summary>Whether it may have a one-time code, judged by which fields a code is read from hold anything, one typed as a one-time code included, so no code is worked out; false is certain.</summary>
    public bool MayHoldCode { get; init; }

    /// <summary>Whether it is a draft login a browser's sign-up kept, from keypaste's custom data on it.</summary>
    public bool IsDraft { get; init; }

    /// <summary>The item, never its username or addresses.</summary>
    /// <returns>The item's path.</returns>
    public override string ToString() => EntryName.Shown(Name);
}

/// <summary>Other KeePass apps' settings that keep an item out of a page's logins: KeePassXC's, as KeePassXC 2.8.0's <c>BrowserService</c> reads them, and Strongbox's.</summary>
[Flags]
internal enum BrowserNarrowing
{
    /// <summary>Nothing keeps it out.</summary>
    None = 0,

    /// <summary><c>BrowserHideEntry</c> on the item, or on a group above it.</summary>
    Hidden = 1,

    /// <summary><c>BrowserOnlyHttpAuth</c>: only for HTTP authentication, which keypaste refuses.</summary>
    OnlyHttpAuthentication = 2,

    /// <summary><c>BrowserRestrictKey</c> on a group above it: only for one KeePassXC connection, which a keypaste pairing never is.</summary>
    RestrictedToKey = 4,

    /// <summary><c>KPEX_DoNotSuggestForAutoFill</c> on the item: Strongbox suggests it for no AutoFill.</summary>
    NotSuggestedByStrongbox = 8,
}
