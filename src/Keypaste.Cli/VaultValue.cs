using Keypaste.Core;

namespace Keypaste.Cli;

/// <summary>A value a command read out of the vault it opened, which it can give only through the <see cref="GivenRecord"/> that names it.</summary>
/// <param name="value">The value.</param>
/// <param name="fields">Each field it comes from, with anything more the log says of it.</param>
internal sealed class VaultValue<T>(T value, params IReadOnlyList<(EntryName Item, string Field, string? More)> fields) : IVaultValue
{
    /// <inheritdoc/>
    public IReadOnlyList<(EntryName Item, string Field, string? More)> Fields { get; } = fields;

    /// <summary>The value, once the log says it is given.</summary>
    /// <param name="record">The record that names it.</param>
    /// <exception cref="InvalidOperationException">The record doesn't name it, so nothing is given.</exception>
    internal T GivenBy(GivenRecord record) =>
        record.Names(this) ? value : throw new InvalidOperationException("a value is recorded before a command gives it");

    /// <inheritdoc/>
    public override string ToString() => "VaultValue { <redacted> }";
}

/// <summary>What the log is told of a value before it is given.</summary>
internal interface IVaultValue
{
    /// <summary>Each field it comes from.</summary>
    IReadOnlyList<(EntryName Item, string Field, string? More)> Fields { get; }
}

/// <summary>Every read of a value a command may make; <c>BannedSymbols.txt</c> keeps the vault's own reads to this file.</summary>
#pragma warning disable RS0030
internal static class VaultValues
{
    /// <summary>What a standard field holds, or null when it is empty.</summary>
    internal static VaultValue<string>? Standard(VaultEntry entry, string field) =>
        Stored(entry, field) is { Length: > 0 } value ? new(value, (EntryName.Of(entry), field, null)) : null;

    /// <summary>Whether a standard field holds a reference in place of a value.</summary>
    internal static bool IsReference(VaultEntry entry, string field) => FieldReferences.IsReference(Stored(entry, field));

    /// <summary>A custom field's value as stored, or null when there is none.</summary>
    internal static VaultValue<string>? Custom(Vault vault, EntryName item, string field) =>
        vault.ReadField(item, field) is { } value ? new(value, (item, field, null)) : null;

    /// <summary>A field's value with its placeholders filled in, or null with why it can't be, and no reason when the field holds nothing.</summary>
    internal static VaultValue<string>? Filled(Vault vault, VaultEntry entry, string field, out string? refusal)
    {
        var item = EntryName.Of(entry);
        var stored = !IsStandard(field) ? vault.ReadField(item, field)
            : Stored(entry, field) is { } held && (held.Length > 0 || field == "password") ? held
            : null;
        var fill = stored is null ? null : vault.FillPlaceholders(item, stored);
        refusal = fill?.Refusal;
        return fill?.Value is { } value ? new(value, (item, field, null)) : null;
    }

    /// <summary>What a field that is a reference gives a terminal, or null with why it gives nothing.</summary>
    internal static VaultValue<string>? Followed(FollowedReference followed, EntryName item, string field, TimeProvider clock, out string refusal) =>
        FieldRelease.ForTerminal(followed, clock.GetUtcNow(), out refusal) is { } value ? new(value, (item, field, null)) : null;

    /// <summary>The current one-time code of one of an item's fields, or of the item itself when none is named, or null with why it can't be computed.</summary>
    internal static VaultValue<string>? Code(Vault vault, EntryName item, string? field, TimeProvider clock, out string? refusal)
    {
        using var spec = field is null ? vault.ReadTotp(item, out refusal) : vault.ReadFieldTotp(item, field, out refusal);
        return spec is null ? null : new(spec.Code(clock).Value, (item, field ?? CredentialFields.Totp, null));
    }

    /// <summary>An environment's variables as the text of a <c>.env</c>, with what the writer had to do that a reader might disagree with, or null with why there is none.</summary>
    internal static VaultValue<DotEnvText>? DotEnv(
        EnvListing listing,
        string environment,
        out IReadOnlyList<DotEnvWriteNote> notes,
        out string error)
    {
        notes = [];

        if (!DotEnvWriter.TryFormat(listing.Variables, out var text, out var refused))
        {
            error = refused;
            return null;
        }

        (notes, error) = (text.Notes, string.Empty);
        return new(text, [.. listing.Sources.Select(source => (source.HeldBy, source.Field, (string?)$" as {source.Key} in {environment}"))]);
    }

    /// <summary>An attachment an item holds, by its name.</summary>
    internal static VaultValue<string> Attachment(EntryName item, string attachment) =>
        new(attachment, (item, CredentialFields.Attachment, $"; attachment {EditLines.Named(attachment)}"));

    /// <summary>Writes an attachment the record names to a new file.</summary>
    internal static AttachmentSaveOutcome Save(Vault vault, VaultValue<string> attachment, GivenRecord record, string file, out string failure) =>
        vault.SaveAttachment(attachment.Fields[0].Item, attachment.GivenBy(record), file, out failure);

    private static bool IsStandard(string field) => field is "username" or "password" or "url" or "notes";

    private static string Stored(VaultEntry entry, string field) => field switch
    {
        "username" => entry.Username,
        "password" => entry.Password,
        "url" => entry.Url,
        "notes" => entry.Notes,
        _ => throw new ArgumentOutOfRangeException(nameof(field), field, null),
    };
}
#pragma warning restore RS0030
