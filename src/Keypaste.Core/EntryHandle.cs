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

    /// <summary>An <see cref="EntryHandle"/>, which resolves to exactly one entry, to none, or, for one made from a name two entries share, is refused.</summary>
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
/// a folder and a title have two. A <see cref="Prefix"/> handle, made from the name by an earlier
/// version and still wherever the UUID is not known, keeps working, and is refused where the name is
/// no longer one item's.
/// </para>
/// <para>
/// <b>The NUL separator is the whole point of a name's digest.</b> <see cref="VaultEntry.Path"/> is
/// <c>GroupPath + "/" + Title</c> with no escaping, so an entry titled <c>b/c</c> in group <c>a</c>
/// and an entry titled <c>c</c> in group <c>a/b</c> have the same path and are genuinely
/// indistinguishable by it. Hashing the two parts with a separator that cannot occur in either
/// gives them different handles, so each remains uniquely addressable. Addressing by path stays
/// available and stays ambiguous — a colliding path is refused rather than guessed at (SECURITY.md law
/// 7).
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
    /// The version marker of a handle made from a name. Every handle starts with a marker, so a change
    /// to how handles are derived is unambiguous rather than silently wrong.
    /// </summary>
    public const string Prefix = "k1_";

    /// <summary>The version marker of a handle made from an item's UUID.</summary>
    public const string ItemPrefix = "k2_";

    /// <summary>The number of hex characters after the version marker.</summary>
    public const int DigestLength = 16;

    /// <summary>The exact length of a handle.</summary>
    public const int Length = 3 + DigestLength;

    /// <summary>The handle an entry is given to an agent under.</summary>
    /// <param name="name">The real, unsanitized name.</param>
    /// <returns>Its item's handle, such as <c>k2_9f3a1c02b7d54e60</c>, or its name's when the name carries neither a UUID nor a handle.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is null.</exception>
    public static string For(EntryName name) => OfItem(name) ?? OfName(name);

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
    internal static string OfUuid(string uuid) => ItemPrefix + Digest(Encoding.UTF8.GetBytes(InvariantUpper.Of(uuid)));

    /// <summary>The handle made from a name alone, as every handle was before items had their own.</summary>
    /// <param name="name">The real, unsanitized name.</param>
    /// <returns>A handle such as <c>k1_9f3a1c02b7d54e60</c>, the same for every item of that folder and title.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is null.</exception>
    public static string OfName(EntryName name)
    {
        ArgumentNullException.ThrowIfNull(name);

        var groupBytes = Encoding.UTF8.GetByteCount(name.GroupPath);
        var titleBytes = Encoding.UTF8.GetByteCount(name.Title);

        var buffer = new byte[groupBytes + 1 + titleBytes];
        Encoding.UTF8.GetBytes(name.GroupPath, buffer);
        buffer[groupBytes] = 0;
        Encoding.UTF8.GetBytes(name.Title, buffer.AsSpan(groupBytes + 1));

        return Prefix + Digest(buffer);
    }

    /// <summary>Whether a handle answers to an entry, compared as its version was made.</summary>
    /// <param name="handle">The handle as an agent gave it.</param>
    /// <param name="name">The entry.</param>
    /// <returns><see langword="true"/> for the item's own handle, or for its name's, which another item of that name answers to as well.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="handle"/> or <paramref name="name"/> is null.</exception>
    public static bool Names(string handle, EntryName name)
    {
        ArgumentNullException.ThrowIfNull(handle);

        return string.Equals(handle.StartsWith(Prefix, StringComparison.Ordinal) ? OfName(name) : For(name), handle, StringComparison.Ordinal);
    }

    private static string Digest(ReadOnlySpan<byte> identity)
    {
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(identity, digest);

        return Convert.ToHexStringLower(digest[..(DigestLength / 2)]);
    }

    /// <summary>Which form an agent used to name an entry.</summary>
    /// <param name="entry">The <c>entry</c> argument exactly as it arrived.</param>
    /// <returns>The form it takes. Says nothing about whether it resolves to anything.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="entry"/> is null.</exception>
    /// <remarks>
    /// A vault entry could in principle be titled <c>k2_0123456789abcdef</c>, which would classify
    /// as a handle. Resolution therefore tries handles first and falls back to an exact path match,
    /// so such an entry stays reachable.
    /// </remarks>
    public static EntryAddressKind Classify(string entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (LooksLikeHandle(entry))
        {
            return EntryAddressKind.Handle;
        }

        return entry.Length == 0 ? EntryAddressKind.Invalid : EntryAddressKind.Path;
    }

    /// <summary>Whether a string is shaped like a handle.</summary>
    /// <param name="value">The argument an agent supplied.</param>
    /// <returns>
    /// <see langword="true"/> if it has either version's marker, the right length and the right alphabet. This says nothing
    /// about whether any entry actually has that handle.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is null.</exception>
    public static bool LooksLikeHandle(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        if (value.Length != Length || !(value.StartsWith(Prefix, StringComparison.Ordinal) || value.StartsWith(ItemPrefix, StringComparison.Ordinal)))
        {
            return false;
        }

        for (var i = Prefix.Length; i < value.Length; i++)
        {
            var c = value[i];
            if (!char.IsAsciiDigit(c) && c is < 'a' or > 'f')
            {
                return false;
            }
        }

        return true;
    }
}
