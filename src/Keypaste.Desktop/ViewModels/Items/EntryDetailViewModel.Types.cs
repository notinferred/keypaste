using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels.Agents;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>What each field type's row reads and does beyond a value: a code's countdown, a reference's source, a type held stricter, and what agents get.</summary>
internal sealed partial class EntryDetailViewModel
{
    /// <summary>How many days before a certificate expires its row turns the warning colour.</summary>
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

    /// <summary>The field's countdown or the same explanation the item's code gives when its setup is invalid.</summary>
    internal (EntryTotpRow? Code, string? Problem) CodeRowFor(EntryFieldRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        try
        {
            string? refusal = null;
            using var read = _session.Read();
            using var spec = read.Vault?.ReadFieldTotp(Name, row.Name, out refusal);

            return spec is null
                ? (null, FieldCodeProblem(row, refusal))
                : (new EntryTotpRow(this, _session.Clock, _post, spec.Digits, spec.Period, () => ReadFieldCode(row), row.DisplayName, row.CopySource), null);
        }
        catch (VaultException e)
        {
            Report(e.Message);
            return (null, FieldCodeProblem(row, null));
        }
    }

    private static string FieldCodeProblem(EntryFieldRow row, string? refusal) =>
        DisplayTextSanitizer.Sanitize(refusal is null
            ? $"{row.DisplayName} could not be read. The vault may have locked. Unlock it, then try again."
            : $"keypaste can't show this field's one-time code. {refusal} Edit the field to correct it.").Text;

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
    /// The line under a Special type's row saying what agents get: its default, or once the person loosened the type's
    /// rule for every agent in the app, what it gives now; null for every other type. A one-time code's row is an ordinary field row with no
    /// such line, so it says only a loosened rule's, which lets its setup key leave.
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

        // What a one-time code gives by default goes unsaid on its row.
        var unloosened = type == FieldType.OneTimeCode ? null : line;

        if (loosened is not { } target)
        {
            return unloosened;
        }

        try
        {
            using var read = _session.Read();

            // The agent the rules give the most, named, so a rule for one agent shows here too.
            if (read.Vault is { } vault && _session.ReadAgentRules(vault).LoosestFor(target, ProjectTag.ProjectsOf(Tags.Select(chip => chip.Tag))) is { Decided.Rule: not AccessRule.Block } loosest)
            {
                var who = loosest.Agent is { } agent ? EntryNameSanitizer.Sanitize(agent, AgentNames.MaximumLength).Text : Strings.EveryAgent;
                return type == FieldType.OneTimeCode ? UseText.CanGetItsSetupKey(who) : UseText.CanGetItsValue(who);
            }
        }
        catch (VaultException)
        {
            // The default holds when the rules can't be read: agents get no more than it says.
        }

        return unloosened;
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

    // The setup as last typed, read once per change, so each second's code comes from it without the key being composed again.
    private Keypaste.Core.Totp.TotpSpec? _setupSpec;

    /// <summary>Reads the setup typed into the one-time code sheet again, once it changed, and shows its code.</summary>
    private void SetupChanged()
    {
        _setupSpec?.Dispose();
        _setupSpec = IsSettingTotp && NewTotp.HasValue ? Keypaste.Core.Totp.TotpSetup.Read(NewTotp.Compose()) : null;
        CheckSetupCode();
    }

    /// <summary>Shows the code the setup gives now and its time left, from the setup as last read.</summary>
    private void CheckSetupCode()
    {
        if (_setupSpec?.Code(_session.Clock) is not { } code)
        {
            SetupCode = string.Empty;
            SetupCodeLeft = string.Empty;
            return;
        }

        TotpSetupProblem = null;
        SetupCode = EntryTotpRow.Grouped(code.Value);
        SetupCodeLeft = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{(int)Math.Ceiling(code.Remaining.TotalSeconds)} s");
    }

    /// <summary>Drops the sheet's code and the setup read for it: its seed zeroed, its timer stopped.</summary>
    private void ForgetSetup()
    {
        _setupCodeTimer?.Dispose();
        _setupCodeTimer = null;
        _setupSpec?.Dispose();
        _setupSpec = null;
        SetupCode = string.Empty;
        SetupCodeLeft = string.Empty;
    }

    partial void OnIsSettingTotpChanged(bool value)
    {
        ForgetSetup();

        if (value)
        {
            _setupCodeTimer = _session.Clock.CreateTimer(_ => _post(CheckSetupCode), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
            SetupChanged();
        }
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

    /// <summary>What the eye of hidden notes shows.</summary>
    internal IRevealSource NotesShown => _notesShown ??= new NotesReveal(() => DisplayNotes);

    private NotesReveal? _notesShown;

    /// <summary>Whether the person hid the item's own notes. Hidden until that is read.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DotsInMonospace))]
    internal partial bool NotesStartHidden { get; private set; } = true;

    /// <summary>Reads whether the notes start hidden, before the notes themselves are read, so hidden ones never reach a text control.</summary>
    private void ReadNotesStartHidden(Vault? vault)
    {
        var notes = vault?.NotesField(Name);
        NotesStartHidden = notes is null || FieldTypes.StartsHidden(notes, ItemKind.None);
        NotesHideKeptByNewer = notes is { IsHideKeptByNewer: true };
    }

    /// <summary>Whether a later version of keypaste keeps which of the item's notes are hidden in a form this one can't change.</summary>
    internal bool NotesHideKeptByNewer { get; private set; }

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

        // Said here too, since the button turns off as soon as this waits.
        Redrawing?.Invoke();
        var problem = await _session.WritingAsync(() => _session.ConfirmTypes(Name, [(row.Name, row.Type)])).ConfigureAwait(true);
        Report(problem);
        ReadFieldsAndTags();
    }

    /// <summary>Type and rules for the field it was opened from, or null while it is closed.</summary>
    [ObservableProperty]
    internal partial TypeAndRulesViewModel? TypeAndRules { get; private set; }

    /// <summary>Opens Type and rules for a field.</summary>
    internal void OpenTypeAndRules(ItemField row)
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

        var custom = row as EntryFieldRow;
        TypeAndRules = new TypeAndRulesViewModel(
            row.DisplayName,
            row.Type,
            custom?.IsTypeGuessed ?? false,
            rules,
            projects,
            custom is { IsWritable: true } && !IsEditing,
            type => _ = RetypeFieldAsync(custom!, type),
            () => TypeAndRules = null,
            () => LimitsRequested?.Invoke())
        {
            Anchor = row,
            StartsHidden = row.StartsHidden,
            HideKeptByNewer = row.HideKeptByNewer,
            HideCommand = row.Type == FieldType.Note && !row.HideKeptByNewer && custom?.IsWritable != false && !IsReadOnlyVault && !IsEditing ? new RelayCommand(() => _ = HideNoteAsync(row)) : null,
        };
    }

    /// <summary>Hides a note on screen, or shows it again, and saves it, as one revision. One its guess would still hide is shown by making it the person's Note.</summary>
    private async Task HideNoteAsync(ItemField row)
    {
        if (row is EntryFieldRow { HidesAsGuess: true } guessed)
        {
            await RetypeFieldAsync(guessed, FieldType.Note, showsNote: true).ConfigureAwait(true);
            return;
        }

        TypeAndRules = null;
        var field = (row as EntryFieldRow)?.Name ?? "Notes";

        if (await WriteAsync((vault, name) => vault.SetNoteHidden(name, field, !row.StartsHidden), null).ConfigureAwait(true))
        {
            FieldRebuilt?.Invoke(field);
        }
    }

    /// <summary>Raised when Type and rules' link asks for the agents' rules.</summary>
    internal event Action? LimitsRequested;

    /// <summary>The confirmation a type change that gives agents more waits on, or null while none does.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsLoosening))]
    internal partial LooseningForm? Loosening { get; private set; }

    internal bool ShowsLoosening => Loosening is not null;

    /// <summary>
    /// Whether a field going from one type to another gives agents more: a type less strict, or one that leaves a Private key, a Passkey or a
    /// one-time code, whose stored value no rule for every type releases.
    /// </summary>
    internal static bool Loosens(FieldType from, FieldType to) =>
        from != to && (FieldTypes.Strictness(to) < FieldTypes.Strictness(from) || from is FieldType.PrivateKey or FieldType.Passkey or FieldType.OneTimeCode);

    /// <summary>Puts type changes that give agents more to the person, as the rules' sheet does, naming what agents then get; Cancel keeps the types.</summary>
    private void AskLoosening(List<(string Field, FieldType From, FieldType To)> changes, Action confirmed)
    {
        AgentRules? rules = null;

        try
        {
            using var read = _session.Read();
            rules = read.Vault is { } vault ? _session.ReadAgentRules(vault) : null;
        }
        catch (VaultException)
        {
            // Said by the defaults when the rules can't be read.
        }

        var projects = ProjectTag.ProjectsOf(Tags.Select(chip => chip.Tag));
        var statement = string.Join(" ", changes.Select(change => GetsAfter(rules, projects, change)));
        var first = changes[0];
        var title = changes.Count == 1
            ? UseText.ChangeFieldType(EntryNameSanitizer.Sanitize(first.Field).Text, FieldTypeWords.Name(first.To))
            : UseText.ChangeFieldsTypes(changes.Count);
        Loosening = new LooseningForm(
            title,
            statement,
            [.. changes.Select(change => new LooseningFact(EntryNameSanitizer.Sanitize(change.Field).Text, $"{FieldTypeWords.Name(change.From)} → {FieldTypeWords.Name(change.To)}"))],
            changes.Count == 1 ? UseText.MakeIt(FieldTypeWords.Name(first.To)) : Strings.ChangeTypes,
            Strings.ChangeTheTypeBackToGiveLess,
            new RelayCommand(() =>
            {
                Loosening = null;
                confirmed();
            }),
            new RelayCommand(() => Loosening = null));
    }

    /// <summary>What agents get from a field once it has its new type, naming the agent the rules give the most.</summary>
    private static string GetsAfter(AgentRules? rules, IReadOnlyList<string> projects, (string Field, FieldType From, FieldType To) change)
    {
        var target = new RuledType(change.To);
        var (decided, agent) = rules?.LoosestFor(target, projects) ?? (new DecidedRule(target.Default, RuleLevel.Default, target, target.Release), null);
        var who = agent is { } named ? EntryNameSanitizer.Sanitize(named, AgentNames.MaximumLength).Text : Strings.EveryAgentInASentence;
        var field = EntryNameSanitizer.Sanitize(change.Field).Text;

        return decided.Rule switch
        {
            AccessRule.Allow => UseText.AsTypeGetsWithoutAsking(FieldTypeWords.Name(change.To), who, field, FieldTypes.Gives(decided.Release)),
            AccessRule.Ask => UseText.AsTypeIsAsked(FieldTypeWords.Name(change.To), who, field, FieldTypes.Gives(decided.Release)),
            _ => UseText.AsTypeAgentsDontGet(FieldTypeWords.Name(change.To), field),
        };
    }

    /// <summary>
    /// Gives a field another type from Type and rules, protecting it as the type says, and records the type on this computer. Agents get it
    /// by the stricter type held here until then, so a looser one is confirmed against that.
    /// </summary>
    private async Task RetypeFieldAsync(EntryFieldRow row, FieldType type, bool showsNote = false, bool confirmed = false)
    {
        TypeAndRules = null;

        // A field shown by a type it doesn't store, or by a guess, is given it all the same, so the type becomes the person's own.
        if (type == row.StoredType && !row.IsTypeGuessed)
        {
            return;
        }

        var decides = row.HeldAs ?? row.Type;

        if (!confirmed && Loosens(decides, type))
        {
            AskLoosening([(row.Name, decides, type)], () => _ = RetypeFieldAsync(row, type, showsNote, confirmed: true));
            return;
        }

        var protect = FieldWrite.ProtectsNew(type);
        var edit = new ItemEdit { Fields = [new FieldEdit(row.Name, row.Name, null, protect == row.IsProtected ? null : protect, type, ShowsNote: showsNote)] };
        var name = Name;

        if (await WriteAsync((vault, item) => vault.EditItem(item, edit).Outcome == ItemEditOutcome.Edited, null).ConfigureAwait(true))
        {
            Report(await _session.WritingAsync(() => _session.ConfirmTypes(name, [(row.Name, type)])).ConfigureAwait(true));
            FieldRebuilt?.Invoke(row.Name);
        }
    }

    private string ReadPlain(string field) => ReadField(field) is { } value ? DisplayTextSanitizer.Sanitize(value, DisplayTextSanitizer.MaximumLength).Text : string.Empty;
}
