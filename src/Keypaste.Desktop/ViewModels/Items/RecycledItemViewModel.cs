using Keypaste.Core;
using Keypaste.Core.Totp;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>
/// The item open in Trash: its kind, its fields to read and where, when and by whom it was deleted. Nothing here changes it.
/// </summary>
/// <remarks>
/// Its own object rather than <see cref="EntryDetailViewModel"/>, which reaches its item by name and writes it: a deleted item answers to
/// no name. <see cref="Dispose"/> drops the rows, so nothing read outlives the choice, the screen or a lock.
/// </remarks>
internal sealed partial class RecycledItemViewModel : ObservableObject, IDisposable
{
    private static readonly string[] _passkeyFacts = ["USERNAME", "RELYING_PARTY"];

    private readonly AppVaultSession _session;
    private readonly RecycledEntryId _id;
    private bool _disposed;

    private RecycledItemViewModel(AppVaultSession session, ClipboardCountdown clipboard, TrashRow row, RecycledItem item)
    {
        _session = session;
        _id = row.Id;
        Row = row;
        Clipboard = clipboard;

        PlaceLead = row.IsFromProject ? $"{Strings.Projects} › " : row.OriginalGroupPath is { Length: > 0 } ? $"{Strings.Folders} › " : string.Empty;
        KindLabel = EntryKinds.Label(row.Kind);
        Created = UseText.Day(item.Created);
        Deleted = session.PersonDeleted(row.Id, row.DeletedAt) ? UseText.ByYou(UseText.Day(row.DeletedAt)) : UseText.Day(row.DeletedAt);
        Fields = RowsOf(item, TemplateChoice.For(row.Kind));
    }

    internal TrashRow Row { get; }

    /// <summary>The item's kind in words, for its tile.</summary>
    internal string KindLabel { get; }

    /// <summary>The heading before the place it was in: "Projects › " or "Folders › ", or nothing.</summary>
    internal string PlaceLead { get; }

    /// <summary>The day it was deleted, and "by you" when the person deleted it in this run, since the vault records no one.</summary>
    internal string Deleted { get; }

    internal string Created { get; }

    /// <summary>The fields it holds something in, in the item pane's order; empty once closed.</summary>
    internal IReadOnlyList<RecycledFieldRow> Fields { get; private set; }

    /// <summary>Whether its hidden values' dots are the monospace's width, as the item pane decides it.</summary>
    internal bool DotsInMonospace => Fields.All(row => row.IsMachineName || !(row.IsRevealable || row.IsSealed));

    internal ClipboardCountdown Clipboard { get; }

    /// <summary>Whether its long fields show every line, all of them together.</summary>
    [ObservableProperty]
    internal partial bool ShowsAllLines { get; set; }

    /// <summary>Opens a deleted item, or null when the vault is locked or the item is no longer in Trash.</summary>
    internal static RecycledItemViewModel? Open(AppVaultSession session, ClipboardCountdown clipboard, TrashRow row) =>
        session.Read(vault => vault.FindRecycled(row.Id), null) is { } item ? new RecycledItemViewModel(session, clipboard, row, item) : null;

    /// <summary>Reads one field's value from the open vault, or null once the item is closed, gone or the vault locked.</summary>
    internal string? Read(string field) => _disposed ? null : _session.Read(vault => vault.ReadRecycledField(_id, field), null);

    /// <summary>Where a reference in one of its fields leads, or null.</summary>
    internal FollowedReference? Follow(string field) => _disposed ? null : _session.Read(vault => vault.FollowRecycledReference(_id, field), null);

    /// <summary>A passkey's account and site, as KeePassXC keeps them beside the passkey.</summary>
    internal string PasskeyWords => string.Join(" · ", _passkeyFacts
        .Select(part => Read(CredentialFields.PasskeyPrefix + part))
        .Where(part => !string.IsNullOrEmpty(part))
        .Select(part => DisplayTextSanitizer.Sanitize(part!).Text));

    public void Dispose()
    {
        _disposed = true;
        Fields = [];
    }

    private List<RecycledFieldRow> RowsOf(RecycledItem item, TemplateChoice layout)
    {
        // Every seed field is one code's setup, and KeePassXC's passkey fields are one passkey.
        var code = item.Fields.FirstOrDefault(field => TotpSpec.IsSourceField(field.Name));
        var passkey = item.Fields.FirstOrDefault(IsPasskey);
        var custom = item.Fields.Where(field => !TotpSpec.IsSourceField(field.Name) && (!IsPasskey(field) || field == passkey)).ToList();

        return
        [
            .. Placed(leads: true),
            .. Standard("UserName", layout.UsernameLabel),
            .. Standard("Password", Strings.Password),
            .. code is null ? Enumerable.Empty<RecycledFieldRow>() : [new RecycledFieldRow(this, code.Name, FieldType.OneTimeCode, Strings.TOTP, startsHidden: false)],
            .. Placed(leads: false),
            .. Standard("URL", Strings.URL),
            .. Standard("Notes", Strings.Notes),
            .. custom.Where(field => layout.Place(field.Name) is null).Select(Row),
        ];

        IEnumerable<RecycledFieldRow> Standard(string field, string label) =>
            item.StandardFields.Contains(field, StringComparer.Ordinal) ? [new RecycledFieldRow(this, field, FieldTypes.OfStandard(field) ?? FieldType.Secret, label, field == "Notes" && FieldTypes.StartsHidden(item.Notes, item.Kind))] : [];

        IEnumerable<RecycledFieldRow> Placed(bool leads) => custom
            .Where(field => layout.Place(field.Name)?.Leads == leads)
            .OrderBy(field => layout.Place(field.Name)!.Value.Order)
            .Select(Row);

        RecycledFieldRow Row(EntryField field)
        {
            var type = IsPasskey(field) ? FieldType.Passkey : FieldTypes.ShownAs(field, item.Kind);
            var name = type == FieldType.Passkey ? Strings.FieldTypePasskey : EntryNameSanitizer.Sanitize(field.Name).Text;
            return new RecycledFieldRow(
                this,
                field.Name,
                type == FieldType.Text && layout.Preset(field.Name) is { IsMultiline: true } ? FieldType.Note : type,
                name,
                FieldTypes.StartsHidden(field, item.Kind),
                EntryRow.IsMachineTitle(name));
        }
    }

    private static bool IsPasskey(EntryField field) => field.Name.StartsWith(CredentialFields.PasskeyPrefix, StringComparison.Ordinal);
}
