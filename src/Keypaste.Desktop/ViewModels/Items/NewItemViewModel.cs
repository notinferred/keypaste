using System.Collections.ObjectModel;
using Keypaste.Core;
using Keypaste.Core.Browser;
using Keypaste.Core.Ownership;
using Keypaste.Core.Totp;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Generator;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>
/// New item: the chosen template's form, its preset fields and any other, saved in the
/// vault in view, in the folder the list showed or in No folder, and created in one change with no history item.
/// </summary>
/// <remarks>
/// A secret it takes, a password, an API key's value or a one-time code's setup, lives in a <see cref="SecretField"/> and is
/// read once, when Save is pressed. A database's or a server's host is a plain custom field named
/// <see cref="HostField"/>, since KeePass has no standard field for one. A pasted connection string fills the fields and is
/// kept whole too, as a Secret, since it is what the person had.
/// </remarks>
internal sealed partial class NewItemViewModel : ObservableObject, IItemForm
{
    /// <summary>The custom field a database's or a server's host is kept in.</summary>
    internal const string HostField = IndexedEntry.HostField;

    /// <summary>The custom fields a database keeps its port, database name and other settings in.</summary>
    internal const string PortField = DatabaseEngines.PortField;

    internal const string DatabaseField = DatabaseEngines.DatabaseField;

    internal const string OptionsField = KindFieldNames.Options;

    /// <summary>The Secret field a database keeps its connection string in, whole, as it was pasted or typed.</summary>
    internal const string ConnectionStringField = DatabaseEngines.ConnectionStringField;

    /// <summary>The plain field a database user's item says what the user is for in.</summary>
    internal const string AccessField = KindFieldNames.Access;

    private const string _keyNameRule = "Name the key as a project reads it: capitals, digits and _, such as OPENAI_API_KEY.";

    private ItemTemplate? _template;
    private string _presetTitle = string.Empty;
    private string _presetUsername = string.Empty;
    private string _presetUrl = string.Empty;
    private string _presetHost = string.Empty;
    private IReadOnlyList<(string Name, string Value)> _presetFields = [];
    private string _folder = string.Empty;
    private bool _closed;
    private bool _titleRefused;
    private string? _titleRefusal;
    private bool _keyNameRefused;
    // A new item's password starts empty, waiting for one typed or Generate (DESIGN, New item: fields empty with placeholders).
    private bool _generatePassword;
    private bool _takesSetupKey;
    private RelayCommand? _addSetupKey;

    private readonly AppVaultSession _vault;
    private readonly SessionLifetime? _unlock;
    private readonly DroppedEdit? _identity;
    private ClipboardCountdown _clipboard;
    private bool _saveFailed;
    private bool _hasUsername;
    private bool _hasPassword;
    private bool _hasUrl;
    private bool _hasOneTimeCode;
    private bool _hasNotes;
    private bool _hasHost;
    private bool _hasEngine;
    private bool _hasConnectionString;
    private bool _hasKey;
    private GeneratorPopoverViewModel? _generatorPopover;
    private UsernameSuggestions _usernames;

    /// <param name="vault">The vault in view, which it is saved in.</param>
    /// <param name="clipboard">What the masked fields paste from.</param>
    /// <param name="template">The template whose form opens.</param>
    internal NewItemViewModel(AppVaultSession vault, ClipboardCountdown clipboard, ItemTemplate template)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(clipboard);

        _vault = vault;
        _unlock = vault.Lifetime;
        _identity = vault.Identity is { } identity ? new DroppedEdit(null, null, identity.Key) : null;
        _clipboard = clipboard;

        using (var read = vault.Read())
        {
            _usernames = new UsernameSuggestions(read.Vault);
        }

        TitlePaste = new OneLinePaste(clipboard);
        UsernamePaste = new OneLinePaste(clipboard);
        UrlPaste = new OneLinePaste(clipboard);
        HostPaste = new OneLinePaste(clipboard);
        KeyNamePaste = new OneLinePaste(clipboard);
        Password = new SecretField(clipboard);
        KeyValue = new SecretField(clipboard);
        OneTimeCode = new SecretField(clipboard);
        ConnectionString = new SecretField(clipboard);
        ConnectionString.Pasted += (_, _) => FillFromConnectionString();
        ConnectionString.PropertyChanged += (_, _) => OnPropertyChanged(nameof(ShowsConnectionStringHelp));
        OneTimeCode.PropertyChanged += (_, _) => OnPropertyChanged(nameof(TakesSetupKey));
        GenerateCommand = new RelayCommand(Generate);
        OpenGeneratorCommand = new RelayCommand(OpenGenerator, () => ShowsPassword);
        CloseGeneratorCommand = new RelayCommand(CloseGenerator);
        AddFieldCommand = new RelayCommand(AddField);
        SwitchTemplateCommand = new RelayCommand<ItemTemplate>(SwitchTemplate, template => _template is { } now && now != template);

        // A password Generate filled stops being regenerated once the person types or pastes over it.
        Password.GeneratedValueReplaced += (_, _) => SetProperty(ref _generatePassword, false, nameof(GeneratePassword));
        Password.PropertyChanged += (_, _) => RefreshDatabaseUrl();
        Generator.PropertyChanged += (_, _) =>
        {
            if (_generatePassword && ShowsPassword)
            {
                FillPassword();
            }
        };

        ChooseTemplate(template);
    }

    /// <summary>Whether the one-time code's row takes its setup key: once Add setup key… is pressed, or while it holds one.</summary>
    internal bool TakesSetupKey => _takesSetupKey || OneTimeCode.HasValue;

    /// <summary>Add setup key…, in the one-time code's row: the row's masked input, holding the keyboard.</summary>
    internal RelayCommand AddSetupKeyCommand => _addSetupKey ??= new RelayCommand(() =>
    {
        _takesSetupKey = true;
        OnPropertyChanged(nameof(TakesSetupKey));
    });

    /// <summary>Where the item will be, as Details says it, keeping the vault name when several are open.</summary>
    internal string LocationLine => Folder.Length > 0 ? $"{Strings.Folders} › {Folder}"
        : VaultName is { } vault ? $"{vault} › {Strings.NoFolder}" : Strings.NoFolder;

    /// <summary>The group path of the folder the list showed as the form opened, which the item is saved in; empty for No folder. It follows the folder's rename and deletion.</summary>
    internal string Folder
    {
        get => _folder;
        set
        {
            if (SetProperty(ref _folder, value))
            {
                OnPropertyChanged(nameof(LocationLine));
            }
        }
    }

    /// <summary>The name of the vault it is saved in while several are open; null while there is no other.</summary>
    internal string? VaultName { get; init; }

    private void ChooseTemplate(ItemTemplate template)
    {
        _template = template;
        var choice = TemplateChoice.Of(template);
        ApplyTemplate(choice);

        if (template == ItemTemplate.Database)
        {
            Generator.LeaveOutSymbolsForDatabase();
        }

        if (_hasPassword && _generatePassword)
        {
            FillPassword();
        }

        OnPropertyChanged(nameof(Template));
        OnPropertyChanged(nameof(SelectedTemplate));
        OnPropertyChanged(nameof(HostExample));
    }

    /// <summary>A kind in the menu the item's icon opens: switches the form to that kind's template, carrying over what was filled in.</summary>
    internal RelayCommand<ItemTemplate> SwitchTemplateCommand { get; }

    /// <summary>The kinds the item's icon offers: every template, the one it has marked.</summary>
    internal IReadOnlyList<NewItemKindOption> SwitchTemplates =>
        [.. TemplateChoice.All.Select(choice => new NewItemKindOption(choice.Label, choice.Template == _template ? "check" : choice.Icon, choice.Template, SwitchTemplateCommand))];

    /// <summary>What the item's icon is called, such as "Change kind: Login".</summary>
    internal string ChangeKindSpoken => UseText.ChangeKind(SelectedTemplate?.Label ?? string.Empty);

    private List<string> _carried = [];

    private string _carriedFrom = string.Empty;

    /// <summary>
    /// The line under the title naming what a switch kept from the kind before, such as "Kept from Login: Website, One-time code."; empty when
    /// nothing was.
    /// </summary>
    internal string CarriedOver => _carried.Count > 0
        ? UseText.KeptFrom(_carriedFrom, string.Join(", ", _carried))
        : string.Empty;

    internal bool HasCarriedOver => CarriedOver.Length > 0;

    /// <summary>
    /// Switches the form to <paramref name="template"/>'s fields. What was filled in stays: a standard field in its row, a template's field in the
    /// new kind's field of the same name, and any other as a custom field of its own type, a hidden one moved masked; empty fields follow the new kind.
    /// </summary>
    private void SwitchTemplate(ItemTemplate template)
    {
        if (_template is not { } from || from == template)
        {
            return;
        }

        var was = TemplateChoice.Of(from);
        var next = TemplateChoice.Of(template);
        List<string> carried = [];
        List<NewItemCustomField> moved = [];
        CloseGenerator();

        // A template's own fields: the filled ones wait for the next kind's rows, the empty ones go with their kind.
        foreach (var preset in CustomFields.Where(custom => custom.IsPreset).ToList())
        {
            CustomFields.Remove(preset);

            if (preset.IsFilled)
            {
                moved.Add(preset);
            }
            else
            {
                preset.Dispose();
            }
        }

        // Rows only some kinds keep: a host, a database's engine and connection string, an API key.
        if (!next.Fields.Contains(NewItemField.Username) && Username.Trim().Length > 0 && Username.Trim() != _presetUsername)
        {
            carried.Add(was.UsernameLabel);
        }

        var host = Host.Trim();
        var keepsHost = template is ItemTemplate.Database or ItemTemplate.Server;

        if (!keepsHost && host.Length > 0)
        {
            var field = new NewItemCustomField(false, RemoveCustomField, _clipboard, Secrets, AddPastedFields) { IsCarried = true, Name = HostField };
            field.TypeChoice = FieldTypeChoice.Of(FieldType.Text);
            field.Value = host;
            CustomFields.Add(field);
            carried.Add(HostField);
            Host = string.Empty;
        }

        if (template != ItemTemplate.Database && ConnectionString.HasValue)
        {
            var field = new NewItemCustomField(true, RemoveCustomField, _clipboard, Secrets, AddPastedFields) { IsCarried = true, Name = ConnectionStringField };
            field.Secret.TakeFrom(ConnectionString);
            CustomFields.Add(field);
            carried.Add(ConnectionStringField);
        }

        ConnectionString.Clear();
        ConnectionStringNote = null;

        if (template != ItemTemplate.ApiKey && KeyValue.HasValue)
        {
            var name = KeyName.Trim();
            var field = new NewItemCustomField(true, RemoveCustomField, _clipboard, Secrets, AddPastedFields) { IsCarried = true, Name = name.Length > 0 ? name : Strings.Key };
            field.Secret.TakeFrom(KeyValue);
            CustomFields.Add(field);
            carried.Add(field.Name);
        }

        if (template != ItemTemplate.ApiKey)
        {
            KeyName = string.Empty;
            KeyValue.Clear();
            KeyValueProblem = null;
        }

        // A password the person entered stays; one keypaste generated follows the next kind, as a new form of it would start.
        var typedPassword = _hasPassword && Password.HasValue && !Password.IsGenerated;
        _hasUsername = next.Fields.Contains(NewItemField.Username) || Username.Trim().Length > 0;
        _hasPassword = next.Fields.Contains(NewItemField.Password) || typedPassword;
        _hasUrl = next.Fields.Contains(NewItemField.Url) || Url.Trim().Length > 0;
        _hasOneTimeCode = next.Fields.Contains(NewItemField.OneTimeCode) || OneTimeCode.HasValue;
        _hasNotes = next.Fields.Contains(NewItemField.Notes) || Notes.Trim().Length > 0;
        _hasHost = keepsHost;
        _hasEngine = template == ItemTemplate.Database;
        _hasConnectionString = template == ItemTemplate.Database;
        _hasKey = template == ItemTemplate.ApiKey;

        // A standard field the next kind's template leaves out keeps its row, since every KeePass item has one.
        carried.AddRange(new (bool Kept, NewItemField Field, string Label)[]
        {
            (typedPassword, NewItemField.Password, Strings.Password),
            (Url.Trim().Length > 0 && Url.Trim() != _presetUrl, NewItemField.Url, Strings.Website),
            (OneTimeCode.HasValue, NewItemField.OneTimeCode, Strings.OneTimeCode),
            (Notes.Trim().Length > 0, NewItemField.Notes, Strings.Notes),
        }.Where(standard => standard.Kept && !next.Fields.Contains(standard.Field)).Select(standard => standard.Label));

        _template = template;

        foreach (var preset in next.CustomFields)
        {
            AddPreset(preset);
        }

        foreach (var field in moved)
        {
            var into = CustomFields.FirstOrDefault(custom => custom.IsPreset && custom.Name == field.Name && (custom.IsProtected || !field.IsProtected));

            if (into is not null)
            {
                into.Take(field);
            }
            else
            {
                // A template's field is written with no type of its own, so a carried one is typed as a new field is, a hidden one always Secret.
                var type = field.IsProtected ? FieldType.Secret : FieldTypeGuesser.Guess(field.Name, field.Value, isProtected: false);
                var custom = new NewItemCustomField(FieldTypeChoice.Masks(type), RemoveCustomField, _clipboard, Secrets, AddPastedFields) { IsCarried = true };
                CustomFields.Add(custom);
                custom.Carry(field, type);
                custom.ValueChanged += RefreshDatabaseUrl;
                carried.Add(field.Name);
            }

            field.Dispose();
        }

        if (_hasEngine)
        {
            Engine ??= DatabaseEngines.All[0];
            Generator.LeaveOutSymbolsForDatabase();
        }
        else
        {
            Engine = null;

            if (from == ItemTemplate.Database)
            {
                Generator.TakeBackSymbols();
            }
        }

        if (!typedPassword)
        {
            // A generated password follows the next kind, as Generate filled it; a Wi-Fi network's is the one its router already has, so it waits to be typed.
            SetProperty(ref _generatePassword, _generatePassword && template != ItemTemplate.Wifi, nameof(GeneratePassword));

            if (_hasPassword && _generatePassword)
            {
                FillPassword();
            }
            else
            {
                Password.Clear();
            }
        }

        _carried = carried;
        _carriedFrom = was.Label;
        ShowCarried();
        OnPropertyChanged(nameof(Template));
        OnPropertyChanged(nameof(SelectedTemplate));
        OnPropertyChanged(nameof(SwitchTemplates));
        OnPropertyChanged(nameof(ChangeKindSpoken));
        OnPropertyChanged(nameof(HostExample));
        SwitchTemplateCommand.NotifyCanExecuteChanged();
        FieldsChanged();
    }

    /// <summary>Says what a switch carried over, in the line under the title.</summary>
    private void ShowCarried()
    {
        OnPropertyChanged(nameof(CarriedOver));
        OnPropertyChanged(nameof(HasCarriedOver));
    }

    /// <summary>
    /// Starts a login for the page a browser asked from: the page's site as its title, its origin as its website and the username
    /// this vault uses most, none of which counts as a draft until changed.
    /// </summary>
    /// <param name="page">What the browser's address for the page gives.</param>
    /// <param name="handBack">What Save and Cancel do once the form closes, to put the browser back in front, or null for nothing; it must not hold the shell, which the form can outlive.</param>
    /// <param name="awaitsClick">Whether the browser still has the keyboard.</param>
    internal void StartFrom(NewLoginPage page, Action? handBack, bool awaitsClick)
    {
        ArgumentNullException.ThrowIfNull(page);

        if (page.Title.Length > 0)
        {
            _presetTitle = page.Title;
            Title = page.Title;
        }

        _presetUrl = page.Website;
        Url = page.Website;
        _presetUsername = _usernames.MostUsed ?? string.Empty;
        Username = _presetUsername;
        HandBack = handBack;
        AwaitsClick = awaitsClick;
    }

    /// <summary>Whether the form came up over the browser, which has the keyboard until the person clicks the window.</summary>
    [ObservableProperty]
    internal partial bool AwaitsClick { get; set; }

    /// <summary>What closing this form by Save or Cancel does after it closes, for a form the browser asked for; null otherwise.</summary>
    internal Action? HandBack { get; private set; }

    private static readonly string[] _fieldProperties =
    [
        nameof(ShowsUsername), nameof(ShowsPassword), nameof(ShowsUrl), nameof(ShowsOneTimeCode), nameof(ShowsHost), nameof(ShowsEngine), nameof(ShowsKey), nameof(ShowsConnectionString), nameof(ShowsConnectionStringHelp),
        nameof(ShowsNotes),
        nameof(PresetCustomFields), nameof(TrailCustomFields), nameof(AddedCustomFields),
    ];

    /// <summary>The template's own custom fields drawn above the username, such as a card's Number or a database's Port.</summary>
    internal IReadOnlyList<NewItemCustomField> PresetCustomFields => [.. CustomFields.Where(custom => custom.IsPreset && !custom.Trails)];

    /// <summary>The template's own custom fields drawn under the password, such as a database's SSL mode and DATABASE_URL.</summary>
    internal IReadOnlyList<NewItemCustomField> TrailCustomFields => [.. CustomFields.Where(custom => custom.IsPreset && custom.Trails)];

    /// <summary>The fields the person added, under Custom fields.</summary>
    internal IReadOnlyList<NewItemCustomField> AddedCustomFields => [.. CustomFields.Where(custom => !custom.IsPreset)];

    /// <summary>Add field: starts an empty row, whose name and value guess its type.</summary>
    internal RelayCommand AddFieldCommand { get; }

    /// <summary>The fields the person added, in the order they were added.</summary>
    internal ObservableCollection<NewItemCustomField> CustomFields { get; } = [];

    internal bool ShowsNotes => _hasNotes;

    private void ApplyTemplate(TemplateChoice choice)
    {
        _hasUsername = choice.Fields.Contains(NewItemField.Username);
        _hasPassword = choice.Fields.Contains(NewItemField.Password);
        _hasUrl = choice.Fields.Contains(NewItemField.Url);
        _hasOneTimeCode = choice.Fields.Contains(NewItemField.OneTimeCode);
        _hasNotes = choice.Fields.Contains(NewItemField.Notes);
        _hasHost = choice.Template is ItemTemplate.Database or ItemTemplate.Server;
        _hasEngine = choice.Template == ItemTemplate.Database;
        _hasConnectionString = choice.Template == ItemTemplate.Database;
        _hasKey = choice.Template == ItemTemplate.ApiKey;

        foreach (var preset in choice.CustomFields)
        {
            AddPreset(preset);
        }

        if (_hasEngine)
        {
            Engine = DatabaseEngines.All[0];
        }

        FieldsChanged();
    }

    private NewItemCustomField AddPreset(PresetField preset)
    {
        var field = new NewItemCustomField(preset, trails: SelectedTemplate?.Trail.Contains(preset) == true, RemoveCustomField, _clipboard, Secrets, AddPastedFields);
        // A protected field, such as Options, holds its value masked, and the URL is built from it too.
        field.ValueChanged += RefreshDatabaseUrl;
        CustomFields.Add(field);
        RefreshDatabaseUrl();
        return field;
    }

    private void FieldsChanged()
    {
        foreach (var name in _fieldProperties)
        {
            OnPropertyChanged(name);
        }

        RefreshDatabaseUrl();
        OpenGeneratorCommand.NotifyCanExecuteChanged();
    }

    private void AddField()
    {
        CustomFields.Add(new NewItemCustomField(false, RemoveCustomField, _clipboard, Secrets, AddPastedFields));
        FieldsChanged();
    }

    /// <summary>
    /// Fills the host, port, user, password, database and options from the connection string just pasted, adding a row for options
    /// when it has some; the string stays whole in its row, and one it cannot read fills nothing and says so.
    /// </summary>
    private void FillFromConnectionString()
    {
        var parts = DatabaseConnection.TryParse(ConnectionString.Compose());

        if (parts is null)
        {
            ConnectionStringNote = Strings.ConnectionStringNotRead;
            return;
        }

        ConnectionStringNote = null;
        Host = parts.Host;

        if (DatabaseEngines.ForScheme(parts.Scheme) is { } engine)
        {
            Engine = engine;
        }

        var (sslMode, options) = DatabaseEngines.TakeSslMode(parts);
        FillCustomField(PortField, parts.Port);
        FillCustomField(DatabaseField, parts.Database);
        FillCustomField(DatabaseEngines.SslModeField, sslMode);
        FillCustomField(OptionsField, options);

        if (parts.Username.Length > 0)
        {
            Username = parts.Username;
        }

        if (parts.Password.Length > 0)
        {
            CloseGenerator();
            Password.Replace(parts.Password);
        }

        FieldsChanged();
    }

    private void FillCustomField(string name, string value)
    {
        var field = CustomFields.FirstOrDefault(custom => custom.IsPreset && custom.Name == name);

        if (field is null && value.Length > 0)
        {
            field = AddPreset(SelectedTemplate?.Preset(name) ?? new PresetField(name, false));
        }

        field?.Fill(value);
    }

    /// <summary>What times how long the values of a paste under review show.</summary>
    internal TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>Runs a timer's work on the window's thread.</summary>
    internal Action<Action> Post { get; init; } = run => run();

    /// <summary>Hides and shows the values of a paste under review, the form's only ones drawn in the clear, as an item's Edit does its secrets.</summary>
    internal ShownSecrets Secrets => _secrets ??= new ShownSecrets(Clock, run => Post(run));

    private ShownSecrets? _secrets;

    // Add N fields: each pasted line after the first is a field of its own, under the one it was pasted into.
    private void AddPastedFields(NewItemCustomField pasted, IReadOnlyList<PastedLine> lines)
    {
        var at = CustomFields.IndexOf(pasted);

        foreach (var line in lines)
        {
            CustomFields.Add(new NewItemCustomField(false, RemoveCustomField, _clipboard, Secrets, AddPastedFields));
            CustomFields.Move(CustomFields.Count - 1, ++at);
            CustomFields[at].Take(line, typing: false);
        }

        FieldsChanged();
    }

    private void RemoveCustomField(NewItemCustomField field)
    {
        CustomFields.Remove(field);
        field.Dispose();
        FieldsChanged();
    }

    internal RelayCommand OpenGeneratorCommand { get; }

    internal RelayCommand CloseGeneratorCommand { get; }

    /// <summary>The generator opened from the password field, or null while it is closed.</summary>
    internal GeneratorPopoverViewModel? GeneratorPopover
    {
        get => _generatorPopover;
        private set
        {
            if (SetProperty(ref _generatorPopover, value))
            {
                OnPropertyChanged(nameof(HasGeneratorPopover));
            }
        }
    }

    internal bool HasGeneratorPopover
    {
        get => _generatorPopover is not null;
        set
        {
            if (!value)
            {
                CloseGenerator();
            }
        }
    }

    private void OpenGenerator()
    {
        if (GeneratorPopover is not null)
        {
            return;
        }

        GeneratorPopover = new GeneratorPopoverViewModel(_clipboard, Generator, Password, KeepGeneratedAsync, UseGenerated, CloseGenerator, GeneratorPreferences, database: _template == ItemTemplate.Database);
    }

    private Task<string?> KeepGeneratedAsync(SecretField value) =>
        GeneratorHistoryViewModel.KeepAsync(_vault, value, null);

    private void UseGenerated(SecretField value)
    {
        SetProperty(ref _generatePassword, true, nameof(GeneratePassword));
        Password.TakeFrom(value);
    }

    private void CloseGenerator()
    {
        var panel = GeneratorPopover;
        GeneratorPopover = null;
        panel?.Dispose();
    }

    /// <summary>The template the form is for: the one it opened with, or the kind it was switched to.</summary>
    internal ItemTemplate? Template => _template;

    internal TemplateChoice? SelectedTemplate => _template is { } template ? TemplateChoice.Of(template) : null;

    internal bool ShowsUsername => _hasUsername;

    internal bool ShowsPassword => _hasPassword;

    internal bool ShowsUrl => _hasUrl;

    internal bool ShowsOneTimeCode => _hasOneTimeCode;

    internal bool ShowsHost => _hasHost;

    /// <summary>Whether the database's Connection string row shows, where pasting a string fills the rows under it.</summary>
    internal bool ShowsConnectionString => _hasConnectionString;

    /// <summary>A database's whole connection string, kept as a Secret since it holds the password.</summary>
    internal SecretField ConnectionString { get; }

    /// <summary>Why the string pasted filled nothing, or null; it names no part of the string.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasConnectionStringNote), nameof(ShowsConnectionStringHelp))]
    internal partial string? ConnectionStringNote { get; private set; }

    internal bool HasConnectionStringNote => ConnectionStringNote is not null;

    /// <summary>Whether the connection string's row says what pasting one does: while it is empty and nothing is wrong with it.</summary>
    internal bool ShowsConnectionStringHelp => ShowsConnectionString && !ConnectionString.HasValue && !HasConnectionStringNote;

    /// <summary>An example host: a database's or a server's port has its own row, so its host goes without one.</summary>
    internal string HostExample => _template == ItemTemplate.Database ? "db.example.com" : "server.example.com";

    /// <summary>Whether a database's Engine row shows, the menu that gives its DATABASE_URL its scheme.</summary>
    internal bool ShowsEngine => _hasEngine;

    /// <summary>The database's engine, or null for any other kind.</summary>
    [ObservableProperty]
    internal partial DatabaseEngine? Engine { get; set; }

    partial void OnEngineChanged(DatabaseEngine? value)
    {
        if (CustomFields.FirstOrDefault(custom => custom.IsPreset && custom.Name == PortField) is { } port && SelectedTemplate?.Preset(PortField) is not null)
        {
            port.ShowExample(value?.DefaultPort);
        }

        RefreshDatabaseUrl();
    }

    partial void OnHostChanged(string value)
    {
        HostPaste.Forget();
        RefreshDatabaseUrl();
    }

    partial void OnUsernameChanged(string value)
    {
        UsernamePaste.Forget();
        RefreshDatabaseUrl();
    }

    partial void OnUrlChanged(string value) => UrlPaste.Forget();

    /// <summary>What a paste into each box of one line does.</summary>
    internal OneLinePaste TitlePaste { get; }

    internal OneLinePaste UsernamePaste { get; }

    internal OneLinePaste UrlPaste { get; }

    internal OneLinePaste HostPaste { get; }

    internal OneLinePaste KeyNamePaste { get; }

    /// <summary>
    /// Gives the DATABASE_URL field what Save writes there: placeholders that fill in from the item's own fields when the URL leaves
    /// keypaste, for each part the form holds.
    /// </summary>
    private void RefreshDatabaseUrl()
    {
        if (CustomFields.FirstOrDefault(custom => custom.IsBuilt) is { } field && DatabaseUrl() is { } url)
        {
            field.Value = url;
        }
    }

    /// <summary>The DATABASE_URL Save writes, or null while there is no engine to give it a scheme.</summary>
    private string? DatabaseUrl()
    {
        if (!_hasEngine || Engine is not { } engine)
        {
            return null;
        }

        string Held(string name) => CustomFields.FirstOrDefault(custom => custom.IsPreset && custom.Name == name)?.ComposeValue().Trim() ?? string.Empty;
        bool Holds(string name) => Held(name).Length > 0;

        return DatabaseEngines.UrlTemplate(
            engine,
            new DatabaseUrlParts(
                _hasUsername && Username.Trim().Length > 0,
                _hasPassword && (Password.HasValue || _generatePassword),
                Holds(PortField),
                Holds(DatabaseField),
                Holds(DatabaseEngines.SslModeField))
            {
                TurnsTlsOff = DatabaseEngines.TurnsTlsOff(Held(DatabaseEngines.SslModeField)),
                Options = Held(OptionsField),
            });
    }

    /// <summary>
    /// Starts another user's item on the server <paramref name="server"/> names, as Add another user… does: its engine, host,
    /// port, database and SSL mode copied, its user and password left for the person, so nothing secret is copied.
    /// </summary>
    internal void StartAsUserOf(ServerConnection server)
    {
        ArgumentNullException.ThrowIfNull(server);

        if (DatabaseEngines.Named(server.Engine) is { } engine)
        {
            Engine = engine;
        }

        Host = server.Host;
        FillCustomField(PortField, server.Port);
        FillCustomField(DatabaseField, server.Database);
        FillCustomField(DatabaseEngines.SslModeField, server.SslMode);
        GeneratePassword = false;
        _presetHost = Host;
        _presetFields = [.. CustomFields.Select(custom => (custom.Name, custom.Value))];
        FieldsChanged();
    }

    internal bool ShowsKey => _hasKey;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TitleProblem), nameof(HasTitleProblem))]
    internal partial string Title { get; set; } = string.Empty;

    /// <summary>Why the title typed cannot be used, or null; an empty one only once Save is pressed on it.</summary>
    internal string? TitleProblem =>
        !HasTitle
            ? (_titleRefused ? "An item needs a title. Type one." : null)
            : EntryNameSanitizer.Sanitize(Title.Trim()) is { WasAltered: true } sanitized
                ? $"That is not a name keypaste will create. Try '{sanitized.Text}'."
                : _titleRefusal;

    /// <summary>Raised with the part Save refused, and the field when it is one's row, so the view gives it the keyboard.</summary>
    internal event Action<NewItemPart, NewItemCustomField?>? Refused;

    private void Refuse(NewItemPart part, NewItemCustomField? field = null) => Refused?.Invoke(part, field);

    partial void OnTitleChanged(string value)
    {
        _titleRefused = false;
        _titleRefusal = null;
        TitlePaste.Forget();
    }

    internal bool HasTitleProblem => TitleProblem is not null;

    private bool HasTitle => Title.Trim().Length > 0;

    /// <summary>
    /// What leaving would lose: anything typed, or the whole item once a save of it failed, and never what the template or the browser's page
    /// preset or a password keypaste generated; nothing while it is being saved, which lands whether or not the form stays.
    /// </summary>
    internal string? UnsavedDraft =>
        IsSaving ? null :
        _saveFailed
        || Title.Trim() != _presetTitle
        || Username.Trim() != _presetUsername
        || Url.Trim() != _presetUrl
        || Host.Trim() != _presetHost
        || new[] { KeyName, Notes }.Any(text => text.Trim().Length > 0)
        || CustomFields.Any(custom => custom.HoldsDraft && !_presetFields.Contains((custom.Name, custom.Value)))
        || KeyValue.HasValue
        || OneTimeCode.HasValue
        || ConnectionString.HasValue
        || (Password.HasValue && !Password.IsGenerated)
            ? _draftName
            : null;

    /// <inheritdoc/>
    public bool IsLockedOut => _unlock is not { IsLive: true };

    /// <inheritdoc/>
    public DroppedEdit? DraftIfClosed => !IsSaving && UnsavedDraft is not null ? _identity : null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SuggestedUsernames), nameof(SuggestedUsernamesSpoken))]
    internal partial string Username { get; set; } = string.Empty;

    /// <summary>The usernames this vault already uses that hold what is typed, which the username box offers; choosing one fills it.</summary>
    internal IReadOnlyList<string> SuggestedUsernames => _usernames.Matching(Username);

    /// <summary>What the username box's list holds for a text, by the same rule as <see cref="SuggestedUsernames"/>.</summary>
    internal Func<string, IReadOnlyList<string>> SuggestUsernames => _usernames.Matching;

    internal string? SuggestedUsernamesSpoken => UsernameSuggestions.Spoken(Username, SuggestedUsernames);

    /// <summary>Every username this vault uses, the username box's items, which it narrows as one is typed.</summary>
    internal IReadOnlyList<string> UsedUsernames => _usernames.Used;

    [ObservableProperty]
    internal partial string Url { get; set; } = string.Empty;

    [ObservableProperty]
    internal partial string Host { get; set; } = string.Empty;

    /// <summary>An API key's name, as the environment variable a project would read it under.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KeyNameProblem), nameof(HasKeyNameProblem))]
    internal partial string KeyName { get; set; } = string.Empty;

    /// <summary>Why the key name typed cannot be used, or null; an empty one only once Save is pressed on it.</summary>
    internal string? KeyNameProblem =>
        (KeyName.Trim().Length > 0 || _keyNameRefused) && !EnvConvention.IsEnvNamedField(KeyName.Trim()) ? _keyNameRule : null;

    partial void OnKeyNameChanged(string value)
    {
        _keyNameRefused = false;
        KeyNamePaste.Forget();
    }

    internal bool HasKeyNameProblem => KeyNameProblem is not null;

    [ObservableProperty]
    internal partial string Notes { get; set; } = string.Empty;

    /// <summary>Whether the password field holds a generated password, which it does unless the person enters their own.</summary>
    internal bool GeneratePassword
    {
        get => _generatePassword;
        set
        {
            if (!SetProperty(ref _generatePassword, value))
            {
                return;
            }

            if (value)
            {
                FillPassword();
            }
            else
            {
                Password.Clear();
            }
        }
    }

    /// <summary>Generate, beside the password: a new generated password, replacing what the field holds.</summary>
    internal RelayCommand GenerateCommand { get; }

    internal DesktopPreferences? GeneratorPreferences { get; init; }

    internal GeneratorViewModel Generator { get; } = new();

    /// <summary>The password: generated, or typed or pasted once <see cref="GeneratePassword"/> is off.</summary>
    internal SecretField Password { get; }

    /// <summary>An API key's value.</summary>
    internal SecretField KeyValue { get; }

    /// <summary>Why Save refused the key's value, or null; it names no value.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasKeyValueProblem))]
    internal partial string? KeyValueProblem { get; private set; }

    internal bool HasKeyValueProblem => KeyValueProblem is not null;

    /// <summary>The item's one-time code: its setup key or <c>otpauth://totp/</c> link, kept as its TOTP; empty for none.</summary>
    internal SecretField OneTimeCode { get; }

    /// <summary>Why Save refused the one-time code, or null; it names no value.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOneTimeCodeProblem))]
    internal partial string? OneTimeCodeProblem { get; private set; }

    internal bool HasOneTimeCodeProblem => OneTimeCodeProblem is not null;

    /// <summary>Where why a Save wrote nothing is said, when it isn't a field's own problem: the window's floating notice.</summary>
    internal Action<string, ToastTone>? Toast { get; set; }

    /// <summary>Shows the item a save made, on the screen the form is on when it lands.</summary>
    internal Action<EntryName>? Created { get; set; }

    /// <inheritdoc/>
    public AppVaultSession SavesIn => _vault;

    /// <inheritdoc/>
    public string? UnsavedChanges => UnsavedDraft;

    /// <inheritdoc/>
    public string? ChangesBeingSaved => IsWriting ? _draftName : null;

    private const string _draftName = "this new item";

    /// <inheritdoc/>
    public bool IsWriting => IsSaving;

    /// <inheritdoc/>
    public Task WriteEnded => _writeEnded.Task;

    private TaskCompletionSource _writeEnded = Ended();

    private static TaskCompletionSource Ended()
    {
        var ended = new TaskCompletionSource();
        ended.SetResult();
        return ended;
    }

    // Set while the form waits off the screen for its save.
    private Action<bool>? _saveEnded;

    /// <inheritdoc/>
    public void WaitOffScreen(Action<string, ToastTone> say, Action<bool> saveEnded)
    {
        CloseGenerator();
        Toast = say;
        _saveEnded = saveEnded;
    }

    /// <summary>Follows the form to the screen that shows it now, whose clipboard and notices it uses from then on.</summary>
    internal void MoveTo(ClipboardCountdown clipboard, Action<string, ToastTone>? toast)
    {
        CloseGenerator();
        _clipboard = clipboard;
        Toast = toast;
        _saveEnded = null;
    }

    /// <summary>Whether the item is being written, while the form takes no more typing.</summary>
    [ObservableProperty]
    internal partial bool IsSaving { get; private set; }

    /// <summary>Why the field types the item was made with could not be recorded on this computer, or null once they were.</summary>
    internal string? TypesUnrecorded { get; private set; }

    /// <summary>Creates the item in the vault in view, with one core call and one save.</summary>
    /// <returns>The item's name, or null when it was refused and its field or the floating notice says why; nothing is written then.</returns>
    internal async Task<EntryName?> CreateAsync()
    {
        var title = Title.Trim();

        if (title.Length == 0)
        {
            _titleRefused = true;
            OnPropertyChanged(nameof(TitleProblem));
            OnPropertyChanged(nameof(HasTitleProblem));
            Refuse(NewItemPart.Title);
            return null;
        }

        if (HasTitleProblem)
        {
            Refuse(NewItemPart.Title);
            return null;
        }

        // A title or place core refuses is the title's own problem, said under it.
        if (!Vault.IsCreatable(new EntryName(Folder, title), out var refused))
        {
            _titleRefusal = refused;
            OnPropertyChanged(nameof(TitleProblem));
            OnPropertyChanged(nameof(HasTitleProblem));
            Refuse(NewItemPart.Title);
            return null;
        }

        List<FieldWrite> fields = [];

        if (ShowsKey)
        {
            var key = KeyName.Trim();

            if (!EnvConvention.IsEnvNamedField(key))
            {
                _keyNameRefused = true;
                OnPropertyChanged(nameof(KeyNameProblem));
                OnPropertyChanged(nameof(HasKeyNameProblem));
                Refuse(NewItemPart.KeyName);
                return null;
            }

            var value = KeyValue.Compose();

            if (value.Length == 0)
            {
                KeyValueProblem = "Type or paste the key's value.";
                Refuse(NewItemPart.KeyValue);
                return null;
            }

            KeyValueProblem = null;

            fields.Add(new FieldWrite(key, value, Protect: true));
        }

        if (ShowsHost && Host.Trim().Length > 0)
        {
            fields.Add(new FieldWrite(HostField, Host.Trim(), Protect: false));
        }

        if (ShowsEngine && Engine is { } engine)
        {
            fields.Add(new FieldWrite(DatabaseEngines.EngineField, engine.Name, Protect: false));
        }

        if (ShowsConnectionString && ConnectionString.HasValue)
        {
            fields.Add(new FieldWrite(ConnectionStringField, ConnectionString.Compose(), Protect: true, FieldType.Secret));
        }

        // Its placeholders name the host, so it is written only once there is one to fill in.
        if (CustomFields.Any(custom => custom.IsBuilt) && Host.Trim().Length > 0 && DatabaseUrl() is { } url)
        {
            fields.Add(new FieldWrite(DatabaseEngines.UrlField, url, Protect: true));
        }

        if (!TryCustomFields(fields))
        {
            return null;
        }

        var password = string.Empty;

        if (ShowsPassword && !TryNewPassword(out password))
        {
            return null;
        }

        string? oneTimeCode = null;

        if (ShowsOneTimeCode && OneTimeCode.HasValue)
        {
            oneTimeCode = OneTimeCode.Compose();

            if (!TotpSetup.IsAccepted(oneTimeCode, out var refusal))
            {
                OneTimeCodeProblem = DisplayTextSanitizer.Sanitize(refusal).Text;
                Refuse(NewItemPart.OneTimeCode);
                return null;
            }
        }

        OneTimeCodeProblem = null;

        var keepsPassword = ShowsPassword && Password.IsGenerated && Password.HasValue ? Generator.Recipe : null;
        // A later Copy can be an alternative to the password chosen with Use.
        var keptBeforeCreate = Password.GeneratedHistoryIds?.ToArray();
        var session = _vault;
        var groupPath = Folder;
        var entry = new VaultEntry
        {
            Title = title,
            GroupPath = groupPath,
            Username = ShowsUsername ? Username.Trim() : string.Empty,
            Password = password,
            Url = ShowsUrl ? Url.Trim() : string.Empty,
            Notes = Notes,
            Kind = SelectedTemplate?.Kind ?? ItemKind.None,
        };
        // A card's or an identity's tag, which makes it one.
        string[] tags = SelectedTemplate?.Tag is { } kind ? [kind] : [];

        // The generated value is copied here, so the write reads nothing of the form, which a lock may close meanwhile.
        using SecretBuffer generated = new();

        if (keepsPassword is not null)
        {
            generated.Append(password);
        }

        var unlock = _unlock;
        var typesUnrecorded = default(string);
        // Whoever waits goes on only after this method has shown how the save ended.
        var ended = _writeEnded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IsSaving = true;
        var saved = false;
        WriteResult<bool> write;

        try
        {
            write = await session.WritingAsync(() => Write(vault =>
                {
                    vault.CreateEntry(entry, fields, tags, oneTimeCode);

                    // The generated password goes into the item's own generator history, and its settings stay with it.
                    if (keepsPassword is { } recipe && vault.EntryUuid(new EntryName(groupPath, title)) is { } uuid)
                    {
                        if (keptBeforeCreate is { Length: > 0 })
                        {
                            foreach (var kept in vault.ReadGeneratorHistory())
                            {
                                if (kept is { ItemUuid: null, Field: null, Browser: null } && keptBeforeCreate.Contains(kept.Id, StringComparer.Ordinal))
                                {
                                    vault.ForgetGenerated(kept.Id);
                                }
                            }
                        }

                        vault.KeepGenerated(generated, uuid);
                        vault.RememberGeneratorSettings(new EntryName(groupPath, title), recipe, keepRevision: false);
                    }

                    return true;
                })).ConfigureAwait(true);
            saved = write.Outcome == WriteOutcome.Saved;
        }
        finally
        {
            IsSaving = false;
            _saveFailed = !saved && !_closed;
            ended.SetResult();
        }

        _saveEnded?.Invoke(saved);

        if (write.Problem("add this again") is { } problem)
        {
            // A title another item in the place already has is the title's own problem, said under it; any other failure is a report.
            if (!_closed && _saveEnded is null && write.Outcome == WriteOutcome.Failed && IsTaken(session, new EntryName(groupPath, title)))
            {
                _titleRefusal = problem;
                OnPropertyChanged(nameof(TitleProblem));
                OnPropertyChanged(nameof(HasTitleProblem));
                Refuse(NewItemPart.Title);
            }
            else
            {
                Toast?.Invoke(problem, ToastTone.Warning);
            }

            return null;
        }

        TypesUnrecorded = typesUnrecorded;
        return new EntryName(groupPath, title);

        // Bound to the unlock the form was opened under, so a save still waiting when the vault locks never reaches a vault opened after it.
        WriteResult<bool> Write(Func<Vault, bool> create)
        {
            if (unlock is null)
            {
                return new WriteResult<bool>(WriteOutcome.Locked);
            }

            var written = session.WriteFor(unlock, create, created => created, lockApart: false, _identity);

            if (written.Outcome == WriteOutcome.Saved)
            {
                List<(string Field, FieldType Type)> typed = [.. fields.Where(field => field.Type is not null && !field.TypeGuessed).Select(field => (field.Name, field.Type!.Value))];
                typesUnrecorded = session.ConfirmTypes(new EntryName(groupPath, title), typed, unlock);
            }

            return written;
        }
    }

    /// <summary>Lets go of everything the form was given or shows from the vault; <see cref="CreateAsync"/> keeps what a save under way still needs.</summary>
    public void Dispose()
    {
        _closed = true;
        _saveEnded = null;
        _saveFailed = false;
        CloseGenerator();
        Password.Dispose();
        KeyValue.Dispose();
        OneTimeCode.Dispose();
        ConnectionString.Dispose();
        TitlePaste.Dispose();
        UsernamePaste.Dispose();
        UrlPaste.Dispose();
        HostPaste.Dispose();
        KeyNamePaste.Dispose();

        _secrets?.Dispose();

        foreach (var field in CustomFields)
        {
            field.Dispose();
        }

        CustomFields.Clear();
        Title = string.Empty;
        Username = string.Empty;
        Url = string.Empty;
        Host = string.Empty;
        KeyName = string.Empty;
        Notes = string.Empty;
        Engine = null;
        _folder = string.Empty;
        _presetTitle = string.Empty;
        _presetUsername = string.Empty;
        _presetUrl = string.Empty;
        _presetHost = string.Empty;
        _presetFields = [];
        _carried = [];
        OnPropertyChanged(nameof(LocationLine));
        OnPropertyChanged(nameof(CarriedOver));
        OnPropertyChanged(nameof(HasCarriedOver));
        _usernames = new UsernameSuggestions(null);
        OnPropertyChanged(nameof(UsedUsernames));
        OnPropertyChanged(nameof(SuggestedUsernames));
        OnPropertyChanged(nameof(SuggestedUsernamesSpoken));
        OnPropertyChanged(nameof(SuggestUsernames));
    }

    private bool TryCustomFields(List<FieldWrite> fields)
    {
        var taken = fields.Select(field => field.Name).ToHashSet(StringComparer.Ordinal);
        NewItemCustomField? refused = null;

        foreach (var field in CustomFields.Where(field => !field.IsUntouched))
        {
            field.SettleTypeCommand.Execute(null);
            var name = field.Name.Trim();

            if (field.Refuses(taken))
            {
                refused ??= field;
                continue;
            }

            fields.Add(new FieldWrite(name, field.ComposeValue(), field.IsProtected, field.IsPreset ? null : field.Type, field.IsTypeGuessed));
        }

        if (refused is not null)
        {
            Refuse(NewItemPart.Field, refused);
        }

        return refused is null;
    }

    /// <summary>Whether an item in the vault already answers to <paramref name="name"/>, which core refuses to create a second of.</summary>
    private static bool IsTaken(AppVaultSession session, EntryName name)
    {
        using var read = session.Read();

        try
        {
            return read.Vault?.Find(name) is not null;
        }
        catch (VaultException)
        {
            // More than one item answers to it, so it is taken too.
            return true;
        }
    }

    private bool TryNewPassword(out string password)
    {
        if (_generatePassword && Generator.Recipe is null)
        {
            password = string.Empty;
            Toast?.Invoke(Generator.Error ?? string.Empty, ToastTone.Warning);
            return false;
        }

        // Empty is allowed: KDBX permits an entry with no password.
        password = Password.Compose();
        return true;
    }

    private void Generate()
    {
        if (_generatePassword)
        {
            FillPassword();
        }
        else
        {
            GeneratePassword = true;
        }
    }

    private void FillPassword()
    {
        if (Generator.Recipe is { } recipe)
        {
            Password.Generate(recipe);
        }
        else
        {
            Password.Clear();
        }
    }
}
