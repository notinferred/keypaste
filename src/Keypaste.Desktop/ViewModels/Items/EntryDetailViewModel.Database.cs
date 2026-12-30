using Keypaste.Core;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>A Database item's connection in the pane: its address read, copied and shown, an older item's versions, and the form Edit fills.</summary>
/// <remarks>No secret is a property here: the address is read out of the vault while it is shown or copied.</remarks>
internal sealed partial class EntryDetailViewModel
{
    private static readonly string[] _connectionFields =
    [
        DatabaseEngines.EngineField, IndexedEntry.HostField, DatabaseEngines.PortField, DatabaseEngines.DatabaseField, DatabaseEngines.SslModeField,
        KindFieldNames.Options, DatabaseEngines.UrlField, DatabaseEngines.ConnectionStringField,
    ];

    private bool _followsFields;
    private bool _hasUrl;
    private bool _pasteGoes;
    private DatabaseSource? _chosen;

    /// <summary>What the item's connection is, or null for any other kind.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsAddress), nameof(ShowsPasteOnly), nameof(ShowsVersions), nameof(IsDatabase), nameof(ShowsRows), nameof(ShowsUsernameRow), nameof(ShowsPasswordRow))]
    internal partial DatabaseLead? Lead { get; private set; }

    /// <summary>The address with its secrets masked; empty where there is none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsAddress))]
    internal partial string AddressShown { get; private set; } = string.Empty;

    /// <summary>What the address follows.</summary>
    [ObservableProperty]
    internal partial string AddressNote { get; private set; } = string.Empty;

    /// <summary>Each connection an undecided item holds, side by side.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<DatabaseVersionColumn> VersionColumns { get; private set; } = [];

    [ObservableProperty]
    internal partial IReadOnlyList<DatabaseVersionRow> VersionRows { get; private set; } = [];

    /// <summary>The connection while the item is edited, or null when Edit has none to fill.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EditsDatabase), nameof(ShowsAddress), nameof(ShowsPasteOnly), nameof(ShowsVersions), nameof(ShowsRows), nameof(ShowsUsernameRow), nameof(ShowsPasswordRow))]
    internal partial DatabaseForm? DatabaseEdit { get; private set; }

    internal bool IsDatabase => Lead is not null;

    internal bool EditsDatabase => DatabaseEdit is not null;

    internal bool ShowsAddress => !IsEditing && Lead is DatabaseLead.Fields or DatabaseLead.Address && AddressShown.Length > 0 && !IsEditing;

    internal bool ShowsPasteOnly => !IsEditing && Lead == DatabaseLead.Paste;

    internal bool ShowsVersions => Lead == DatabaseLead.Undecided && DatabaseEdit is null;

    /// <summary>Whether the user and password have their own rows: not while the database's form holds them, nor among versions nobody chose between.</summary>
    internal bool ShowsRows => !ShowsVersions && DatabaseEdit is null;

    internal string VersionsHeading => VersionColumns.Count == 2 ? Strings.ItemHoldsTwoConnections : Strings.ItemHoldsThreeConnections;

    internal string VersionsNote => IsEditing ? Strings.ChooseOneConnectionFirst : _hasUrl ? Strings.NothingWasChangedChooseOne : Strings.NothingWasChangedChooseOneNoUrl;

    /// <summary>What the press beside Copy address does with the clipboard.</summary>
    internal string AddressCopyNote => DatabaseForm.Format(HasPassword ? Strings.ThePasswordInItIsCleared : Strings.AddressMayHoldPassword, (int)_clipboard.ClearsAfter.TotalSeconds);

    internal string AddressSpoken => DatabaseForm.Format(Strings.AddressSpoken, AddressShown.Replace(DatabaseForm.Mask, string.Empty, StringComparison.Ordinal));

    /// <summary>Hands the whole address over while it is shown.</summary>
    internal IRevealSource AddressSource => _addressSource ??= new AddressReveal(this);

    private AddressReveal? _addressSource;

    internal AsyncRelayCommand CopyAddressCommand => _copyAddress ??= new AsyncRelayCommand(() => CopyConnectionAsync(item => item.Lead == DatabaseLead.Paste ? item.Versions[^1].Address : item.Address));

    private AsyncRelayCommand? _copyAddress;

    internal AsyncRelayCommand CopyWithoutPasswordCommand => _copyWithout ??= new AsyncRelayCommand(() => CopyConnectionAsync(item => item.Stored.WriteWithoutSecrets()));

    private AsyncRelayCommand? _copyWithout;

    internal AsyncRelayCommand CopyAsPairsCommand => _copyPairs ??= new AsyncRelayCommand(() => CopyConnectionAsync(item => item.Connection.WritePairs()));

    private AsyncRelayCommand? _copyPairs;

    [ObservableProperty]
    internal partial bool OffersWithoutPassword { get; private set; }

    /// <summary>What copying it without the password is called, which leaves out the options that could hold one.</summary>
    [ObservableProperty]
    internal partial string WithoutPasswordLabel { get; private set; } = Strings.CopyWithoutThePassword;

    [ObservableProperty]
    internal partial bool OffersPairs { get; private set; }

    /// <summary>Whether a kept address holds the password as text, so a new password would leave it with the old one; it is changed in the address.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(GeneratePasswordCommand))]
    internal partial bool AddressHoldsPassword { get; private set; }

    private DatabaseItem? ReadConnection()
    {
        try
        {
            using var read = _session.Read();
            return read.Vault is { } vault ? DatabaseItem.Read(vault, Name) : null;
        }
        catch (VaultException e)
        {
            Report(e.Message);
            return null;
        }
    }

    private async Task CopyConnectionAsync(Func<DatabaseItem, string?> choose)
    {
        if (ReadConnection() is not { } item)
        {
            return;
        }

        if (item.Refusal is { } refused)
        {
            Leaving(refused, Strings.TheAddress, "copied");
            return;
        }

        if (choose(item) is not { Length: > 0 } address)
        {
            Report(Strings.TheAddressCantBeWritten);
            return;
        }

        var source = Fields.FirstOrDefault(row => row.Name == DatabaseEngines.UrlField)?.CopySource;
        await CopyCountedAsync(() => _clipboard.CopyAsync(address, Strings.Address, source)).ConfigureAwait(true);
    }

    private void ReadDatabase(Vault vault)
    {
        var item = Kind == EntryKind.Database ? DatabaseItem.Read(vault, Name) : null;
        _followsFields = item is not null && vault.AddressFollowsFields(Name) == true;
        _hasUrl = item?.Versions.Any(version => version.Source == DatabaseSource.Url) == true;
        Lead = item?.Lead;
        AddressShown = item?.Shown(DatabaseForm.Mask) ?? string.Empty;
        AddressNote = item?.Lead switch
        {
            DatabaseLead.Address when AddressShown == DatabaseForm.Mask => Strings.KeptUnread,
            DatabaseLead.Address when item.Connection.Gap != DatabaseAddressGap.None => Strings.KeptAsPastedRowsShow,
            DatabaseLead.Address => Strings.WrittenByHandRowsShow,
            _ => _hasUrl ? Strings.WrittenFromTheFields : Strings.WrittenFromTheFieldsOnceSaved,
        };
        OffersWithoutPassword = item is { Lead: DatabaseLead.Fields } && item.Stored.WriteWithoutSecrets() is not null;
        WithoutPasswordLabel = item?.Stored.HasOptionsWithoutARow == true ? Strings.CopyWithoutThePasswordOrOtherOptions : Strings.CopyWithoutThePassword;
        OffersPairs = item is { Lead: DatabaseLead.Fields } && item.Connection.WritePairs() is not null;
        AddressHoldsPassword = item is { Lead: DatabaseLead.Address } && item.Connection is { Password.Length: > 0 } or { Gap: DatabaseAddressGap.Unread } && vault.ReadField(Name, DatabaseEngines.UrlField)?.Contains("{PASSWORD}", StringComparison.OrdinalIgnoreCase) == false;
        SslText = item is null ? string.Empty : DatabaseForm.SslWords(item.Connection);
        (VersionColumns, VersionRows) = item is { Lead: DatabaseLead.Undecided } ? SideBySide(item) : ([], []);

        foreach (var name in new[] { nameof(VersionsHeading), nameof(VersionsNote), nameof(AddressCopyNote), nameof(AddressSpoken), nameof(EmptyTemplateRows) })
        {
            OnPropertyChanged(name);
        }
    }

    /// <summary>The item's SSL in plain words, in its SSL row.</summary>
    internal string SslText { get; private set; } = string.Empty;

    private (IReadOnlyList<DatabaseVersionColumn> Columns, IReadOnlyList<DatabaseVersionRow> Rows) SideBySide(DatabaseItem item)
    {
        List<DatabaseVersionColumn> columns =
        [
            .. item.Versions.Select(version => new DatabaseVersionColumn(
                version.Source,
                version.Source switch { DatabaseSource.Fields => Strings.TheFields, DatabaseSource.Url => DatabaseEngines.UrlField, _ => Strings.ConnectionString },
                version.Source switch { DatabaseSource.Fields => Strings.HostPortAndTheRest, DatabaseSource.Url => Strings.WhatProgramsGet, _ => Strings.FromAnEarlierPaste },
                Changes.Command(() => UseVersion(version.Source), () => !IsSaving),
                new AsyncRelayCommand(() => CopyConnectionAsync(now => now.Versions.FirstOrDefault(other => other.Source == version.Source)?.Address)))),
        ];
        var first = item.Versions[0].Connection;
        List<DatabaseVersionRow> rows = [];

        // A field that fills in from another can hold a secret, so its row says only whether the versions agree.
        void Add(string label, Func<DatabaseConnection, string> part, Func<DatabaseConnection, DatabaseConnection, bool>? same = null, bool secret = false, bool always = true)
        {
            var read = item.Versions.Select(version => version.Connection).ToList();
            bool Same(DatabaseConnection? one) => one is null || first is null || (same?.Invoke(one, first) ?? string.Equals(part(one), part(first), StringComparison.Ordinal));
            var differs = !read.All(Same);

            if (!always && !differs && read.All(one => one is null || part(one).Length == 0))
            {
                return;
            }

            rows.Add(new DatabaseVersionRow(label, [.. read.Select(one => one is null ? Strings.CantBeRead
                : part(one).Length == 0 ? Strings.NotSet
                : !secret ? DisplayTextSanitizer.Sanitize(part(one)).Text
                : Same(one) ? Strings.TheSavedOne : Strings.AnotherOne)], differs));
        }

        bool Hidden(string stored, string filled) => !string.Equals(stored, filled, StringComparison.Ordinal);
        var held = item.Versions.FirstOrDefault(version => version.Source == DatabaseSource.Fields)?.Connection;
        var stored = item.Stored;

        Add(Strings.Engine, one => one.Engine?.Name ?? string.Empty);
        Add(Strings.Host, one => one.Host, (one, other) => string.Equals(one.Host, other.Host, StringComparison.OrdinalIgnoreCase), held is not null && Hidden(stored.Host, held.Host));
        Add(Strings.Port, one => one.Port, secret: held is not null && Hidden(stored.Port, held.Port));
        Add(Strings.User, one => one.Username, secret: held is not null && Hidden(stored.Username, held.Username));
        Add(Strings.Password, one => one.Password, secret: true);
        Add(Strings.Database, one => one.Database, secret: held is not null && Hidden(stored.Database, held.Database));
        Add(Strings.Ssl, one => one.Engine?.SslOf(one.SslMode, one.Options) is { Does: DatabaseSsl.Unset } ? string.Empty : DatabaseForm.SslWords(one), (one, other) => one.SaysTheSameSsl(other));
        Add(Strings.OtherOptions, one => one.Options, (one, other) => one.SaysTheSameOptions(other), secret: true, always: false);

        if (item.Versions.Any(version => version.Connection is { Gap: not DatabaseAddressGap.None }))
        {
            Add(Strings.AlsoSays, one => one.Gap switch { DatabaseAddressGap.None => string.Empty, DatabaseAddressGap.Tunnel => DatabaseForm.Format(Strings.ThroughServer, one.Tunnel), _ => Strings.AFormOfItsOwn });
        }

        // The same password that a program may misread is what sets the two apart.
        if (item.Versions.Any(version => version is { Source: DatabaseSource.Url, Connection.IsLoose: true }))
        {
            var at = rows.FindIndex(row => row.Label == Strings.Password);
            rows[at] = rows[at] with
            {
                Cells = [.. rows[at].Cells.Select((cell, index) => item.Versions[index].Source == DatabaseSource.Url && cell == Strings.TheSavedOne ? Strings.TheSavedOneNotEncoded : cell)],
                Differs = true,
            };
        }

        return (columns, rows);
    }

    /// <summary>Use this one: Edit with its rows filled from that version, which only Save writes.</summary>
    private void UseVersion(DatabaseSource source) => LeavingFieldForm(() =>
    {
        _chosen = source;

        if (IsEditing)
        {
            FillDatabaseEdit();
        }
        else if (!OpenEdit())
        {
            _chosen = null;
        }
    });

    // Every row of the connection must be one the form can hold as text: a value another app hid, or one that follows another item, keeps its own row.
    private bool FormHoldsTheConnection => Lead is not null && Fields.Where(row => _connectionFields.Take(5).Contains(row.Name, StringComparer.Ordinal)).All(row => row is { ShowsInClear: true, IsReadOnly: false });

    /// <summary>Whether a field is one the database's form writes, so Edit has no row of its own for it.</summary>
    private bool IsConnectionField(string name) => FormHoldsTheConnection && _connectionFields.Contains(name) && (name != DatabaseEngines.ConnectionStringField || Lead is DatabaseLead.Undecided or DatabaseLead.Paste);

    private void OpenDatabaseEdit()
    {
        if (!FormHoldsTheConnection)
        {
            return;
        }

        foreach (var row in Fields.Where(row => IsConnectionField(row.Name)))
        {
            row.RemovedInEdit = true;
        }

        if (Lead != DatabaseLead.Undecided || _chosen is not null)
        {
            FillDatabaseEdit();
        }

        OnPropertyChanged(nameof(VersionsNote));
    }

    private void FillDatabaseEdit()
    {
        if (ReadConnection() is not { } item)
        {
            return;
        }

        var form = new DatabaseForm(_clipboard, NewPassword, OpenGeneratorCommand, _usernames) { ShowsPassword = true, Secrets = EditSecrets };
        form.PasswordReplaced += CloseGeneratorKeepingEdit;
        var byHand = item.Lead == DatabaseLead.Address ? ReadField(DatabaseEngines.UrlField) : null;
        form.Load(byHand is null ? item.Stored : item.Connection, item.EngineName, byHand, withPassword: false);
        form.Opened();

        // A kept address names its own user, which the row shows; showing it changes nothing.
        if (byHand is not null)
        {
            _editOpenedWith.Username = form.Username;
        }

        ReadMovable();
        form.OtherUsers = _movable.Count;

        if (_chosen is { } source && item.Versions.FirstOrDefault(version => version.Source == source) is { } version)
        {
            var fits = source == DatabaseSource.Fields || version.Connection is { Gap: DatabaseAddressGap.None };
            form.Load(source == DatabaseSource.Fields ? item.Stored : version.Connection ?? item.Stored with { Host = string.Empty, Port = string.Empty, Database = string.Empty, SslMode = string.Empty, Options = string.Empty }, version.Connection?.Engine?.Name ?? item.EngineName, fits ? null : version.Address, withPassword: source != DatabaseSource.Fields);
        }

        // An earlier paste goes only once what replaces it is there, its history keeps it and nothing else reads it.
        var paste = item.Versions.Any(other => other.Source == DatabaseSource.Paste);
        var stays = paste ? PasteStays(item) : null;
        _pasteGoes = paste && stays is null;
        List<string> said = [];

        if (_chosen is { } chosen)
        {
            said.Add(chosen switch { DatabaseSource.Fields => Strings.FilledFromTheFields, DatabaseSource.Url => Strings.FilledFromDatabaseUrl, _ => Strings.FilledFromTheConnectionString });
            said.Add(Strings.SavingWritesTheAddress);

            if (item.Versions.Any(other => other.Source == chosen && other.Connection is null) && RowsHeld(item.Stored) is { Length: > 0 } rows)
            {
                said.Add(DatabaseForm.Format(KeepsHistory() ? Strings.SavingTakesRows : Strings.SavingTakesRowsForGood, rows));
            }
        }

        if (stays is { Length: > 0 } || _pasteGoes)
        {
            said.Add(stays ?? Strings.SavingRemovesTheConnectionString);
        }

        if (said.Count > 0)
        {
            form.Say(string.Join(' ', said));
        }

        form.Edited += () =>
        {
            DraftUsername = form.Username;
            SaveLines = [];
            ForgetSolvedProblem();
        };
        DraftUsername = form.Username;
        DatabaseEdit?.Dispose();
        DatabaseEdit = form;
    }

    private static string RowsHeld(DatabaseConnection held) => string.Join(", ", new[]
    {
        (Strings.Host, held.Host), (Strings.Port, held.Port), (Strings.Database, held.Database), (Strings.Ssl, held.SslMode), (Strings.OtherOptions, held.Options),
    }.Where(row => row.Item2.Length > 0).Select(row => row.Item1));

    private bool KeepsHistory()
    {
        using var read = _session.Read();
        return read.Vault?.KeepsNextRevision(Name) ?? true;
    }

    // Why Connection string stays through a save: null when it goes, empty when nothing is to be said.
    private string? PasteStays(DatabaseItem item)
    {
        if (!item.HasSpentPaste && _chosen is null && item.Lead != DatabaseLead.Paste)
        {
            return string.Empty;
        }

        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            return string.Empty;
        }

        try
        {
            if (!vault.KeepsNextRevision(Name))
            {
                return Strings.ConnectionStringStaysNoHistory;
            }

            var change = FieldRenameChange.Preview(vault, Name, DatabaseEngines.ConnectionStringField);
            List<string> users = [.. change?.References ?? [], .. change?.Placeholders ?? []];
            return users.Count > 0 ? DatabaseForm.Format(Strings.ConnectionStringStaysUsedBy, DisplayTextSanitizer.Sanitize(string.Join(", ", users)).Text) : null;
        }
        catch (VaultException e)
        {
            Report(e.Message);
            return string.Empty;
        }
    }

    private void CloseDatabaseEdit()
    {
        var form = DatabaseEdit;
        DatabaseEdit = null;
        _chosen = null;
        _pasteGoes = false;
        form?.Dispose();
    }

    /// <summary>Whether Save writes the connection: a row changed, or the item never said its address follows its fields.</summary>
    private bool WritesConnection => DatabaseEdit is { } form && (form.IsChanged || PasswordChanged || _pasteGoes || (!_followsFields && !form.IsKept && form.ComposeFields().Follows == true));

    /// <summary>The connection's own fields as the edit writes them, and whether the address follows them.</summary>
    private (IEnumerable<FieldEdit> Fields, bool? Follows) ComposeConnection()
    {
        if (DatabaseEdit is not { } form || !WritesConnection)
        {
            return ([], null);
        }

        var held = Fields.Select(row => row.Name).ToHashSet(StringComparer.Ordinal);
        var (written, follows) = form.ComposeFields();
        List<FieldEdit> edits =
        [
            .. written.Where(field => field.Value is not null || held.Contains(field.Field)).Select(field =>
                field.Value is null ? new FieldEdit(field.Field, null) : held.Contains(field.Field) ? new FieldEdit(field.Field, field.Field, field.Value, field.Protect ? true : null) : new FieldEdit(null, field.Field, field.Value, field.Protect, field.Protect ? null : FieldType.Text)),
        ];

        // An empty form replaces no earlier paste.
        if (_pasteGoes && written.Any(field => field is { Field: DatabaseEngines.UrlField, Value: not null }))
        {
            edits.Add(new FieldEdit(DatabaseEngines.ConnectionStringField, null));
        }

        return (edits, follows);
    }

    private sealed class AddressReveal(EntryDetailViewModel owner) : IRevealSource
    {
        public int MaskedLength => EntryFieldRow.MaskWidth;

        public event EventHandler? Changed
        {
            add => owner.Changed += value;
            remove => owner.Changed -= value;
        }

        public string? Reveal() => owner.ReadConnection() is { } item ? item.Lead == DatabaseLead.Paste ? item.Versions[^1].Address : item.Address : null;

        public void Conceal()
        {
        }
    }
}
