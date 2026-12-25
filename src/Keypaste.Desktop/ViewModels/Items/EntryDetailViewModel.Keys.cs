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

        if (await ReadChosenAsync(row, Strings.ChooseAPrivateKey).ConfigureAwait(true) is not { } file)
        {
            return;
        }

        try
        {
            if (KeyHalves.TryPrivateKey(KeyHalves.Text(file), out var key, out var refusal))
            {
                await ReplaceAsync(row, key).ConfigureAwait(true);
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
    private EntryFieldRow? CertificateField => ItemCertificate is null ? null : Fields.FirstOrDefault(row => row.HasCertificateFacts);

    /// <summary>Whether the header offers to replace the item's certificate.</summary>
    internal bool OffersReplaceCertificate => CertificateField is { IsWritable: true };

    /// <summary>Puts the certificate in a file the person chooses in place of the item's.</summary>
    [RelayCommand(CanExecute = nameof(CanChange))]
    private async Task ReplaceCertificateAsync()
    {
        if (CertificateField is not { } row || !CanReplace(row) || await ReadChosenAsync(row, Strings.ChooseACertificate).ConfigureAwait(true) is not { } file)
        {
            return;
        }

        try
        {
            if (KeyHalves.CertificatesOf(file, out var heldKey) is { } certificates)
            {
                await ReplaceAsync(row, certificates, heldKey ? "The file holds a private key too, which keypaste left out." : null).ConfigureAwait(true);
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
    }

    private async Task<byte[]?> ReadChosenAsync(EntryFieldRow row, string title)
    {
        if (_picker is null || await _picker.PickKeyFileAsync(title).ConfigureAwait(true) is not { } path)
        {
            return null;
        }

        var failure = string.Empty;
        var file = await Task.Run(() => KeyFile.Read(path, out failure)).ConfigureAwait(true);

        if (StillCanReplace(row))
        {
            if (file is null)
            {
                Report(failure);
            }

            return file;
        }

        CryptographicOperations.ZeroMemory(file);
        return null;
    }

    private async Task ReplaceAsync(EntryFieldRow row, string value, string? leftOut = null)
    {
        var old = ReadField(row.Name);
        var unfit = Unfit(row, value);

        if (Bare(old) == Bare(value))
        {
            // A held key pastes again and again, and the notice of the first paste says it all while it stands.
            var same = _replaced is { } last && last.Field == row.Name && OffersUndo?.Invoke(last.Said) == true ? null : $"{row.DisplayName} already holds that one, so nothing changed.";
            Report(string.Join(' ', new[] { same, unfit }.OfType<string>()) is { Length: > 0 } again ? again : null);
            return;
        }

        var item = Name;
        var held = !string.IsNullOrEmpty(old);

        var keeps = true;

        // Nothing asks before a replacement, so one that would lose the old value for good is left to Edit.
        var replaced = await WriteOrSayAsync(
            (vault, name) =>
            {
                if (vault.Fields(name) is null)
                {
                    return false;
                }

                keeps = !held || vault.KeepsNextRevision(name);
                return keeps && vault.SetFields(name, [new FieldWrite(row.Name, value, Type: row.StoredType)]);
            },
            () => keeps ? null : $"This vault wouldn't keep the old {row.DisplayName} in the item's history, so nothing changed. To replace it for good, open Edit.").ConfigureAwait(true);

        if (replaced)
        {
            var replacement = held ? UseText.FieldReplaced(row.DisplayName) : UseText.FieldAdded(row.DisplayName);
            _replaced = (row.Name, replacement);
            ListedFactsChanged?.Invoke(Name);
            OfferUndo?.Invoke(replacement, row.DisplayName, PutBackField(item), false);
            FieldRebuilt?.Invoke(row.Name);
            Report(string.Join(' ', new[] { unfit, leftOut }.OfType<string>()) is { Length: > 0 } said ? said : null);
        }

        static string? Bare(string? held) => held?.ReplaceLineEndings("\n").Trim();
    }

    /// <summary>What to say when a new key or certificate is not for the other half the item keeps beside it, or when that can't be told; null when it fits or there is none.</summary>
    private string? Unfit(EntryFieldRow row, string value)
    {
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
            return stale.Count > 0 ? $"The new key doesn't fit what this item keeps beside it: {string.Join(", ", stale)}. Replace that too, or undo." : Unsure(halves.Any(half => half.Fits is null));
        }

        return halves.Count == 0 || halves.Any(half => half.Fits == true) ? null
            : halves.TrueForAll(half => half.Fits == false) ? "This certificate doesn't fit the private key kept with it. Replace the key too, or undo."
            : Unsure(true);

        static string? Unsure(bool unsure) => unsure ? "keypaste can't tell whether this private key and what is kept with it belong together. Check them before you use them." : null;
    }
}
