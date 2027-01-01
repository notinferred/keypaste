using System.Diagnostics.CodeAnalysis;
using Keypaste.Core.Agents;
using Keypaste.Core.Editing;
using Keypaste.Core.Home;
using Keypaste.Core.Totp;
using Keypaste.Messages.Requests;

namespace Keypaste.Core.Approval;

/// <summary>
/// Reads one field out of an unlocked vault, and refuses everything it cannot do unambiguously.
/// </summary>
/// <remarks>
/// <para>
/// The vault arrives through a delegate rather than as a constructor argument because the approver
/// auto-locks on idle: the session disposes its <see cref="Vault"/> and returns
/// <see langword="null"/> here until the human unlocks again, which turns an expired session into
/// <see cref="CredentialFailure.VaultLocked"/> rather than into a disposed-object exception.
/// </para>
/// <para>
/// Every read is of the vault as its file holds it (<see cref="Vault.ReadSavedRequest"/>), so an edit not yet
/// saved and a file somebody else has written are refused rather than answered from memory.
/// </para>
/// <para>
/// Every failure path returns <see langword="false"/>. Nothing here throws for a request it cannot
/// satisfy, and nothing here guesses (docs/security-model.md law 7).
/// </para>
/// </remarks>
/// <param name="unlockedVault">
/// The vault currently unlocked in this process, or <see langword="null"/> when none is.
/// </param>
/// <param name="clock">What a TOTP code is computed for; null is the system clock.</param>
/// <param name="identity">The vault as its agent rules name it; without it, sentences kept for a vault hold here as for one that may be a copy.</param>
public sealed class VaultCredentialSource(Func<Vault?> unlockedVault, TimeProvider? clock = null, VaultIdentity? identity = null) : ICredentialSource
{
    private readonly Func<Vault?> _unlockedVault =
        unlockedVault ?? throw new ArgumentNullException(nameof(unlockedVault));

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <inheritdoc/>
    /// <remarks>Null when no vault is unlocked, no single entry has that name, or the vault cannot be read.</remarks>
    public string? ItemId(EntryName name)
    {
        ArgumentNullException.ThrowIfNull(name);

        try
        {
            return _unlockedVault()?.EntryUuid(name);
        }
        catch (Exception failure) when (failure is VaultException or ObjectDisposedException)
        {
            return null;
        }
    }

    /// <inheritdoc/>
    public EntryName? ItemNamed(string item)
    {
        ArgumentNullException.ThrowIfNull(item);

        try
        {
            return _unlockedVault()?.EntryNameOf(item);
        }
        catch (Exception failure) when (failure is VaultException or ObjectDisposedException)
        {
            return null;
        }
    }

    /// <inheritdoc/>
    public bool TryLink(AccessSentences sentences, [NotNullWhen(true)] out LinkedAccess? linked, out CredentialFailure failure)
    {
        ArgumentNullException.ThrowIfNull(sentences);

        linked = null;

        try
        {
            if (_unlockedVault() is not { } vault)
            {
                failure = CredentialFailure.VaultLocked;
                return false;
            }

            linked = LinkedAccess.Read(vault, identity ?? VaultIdentity.Of(Path.GetDirectoryName(vault.Path) ?? vault.Path, vault.Path), sentences);
            failure = CredentialFailure.None;
            return true;
        }
        catch (Exception problem) when (problem is VaultException or ObjectDisposedException or ArgumentException)
        {
            failure = problem is ObjectDisposedException ? CredentialFailure.VaultLocked : CredentialFailure.Failed;
            return false;
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Read from the open vault: a field is
    /// released only after a read of the saved file, which refuses a tag not yet saved.
    /// </remarks>
    public IReadOnlyList<string> Tags(EntryName name)
    {
        ArgumentNullException.ThrowIfNull(name);

        try
        {
            return _unlockedVault()?.Tags(name) ?? [];
        }
        catch (Exception failure) when (failure is VaultException or ObjectDisposedException)
        {
            return [];
        }
    }

    /// <inheritdoc/>
    public ItemKind Kind(EntryName name)
    {
        ArgumentNullException.ThrowIfNull(name);

        try
        {
            return _unlockedVault()?.KindAndExpiry(name)?.Kind ?? ItemKind.None;
        }
        catch (Exception failure) when (failure is VaultException or ObjectDisposedException)
        {
            return ItemKind.None;
        }
    }

    /// <inheritdoc/>
    public bool IsProtected(EntryName name, string field)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(field);

        try
        {
            return _unlockedVault()?.Fields(name)?.Any(held => held.IsProtected && string.Equals(held.Name, field, StringComparison.Ordinal)) == true;
        }
        catch (Exception failure) when (failure is VaultException or ObjectDisposedException)
        {
            return false;
        }
    }

    /// <inheritdoc/>
    public bool IsNotSecret(EntryName name, string field)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(field);

        try
        {
            return _unlockedVault() is { } vault && vault.ShowsAsNotSecret(name, field);
        }
        catch (Exception failure) when (failure is VaultException or ObjectDisposedException)
        {
            return false;
        }
    }

    /// <inheritdoc/>
    public bool MarkWaits(Agents.AgentRules rules, EntryName name, string field)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(field);

        try
        {
            return _unlockedVault()?.MarkWaits(rules, name, field) != false;
        }
        catch (Exception failure) when (failure is VaultException or ObjectDisposedException)
        {
            return true;
        }
    }

    /// <inheritdoc/>
    /// <remarks>What cannot be read counts as a Secret, so a doubt asks.</remarks>
    public FieldType? FilledType(EntryName name, string field)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(field);

        try
        {
            return _unlockedVault()?.FilledType(name, field);
        }
        catch (Exception failure) when (failure is VaultException or ObjectDisposedException)
        {
            return FieldType.Secret;
        }
    }

    /// <inheritdoc/>
    public IReadOnlyList<(string Field, FieldType Type)> FilledFields(EntryName name, string field)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(field);

        try
        {
            return _unlockedVault()?.FilledFields(name, field) ?? [];
        }
        catch (Exception failure) when (failure is VaultException or ObjectDisposedException)
        {
            return [];
        }
    }

    /// <inheritdoc/>
    public ItemFacts Facts(EntryName name)
    {
        ArgumentNullException.ThrowIfNull(name);

        try
        {
            return _unlockedVault() is { } vault ? vault.AtOnce(() => FactsOf(vault, name)) : ItemFacts.None;
        }
        catch (Exception failure) when (failure is VaultException or ObjectDisposedException)
        {
            return ItemFacts.None;
        }
    }

    private static ItemFacts FactsOf(Vault vault, EntryName name)
    {
        if (vault.KindAndExpiry(name) is not { } item)
        {
            return ItemFacts.None;
        }

        List<RequestSubject> secrets = vault.IsFieldEmpty(name, "Password") ? [] : [SaveRequestRules.Password];
        secrets.AddRange(vault.IsFieldEmpty(name, "Notes") ? (IEnumerable<RequestSubject>)[] : ["notes"]);
        secrets.AddRange((vault.Fields(name) ?? []).Where(field => FieldTypes.Of(vault.TypeOfCustom(name, field.Name)).Group != FieldMenuGroup.CanBeShown && !vault.IsFieldEmpty(name, field.Name)).Select(field => RequestSubject.OfField(field.Name)));
        secrets.AddRange((vault.Attachments(name) ?? []).Select(attachment => RequestSubject.OfAttachment(attachment.Name)));
        return new ItemFacts(item.Expires, secrets, vault.VersionOf(name) ?? string.Empty);
    }

    /// <inheritdoc/>
    public bool KeepsRules => _unlockedVault() is { WriteBlock: null };

    /// <inheritdoc/>
    public FieldType? StoredType(EntryName name, string field)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(field);

        try
        {
            return _unlockedVault()?.Fields(name)?.FirstOrDefault(held => string.Equals(held.Name, field, StringComparison.Ordinal))?.Type;
        }
        catch (Exception failure) when (failure is VaultException or ObjectDisposedException)
        {
            return null;
        }
    }

    /// <inheritdoc/>
    /// <remarks>With no vault unlocked, or no single such entry, at least a Secret.</remarks>
    public FieldType EffectiveType(EntryName name, string field, FieldType type)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(field);

        try
        {
            return _unlockedVault() is { } vault ? vault.Types.Effective(vault.EntryUuid(name), field, type) : FieldTypes.Stricter(type, FieldType.Secret);
        }
        catch (Exception failure) when (failure is VaultException or ObjectDisposedException)
        {
            return FieldTypes.Stricter(type, FieldType.Secret);
        }
    }

    /// <inheritdoc/>
    public bool TryFollow(EntryName name, string field, out ReferenceSource? source, out string? refusal, out CredentialFailure failure)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(field);

        source = null;
        refusal = null;

        if (_unlockedVault() is not { } vault)
        {
            failure = CredentialFailure.VaultLocked;
            return false;
        }

        try
        {
            failure = Failure(vault.ReadSavedReference(name, field, out var followed, gives: false));
            source = followed?.Reached;
            refusal = followed?.Refusal;
        }
        catch (Exception)
        {
            // As in TryReadItems: whatever the vault throws, the answer is a refusal (law 7).
            failure = CredentialFailure.Failed;
        }

        return failure == CredentialFailure.None;
    }

    /// <inheritdoc/>
    public bool TryResolve(
        string entryArgument,
        [NotNullWhen(true)] out EntryName? name,
        out CredentialFailure failure)
    {
        ArgumentNullException.ThrowIfNull(entryArgument);

        name = null;

        if (!TryReadItems(Naming(entryArgument), field: null, out var items, out _, out _, out failure))
        {
            return false;
        }

        if (entryArgument.Length == 0)
        {
            failure = CredentialFailure.NotFound;
            return false;
        }

        name = Single(items, out failure);
        return name is not null;
    }

    /// <summary>What an <c>entry</c> argument names: one shaped like a handle is never tried as a path, which is text whoever edits the vault chooses.</summary>
    private static Func<EntryName, bool> Naming(string entryArgument) =>
        EntryHandle.Classify(entryArgument) == EntryAddressKind.Handle
            ? item => item.Uuid is { } uuid && string.Equals(EntryHandle.OfUuid(uuid), entryArgument, StringComparison.Ordinal)
            : item => string.Equals(TerminalEdit.PathOf(item), entryArgument, StringComparison.Ordinal);

    /// <summary>The item a request was decided for: by name, and by UUID where the name carries one, so an item renamed or moved meanwhile no longer answers.</summary>
    private static Func<EntryName, bool> Decided(EntryName name) =>
        item => item.Equals(name) && (name.Uuid is null || string.Equals(item.Uuid, name.Uuid, StringComparison.Ordinal));

    /// <inheritdoc/>
    public bool TryChoose(string entryArgument, out IReadOnlyList<EntryName> items, out CredentialFailure failure)
    {
        ArgumentNullException.ThrowIfNull(entryArgument);

        items = [];

        if (!TryReadItems(Naming(entryArgument), field: null, out var named, out _, out _, out failure))
        {
            return false;
        }

        // A handle stands for one item, so two answering to it is a damaged file and no choice to put to a person (law 7).
        if (EntryHandle.Classify(entryArgument) == EntryAddressKind.Handle)
        {
            failure = CredentialFailure.Ambiguous;
            return false;
        }

        items = named;
        return true;
    }

    /// <inheritdoc/>
    /// <remarks>A field a listing leaves out because its type never leaves is held, so its refusal stays the rules' to give.</remarks>
    public bool Holds(EntryName name, string field, out IReadOnlyList<string> fields)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(field);

        fields = [];

        try
        {
            if (_unlockedVault() is not { } vault)
            {
                return true;
            }

            vault.ReadSavedIndex((_, _) => false, out var index);
            var listed = index?.FirstOrDefault(entry => entry.Listing.Name.IsSameItem(name))?.Listing;

            if (listed is null)
            {
                return true;
            }

            var custom = vault.Fields(name)?.Any(held => string.Equals(held.Name, field, StringComparison.Ordinal)) == true;

            // A listing leaves out a file's field and a reference's, which the item still holds.
            if (custom ? !vault.IsFieldEmpty(name, field) : listed.Fields.Contains(field, StringComparer.Ordinal))
            {
                return true;
            }

            fields = [.. listed.Fields.Where(other => !string.Equals(other, field, StringComparison.Ordinal))];
            return false;
        }
        catch (Exception)
        {
            // Whatever the vault throws, the read after this one refuses it with its own reason (law 7).
            return true;
        }
    }

    /// <inheritdoc/>
    public bool TryRead(
        EntryName name,
        string field,
        ReleaseForm release,
        [NotNullWhen(true)] out ReleasedField? value,
        out CredentialFailure failure,
        out string unfilled)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(field);

        value = null;
        unfilled = string.Empty;

        if (!CredentialFields.IsRequestable(field))
        {
            failure = CredentialFailure.NoSuchField;
            return false;
        }

        var isWithheld = release is ReleaseForm.Never or ReleaseForm.UseUnseen;
        var isCode = string.Equals(field, CredentialFields.Totp, StringComparison.Ordinal);

        // Found again rather than carried over from TryResolve, because the vault can be edited while the human is deciding.
        if (!TryReadItems(Decided(name), isWithheld || isCode ? null : field, out var items, out var stored, out var type, out failure)
            || Single(items, out failure) is null)
        {
            return false;
        }

        if (isWithheld)
        {
            // Nothing of it leaves, whatever the answer (law 7).
            failure = CredentialFailure.NoSuchField;
            return false;
        }

        if (isCode)
        {
            return TryCompute(name, out value, out failure);
        }

        // Only an attachment is a File, and it is read apart from a field's text, so none leaves here (law 7).
        if (type is FieldType.File)
        {
            failure = CredentialFailure.NoSuchField;
            return false;
        }

        // A request for one field follows a reference before deciding it, as its source. A linked set's members and a value prompt's
        // suggestions are decided and shown by the field the person sees, so a reference read here was decided on the wrong field and is
        // refused rather than released under the referring field's rule; its text never leaves as a value (law 7).
        if (type is FieldType.Reference || FieldReferences.IsReference(stored))
        {
            failure = CredentialFailure.Unfilled;
            unfilled = "is a reference, which keypaste follows only when an agent asks for that field alone or a run reads it";
            return false;
        }

        if (release == ReleaseForm.CurrentCode)
        {
            return TryCompute(field, stored, out value, out failure);
        }

        if (!TryFill(name, field, stored, out var text, out failure, out unfilled))
        {
            return false;
        }

        if (text.Length == 0)
        {
            failure = CredentialFailure.Empty;
            return false;
        }

        value = new ReleasedField(field, text);
        failure = CredentialFailure.None;
        return true;
    }

    /// <inheritdoc/>
    public bool TryReadAttachment(EntryName name, string attachment, [NotNullWhen(true)] out ReleasedField? value, out CredentialFailure failure)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(attachment);

        value = null;

        if (!TryReadItems(Decided(name), field: null, out var items, out _, out _, out failure)
            || Single(items, out failure) is not { } item)
        {
            return false;
        }

        if (_unlockedVault() is not { } vault)
        {
            failure = CredentialFailure.VaultLocked;
            return false;
        }

        byte[]? bytes;

        try
        {
            // By the one item found, so two items sharing its name never make the read guess.
            bytes = vault.ReadAttachment(item, attachment);
        }
        catch (Exception)
        {
            failure = CredentialFailure.Failed;
            return false;
        }

        if (bytes is null)
        {
            failure = CredentialFailure.NoSuchField;
            return false;
        }

        if (bytes.Length == 0 || bytes.Length > EntryAttachment.MaximumSize)
        {
            failure = bytes.Length == 0 ? CredentialFailure.Empty : CredentialFailure.TooLarge;
            Array.Clear(bytes);
            return false;
        }

        try
        {
            value = new ReleasedField(CredentialFields.Attachment, Convert.ToBase64String(bytes));
        }
        finally
        {
            Array.Clear(bytes);
        }

        failure = CredentialFailure.None;
        return true;
    }

    /// <summary>Why a vault that does not match its file answered nothing.</summary>
    internal static CredentialFailure Failure(SavedRead state) => state switch
    {
        SavedRead.Current => CredentialFailure.None,
        SavedRead.ChangedOnDisk => CredentialFailure.ChangedOnDisk,
        SavedRead.Unsaved => CredentialFailure.Unsaved,
        _ => CredentialFailure.Failed,
    };

    /// <summary>The item's current TOTP code, computed from the saved file only now; the seed goes no further than the spec, which is zeroed here.</summary>
    private bool TryCompute(EntryName name, [NotNullWhen(true)] out ReleasedField? value, out CredentialFailure failure)
    {
        value = null;

        if (_unlockedVault() is not { } vault)
        {
            failure = CredentialFailure.VaultLocked;
            return false;
        }

        TotpSpec? spec = null;
        TotpCode code;

        try
        {
            failure = Failure(vault.ReadSavedTotp(name, out spec, out _));

            if (failure != CredentialFailure.None || spec is null)
            {
                failure = failure == CredentialFailure.None ? CredentialFailure.NoCode : failure;
                return false;
            }

            code = spec.Code(_clock);
        }
        catch (Exception)
        {
            // As in TryReadItems: whatever the vault throws, the answer is a refusal (law 7).
            failure = CredentialFailure.Failed;
            return false;
        }
        finally
        {
            spec?.Dispose();
        }

        value = new ReleasedField(CredentialFields.Totp, code.Value) { CurrentFor = code.Remaining };
        return true;
    }

    /// <summary>The current code of a field typed One-time code, computed from its saved setup key only now; the key goes no further than the spec, which is zeroed here.</summary>
    private bool TryCompute(string field, string setupKey, [NotNullWhen(true)] out ReleasedField? value, out CredentialFailure failure)
    {
        value = null;

        TotpSpec? spec = null;
        TotpCode code;

        try
        {
            spec = TotpSpec.FromField(setupKey, field, out _);

            if (spec is null)
            {
                failure = CredentialFailure.NoCode;
                return false;
            }

            code = spec.Code(_clock);
        }
        catch (Exception)
        {
            // As in TryReadItems: whatever the computation throws, the answer is a refusal (law 7).
            failure = CredentialFailure.Failed;
            return false;
        }
        finally
        {
            spec?.Dispose();
        }

        value = new ReleasedField(field, code.Value) { CurrentFor = code.Remaining };
        failure = CredentialFailure.None;
        return true;
    }

    /// <summary>The field's text with its own entry's placeholders filled in from the saved file, read only when it holds one.</summary>
    private bool TryFill(EntryName name, string field, string stored, out string text, out CredentialFailure failure, out string unfilled)
    {
        text = stored;
        failure = CredentialFailure.None;
        unfilled = string.Empty;

        if (!KeePassPlaceholders.Holds(stored))
        {
            return true;
        }

        if (_unlockedVault() is not { } vault)
        {
            failure = CredentialFailure.VaultLocked;
            return false;
        }

        PlaceholderFill? fill = null;

        try
        {
            failure = Failure(vault.ReadSavedFill(name, field, stored, out fill));
        }
        catch (Exception)
        {
            // As in TryReadItems: whatever the vault throws, the answer is a refusal (law 7).
            failure = CredentialFailure.Failed;
        }

        if (failure != CredentialFailure.None)
        {
            return false;
        }

        if (fill?.Value is not { } filled)
        {
            failure = fill is null ? CredentialFailure.NotFound : CredentialFailure.Unfilled;
            unfilled = fill?.Refusal ?? string.Empty;
            return false;
        }

        text = filled;
        return true;
    }

    /// <summary>The one item found, or null with the reason there is not exactly one.</summary>
    private static EntryName? Single(IReadOnlyList<EntryName> items, out CredentialFailure failure)
    {
        // Two items answer to one name. Denying both is the only fail-closed answer,
        // and the handle form is what keeps each of them individually addressable.
        failure = items.Count switch
        {
            0 => CredentialFailure.NotFound,
            1 => CredentialFailure.None,
            _ => CredentialFailure.Ambiguous,
        };

        return items is [var only] ? only : null;
    }

    /// <summary>The items a request may mean and, where exactly one does, the text and kept type of the one field asked for, by <see cref="Vault.ReadSavedRequest"/>.</summary>
    private bool TryReadItems(
        Func<EntryName, bool> matches,
        string? field,
        [NotNullWhen(true)] out IReadOnlyList<EntryName>? items,
        out string text,
        out FieldType? type,
        out CredentialFailure failure)
    {
        items = null;
        text = string.Empty;
        type = null;

        var vault = _unlockedVault();

        if (vault is null)
        {
            failure = CredentialFailure.VaultLocked;
            return false;
        }

        try
        {
            failure = Failure(vault.ReadSavedRequest(matches, field, out items, out var value, out type));
            text = value ?? string.Empty;
        }
        catch (Exception)
        {
            // Anything at all. A narrower filter lets an IOException or a cryptographic failure out
            // of the vault escape the approver and reach the bridge as an unlogged failure; failing
            // closed here is what makes the caller's refusal a decision (law 7).
            items = null;
            failure = CredentialFailure.Failed;
        }

        return items is not null;
    }
}
