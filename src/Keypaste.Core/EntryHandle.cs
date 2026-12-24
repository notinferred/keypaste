namespace Keypaste.Core;

/// <summary>How an agent chose to name an entry.</summary>
/// <remarks>
/// Recorded on every audit line, because "was this request even addressable?" is a question a
/// reader should be able to answer at a glance, and because the two forms have different safety
/// properties: a handle is unambiguous, a path may not be.
/// </remarks>
public enum EntryAddressKind
{
    /// <summary>Not a usable address at all.</summary>
    Invalid = 0,

    /// <summary>An <see cref="EntryHandle"/>, which resolves to exactly one entry or to none.</summary>
    Handle = 1,

    /// <summary>
    /// A slash-separated entry path. Convenient for a human typing a name, and ambiguous
    /// whenever a title contains a slash — an ambiguous one is refused rather than guessed at.
    /// </summary>
    Path = 2,
}

/// <summary>
/// A stable, injection-proof way for an agent to name an entry back to keypaste.
/// </summary>
/// <remarks>
/// <para>
/// The listing an agent sees is <em>sanitized</em> (<see cref="EntryNameSanitizer"/>), and
/// sanitizing is lossy, so the displayed title cannot be used to address the entry it came from. A
/// handle solves that: it is a digest, contains no attacker-controlled bytes, and is therefore safe
/// to echo anywhere.
/// </para>
/// <para>
/// <b>It is made from the item's UUID.</b> So it survives a rename and a move, and two items sharing
/// a folder and a title have two. One an earlier version made from the name alone
/// (<see cref="IsFromEarlierVersion"/>) names no item and is refused.
/// </para>
/// <para>
/// <b>An argument shaped like a handle is only ever a handle.</b> A path is text anyone who can edit
/// the vault chooses, so an item titled like a handle is reached by its own handle and never by that
/// title, and no title can take the place of a handle that names nothing any more.
/// </para>
/// <para>
/// <b>What a handle is not.</b> It is not a secret, and knowing one is not evidence of
/// authorization. It is a stable address and nothing more; every request that carries one is still
/// subject to the same approval. It is also not a privacy measure — it happens to be a hash, but
/// the reason is addressability, and law 5 is satisfied by the audit log never leaving the
/// machine rather than by anything here.
/// </para>
/// </remarks>
public static class EntryHandle
{
    /// <summary>
    /// The version marker. Every handle starts with one, so a change to how handles are derived is
    /// unambiguous rather than silently wrong.
    /// </summary>
    public const string Prefix = "k2_";

    private const string _earlierPrefix = "k1_";

    /// <summary>The number of hex characters after the version marker.</summary>
    public const int DigestLength = 16;

    /// <summary>The exact length of a handle.</summary>
    public const int Length = 3 + DigestLength;

    /// <summary>The handle an entry is given to an agent under.</summary>
    /// <param name="name">The name, carrying its item's identity.</param>
    /// <returns>Its item's handle, such as <c>k2_9f3a1c02b7d54e60</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> carries neither a UUID nor a handle.</exception>
    public static string For(EntryName name) =>
        OfItem(name) ?? throw new ArgumentException("the name carries no item's identity, so it has no handle", nameof(name));

    /// <summary>The handle of the item a name carries the identity of, or null when it carries none.</summary>
    /// <param name="name">The name.</param>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is null.</exception>
    internal static string? OfItem(EntryName name)
    {
        ArgumentNullException.ThrowIfNull(name);

        return name.Handle ?? (name.Uuid is { } uuid ? OfUuid(uuid) : null);
    }

    /// <summary>The handle of the item with a UUID.</summary>
    /// <param name="uuid">The UUID as hex.</param>
    internal static string OfUuid(string uuid)
    {
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(Encoding.UTF8.GetBytes(InvariantUpper.Of(uuid)), digest);

        return Prefix + Convert.ToHexStringLower(digest[..(DigestLength / 2)]);
    }

    /// <summary>Which form an agent used to name an entry.</summary>
    /// <param name="entry">The <c>entry</c> argument exactly as it arrived.</param>
    /// <returns>The form it takes. Says nothing about whether it resolves to anything.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="entry"/> is null.</exception>
    /// <remarks>
    /// An earlier version's handle is one here too, so it is refused as a handle and never read as the
    /// path of an item titled like it.
    /// </remarks>
    public static EntryAddressKind Classify(string entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (LooksLikeHandle(entry) || IsFromEarlierVersion(entry))
        {
            return EntryAddressKind.Handle;
        }

        return entry.Length == 0 ? EntryAddressKind.Invalid : EntryAddressKind.Path;
    }

    /// <summary>Whether a string is shaped like a handle.</summary>
    /// <param name="value">The argument an agent supplied.</param>
    /// <returns>
    /// <see langword="true"/> if it has the version marker, the right length and the right alphabet. This says nothing
    /// about whether any entry actually has that handle.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is null.</exception>
    public static bool LooksLikeHandle(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        return HasShape(value, Prefix);
    }

    /// <summary>Whether a string is shaped like a handle an earlier version made from an item's name, which no longer names an item.</summary>
    /// <param name="value">The argument an agent supplied.</param>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is null.</exception>
    public static bool IsFromEarlierVersion(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        return HasShape(value, _earlierPrefix);
    }

    private static bool HasShape(string value, string prefix) =>
        value.Length == Length
        && value.StartsWith(prefix, StringComparison.Ordinal)
        && value.AsSpan(prefix.Length).IndexOfAnyExcept("0123456789abcdef") < 0;
}
