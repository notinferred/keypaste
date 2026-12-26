using System.Diagnostics.CodeAnalysis;
using Keypaste.Core.Agents;

namespace Keypaste.Core.Approval;

/// <summary>
/// Resolves an agent's entry argument to a name, and — separately — reads one field of it.
/// </summary>
/// <remarks>
/// <para>
/// This is the second seam, kept apart from listing. It is deliberately not
/// <c>IEntryNameSource</c>: fusing the listing path and the credential path into one "vault access"
/// abstraction would give the listing path the ability to return a secret, which is the single
/// change most likely to turn <c>list_entry_names</c> into an exfiltration tool.
/// </para>
/// <para>
/// <b>Resolving and reading are two calls, and the order matters.</b> Resolution yields an
/// <see cref="EntryName"/>, which structurally cannot carry a secret, so the caller can re-check
/// its exposure globs and check its settings <em>before</em> anything decrypts a field. A
/// single <c>TryRead(entryArgument, field)</c> would have to read the value before the human had
/// approved anything, which puts a secret in memory for requests that are about to be denied.
/// </para>
/// </remarks>
public interface ICredentialSource
{
    /// <summary>Finds what sentences mean in the open vault now.</summary>
    /// <param name="sentences">The sentences.</param>
    /// <param name="linked">What decides by them, or null.</param>
    /// <param name="failure">Why not.</param>
    /// <returns>Whether the vault could be read.</returns>
    bool TryLink(Agents.AccessSentences sentences, [NotNullWhen(true)] out Agents.LinkedAccess? linked, out CredentialFailure failure);

    /// <summary>An entry's UUID as hex, which a line names it by.</summary>
    /// <param name="name">The entry.</param>
    /// <returns>The UUID, or null when it cannot be read, so no row covers it and none is offered.</returns>
    string? ItemId(EntryName name) => null;

    /// <summary>An entry's kind, by <see cref="ItemKinds"/>' rule, which decides whether its protected fields are a card's or an identity's.</summary>
    /// <param name="name">The entry.</param>
    /// <returns>None when it has none, or cannot be read, so its fields stay custom fields.</returns>
    ItemKind Kind(EntryName name) => ItemKind.None;

    /// <summary>Whether one custom field of an entry is protected, read without its value, which decides whether a card's or an identity's kind makes it theirs.</summary>
    /// <param name="name">The entry.</param>
    /// <param name="field">The field's name.</param>
    /// <returns>False when it is not, or cannot be read, so the field stays a custom field.</returns>
    bool IsProtected(EntryName name, string field) => false;

    /// <summary>The type a custom field of an entry keeps, read without reading its value.</summary>
    /// <param name="name">The entry.</param>
    /// <param name="field">The custom field's name.</param>
    /// <returns>The stored type, or null when it keeps none or cannot be read, which counts as a Secret.</returns>
    FieldType? StoredType(EntryName name, string field) => null;

    /// <summary>Whether the person marked the project's key a custom field holds "not secret", and the field shows (<see cref="Projects.NotSecretKeys"/>).</summary>
    /// <param name="name">The entry.</param>
    /// <param name="field">The custom field's name.</param>
    /// <returns>False when it has no mark, no mark shows it, or it cannot be read.</returns>
    bool IsNotSecret(EntryName name, string field) => false;

    /// <summary>Whether a marked key a custom field holds waits for the person on this computer, which knew one of its values as a stricter type.</summary>
    /// <param name="rules">What this computer recorded.</param>
    /// <param name="name">The entry.</param>
    /// <param name="field">The custom field's name.</param>
    /// <returns>True when it waits, or cannot be read.</returns>
    bool MarkWaits(Agents.AgentRules rules, EntryName name, string field) => false;

    /// <summary>The strictest type among the fields of the same entry a field's value fills in, so an address built from a hidden value is decided as that value is.</summary>
    /// <param name="name">The entry.</param>
    /// <param name="field">The field as a request names it, or a custom field's name.</param>
    /// <returns>Null when it fills in none.</returns>
    FieldType? FilledType(EntryName name, string field) => null;

    /// <summary>The entry's own fields a field's value fills in, by the names a request gives them, each with its type.</summary>
    /// <param name="name">The entry.</param>
    /// <param name="field">The field as a request names it, or a custom field's name.</param>
    /// <returns>None when it fills in none, or can't be read, which the read after it then refuses.</returns>
    IReadOnlyList<(string Field, FieldType Type)> FilledFields(EntryName name, string field) => [];

    /// <summary>What a card says of an entry besides its name.</summary>
    /// <param name="name">The entry.</param>
    /// <returns>The facts; an entry that can't be read has none, so its card names the field.</returns>
    ItemFacts Facts(EntryName name) => ItemFacts.None;

    /// <summary>Whether what the person says of an agent can be kept, which a vault opened to read only can't.</summary>
    bool KeepsRules => true;

    /// <summary>The type that decides a custom field on a path no agent rule decides: never looser than this computer recorded for it.</summary>
    /// <param name="name">The entry.</param>
    /// <param name="field">The custom field's name.</param>
    /// <param name="type">Its type by its name, kind and stored type.</param>
    /// <returns>The stricter of it and the recorded type.</returns>
    FieldType EffectiveType(EntryName name, string field, FieldType type) => type;

    /// <summary>
    /// Where a field whose whole value is a reference leads, read from the saved file without reading the source's value out: the item and
    /// field whose type and rule then decide the request, or why it leads nowhere.
    /// </summary>
    /// <param name="name">The entry holding the field.</param>
    /// <param name="field">The field as a request names it.</param>
    /// <param name="source">The source, when the field holds a reference that reached one; otherwise null.</param>
    /// <param name="refusal">Why a reference the field holds leads nowhere keypaste releases, completing a sentence about the field; otherwise null.</param>
    /// <param name="failure">Why the vault could not be read, when this returns false.</param>
    /// <returns>False only when the vault could not be read, which refuses the request.</returns>
    bool TryFollow(EntryName name, string field, out ReferenceSource? source, out string? refusal, out CredentialFailure failure)
    {
        source = null;
        refusal = null;
        failure = CredentialFailure.None;
        return true;
    }

    /// <summary>The name of the entry with a UUID, for a row or a confirmation to show.</summary>
    /// <param name="item">The UUID as hex.</param>
    /// <returns>Its name, or null when no live entry has it.</returns>
    EntryName? ItemNamed(string item) => null;

    /// <summary>Finds which entry an agent's <c>entry</c> argument names.</summary>
    /// <param name="entryArgument">The argument exactly as it arrived, handle or path.</param>
    /// <param name="name">The entry it names, when exactly one entry does.</param>
    /// <param name="failure">Why not, when no single entry does.</param>
    /// <returns><see langword="true"/> when exactly one entry answers to the argument.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="entryArgument"/> is null.</exception>
    /// <remarks>
    /// An argument shaped like a handle (<see cref="EntryHandle.Classify"/>) is only ever tried as one, so an item titled
    /// like a handle is never reached by that title. An argument matching more than one entry is
    /// <see cref="CredentialFailure.Ambiguous"/>. A name read from a vault carries its
    /// UUID, so what follows reaches that entry and never another of its name.
    /// </remarks>
    bool TryResolve(
        string entryArgument,
        [NotNullWhen(true)] out EntryName? name,
        out CredentialFailure failure);

    /// <summary>Every item an agent's path names, by the rule <see cref="TryResolve"/> applies, for the person to pick one; a handle offers no pick.</summary>
    /// <param name="entryArgument">The argument exactly as it arrived, handle or path.</param>
    /// <param name="items">The items, each carrying its UUID, in the vault's order.</param>
    /// <param name="failure">Why none could be read.</param>
    /// <returns><see langword="true"/> when the vault could be read and the argument is a path.</returns>
    /// <remarks>Nothing here reads a field the agent asked for.</remarks>
    bool TryChoose(string entryArgument, out IReadOnlyList<EntryName> items, out CredentialFailure failure)
    {
        items = [];
        failure = CredentialFailure.Ambiguous;
        return false;
    }

    /// <summary>The items an ambiguous path names that an agent sees at all, so what it is told never shows that another is there.</summary>
    /// <param name="entryArgument">The argument <see cref="TryResolve"/> found ambiguous.</param>
    /// <param name="sight">What the agent's bridge exposes.</param>
    /// <returns>The items' names, each carrying its UUID; empty when the agent sees none or the argument is no path.</returns>
    IReadOnlyList<EntryName> Seen(string entryArgument, IAgentSight sight)
    {
        ArgumentNullException.ThrowIfNull(sight);

        return TryChoose(entryArgument, out var items, out _)
            ? [.. items.Select(item => item).Where(name => sight.Reach(name, Tags(name)) != ExposureReach.None)]
            : [];
    }

    /// <summary>Whether an entry holds something in a field, read without its value, so a request for one it lacks or left empty is refused before a person is asked.</summary>
    /// <param name="name">The entry, as <see cref="TryResolve"/> or <see cref="TryChoose"/> returned it.</param>
    /// <param name="field">The field as the request names it.</param>
    /// <param name="fields">The fields a listing names for the entry, when it lacks this one; otherwise empty.</param>
    /// <returns><see langword="false"/> only when the entry was read and lacks the field; a vault that can't be read is left for the read to refuse.</returns>
    bool Holds(EntryName name, string field, out IReadOnlyList<string> fields)
    {
        fields = [];
        return true;
    }

    /// <summary>Reads one field of one entry, with the entry's own placeholders filled in, or computes its current TOTP code.</summary>
    /// <param name="name">The entry, as returned by <see cref="TryResolve"/>, or one of <see cref="TryChoose"/>'s, which is read only while its UUID and its name still agree.</param>
    /// <param name="field">
    /// Which field, exactly as the tool schema spells it, or <see cref="CredentialFields.Totp"/> for the code, which is
    /// released with how long it stays current and never with its seed.
    /// </param>
    /// <param name="release">
    /// What the rules decided a release carries: the value; the current code computed from the field's setup key; or nothing, which is
    /// refused. A Reference is refused, since a request follows it to its source first.
    /// </param>
    /// <param name="value">The released field, when one could be read.</param>
    /// <param name="failure">Why not, when none could.</param>
    /// <param name="unfilled">
    /// On <see cref="CredentialFailure.Unfilled"/>, why the value cannot leave, naming the placeholder and
    /// never a value, such as <c>holds the KeePass placeholder {REF:…}, which keypaste does not fill in</c>;
    /// otherwise empty.
    /// </param>
    /// <returns><see langword="true"/> when the field was read and filled in, and is not empty.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> or <paramref name="field"/> is null.</exception>
    /// <remarks>
    /// Call this only after a human has approved the request, or after a setting they confirmed answers it.
    /// It is the only method in keypaste that turns an entry into a secret on the agent path.
    /// </remarks>
    bool TryRead(
        EntryName name,
        string field,
        ReleaseForm release,
        [NotNullWhen(true)] out ReleasedField? value,
        out CredentialFailure failure,
        out string unfilled);

    /// <summary>Reads one attachment of one entry as base64, for a release a person or a rule allowed.</summary>
    /// <param name="name">The entry, as <see cref="TryRead"/> takes it.</param>
    /// <param name="attachment">The attachment's name, exactly as the item holds it.</param>
    /// <param name="value">The attachment's bytes as base64 under <see cref="CredentialFields.Attachment"/>, when it could be read.</param>
    /// <param name="failure">Why not: <see cref="CredentialFailure.NoSuchField"/> when the item holds no attachment of that name.</param>
    /// <returns><see langword="true"/> when the attachment was read and is not empty.</returns>
    /// <remarks>Call this only where <see cref="TryRead"/> may be called.</remarks>
    bool TryReadAttachment(EntryName name, string attachment, [NotNullWhen(true)] out ReleasedField? value, out CredentialFailure failure)
    {
        value = null;
        failure = CredentialFailure.NoSuchField;
        return false;
    }

    /// <summary>The entry's own tags, which decide what a <c>tag:</c> exposure reaches.</summary>
    /// <param name="name">The entry, as returned by <see cref="TryResolve"/>.</param>
    /// <returns>Its tags, or none when they cannot be read, so a tag reaches nothing it cannot be shown to carry.</returns>
    IReadOnlyList<string> Tags(EntryName name);
}

/// <summary>What a card says of an entry besides its name, never a value.</summary>
/// <param name="Expires">When it expires or expired, or null for one with no such date.</param>
/// <param name="Secrets">The fields and files it holds that aren't shown, by the names a request gives them.</param>
/// <param name="Version">What tells whether it was saved again since.</param>
public sealed record ItemFacts(DateTimeOffset? Expires, IReadOnlyList<RequestSubject> Secrets, string Version)
{
    /// <summary>Those of an entry that can't be read.</summary>
    public static ItemFacts None { get; } = new(null, [], string.Empty);
}
