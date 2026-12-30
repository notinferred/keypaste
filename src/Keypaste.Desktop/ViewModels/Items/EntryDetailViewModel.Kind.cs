using System.Collections.ObjectModel;
using Keypaste.Core;
using Keypaste.Core.Totp;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>An item's rows by its kind, the database server card, and Edit's rows for each.</summary>
internal sealed partial class EntryDetailViewModel
{
    private DateTimeOffset? _expires;
    private DateTime? _editOpenedExpires;

    /// <summary>The template the item's kind follows, which orders its rows and chooses the ones Edit offers.</summary>
    internal TemplateChoice Layout => TemplateChoice.For(Kind);

    /// <summary>What the username's row is called for the item's kind.</summary>
    internal string UsernameLabel => Layout.UsernameLabel;

    /// <summary>The template's own fields the item holds, drawn above its username in the template's order.</summary>
    internal IReadOnlyList<EntryFieldRow> LeadFields => Placed(leads: true);

    /// <summary>The template's own fields the item holds, drawn under its password in the template's order.</summary>
    internal IReadOnlyList<EntryFieldRow> TrailFields => [.. Placed(leads: false).Where(row => !StandsUnderAddress(row))];

    /// <summary>What a database's user is for, under its address.</summary>
    internal IReadOnlyList<EntryFieldRow> UnderAddressFields => [.. Placed(leads: false).Where(StandsUnderAddress)];

    private bool StandsUnderAddress(EntryFieldRow row) => IsDatabase && row.Name == KindFieldNames.Access;

    /// <summary>The fields the pane draws: <see cref="Fields"/> without the ones the one-time code row already shows a code from.</summary>
    /// <remarks>KeePassXC's passkey parts are drawn as the one passkey row they make up.</remarks>
    private IEnumerable<EntryFieldRow> Shown => (_totp is null ? Fields : Fields.Where(row => !TotpSpec.IsSourceField(row.Name))).Where(row => !IsPasskeyPart(row));

    // A passkey signs in as the password does, so it stands under it, ahead of the template's own fields there.
    private (bool Leads, int Order)? PlaceOf(EntryFieldRow row) => row.Type == FieldType.Passkey ? (false, -1) : Layout.Place(row.Name);

    // The address row says what these hold, and an unread paste has its own.
    private bool IsShownAsAddress(string name) =>
        (Lead is DatabaseLead.Fields or DatabaseLead.Address && AddressShown.Length > 0 && name is DatabaseEngines.UrlField or KindFieldNames.Options)
        || (Lead == DatabaseLead.Paste && name == DatabaseEngines.ConnectionStringField)
        || (Lead == DatabaseLead.Undecided && FormHoldsTheConnection && _connectionFields.Contains(name));

    private List<EntryFieldRow> Placed(bool leads) =>
    [
        .. Shown.Where(row => !IsShownAsAddress(row.Name))
            .Select(row => (Row: row, Place: PlaceOf(row)))
            .Where(placed => placed.Place?.Leads == leads)
            .OrderBy(placed => placed.Place!.Value.Order)
            .Select(placed => placed.Row),
    ];

    private void LayoutChanged()
    {
        foreach (var name in new[] { nameof(Layout), nameof(UsernameLabel), nameof(LeadFields), nameof(TrailFields), nameof(UnderAddressFields), nameof(ListedFields), nameof(HasListedFields), nameof(ShowsExpiryEdit) })
        {
            OnPropertyChanged(name);
        }
    }

    partial void OnKindChanged(EntryKind value) => LayoutChanged();

    /// <summary>Whether a tag only says what the item is, a card's or an identity's, which no chip shows but every write keeps.</summary>
    internal static bool IsKindTag(string tag) =>
        string.Equals(tag, ItemKinds.CardTag, StringComparison.OrdinalIgnoreCase) || string.Equals(tag, ItemKinds.IdentityTag, StringComparison.OrdinalIgnoreCase);

    /// <summary>The database server this item is one user of, with every user on it; null for any other item or one with no plain host.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsServer), nameof(ServerUsers), nameof(ServerAddress), nameof(ServerCount))]
    [NotifyCanExecuteChangedFor(nameof(AddUserCommand))]
    internal partial DatabaseServer? Server { get; private set; }

    /// <summary>Whether the server card shows, under the item's own card.</summary>
    internal bool ShowsServer => !IsEditing && Server is not null;

    /// <summary>The server's host and port, the card's heading.</summary>
    internal string ServerAddress => Server is null ? string.Empty : DisplayTextSanitizer.Sanitize(Server.Address).Text;

    /// <summary>How many users the vault keeps on the server.</summary>
    internal string ServerCount => Server is null ? string.Empty : UseText.UsersOnServer(Server.Users.Count);

    /// <summary>Each user on the server, this item among them.</summary>
    internal IReadOnlyList<ServerUserRow> ServerUsers => Server is null
        ? []
        : [.. Server.Users.Select(user => new ServerUserRow(user, user.Name.Uuid == _uuid, _session.Clock.GetUtcNow(), name => OpenRequested?.Invoke(name)))];

    /// <summary>Raised with another item the server card opened, which the list selects.</summary>
    internal event Action<EntryName>? OpenRequested;

    /// <summary>Raised with the connection Add another user… copies, which the list opens New item with.</summary>
    internal event Action<ServerConnection>? AddUserRequested;

    /// <summary>Add another user…: a new Database item with this one's connection, its user and password left blank.</summary>
    [RelayCommand(CanExecute = nameof(CanAddUser))]
    private void AddUser()
    {
        if (ReadConnection() is not { } item)
        {
            return;
        }

        // A field that fills in from another would copy what it fills in from, so it goes as stored.
        var (connection, leaves) = (item.Lead == DatabaseLead.Fields ? item.Stored : item.Connection).ForAnotherUser();
        var title = DisplayTextSanitizer.Sanitize(Title).Text;
        AddUserRequested?.Invoke(new ServerConnection(
            connection,
            item.EngineName,
            DatabaseForm.Format(item.Lead == DatabaseLead.Address ? Strings.ConnectionComesFromKept : leaves ? Strings.ConnectionComesFromWithout : Strings.ConnectionComesFrom, title)));
    }

    private bool CanAddUser => CanChange && Server is not null;

    private void ReadServer(Vault vault)
    {
        ReadDatabase(vault);
        Server = Kind == EntryKind.Database ? DatabaseServers.Of(vault, Name) : null;
        AddUserCommand.NotifyCanExecuteChanged();
    }

    /// <summary>The template's own fields while the item is edited, drawn above its username.</summary>
    internal ObservableCollection<EditedFieldRow> EditedLeadFields { get; } = [];

    /// <summary>The template's own fields while the item is edited, drawn under its password.</summary>
    internal ObservableCollection<EditedFieldRow> EditedTrailFields { get; } = [];

    internal IEnumerable<EditedFieldRow> AllEditedFields => EditedLeadFields.Concat(EditedTrailFields).Concat(EditedFields);

    /// <summary>Whether Edit offers the username: the kind uses one, or the item has one.</summary>
    internal bool EditsUsername => Uses(NewItemField.Username) || _editOpenedWith.Username.Length > 0;

    /// <summary>Whether Edit offers the password: the kind uses one, or the item has one.</summary>
    internal bool EditsPassword => Uses(NewItemField.Password) || HasPassword;

    /// <summary>Whether Edit offers the website: the kind uses one, or the item has one.</summary>
    internal bool EditsUrl => Uses(NewItemField.Url) || _editOpenedWith.Url.Length > 0;

    // An item of no kept kind may be anything, so it is offered every standard row, as KeePass offers them.
    private bool Uses(NewItemField field) => Layout.Template == ItemTemplate.Blank || Layout.Fields.Contains(field);

    /// <summary>Whether Edit offers when the item expires: a database user's does, as does any item that has an expiry.</summary>
    internal bool ShowsExpiryEdit => Kind == EntryKind.Database || _expires is not null;

    /// <summary>The day the item expires while it is edited, or null for never; KeePass's own expiry, which KeePassXC shows too.</summary>
    [ObservableProperty]
    internal partial DateTime? DraftExpires { get; set; }

    partial void OnDraftExpiresChanged(DateTime? value) => SaveLines = [];

    /// <summary>Clears the day the item expires, so it never does.</summary>
    [RelayCommand]
    private void ClearExpires() => DraftExpires = null;

    private void EditedRowChanged()
    {
        SaveLines = [];
        ForgetSolvedProblem();
    }

    /// <summary>Fills Edit with the item's rows as its kind lays them out: its template's own fields, each where the template puts it, then the rest.</summary>
    private void OpenEditedRows()
    {
        DisposeEditedFields();
        var layout = Layout;
        var empty = EmptyTemplateRows;

        // An API key's own key, which the person named, leads as the template's row would.
        foreach (var key in LeadFields.Where(row => layout.Preset(row.Name) is null))
        {
            EditedLeadFields.Add(EditedRow(key, new PresetField(key.Name, key.IsProtected)));
        }

        foreach (var preset in layout.Lead)
        {
            AddTemplateRow(preset, EditedLeadFields, empty);
        }

        foreach (var passkey in Placed(leads: false).Where(row => layout.Preset(row.Name) is null))
        {
            EditedTrailFields.Add(EditedRow(passkey, preset: null));
        }

        foreach (var preset in layout.Trail)
        {
            AddTemplateRow(preset, EditedTrailFields, empty);
        }

        foreach (var row in ListedFields)
        {
            EditedFields.Add(EditedRow(row, preset: null));
        }

        _editOpenedExpires = _expires?.ToLocalTime().Date;
        DraftExpires = _editOpenedExpires;
        OnPropertyChanged(nameof(EditsUsername));
        OnPropertyChanged(nameof(EditsPassword));
        OnPropertyChanged(nameof(EditsUrl));
    }

    // A template's field the item lacks is offered empty, so a card made blank or changed to a card takes its Number here.
    private void AddTemplateRow(PresetField preset, ObservableCollection<EditedFieldRow> rows, IReadOnlyList<EmptyTemplateRow> empty)
    {
        // The database's own form holds its connection.
        if (IsDatabase && IsConnectionField(preset.Name))
        {
            return;
        }

        if (Shown.FirstOrDefault(row => row.Name == preset.Name) is { } held)
        {
            rows.Add(EditedRow(held, preset));
        }
        else if (empty.Any(row => row.Name == preset.Name))
        {
            rows.Add(NewEditedField(null, preset));
        }
    }

    private EditedFieldRow EditedRow(EntryFieldRow row, PresetField? preset)
    {
        var edited = OpenedEditedRow(row, preset);

        // A reference shows where it leads while edited too, never its kp:// or {REF:} text.
        if (row.IsReference && row.Reference?.Source is not null)
        {
            edited.ShowLinked(row.ReferenceText);
        }

        return edited;
    }

    private EditedFieldRow OpenedEditedRow(EntryFieldRow row, PresetField? preset) =>
        NewEditedField(
            new EntryField(row.Name, row.IsProtected, row.IsReadOnly) { Type = row.StoredType, IsTypeGuessed = row.IsTypeGuessed, IsMarkedHidden = row.IsMarkedHidden },
            preset,
            // A Note's lines, as every secret, load into the drawn editor when Edit opens, never as text.
            row.Type switch
            {
                FieldType.Note => null,
                FieldType.Reference => ReadField(row.Name),
                _ => row.Value,
            });

    /// <summary>The expiry the edit writes, or null when it keeps the one the item has: the day chosen is the last it works, so it expires as that day ends, where the person is.</summary>
    private ItemExpiry? ComposeExpiry() =>
        DraftExpires?.Date == _editOpenedExpires
            ? null
            : new ItemExpiry(DraftExpires is { } day ? new DateTimeOffset(DateTime.SpecifyKind(day.Date.AddDays(1).AddSeconds(-1), DateTimeKind.Local)) : null);

    /// <summary>The other users Save moves to this edit's host and port, and those, when it is chosen.</summary>
    private (IReadOnlyList<EntryName> Names, string Host, string Port) OtherUserChanges() =>
        DatabaseEdit is { UpdatesOtherUsers: true, OffersOtherUsers: true } form ? (_movable, form.Host.Trim(), form.TakesPort ? form.Port.Trim() : string.Empty) : ([], string.Empty, string.Empty);

    private IReadOnlyList<EntryName> _movable = [];

    // Those whose fields are their connection and whose port is written the same, since a program can take an unwritten one from elsewhere.
    private void ReadMovable()
    {
        using var read = _session.Read();
        _movable = read.Vault is not { } vault || Server is null ? [] : [.. Server.Users.Where(user => user.Name.Uuid != _uuid && user.HasSamePort && DatabaseItem.Read(vault, user.Name)?.Lead == DatabaseLead.Fields).Select(user => user.Name)];
    }
}
