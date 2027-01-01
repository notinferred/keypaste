using System.Collections.ObjectModel;
using Keypaste.Core;
using Keypaste.Core.Browser;
using Keypaste.Core.Ownership;
using Keypaste.Core.Totp;
using Keypaste.Desktop.Clipboard;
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
/// <see cref="HostField"/>, since KeePass has no standard field for one.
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
    private string _folder = string.Empty;
    private bool _closed;
    private bool _titleRefused;
    private string? _titleRefusal;
    private bool _keyNameRefused;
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
    private bool _hasKey;
    private GeneratorWindowViewModel? _generator;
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
        OneTimeCode.PropertyChanged += (_, _) => OnPropertyChanged(nameof(TakesSetupKey));
        OpenGeneratorCommand = new RelayCommand(OpenGenerator, () => ShowsPassword);
        AddFieldCommand = new RelayCommand(AddField);
        SwitchTemplateCommand = new RelayCommand<ItemTemplate>(SwitchTemplate, template => _template is { } now && now != template);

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

        OnPropertyChanged(nameof(Template));
        OnPropertyChanged(nameof(SelectedTemplate));
        OnPropertyChanged(nameof(SubLine));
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

        // A database's own rows wait for the next kind's as any template's do, its host as a server's.
        if (Database is { } leaving)
        {
            Host = leaving.Host;
            moved.AddRange(FieldsOf(leaving));
            SetDatabase(null);
        }

        // Rows only some kinds keep: a host, an API key.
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

        // A password the person entered stays, in a row of its own where the kind has none; one applied from the generator is dropped there.
        var typedPassword = _hasPassword && Password.HasValue && !Password.IsGenerated;
        _hasUsername = next.Fields.Contains(NewItemField.Username) || Username.Trim().Length > 0;
        _hasPassword = next.Fields.Contains(NewItemField.Password) || typedPassword;
        _hasUrl = next.Fields.Contains(NewItemField.Url) || Url.Trim().Length > 0;
        _hasOneTimeCode = next.Fields.Contains(NewItemField.OneTimeCode) || OneTimeCode.HasValue;
        _hasNotes = next.Fields.Contains(NewItemField.Notes) || Notes.Trim().Length > 0;
        _hasHost = template == ItemTemplate.Server;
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
        _subLine = null;

        foreach (var preset in next.CustomFields)
        {
            AddPreset(preset);
        }

        if (template == ItemTemplate.Database)
        {
            SetDatabase(NewDatabase());
            Database!.Take(new DatabaseConnection(host, Taken(PortField), Username, string.Empty, Taken(DatabaseField), Taken(OptionsField)) { SslMode = Taken(DatabaseEngines.SslModeField) }, Taken(DatabaseEngines.UrlField) is { Length: > 0 } kept ? kept : null);
            Host = string.Empty;

            // Each of the connection's fields has one owner, so what another kind kept of it leaves the form's own fields.
            string Taken(string name)
            {
                if (moved.Concat(CustomFields.Where(field => !field.IsPreset)).FirstOrDefault(field => field.Name.Trim() == name) is not { } field)
                {
                    return string.Empty;
                }

                var value = field.ComposeValue();
                moved.Remove(field);
                CustomFields.Remove(field);
                field.Dispose();
                return value;
            }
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
                carried.Add(field.Name);
            }

            field.Dispose();
        }

        if (!_hasPassword)
        {
            Password.Clear();
        }

        _carried = carried;
        _carriedFrom = was.Label;
        ShowCarried();
        OnPropertyChanged(nameof(Template));
        OnPropertyChanged(nameof(SelectedTemplate));
        OnPropertyChanged(nameof(SubLine));
        OnPropertyChanged(nameof(SwitchTemplates));
        OnPropertyChanged(nameof(ChangeKindSpoken));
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
        nameof(ShowsUsername), nameof(ShowsPassword), nameof(ShowsUrl), nameof(ShowsOneTimeCode), nameof(ShowsHost), nameof(ShowsKey), nameof(ShowsUsernameRow), nameof(ShowsPasswordRow), nameof(OffersNote),
        nameof(ShowsNotes),
        nameof(PresetCustomFields), nameof(AddedCustomFields),
    ];

    /// <summary>The template's own custom fields drawn above the username, such as a card's Number or a server's Port.</summary>
    internal IReadOnlyList<NewItemCustomField> PresetCustomFields => [.. CustomFields.Where(custom => custom.IsPreset)];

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
        _hasHost = choice.Template == ItemTemplate.Server;
        _hasKey = choice.Template == ItemTemplate.ApiKey;

        foreach (var preset in choice.CustomFields)
        {
            AddPreset(preset);
        }

        SetDatabase(choice.Template == ItemTemplate.Database ? NewDatabase() : null);
        FieldsChanged();
    }

    /// <summary>A database's connection being filled in, or null for any other kind.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave), nameof(IsDatabase))]
    internal partial DatabaseForm? Database { get; private set; }

    internal bool IsDatabase => Database is not null;

    /// <summary>Whether the form is far enough to save: a database's is once its engine is chosen.</summary>
    internal bool CanSave => Database is not { HasEngine: false };

    /// <summary>Add a note, under a database's rows, for a note it doesn't start with.</summary>
    internal RelayCommand AddNoteCommand => _addNote ??= new RelayCommand(() =>
    {
        _hasNotes = true;
        FieldsChanged();
    });

    private RelayCommand? _addNote;

    internal bool OffersNote => Database is { HasEngine: true } && !_hasNotes;

    private DatabaseForm NewDatabase()
    {
        var made = new DatabaseForm(_clipboard, Password, OpenGeneratorCommand, _usernames);
        made.PasswordReplaced += CloseGenerator;
        made.Edited += () => Username = made.Username;
        made.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(DatabaseForm.HasEngine))
            {
                OnPropertyChanged(nameof(CanSave));
                FieldsChanged();
            }
        };
        return made;
    }

    private void SetDatabase(DatabaseForm? form)
    {
        var old = Database;
        Database = form;
        old?.Dispose();
    }

    // What a database's rows hold as fields another kind can keep, its secrets moved masked.
    private IEnumerable<NewItemCustomField> FieldsOf(DatabaseForm form)
    {
        foreach (var (name, value, protect) in form.ComposeFields().Fields)
        {
            if (value is null || name is HostField or DatabaseEngines.EngineField || (name == DatabaseEngines.UrlField && !form.IsKept))
            {
                continue;
            }

            var field = new NewItemCustomField(new PresetField(name, protect), RemoveCustomField, _clipboard, Secrets, AddPastedFields);

            if (protect)
            {
                field.Secret.Replace(value);
            }
            else
            {
                field.Value = value;
            }

            yield return field;
        }
    }

    private NewItemCustomField AddPreset(PresetField preset)
    {
        var field = new NewItemCustomField(preset, RemoveCustomField, _clipboard, Secrets, AddPastedFields);
        CustomFields.Add(field);
        return field;
    }

    private void FieldsChanged()
    {
        foreach (var name in _fieldProperties)
        {
            OnPropertyChanged(name);
        }

        OpenGeneratorCommand.NotifyCanExecuteChanged();
    }

    private void AddField()
    {
        CustomFields.Add(new NewItemCustomField(false, RemoveCustomField, _clipboard, Secrets, AddPastedFields));
        FieldsChanged();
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

    private void OpenGenerator()
    {
        if (Generators.IsOpenFor(Password))
        {
            return;
        }

        var title = Title.Trim();
        _generator = new GeneratorWindowViewModel(
            Generators,
            _clipboard,
            value => GeneratorHistoryViewModel.KeepAsync(_vault, value, null),
            new GeneratorUse(new GeneratorPlace(title.Length > 0 ? title : Strings.NewItem, UseText.InVault(Strings.Password, Generators.VaultName(_vault))), GeneratorUse.Into(Password))
            {
                Target = Password,
                Choices = Generator,
                Database = _template == ItemTemplate.Database,
            });
        Generators.Open(_generator);
    }

    private void CloseGenerator() => Generators.Close(_generator);

    /// <summary>The template the form is for: the one it opened with, or the kind it was switched to.</summary>
    internal ItemTemplate? Template => _template;

    internal TemplateChoice? SelectedTemplate => _template is { } template ? TemplateChoice.Of(template) : null;

    internal bool ShowsUsername => _hasUsername;

    internal bool ShowsPassword => _hasPassword;

    /// <summary>Whether the username has its own row here; a database's user and password are among its rows.</summary>
    internal bool ShowsUsernameRow => _hasUsername && Database is null;

    internal bool ShowsPasswordRow => _hasPassword && Database is null;

    internal bool ShowsUrl => _hasUrl;

    internal bool ShowsOneTimeCode => _hasOneTimeCode;

    internal bool ShowsHost => _hasHost;

    partial void OnHostChanged(string value)
    {
        HostPaste.Forget();
    }

    partial void OnUsernameChanged(string value)
    {
        UsernamePaste.Forget();
    }

    partial void OnUrlChanged(string value) => UrlPaste.Forget();

    /// <summary>What a paste into each box of one line does.</summary>
    internal OneLinePaste TitlePaste { get; }

    internal OneLinePaste UsernamePaste { get; }

    internal OneLinePaste UrlPaste { get; }

    internal OneLinePaste HostPaste { get; }

    internal OneLinePaste KeyNamePaste { get; }

    /// <summary>
    /// Starts another user's item on the server <paramref name="server"/> names, as Add another user… does: all its connection needs is there,
    /// and its user and password are left for the person.
    /// </summary>
    internal void StartAsUserOf(ServerConnection server)
    {
        ArgumentNullException.ThrowIfNull(server);

        Database!.Load(server.Connection, server.EngineName, kept: null, withPassword: false);
        Database.Say(server.Note);
        Database.Opened();
        _subLine = UseText.AnotherUserOn(DisplayTextSanitizer.Sanitize(server.Connection.Host).Text);
        OnPropertyChanged(nameof(SubLine));
        FieldsChanged();
    }

    /// <summary>What the line under the title says: the kind, or whose server another user is for.</summary>
    internal string SubLine => _subLine ?? SelectedTemplate?.Label ?? string.Empty;

    private string? _subLine;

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

    /// <summary>Raised with the database's row Save refused, so the view gives it the keyboard.</summary>
    internal event Action<DatabaseProblem>? DatabaseRefused;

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
        || Host.Trim().Length > 0
        || new[] { KeyName, Notes }.Any(text => text.Trim().Length > 0)
        || CustomFields.Any(custom => custom.HoldsDraft)
        || KeyValue.HasValue
        || OneTimeCode.HasValue
        || Database is { IsChanged: true }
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

    /// <summary>The generator's window, which Generate beside the password opens.</summary>
    internal Generators Generators { get; init; } = new();

    internal GeneratorViewModel Generator { get; } = new();

    /// <summary>The password: typed, pasted or applied from the generator.</summary>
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
    public bool HoldsUnsaved => UnsavedDraft is not null || (!IsSaving && (Password.HasValue || CustomFields.Any(custom => custom.Secret.HasValue)));

    /// <inheritdoc/>
    public string? ChangesBeingSaved => IsWriting ? _draftName : null;

    private const string _draftName = "this new item";

    /// <inheritdoc/>
    public bool IsWriting => IsSaving && !_writeEnded.Task.IsCompleted;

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

        bool? addressFollows = null;

        if (Database is { } database)
        {
            if (!database.HasEngine)
            {
                return null;
            }

            if (database.Refuses() is { } wrong)
            {
                DatabaseRefused?.Invoke(wrong);
                return null;
            }

            var (written, follows) = database.ComposeFields();
            fields.AddRange(written.Where(field => field.Value is not null).Select(field => new FieldWrite(field.Field, field.Value!, field.Protect, field.Protect ? null : FieldType.Text)));
            addressFollows = follows;
        }

        if (!TryCustomFields(fields))
        {
            return null;
        }

        // Empty is allowed: KDBX permits an entry with no password.
        var password = ShowsPassword ? Password.Compose() : string.Empty;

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
        // Read in the write, since the value's own keep may still wait before it.
        var keptBeforeCreate = Password.GeneratedHistoryIds;
        var session = _vault;
        var groupPath = Folder;
        var entry = new VaultEntry
        {
            Title = title,
            GroupPath = groupPath,
            Username = !ShowsUsername ? string.Empty : Database is null ? Username.Trim() : Username,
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
        // Whoever waits for a save that failed goes on only after this method has shown it.
        var ended = _writeEnded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IsSaving = true;
        var saved = false;
        WriteResult<bool> write;

        try
        {
            write = await session.WritingAsync(() => Write(vault =>
                {
                    vault.CreateEntry(entry, fields, tags, oneTimeCode, addressFollows);

                    // The generated password goes into the item's own generator history, and its settings stay with it.
                    if (keepsPassword is { } recipe && vault.EntryUuid(new EntryName(groupPath, title)) is { } uuid)
                    {
                        if (keptBeforeCreate is { IsEmpty: false })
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
                }), ended: result =>
                {
                    // The item is in the file; the form stays still until the list has read it.
                    if (result.Outcome == WriteOutcome.Saved)
                    {
                        ended.TrySetResult();
                    }
                }).ConfigureAwait(true);
            saved = write.Outcome == WriteOutcome.Saved;
        }
        finally
        {
            IsSaving = false;
            _saveFailed = !saved && !_closed;
            ended.TrySetResult();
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
        SetDatabase(null);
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
        _folder = string.Empty;
        _presetTitle = string.Empty;
        _presetUsername = string.Empty;
        _presetUrl = string.Empty;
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
}
