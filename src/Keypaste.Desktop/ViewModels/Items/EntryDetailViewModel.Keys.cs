using System.Security.Cryptography;
using Keypaste.Core;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>Another private key or certificate in place of the one a field holds, from the clipboard or a file; the old one stays in the item's history.</summary>
internal sealed partial class EntryDetailViewModel
{
    // The field whose key or certificate was replaced last.
    private (string Field, string Said)? _replaced;

    /// <summary>Whether a field's key or certificate can be replaced from its row.</summary>
    internal bool CanReplace(EntryFieldRow? row) =>
        row is { IsWritable: true } && !_disposed && !IsReadOnlyVault && !IsEditing && !IsSaving && !History.IsOpen;

    // A file marked read-only while the person chose a key says so, since the row was on when they pressed it.
    private bool StillCanReplace(EntryFieldRow row)
    {
        if (!_disposed && ReadOnlyReason is { } why)
        {
            Report(why);
            return false;
        }

        return CanReplace(row);
    }

    /// <summary>Puts the private key on the clipboard in place of the field's.</summary>
    internal async Task PasteKeyAsync(EntryFieldRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        using var pasted = new SecretBuffer();
        var outcome = await _clipboard.TryPasteLinesIntoAsync(pasted).ConfigureAwait(true);

        if (!StillCanReplace(row))
        {
            return;
        }

        if (outcome != PasteOutcome.Pasted)
        {
            Report(SecretField.NoteFor(outcome));
        }
        else if (KeyHalves.TryPrivateKey(new string(pasted.Value), out var key, out var refusal))
        {
            await ReplaceAsync(row, key).ConfigureAwait(true);
        }
        else
        {
            Report(Refused(refusal) ?? "The clipboard doesn't hold one whole private key, so nothing changed. Copy the key from its BEGIN line to its END line, then paste again.");
        }
    }

    /// <summary>Puts the private key in a file the person chooses in place of the field's. The vault keeps neither the file's path nor its name.</summary>
    internal async Task ImportKeyAsync(EntryFieldRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        if (await ReadChosenAsync(() => Fields.FirstOrDefault(now => now.Name == row.Name && now.Type == row.Type), $"{row.DisplayName} is no longer on this item.", Strings.ChooseAPrivateKey).ConfigureAwait(true) is not ({ } file, { } holder))
        {
            return;
        }

        try
        {
            if (KeyHalves.TryPrivateKey(KeyHalves.Text(file), out var key, out var refusal))
            {
                await ReplaceAsync(holder, key).ConfigureAwait(true);
            }
            else
            {
                Report(Refused(refusal) ?? "That file doesn't hold one whole private key keypaste can read, so nothing changed. Choose a key that starts with a BEGIN line.");
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(file);
        }
    }

    /// <summary>What to say of a key that was found and not taken; null when the text holds no one whole key.</summary>
    private static string? Refused(PrivateKeyRefusal refusal) => refusal switch
    {
        PrivateKeyRefusal.LacksLineBreaks => "This key's line breaks are missing, so nothing changed. Copy it again from its own file.",
        PrivateKeyRefusal.UnknownKind => "keypaste doesn't know this kind of key, so nothing changed. To use it anyway, open Edit.",
        _ => null,
    };

    /// <summary>The field that holds the certificate the item is for.</summary>
    private EntryFieldRow? CertificateField => _certificateField is { } holder ? Fields.FirstOrDefault(row => row.Name == holder) : null;

    /// <summary>Whether the header offers to replace the item's certificate.</summary>
    internal bool OffersReplaceCertificate => CertificateField is { IsWritable: true };

    /// <summary>Puts the certificate in a file the person chooses in place of the item's.</summary>
    [RelayCommand(CanExecute = nameof(CanChange))]
    private async Task ReplaceCertificateAsync()
    {
        if (ItemCertificate is not { } chosen || !CanReplace(CertificateField))
        {
            return;
        }

        if (await ReadChosenAsync(() => ItemCertificate is { } now && IsSame(now, chosen) ? CertificateField : null, "That certificate is no longer on this item, so nothing changed.", Strings.ChooseACertificate).ConfigureAwait(true) is not ({ } file, { } field))
        {
            return;
        }

        try
        {
            if (KeyHalves.CertificatesOf(file, out var heldKey) is { } certificates)
            {
                await ReplaceAsync(field, certificates, heldKey ? "The file holds a private key too, which keypaste left out." : null).ConfigureAwait(true);
            }
            else
            {
                Report("That file holds no certificate keypaste can read, so nothing changed. Choose a .pem, .crt or .cer file.");
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(file);
        }

        static bool IsSame(CertificateFacts one, CertificateFacts other) => (one.Subject, one.Issuer, one.Expires) == (other.Subject, other.Issuer, other.Expires);
    }

    /// <summary>Reads the file the person chooses for a field, and finds that field again, since another program's save can rename it or put something else under its name while they choose.</summary>
    /// <param name="find">The field as the item holds it now, or null once it is gone.</param>
    /// <param name="gone">What to say once it is gone.</param>
    /// <param name="title">The file picker's title.</param>
    private async Task<(byte[] File, EntryFieldRow Field)?> ReadChosenAsync(Func<EntryFieldRow?> find, string gone, string title)
    {
        if (_picker is null || await _picker.PickKeyFileAsync(title).ConfigureAwait(true) is not { } path)
        {
            return null;
        }

        var failure = string.Empty;
        var file = await Task.Run(() => KeyFile.Read(path, out failure)).ConfigureAwait(true);

        var field = _disposed ? null : find();

        if (!_disposed && field is null)
        {
            Report(gone);
        }
        else if (field is not null && StillCanReplace(field))
        {
            if (file is not null)
            {
                return (file, field);
            }

            Report(failure);
        }

        CryptographicOperations.ZeroMemory(file);
        return null;
    }

    private async Task ReplaceAsync(EntryFieldRow row, string value, string? leftOut = null)
    {
        var old = ReadField(row.Name);

        if (Bare(old) == Bare(value))
        {
            // A held key pastes again and again, and the notice of the first paste says it all while it stands.
            var undoes = _replaced is { } last && last.Field == row.Name && OffersUndo?.Invoke(last.Said) == true;
            var same = undoes ? null : $"{row.DisplayName} already holds that one, so nothing changed.";
            Report(string.Join(' ', new[] { same, Unfit(row, value, undoes) }.OfType<string>()) is { Length: > 0 } again ? again : null);
            return;
        }

        var held = !string.IsNullOrEmpty(old);

        var keeps = true;
        ReplacedVersions? before = null;
        Func<Vault, bool>? undo = null;

        // Nothing asks before a replacement, so one that would lose the old value for good is left to Edit.
        var replaced = await WriteOrSayAsync(
            (vault, name) =>
            {
                if (vault.Fields(name) is null)
                {
                    return false;
                }

                keeps = vault.KeepsNextRevision(name);
                before = ReplacedVersions.Of(vault, name);
                return (keeps || !held) && ChangeField(vault, name, row.Name, keeps, () => vault.SetFields(name, [new FieldWrite(row.Name, value, Type: row.StoredType)]), out undo);
            },
            () => keeps ? null : $"This vault wouldn't keep the old {row.DisplayName} in the item's history, so nothing changed. To replace it for good, open Edit.").ConfigureAwait(true);

        if (replaced)
        {
            var replacement = held ? UseText.FieldReplaced(row.DisplayName, !_session.HasLost(before)) : UseText.FieldAdded(row.DisplayName);
            _replaced = (row.Name, replacement);
            ListedFactsChanged?.Invoke(Name);
            OfferUndo?.Invoke(replacement, row.DisplayName, undo, false);
            FieldRebuilt?.Invoke(row.Name);
            Report(string.Join(' ', new[] { Unfit(row, value, undo is not null), leftOut }.OfType<string>()) is { Length: > 0 } said ? said : null);
        }

        static string? Bare(string? held) => held?.ReplaceLineEndings("\n").Trim();
    }

    /// <summary>What to say when a new key or certificate is not for the other half the item keeps beside it, or when that can't be told; null when it fits or there is none.</summary>
    /// <param name="row">The field that holds the new one.</param>
    /// <param name="value">The new key or certificate.</param>
    /// <param name="undoes">Whether Undo is offered for it.</param>
    private string? Unfit(EntryFieldRow row, string value, bool undoes)
    {
        var orUndo = undoes ? ", or undo" : string.Empty;
        var isKey = row.Type == FieldType.PrivateKey;
        var halves = Fields
            .Where(other => isKey ? other.Type == FieldType.Certificate || other.Name is KindFieldNames.PublicKey or KindFieldNames.Fingerprint : other.Type == FieldType.PrivateKey)
            .Select(other => (other.DisplayName, Held: ReadField(other.Name)))
            .Where(other => !string.IsNullOrWhiteSpace(other.Held))
            .Select(other => (other.DisplayName, Fits: isKey ? KeyHalves.Match(value, other.Held) : KeyHalves.Match(other.Held, value)))
            .ToList();

        if (isKey)
        {
            var stale = halves.Where(half => half.Fits == false).Select(half => half.DisplayName).ToList();
            return stale.Count > 0 ? $"The new key doesn't fit what this item keeps beside it: {string.Join(", ", stale)}. Replace that too{orUndo}." : Unsure(halves.Any(half => half.Fits is null));
        }

        return halves.Count == 0 || halves.Any(half => half.Fits == true) ? null
            : halves.TrueForAll(half => half.Fits == false) ? $"This certificate doesn't fit the private key kept with it. Replace the key too{orUndo}."
            : Unsure(true);

        static string? Unsure(bool unsure) => unsure ? "keypaste can't tell whether this private key and what is kept with it belong together. Check them before you use them." : null;
    }
}
