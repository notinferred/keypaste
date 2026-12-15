using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels;

/// <summary>What each field type's row reads and does beyond a value: a code's countdown, a reference's source, a type held stricter, and what agents get.</summary>
internal sealed partial class EntryDetailViewModel
{
    /// <summary>How many days before a certificate expires its row turns the warning colour (DESIGN, Field row; final F2-3).</summary>
    internal int CertificateWarnDays { get; init; } = Core.Settings.AppSettings.DefaultCertificateWarningDays;

    /// <summary>Now, by the session's clock.</summary>
    internal DateTimeOffset Now => _session.Clock.GetUtcNow();

    /// <summary>A passkey's account, as KeePassXC keeps it beside the passkey.</summary>
    internal string PasskeyAccount => ReadPlain(CredentialFields.PasskeyPrefix + "USERNAME");

    /// <summary>A passkey's site, as KeePassXC keeps it beside the passkey.</summary>
    internal string PasskeySite => ReadPlain(CredentialFields.PasskeyPrefix + "RELYING_PARTY");

    /// <summary>The passkey field the pane draws as the item's one passkey row; KeePassXC's other passkey fields are parts of it.</summary>
    private string? PasskeyRow => Fields.Where(row => row.Name.StartsWith(CredentialFields.PasskeyPrefix, StringComparison.Ordinal))
        .OrderBy(row => row.Name == CredentialFields.PasskeyPrefix + "PRIVATE_KEY_PEM" ? 0 : 1)
        .Select(row => row.Name)
        .FirstOrDefault();

    /// <summary>Whether a field is one of KeePassXC's passkey parts that its passkey row stands for.</summary>
    private bool IsPasskeyPart(EntryFieldRow row) =>
        row.Name.StartsWith(CredentialFields.PasskeyPrefix, StringComparison.Ordinal) && row.Name != PasskeyRow;

    /// <summary>Where a field holding a reference leads, or null when it holds none.</summary>
    internal FollowedReference? FollowField(string field)
    {
        try
        {
            using var read = _session.Read();
            return read.Vault?.FollowReference(Name, field);
        }
        catch (VaultException e)
        {
            Report(e.Message);
            return null;
        }
    }

    /// <summary>A one-time code field's code and countdown, its setup key read only to compute each code; null when it is not one keypaste can compute.</summary>
    internal EntryTotpRow? CodeRowFor(EntryFieldRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        try
        {
            using var read = _session.Read();
            using var spec = read.Vault?.ReadFieldTotp(Name, row.Name, out _);

            return spec is null ? null : new EntryTotpRow(this, _session.Clock, _post, spec.Digits, spec.Period, () => ReadFieldCode(row), row.DisplayName);
        }
        catch (VaultException e)
        {
            Report(e.Message);
            return null;
        }
    }

    /// <summary>The type this computer's app recorded for a field, which agents get it as while a looser one set elsewhere waits; null when none is.</summary>
    internal FieldType? HeldTypeOf(string field)
    {
        if (_uuid is not { Length: > 0 } uuid)
        {
            return null;
        }

        try
        {
            using var read = _session.Read();
            return read.Vault is { } vault ? _session.ReadAgentRules(vault).ConfirmedFor(uuid, field) : null;
        }
        catch (VaultException)
        {
            return null;
        }
    }

    /// <summary>
    /// The line under a Special type's row saying what agents get (DESIGN, Field row): its default, or once the person loosened the type's
    /// rule for every agent in the app, what it gives now; null for every other type.
    /// </summary>
    internal string? AgentsGetLine(FieldType type, string? source)
    {
        if (FieldTypeWords.AgentsGet(type, source) is not { } line)
        {
            return null;
        }

        var loosened = type switch
        {
            FieldType.OneTimeCode => new RuledType(type, SetupKey: true),
            FieldType.PrivateKey or FieldType.Passkey => new RuledType(type),
            _ => (RuledType?)null,
        };

        if (loosened is not { } target)
        {
            return line;
        }

        try
        {
            using var read = _session.Read();

            if (read.Vault is { } vault && _session.ReadAgentRules(vault).ForTarget(target).Rule != AccessRule.Block)
            {
                return type == FieldType.OneTimeCode ? Strings.AgentsCanGetItsSetupKeyYouAllowedItInKeypaste : Strings.AgentsCanGetItsValueYouAllowedItInKeypaste;
            }
        }
        catch (VaultException)
        {
            // The default holds when the rules can't be read: agents get no more than it says.
        }

        return line;
    }

    /// <summary>The code the setup typed into the one-time code sheet gives now, grouped, for the person to check against the site; empty until it gives one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSetupCode), nameof(SetupCheck))]
    internal partial string SetupCode { get; private set; } = string.Empty;

    /// <summary>That code as its row draws it, large, as a code is drawn.</summary>
    internal ShownCode SetupCheck => new(SetupCode);

    /// <summary>The seconds that code has left, as its row says them.</summary>
    [ObservableProperty]
    internal partial string SetupCodeLeft { get; private set; } = string.Empty;

    internal bool HasSetupCode => SetupCode.Length > 0;

    private ITimer? _setupCodeTimer;

    /// <summary>Computes the setup's current code while the sheet is open: at each change to the key, and each second.</summary>
    private void CheckSetupCode()
    {
        if (!IsSettingTotp || !NewTotp.HasValue || Keypaste.Core.Totp.TotpSetup.CurrentCode(NewTotp.Compose(), _session.Clock) is not { } code)
        {
            SetupCode = string.Empty;
            SetupCodeLeft = string.Empty;
            return;
        }

        SetupCode = EntryTotpRow.Grouped(code.Value);
        SetupCodeLeft = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{(int)Math.Ceiling(code.Remaining.TotalSeconds)} s");
    }

    partial void OnIsSettingTotpChanged(bool value)
    {
        _setupCodeTimer?.Dispose();
        _setupCodeTimer = value ? _session.Clock.CreateTimer(_ => _post(CheckSetupCode), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1)) : null;
        CheckSetupCode();
    }

    /// <summary>How many fields the <c>@</c> picker lists at most.</summary>
    private const int _mostPicks = 8;

    /// <summary>
    /// Other items' fields whose item title or field name holds <paramref name="query"/>, for the picker typing <c>@</c> opens: each item's
    /// username, password and website, then its custom fields, each with its type; never a value.
    /// </summary>
    internal IReadOnlyList<FieldPick> PickFields(string query)
    {
        ArgumentNullException.ThrowIfNull(query);

        try
        {
            using var read = _session.Read();

            if (read.Vault is not { } vault)
            {
                return [];
            }

            List<FieldPick> picks = [];

            foreach (var entry in vault.ReadEntries().Where(entry => entry.Uuid is not null && entry.Uuid != _uuid).OrderBy(entry => entry.Title, StringComparer.CurrentCultureIgnoreCase))
            {
                var item = EntryName.Of(entry) with { Uuid = entry.Uuid };
                var title = EntryNameSanitizer.Sanitize(entry.Title).Text;
                var titleMatches = title.Contains(query, StringComparison.CurrentCultureIgnoreCase);
                IEnumerable<(string Field, string Label, FieldType Type)> fields =
                [
                    .. entry.Username.Length > 0 ? [("username", Strings.Username, FieldType.Text)] : Array.Empty<(string, string, FieldType)>(),
                    .. entry.Password.Length > 0 ? [("password", Strings.Password, FieldType.Secret)] : Array.Empty<(string, string, FieldType)>(),
                    .. entry.Url.Length > 0 ? [("url", Strings.URL, FieldType.Url)] : Array.Empty<(string, string, FieldType)>(),
                    .. (vault.Fields(item) ?? []).Where(field => !field.IsReadOnly).Select(field => (field.Name, EntryNameSanitizer.Sanitize(field.Name).Text, FieldTypes.ShownAs(field, entry.Kind))),
                ];

                foreach (var (field, label, type) in fields.Where(field => titleMatches || field.Label.Contains(query, StringComparison.CurrentCultureIgnoreCase)))
                {
                    picks.Add(new FieldPick(item, field, $"{EntryName.Shown(item)} › {label}", type));

                    if (picks.Count == _mostPicks)
                    {
                        return picks;
                    }
                }
            }

            return picks;
        }
        catch (VaultException e)
        {
            Report(e.Message);
            return [];
        }
    }

    /// <summary>Whether the item holds a private key and its public half, which its header copies.</summary>
    internal bool HasPublicKey => Fields.Any(row => row.Type == FieldType.PrivateKey) && Fields.Any(row => row.Name == KindFieldNames.PublicKey);

    /// <summary>Copies the item's public key, which is no secret but goes through the clipboard's countdown as every copy does.</summary>
    [RelayCommand]
    private async Task CopyPublicKeyAsync()
    {
        if (ReadField(KindFieldNames.PublicKey) is { Length: > 0 } key)
        {
            await CopyCountedAsync(() => _clipboard.CopyAsync(key.Trim(), Strings.PublicKey)).ConfigureAwait(true);
        }
    }

    /// <summary>What the notes' eye shows: the item's notes are a Note, which starts hidden (founder, 2026-12-14: "Also Note and Certificate").</summary>
    internal IRevealSource NotesShown => _notesShown ??= new NotesReveal(this);

    private NotesReveal? _notesShown;

    /// <summary>The notes as their eye reads them, while shown.</summary>
    private sealed class NotesReveal(EntryDetailViewModel owner) : IRevealSource
    {
        public int MaskedLength => EntryFieldRow.MaskWidth;

        public string? Reveal() => owner.DisplayNotes;

        public void Conceal()
        {
        }
    }

    /// <summary>What agents get from the item's own one-time code, as its row says under it.</summary>
    internal string TotpAgentsGet => AgentsGetLine(FieldType.OneTimeCode, null) ?? string.Empty;

    /// <summary>Writes to an email field's address in the person's mail app.</summary>
    internal async Task WriteToFieldAsync(EntryFieldRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        if (row.Value is not { Length: > 0 } address || address.Any(char.IsWhiteSpace) || !address.Contains('@', StringComparison.Ordinal)
            || !Uri.TryCreate("mailto:" + Uri.EscapeDataString(address).Replace("%40", "@", StringComparison.Ordinal), UriKind.Absolute, out var mail))
        {
            Report($"{row.DisplayName} is not an email address keypaste can write to. Copy it to use it.");
            return;
        }

        if (!await LaunchAsync(mail).ConfigureAwait(true))
        {
            Report($"Your system didn't open a mail app for {row.DisplayValue}. Copy the address instead.");
        }
    }

    /// <summary>The Note open for reading, its name and lines, or null while none is; read when opened and dropped when closed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsOpenedNote))]
    internal partial OpenedNote? OpenedNote { get; private set; }

    internal bool ShowsOpenedNote => OpenedNote is not null;

    /// <summary>Opens a Note's lines to read, as its row's Open does.</summary>
    internal void OpenNote(EntryFieldRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        if (ReadField(row.Name) is { } text)
        {
            OpenedNote = new OpenedNote(row.DisplayName, DisplayTextSanitizer.Sanitize(text, DisplayTextSanitizer.MaximumNotesLength).Text, new RelayCommand(() => OpenedNote = null));
        }
    }

    /// <summary>Asks where to save a copy of a certificate, and has the vault write it there only where nothing is.</summary>
    internal async Task SaveCertificateCopyAsync(EntryFieldRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        if (_picker is null || await _picker.PickAttachmentDestinationAsync(EntryAttachmentRow.SafeFileName(row.CertificateName + ".pem")).ConfigureAwait(true) is not { } picked)
        {
            return;
        }

        try
        {
            using var read = _session.Read();

            if (read.Vault is not { } vault)
            {
                Report("The vault is locked. Unlock it, then try again.");
                return;
            }

            var outcome = vault.SaveCertificate(Name, row.Name, System.IO.Path.GetFullPath(picked), out var failure);
            Report(outcome switch
            {
                CertificateSaveOutcome.Saved => null,
                CertificateSaveOutcome.PathAlreadyExists => "Something is already at that path, so nothing was saved. Choose another name.",
                CertificateSaveOutcome.NotFound => $"{row.DisplayName} is no longer a certificate in this item.",
                _ => $"The copy was not saved: {failure}",
            });
        }
        catch (VaultException e)
        {
            Report(e.Message);
        }
    }

    /// <summary>Opens the item a reference leads to.</summary>
    internal void GoTo(EntryName source) => OpenRequested?.Invoke(source);

    /// <summary>Toggles a checkbox field and saves it, as one revision.</summary>
    internal async Task ToggleCheckboxAsync(EntryFieldRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        var value = FieldTypes.Checkbox(!row.IsChecked);
        await WriteAsync((vault, name) => vault.SetFields(name, [new FieldWrite(row.Name, value)]), null).ConfigureAwait(true);
    }

    /// <summary>Records on this computer the type a field was given elsewhere, so agents get it as that type from now on.</summary>
    internal async Task ConfirmFieldTypeAsync(EntryFieldRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        var problem = await _session.WritingAsync(() => _session.ConfirmTypes(Name, [(row.Name, row.Type)])).ConfigureAwait(true);
        Report(problem);
        ReadFieldsAndTags();
    }

    /// <summary>Type and rules for the field it was opened from, or null while it is closed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsTypeAndRules))]
    internal partial TypeAndRulesViewModel? TypeAndRules { get; private set; }

    internal bool ShowsTypeAndRules => TypeAndRules is not null;

    /// <summary>Opens Type and rules for a field.</summary>
    internal void OpenTypeAndRules(EntryFieldRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        AgentRules? rules = null;
        IReadOnlyList<string> projects = [];

        try
        {
            using var read = _session.Read();

            if (read.Vault is { } vault)
            {
                rules = _session.ReadAgentRules(vault);
                projects = ProjectTag.ProjectsOf(Tags.Select(chip => chip.Tag));
            }
        }
        catch (VaultException e)
        {
            Report(e.Message);
        }

        TypeAndRules = new TypeAndRulesViewModel(
            row.DisplayName,
            row.Type,
            row.IsTypeGuessed,
            rules,
            projects,
            row.IsWritable && !IsEditing,
            type => _ = RetypeFieldAsync(row, type),
            () => TypeAndRules = null,
            () => LimitsRequested?.Invoke())
        {
            Anchor = row,
        };
    }

    /// <summary>Raised when Type and rules' link asks for the agents' rules.</summary>
    internal event Action? LimitsRequested;

    /// <summary>Gives a field another type from Type and rules, protecting it as the type says, and records the type on this computer.</summary>
    private async Task RetypeFieldAsync(EntryFieldRow row, FieldType type)
    {
        TypeAndRules = null;

        // A field shown by a type it doesn't store, or by a guess, is given it all the same, so the type becomes the person's own.
        if (type == row.StoredType && !row.IsTypeGuessed)
        {
            return;
        }

        var protect = FieldWrite.ProtectsNew(type);
        var edit = new ItemEdit { Fields = [new FieldEdit(row.Name, row.Name, null, protect == row.IsProtected ? null : protect, type)] };
        var name = Name;

        if (await WriteAsync((vault, item) => vault.EditItem(item, edit).Outcome == ItemEditOutcome.Edited, null).ConfigureAwait(true))
        {
            Report(await _session.WritingAsync(() => _session.ConfirmTypes(name, [(row.Name, type)])).ConfigureAwait(true));
            FieldRebuilt?.Invoke(row.Name);
        }
    }

    private string ReadPlain(string field) => ReadField(field) is { } value ? DisplayTextSanitizer.Sanitize(value, DisplayTextSanitizer.MaximumLength).Text : string.Empty;
}

/// <summary>A one-time code as a row draws it, large, for the person to read out.</summary>
/// <param name="Code">The code, grouped.</param>
internal sealed record ShownCode(string Code);

/// <summary>A Note opened to read: its name, its lines, drawn as a revealed value is so no text control publishes them, and what closes it.</summary>
/// <param name="Name">The field's name.</param>
/// <param name="Text">Its lines, as the pane draws text.</param>
/// <param name="Close">Closes it, dropping the lines.</param>
internal sealed record OpenedNote(string Name, string Text, RelayCommand Close) : IRevealSource
{
    public int MaskedLength => EntryFieldRow.MaskWidth;

    public string? Reveal() => Text;

    public void Conceal()
    {
    }

    /// <summary>Never the lines, so a debugger or a log shows only the name.</summary>
    public override string ToString() => Name;
}
