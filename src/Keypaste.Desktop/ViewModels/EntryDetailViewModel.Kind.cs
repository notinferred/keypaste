using System.Collections.ObjectModel;
using Keypaste.Core;
using Keypaste.Core.Totp;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels;

/// <summary>A database's connection as Add another user… copies it: only its known plain fields, never a user or a password.</summary>
/// <param name="Engine">Its engine, as its Engine field names it.</param>
/// <param name="Host">Its host.</param>
/// <param name="Port">Its port, or empty.</param>
/// <param name="Database">Its database, or empty.</param>
/// <param name="SslMode">Its SSL mode, or empty.</param>
internal sealed record ServerConnection(string Engine, string Host, string Port, string Database, string SslMode);

/// <summary>One user of a database server as the server card lists it: who, what for, where, and when it expires.</summary>
internal sealed class ServerUserRow
{
    internal ServerUserRow(DatabaseUser user, bool isThis, DateTimeOffset now, Action<EntryName> open)
    {
        Name = user.Name;
        IsThis = isThis;
        Label = EntryNameSanitizer.Sanitize(user.Username.Length > 0 ? user.Username : user.Name.Title).Text;

        List<string> parts = [];

        if (user.Access.Length > 0)
        {
            parts.Add(DisplayTextSanitizer.Sanitize(user.Access).Text);
        }

        if (user.Stages.Count > 0)
        {
            parts.Add(EntryNameSanitizer.Sanitize(string.Join(", ", user.Stages)).Text);
        }

        if (user.Expires is { } expires)
        {
            var days = (int)Math.Ceiling((expires - now).TotalDays);
            parts.Add(UseText.ExpiresIn(days));
        }

        Detail = string.Join(" · ", parts);
        Spoken = Detail.Length > 0 ? $"{Label}, {Detail}" : Label;
        OpenCommand = new RelayCommand(() => open(Name), () => !IsThis);
    }

    internal EntryName Name { get; }

    /// <summary>Whether it is the item the pane shows, which the card names without opening.</summary>
    internal bool IsThis { get; }

    internal bool IsOther => !IsThis;

    /// <summary>Its user, or its title where it names none.</summary>
    internal string Label { get; }

    /// <summary>What the user is for, the stages it is in and when it expires, as far as the item says.</summary>
    internal string Detail { get; }

    internal string Spoken { get; }

    /// <summary>Opens the item in the pane.</summary>
    internal RelayCommand OpenCommand { get; }
}

/// <summary>An item's rows by its kind, the database server card, and Edit's rows for each.</summary>
internal sealed partial class EntryDetailViewModel
{
    private DateTimeOffset? _expires;
    private DateTime? _editOpenedExpires;
    private ServerConnection? _connection;

    /// <summary>The template the item's kind follows, which orders its rows and chooses the ones Edit offers.</summary>
    internal TemplateChoice Layout => TemplateChoice.For(Kind);

    /// <summary>What the username's row is called for the item's kind.</summary>
    internal string UsernameLabel => Layout.UsernameLabel;

    /// <summary>The template's own fields the item holds, drawn above its username in the template's order.</summary>
    internal IReadOnlyList<EntryFieldRow> LeadFields => Placed(leads: true);

    /// <summary>The template's own fields the item holds, drawn under its password in the template's order.</summary>
    internal IReadOnlyList<EntryFieldRow> TrailFields => Placed(leads: false);

    /// <summary>The fields the pane draws: <see cref="Fields"/> without the ones the one-time code row already shows a code from.</summary>
    /// <remarks>KeePassXC's passkey parts are drawn as the one passkey row they make up.</remarks>
    private IEnumerable<EntryFieldRow> Shown => (_totp is null ? Fields : Fields.Where(row => !TotpSpec.IsSourceField(row.Name))).Where(row => !IsPasskeyPart(row));

    private List<EntryFieldRow> Placed(bool leads) =>
    [
        .. Shown
            .Select(row => (Row: row, Place: Layout.Place(row.Name)))
            .Where(placed => placed.Place?.Leads == leads)
            .OrderBy(placed => placed.Place!.Value.Order)
            .Select(placed => placed.Row),
    ];

    private void LayoutChanged()
    {
        foreach (var name in new[] { nameof(Layout), nameof(UsernameLabel), nameof(LeadFields), nameof(TrailFields), nameof(ListedFields), nameof(HasListedFields), nameof(ShowsExpiryEdit) })
        {
            OnPropertyChanged(name);
        }
    }

    partial void OnKindChanged(EntryKind oldValue, EntryKind newValue)
    {
        if (newValue == EntryKind.Database)
        {
            Generator.LeaveOutSymbolsForDatabase();
        }
        else if (oldValue == EntryKind.Database)
        {
            Generator.TakeBackSymbols();
        }

        LayoutChanged();
    }

    /// <summary>Whether a tag only says what the item is, a card's or an identity's, which no chip shows but every write keeps.</summary>
    internal static bool IsKindTag(string tag) =>
        string.Equals(tag, ItemKinds.CardTag, StringComparison.OrdinalIgnoreCase) || string.Equals(tag, ItemKinds.IdentityTag, StringComparison.OrdinalIgnoreCase);

    /// <summary>The database server this item is one user of, with every user on it; null for any other item or one with no plain host.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsServer), nameof(ServerUsers), nameof(ServerAddress), nameof(ServerCount))]
    [NotifyCanExecuteChangedFor(nameof(AddUserCommand))]
    internal partial DatabaseServer? Server { get; private set; }

    /// <summary>Whether the item's DATABASE_URL would leave broken, since its user or password holds a character a URL takes only encoded.</summary>
    [ObservableProperty]
    internal partial bool DatabaseUrlBreaks { get; private set; }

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
        if (_connection is { } connection)
        {
            AddUserRequested?.Invoke(connection);
        }
    }

    private bool CanAddUser => Server is not null && _connection is not null;

    private void ReadServer(Vault vault)
    {
        string Plain(string field) => Fields.FirstOrDefault(row => row.Name == field && row.ShowsInClear)?.Value?.Trim() ?? string.Empty;

        Server = Kind == EntryKind.Database ? DatabaseServers.Of(vault, Name) : null;
        DatabaseUrlBreaks = Kind == EntryKind.Database && DatabaseEngines.UrlBreaks(vault, Name);
        _connection = Server is null
            ? null
            : new ServerConnection(Plain(DatabaseEngines.EngineField), Plain(IndexedEntry.HostField), Plain(DatabaseEngines.PortField), Plain(DatabaseEngines.DatabaseField), Plain(DatabaseEngines.SslModeField));
        AddUserCommand.NotifyCanExecuteChanged();
    }

    /// <summary>The template's own fields while the item is edited, drawn above its username.</summary>
    internal ObservableCollection<EditedFieldRow> EditedLeadFields { get; } = [];

    /// <summary>The template's own fields while the item is edited, drawn under its password.</summary>
    internal ObservableCollection<EditedFieldRow> EditedTrailFields { get; } = [];

    private IEnumerable<EditedFieldRow> AllEditedFields => EditedLeadFields.Concat(EditedTrailFields).Concat(EditedFields);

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
    [NotifyPropertyChangedFor(nameof(ExpiryChanged))]
    internal partial DateTime? DraftExpires { get; set; }

    internal bool ExpiryChanged => IsEditing && ComposeExpiry() is not null;

    partial void OnDraftExpiresChanged(DateTime? value) => SaveLines = [];

    /// <summary>Clears the day the item expires, so it never does.</summary>
    [RelayCommand]
    private void ClearExpires() => DraftExpires = null;

    /// <summary>Whether Save offers to change the other users on the server too: the host or the port typed differs from the one the edit opened with.</summary>
    internal bool OffersServerUpdate => IsEditing && OtherUsers.Count > 0 && ServerRowsChanged();

    /// <summary>What the offer says: how many other users it changes.</summary>
    internal string ServerUpdateLabel => UseText.UpdateOtherUsers(OtherUsers.Count);

    /// <summary>Whether Save changes the other users' host and port to this item's too.</summary>
    [ObservableProperty]
    internal partial bool UpdateOtherUsers { get; set; }

    private List<DatabaseUser> OtherUsers => Server is null ? [] : [.. Server.Users.Where(user => user.Name.Uuid != _uuid)];

    private bool ServerRowsChanged() => ServerRows().Any(row => row.TextChanged);

    private IEnumerable<EditedFieldRow> ServerRows() =>
        EditedLeadFields.Where(row => row.OpenedName is IndexedEntry.HostField or DatabaseEngines.PortField && row.TakesText);

    private void EditedRowChanged()
    {
        SaveLines = [];
        OnPropertyChanged(nameof(OffersServerUpdate));
        OnPropertyChanged(nameof(ServerUpdateLabel));
    }

    /// <summary>Fills Edit with the item's rows as its kind lays them out: its template's own fields, each where the template puts it, then the rest.</summary>
    private void OpenEditedRows()
    {
        DisposeEditedFields();
        var layout = Layout;

        // An API key's own key, which the person named, leads as the template's row would.
        foreach (var key in LeadFields.Where(row => layout.Preset(row.Name) is null))
        {
            EditedLeadFields.Add(EditedRow(key, new PresetField(key.Name, key.IsProtected)));
        }

        foreach (var preset in layout.Lead)
        {
            AddTemplateRow(preset, EditedLeadFields);
        }

        foreach (var preset in layout.Trail)
        {
            AddTemplateRow(preset, EditedTrailFields);
        }

        foreach (var row in ListedFields)
        {
            EditedFields.Add(EditedRow(row, preset: null));
        }

        _editOpenedExpires = _expires?.ToLocalTime().Date;
        DraftExpires = _editOpenedExpires;
        UpdateOtherUsers = false;
        OnPropertyChanged(nameof(EditsUsername));
        OnPropertyChanged(nameof(EditsPassword));
        OnPropertyChanged(nameof(EditsUrl));
        OnPropertyChanged(nameof(OffersServerUpdate));
    }

    // A template's field the item lacks is offered empty, so a card made blank or changed to a card takes its Number here.
    private void AddTemplateRow(PresetField preset, ObservableCollection<EditedFieldRow> rows)
    {
        if (Shown.FirstOrDefault(row => row.Name == preset.Name) is { } held)
        {
            rows.Add(EditedRow(held, preset));
        }
        else if (TemplateChoice.EditOffersEmpty(preset))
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
            new EntryField(row.Name, row.IsProtected, row.IsReadOnly) { Type = row.StoredType, IsTypeGuessed = row.IsTypeGuessed },
            preset,
            // A Note starts hidden, and editing shows its lines (DESIGN, DX-034), since a masked input takes one.
            row.Type switch
            {
                FieldType.Note => ReadField(row.Name),
                FieldType.Reference => ReadField(row.Name),
                _ => row.Value,
            },
            FieldTypeChoice.Masks(row.Type) ? row : null);

    /// <summary>The expiry the edit writes, or null when it keeps the one the item has: the day chosen is the last it works, so it expires as that day ends, where the person is.</summary>
    private ItemExpiry? ComposeExpiry() =>
        DraftExpires?.Date == _editOpenedExpires
            ? null
            : new ItemExpiry(DraftExpires is { } day ? new DateTimeOffset(DateTime.SpecifyKind(day.Date.AddDays(1).AddSeconds(-1), DateTimeKind.Local)) : null);

    /// <summary>The edits Update the other users makes, read when it is chosen: each other user's host and port set to what this edit gives them.</summary>
    private List<(EntryName Name, List<(string Field, string Value)> Values)> OtherUserChanges()
    {
        if (!UpdateOtherUsers || !OffersServerUpdate)
        {
            return [];
        }

        List<(string, string)> values = [.. ServerRows().Where(row => row.TextChanged && row.Text.Trim().Length > 0).Select(row => (row.OpenedName!, row.Text.Trim()))];

        return [.. OtherUsers.Select(user => (user.Name, values))];
    }

    /// <summary>Writes one other user's new host and port in the same save as the edit, each field keeping its protection; one it lacks is added plain, as its template writes it.</summary>
    private static void WriteOtherUser(Vault vault, EntryName name, List<(string Field, string Value)> values)
    {
        if (values.Count == 0)
        {
            return;
        }

        var held = vault.Fields(name) ?? [];

        vault.EditItem(name, new ItemEdit
        {
            Fields = [.. values.Select(value => held.Any(field => field.Name == value.Field)
                ? new FieldEdit(value.Field, value.Field, value.Value, Protect: null)
                : new FieldEdit(null, value.Field, value.Value, Protect: false))],
        });
    }
}
