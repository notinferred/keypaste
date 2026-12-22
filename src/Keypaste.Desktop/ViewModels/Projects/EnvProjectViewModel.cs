using System.Windows.Input;
using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Generator;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>
/// One project's card: its name, how many variables it holds, and its masked table.
/// </summary>
/// <remarks>
/// <para>
/// <b>One reveal at a time, and it lives here.</b> A row asks this object to reveal it, and this
/// object conceals whatever was revealed before. Putting the rule in the view model rather than in
/// the control means "only one value is ever on screen" is assertable with no display — and it means
/// a row cannot reveal itself behind the screen's back.
/// </para>
/// <para>
/// <b>Reading goes through <see cref="EnvResolution"/> and writing through <see cref="EnvStore"/>,
/// which is what makes the CLI agree.</b> Where a key lives, where a new one lands, the rule for a
/// name and the outcome of a write are all core's. A screen that wrote anywhere else would
/// round-trip through <c>Vault.Open</c> perfectly and be invisible to <c>keypaste run</c>, which is
/// exactly the mutation the consistency tests exist to catch.
/// </para>
/// </remarks>
internal sealed partial class EnvProjectViewModel : ObservableObject, IDisposable
{
    private const int _shownCandidates = 50;

    private readonly AppVaultSession _session;

    private readonly Action<string?> _report;
    private bool _emptyProfileRefused;
    private string _newProfile = string.Empty;
    private readonly Action<string?, ToastTone> _announce;
    private readonly IVaultFilePicker? _picker;
    private readonly Action _projectsChanged;

    private ProjectCatalog? _catalog;
    private EnvEntryCandidate? _chosenEntry;
    private string _selectedProfile = EnvProfileNames.Default;
    private GeneratorPopoverViewModel? _generatorPopover;

    // Whether the replacement value is the one the popover made for it, so a save remembers the settings it was made by.
    private bool _replacementFromPopover;

    internal EnvProjectViewModel(
        AppVaultSession session,
        ClipboardCountdown clipboard,
        string name,
        Action<string?> report,
        Action<string?, ToastTone>? announce = null,
        IVaultFilePicker? picker = null,
        Action? imported = null,
        Action? projectsChanged = null,
        Core.Processes.IProcessRunner? git = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(clipboard);
        ArgumentNullException.ThrowIfNull(report);

        _session = session;
        _report = report;
        _announce = announce ?? ((_, _) => { });
        _picker = picker;
        _projectsChanged = projectsChanged ?? (() => { });
        Clipboard = clipboard;
        Name = name;

        ConfirmRemoveCommand = new AsyncRelayCommand(ConfirmRemoveAsync, () => Removing is not null);
        CancelRemoveCommand = new RelayCommand(() => Removing = null, () => Removing is not null);

        Setup = new ProjectSetupViewModel(this, session, picker, report, ReloadWithProjects);
        Setup.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(Setup.IsVisible) or nameof(Setup.NeedsFolderChoice))
            {
                SetupChanged();
            }
        };
        Paste = new EnvPasteViewModel(session, clipboard, name, () => SelectedProfile, report, _announce, ReloadWithProjects)
        {
            Setup = Setup,
        };
        Paste.PropertyChanged += OnPasteChanged;
        ReplacementValue = new SecretField(clipboard);
        GenerateIntoCommand = new RelayCommand<SecretField>(GenerateInto);
        OpenGeneratorCommand = new RelayCommand<SecretField>(OpenGeneratorFor);

        // While the panel is open, its Apply is what changes these choices, and the value it hands over is the one shown.
        Generator.PropertyChanged += (_, _) =>
        {
            if (_generatorPopover is not null)
            {
                return;
            }

            if (ReplacementValue.IsGenerated)
            {
                GenerateInto(ReplacementValue);
            }
        };
        ConfirmReplaceCommand = new AsyncRelayCommand(ConfirmReplaceAsync, () => Replacing is not null);
        CancelReplaceCommand = new RelayCommand(CancelReplace, () => Replacing is not null);
        BeginAddProfileCommand = new RelayCommand(BeginAddProfile, () => !IsAddingProfile);
        ConfirmAddProfileCommand = new RelayCommand(ConfirmAddProfile, () => IsAddingProfile);
        CancelAddProfileCommand = new RelayCommand(() => IsAddingProfile = false, () => IsAddingProfile);
        ShowKeysCommand = new RelayCommand(ShowKeys);
        BeginRenameCommand = new RelayCommand(BeginRename);
        BeginRenameSelectedStageCommand = new RelayCommand(() => BeginRenameStage(SelectedProfile), () => !string.Equals(SelectedProfile, EnvProfileNames.Default, StringComparison.Ordinal));
        ConfirmRenameStageCommand = new AsyncRelayCommand(ConfirmRenameStageAsync, () => IsRenamingStage && _stageRename is not null);
        CancelRenameStageCommand = new RelayCommand(CancelRenameStage, () => IsRenamingStage);
        ConfirmRenameCommand = new AsyncRelayCommand(ConfirmRenameAsync, () => IsRenaming && RenameProblem is null && _rename is not null);
        CancelRenameCommand = new RelayCommand(CancelRename, () => IsRenaming);
        BeginDeleteCommand = new RelayCommand(BeginDelete);
        ConfirmDeleteCommand = new AsyncRelayCommand(ConfirmDeleteAsync, () => IsConfirmingDelete);
        CancelDeleteCommand = new RelayCommand(CancelDelete, () => IsConfirmingDelete);
        ShowItemsCommand = new RelayCommand(ShowItems);
        ConfirmTagChangeCommand = new AsyncRelayCommand(ConfirmTagChangeAsync, () => PendingTagChange is not null);
        CancelTagChangeCommand = new RelayCommand(CancelTagChange, () => PendingTagChange is not null);

        Folder = new ProjectFolderViewModel(session, name, picker, report, _announce, KeysOf, imported is null ? ReloadWithProjects : () => { imported(); _projectsChanged(); })
        {
            Git = git,
            SelectedStage = () => SelectedProfile,
            Setup = Setup,
        };
        Folder.PropertyChanged += OnFolderChanged;
        Copy = new EnvCopyMenu(session, clipboard, name, () => SelectedProfile, () => Folder.Folder, picker, report, _announce);
        Copy.PropertyChanged += OnCopyChanged;
        Seal = new ProjectSealViewModel(session, name, () => Folder.ReferencePath, report, _announce, () => AskSeal);
        Seal.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Seal.AllowedFolders))
            {
                Setup.Refresh();
            }
        };
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IsFormOpen))
            {
                OnPropertyChanged(nameof(AddRowLeads));
            }
        };

        Reload();
    }

    /// <summary>The project's name, as the vault holds it. Addresses the set, and must stay
    /// executable in <see cref="EnvCopyMenu.RunCommand"/>.</summary>
    internal string Name { get; }

    /// <summary>The name as the card draws it.</summary>
    /// <remarks>
    /// <see cref="EnvCopyMenu.RunCommand"/> deliberately keeps <see cref="Name"/> instead: it is a line somebody
    /// pastes into a shell, and a scrubbed one would not run. A project whose name needs scrubbing can
    /// only have been tagged outside keypaste, and the card above the command shows the drawn form.
    /// </remarks>
    internal string DisplayName => EntryNameSanitizer.Sanitize(Name).Text;

    /// <summary>The environment's two letters for its tile.</summary>
    internal string Initials => EnvListRow.InitialsOf(DisplayName);

    /// <summary>The tile's colour, the same for a name wherever it is drawn.</summary>
    internal Guid Hue => EnvListRow.HueOf(Name);

    /// <summary>Imports a <c>.env</c> into this project.</summary>

    /// <summary>The project's folder on this computer.</summary>
    internal ProjectFolderViewModel Folder { get; }

    /// <summary>The last row of the selected stage: a line typed or a <c>.env</c> pasted, previewed before it is saved.</summary>
    internal EnvPasteViewModel Paste { get; }

    /// <summary>What the selected stage copies or exports.</summary>
    internal EnvCopyMenu Copy { get; }

    /// <summary>The project's seal on this computer: its folder's file, the folders allowed, and Rotate seal key.</summary>
    internal ProjectSealViewModel Seal { get; }

    internal ProjectSetupViewModel Setup { get; }

    internal Func<bool> ShellHookNeedsLink
    {
        get => Seal.ShellHookNeedsLink;
        init => Seal.ShellHookNeedsLink = value;
    }

    /// <summary>Whether the project shows its items rather than its keys.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowingKeys))]
    internal partial bool ShowingItems { get; private set; }

    internal bool ShowingKeys => !ShowingItems;

    internal RelayCommand ShowKeysCommand { get; }

    internal RelayCommand ShowItemsCommand { get; }

    /// <summary>The clipboard a row copies through.</summary>
    internal ClipboardCountdown Clipboard { get; }

    /// <summary>Copies a variable's value as <paramref name="copy"/> does, and counts it as the person's use of its item once it reached the clipboard.</summary>
    /// <param name="item">The item the value is in.</param>
    /// <param name="clipboard">The countdown <paramref name="copy"/> copies through.</param>
    /// <param name="copy">The copy, through <see cref="Clipboard"/>.</param>
    /// <returns>Completes once the copy was attempted and any use counted.</returns>
    internal async Task CopyCountedAsync(EntryName item, ClipboardCountdown clipboard, Func<Task> copy)
    {
        ArgumentNullException.ThrowIfNull(clipboard);
        ArgumentNullException.ThrowIfNull(copy);

        var landed = clipboard.Landings;
        await copy().ConfigureAwait(true);

        if (clipboard.Landings > landed)
        {
            _session.CountUse(item);
        }
    }

    /// <summary>The variables, masked.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Count), nameof(Summary))]
    internal partial IReadOnlyList<EnvVariableRow> Variables { get; private set; } = [];

    /// <summary>How many variables this project holds.</summary>
    internal int Count => Variables.Count;

    /// <summary>What the card says under its name.</summary>
    internal string Summary => UseText.Variables(Count);

    /// <summary>Whether another open vault has a project of this name, which the copied run command then names its vault for.</summary>
    internal Func<string, bool> ProjectElsewhere
    {
        get => Copy.ProjectElsewhere;
        init => Copy.ProjectElsewhere = value;
    }

    /// <summary>Told once the run command is copied, so the window can offer to link the <c>keypaste</c> it runs; none tells nobody.</summary>
    internal Action? RunCommandCopied
    {
        get => Copy.RunCommandCopied;
        init => Copy.RunCommandCopied = value;
    }

    /// <summary>
    /// What the project's record could not match back after an edit in another app, with what to do, or null; a reference carrying
    /// such a variable's ID is refused until it is settled.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRecordNotice))]
    internal partial string? RecordNotice { get; private set; }

    internal bool HasRecordNotice => RecordNotice is not null;

    [RelayCommand]
    private void DismissRecordNotice() => RecordNotice = null;

    /// <summary>The project's profiles: <c>dev</c> first, protected ones last.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<EnvProfileInfo> Profiles { get; private set; } = [];

    /// <summary>
    /// The list's stage rows: <see cref="Profiles"/>, plus the selected stage while it has
    /// no variable yet, placed before any protected one.
    /// </summary>
    [ObservableProperty]
    internal partial IReadOnlyList<EnvProfileColumn> Columns { get; private set; } = [];

    /// <summary>Every variable of the project, as the selected stage holds it. Holds no value.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRows))]
    internal partial IReadOnlyList<EnvKeyRow> Rows { get; private set; } = [];

    internal bool HasRows => Rows.Count > 0;

    /// <summary>Whether the selected profile is protected, so every release of it is asked live.</summary>
    internal bool SelectedIsProtected => EnvProfileNames.IsProtected(SelectedProfile);

    /// <summary>Whether the new-profile form is open.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFormOpen))]
    [NotifyCanExecuteChangedFor(nameof(BeginAddProfileCommand), nameof(ConfirmAddProfileCommand), nameof(CancelAddProfileCommand))]
    internal partial bool IsAddingProfile { get; private set; }

    /// <summary>The name of the stage being started, in lower case with dashes as it is typed (<see cref="EnvNameTyping.Stage"/>).</summary>
    internal string NewProfile
    {
        get => _newProfile;
        set
        {
            if (SetProperty(ref _newProfile, EnvNameTyping.Stage(value ?? string.Empty)))
            {
                _emptyProfileRefused = false;
                OnPropertyChanged(nameof(NewProfileProblem));
                OnPropertyChanged(nameof(HasNewProfileProblem));
            }
        }
    }

    internal RelayCommand BeginAddProfileCommand { get; }

    /// <summary>Selects the new profile and opens the add form, since its first key is what creates it.</summary>
    internal RelayCommand ConfirmAddProfileCommand { get; }

    internal RelayCommand CancelAddProfileCommand { get; }

    /// <summary>Every key against every profile. Holds no value.</summary>
    [ObservableProperty]
    internal partial EnvMatrix? Matrix { get; private set; }

    /// <summary>The profile the table shows and every add, replace, remove, import and launch goes to.</summary>
    /// <remarks>A profile that does not exist yet may be chosen: the first variable added to it creates it, as <c>project set --stage</c> does.</remarks>
    internal string SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            if (!EnvProfileNames.IsValid(value, out var invalid))
            {
                _report(invalid);
                return;
            }

            if (SetProperty(ref _selectedProfile, value))
            {
                BeginRenameSelectedStageCommand.NotifyCanExecuteChanged();
                OnPropertyChanged(nameof(SelectedIsProtected));
                Copy.Changed();
                Paste.Forget();
                Revealed = null;
                Removing = null;
                CancelReplace();
                CloseEntryForms();
                Reload();
            }
        }
    }

    /// <summary>Which variable is revealed right now, by name. Never its value.</summary>
    /// <remarks>
    /// Exposed so a test can assert that revealing is single and transient without reaching into a
    /// control. A key is already on screen; a value is what must not be.
    /// </remarks>
    internal string? RevealedKey => Revealed?.Key;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RevealedKey))]
    private partial EnvVariableRow? Revealed { get; set; }

    /// <summary>The variable a confirmation is pending for, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RemovePrompt), nameof(IsRemoving), nameof(IsFormOpen))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmRemoveCommand), nameof(CancelRemoveCommand))]
    internal partial EnvVariableRow? Removing { get; private set; }

    internal bool IsRemoving => Removing is not null;

    partial void OnRemovingChanged(EnvVariableRow? oldValue, EnvVariableRow? newValue)
    {
        oldValue?.ConfirmRemove(false);
        newValue?.ConfirmRemove(true);
    }

    /// <summary>Whether a form, preview or confirmation is open or a variable is ready to save.</summary>
    internal bool IsFormOpen => Paste.CanSaveNew || IsAnotherFormOpen;

    /// <summary>Whether the add row's Save takes the accent: a variable is ready to save and no other form holds it.</summary>
    internal bool AddRowLeads => Paste.CanSaveNew && !IsAnotherFormOpen;

    private bool IsAnotherFormOpen =>
        Paste.IsPreviewing || IsAddingProfile || IsReplacing || IsRemoving || IsAddingEntry || IsConfirmingTagChange
        || Folder.IsReviewingMove || Folder.IsReviewingUndo || Copy.IsConfirmingCopy || IsRenaming || IsConfirmingDelete || IsRenamingStage;

    /// <summary>The variable whose value is being replaced, or null.</summary>
    /// <remarks>
    /// One at a time, on the project rather than on each row, for the reason
    /// <see cref="Removing"/> is shaped this way and <see cref="RevealedKey"/> before it: a form
    /// per row would mean one live <see cref="SecretField"/> per variable, and a screen holding
    /// thirty buffers in order to use one of them.
    /// </remarks>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReplacePrompt), nameof(ReplaceWords), nameof(IsReplacing), nameof(IsFormOpen))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmReplaceCommand), nameof(CancelReplaceCommand))]
    internal partial EnvVariableRow? Replacing { get; private set; }

    internal bool IsReplacing => Replacing is not null;

    /// <summary>What the replace form is headed with.</summary>
    /// <remarks>An entry several environments read is named with each of them, since every one gets the new value.</remarks>
    internal string ReplacePrompt => Replacing is { } row
        ? $"New value for {row.DisplayKey} on {EntryName.Shown(row.Source.Entry)}{ReadBy(row.Source.Entry)}. The old one stays in the item's history."
        : string.Empty;

    /// <summary>The key and the item in <see cref="ReplacePrompt"/>, for its mono runs.</summary>
    internal string? ReplaceWords => Replacing is { } row ? $"{row.DisplayKey}|{EntryName.Shown(row.Source.Entry)}" : null;

    /// <summary>The value replacing an existing variable value.</summary>
    internal SecretField ReplacementValue { get; }

    /// <summary>Generate, beside a form's value: a generated value in place of what the field holds.</summary>
    internal RelayCommand<SecretField> GenerateIntoCommand { get; }

    /// <summary>Puts a generated value in a form's field, or why none can be generated under the replace form.</summary>
    internal void GenerateInto(SecretField? field)
    {
        if (field is null)
        {
            return;
        }

        if (Generator.Recipe is { } recipe)
        {
            ReplaceProblem = null;
            field.Generate(recipe);
        }
        else
        {
            field.Clear();
            ReplaceProblem = ReferenceEquals(field, ReplacementValue) ? Generator.Error : null;
        }
    }

    internal DesktopPreferences? GeneratorPreferences { get; init; }

    /// <summary>What Generate puts in the replace form's value.</summary>
    internal GeneratorViewModel Generator { get; } = new();

    /// <summary>Generate, beside a form's value: the generator, whose Apply puts its value in that field.</summary>
    internal RelayCommand<SecretField> OpenGeneratorCommand { get; }

    /// <summary>The generator while it is open for a replacement value, else null.</summary>
    internal GeneratorPopoverViewModel? ReplacementGenerator => GeneratorFor(ReplacementValue);

    private GeneratorPopoverViewModel? GeneratorFor(SecretField field) =>
        _generatorPopover is { } panel && ReferenceEquals(panel.Target, field) ? panel : null;

    private void OpenGeneratorFor(SecretField? field)
    {
        if (field is null || GeneratorFor(field) is not null)
        {
            return;
        }

        CloseGenerator();
        SecretRecipe? saved = null;
        if (ReferenceEquals(field, ReplacementValue) && !field.IsGenerated && Replacing is { } row)
        {
            using var read = _session.Read();
            saved = read.Vault?.ReadGeneratorSettings(row.Source.Entry);
        }

        GeneratorPopover = new GeneratorPopoverViewModel(Clipboard, Generator, field, value => KeepGeneratedAsync(field, value),
            value => UseGenerated(field, value), CloseGenerator, GeneratorPreferences, saved);
    }

    // A replaced variable's value is kept on the item that holds it, under the variable's field; a new variable has no item yet.
    private Task<string?> KeepGeneratedAsync(SecretField field, SecretField value)
    {
        if (!ReferenceEquals(field, ReplacementValue) || Replacing is not { } row)
        {
            return GeneratorHistoryViewModel.KeepAsync(_session, value, null);
        }

        string? uuid;

        using (var read = _session.Read())
        {
            uuid = read.Vault?.EntryUuid(row.Source.Entry);
        }

        return GeneratorHistoryViewModel.KeepAsync(_session, value, uuid, row.Source.Field);
    }

    private void UseGenerated(SecretField field, SecretField value)
    {
        field.TakeFrom(value);
        _replacementFromPopover |= ReferenceEquals(field, ReplacementValue);
        ReplaceProblem = null;
    }

    private void CloseGenerator()
    {
        var panel = GeneratorPopover;
        GeneratorPopover = null;
        panel?.Dispose();
    }

    /// <summary>The generator open for one of the project's fields, or null while it is closed.</summary>
    internal GeneratorPopoverViewModel? GeneratorPopover
    {
        get => _generatorPopover;
        private set
        {
            _generatorPopover = value;
            OnPropertyChanged(nameof(GeneratorPopover));
            OnPropertyChanged(nameof(ReplacementGenerator));
        }
    }

    private void OnPasteChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(EnvPasteViewModel.IsPreviewing) or nameof(EnvPasteViewModel.CanSaveNew))
        {
            OnPropertyChanged(nameof(IsFormOpen));
        }
    }

    partial void OnReplacingChanged(EnvVariableRow? oldValue, EnvVariableRow? newValue)
    {
        _replacementFromPopover = false;
        oldValue?.EditInPlace(false);
        newValue?.EditInPlace(true);

        if (GeneratorFor(ReplacementValue) is not null)
        {
            CloseGenerator();
        }
    }

    /// <summary>Replaces the value, having been given one.</summary>
    internal AsyncRelayCommand ConfirmReplaceCommand { get; }

    internal RelayCommand CancelReplaceCommand { get; }

    /// <summary>Why the replace form's value did not go in, shown under it; the form stays open.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReplaceProblem))]
    internal partial string? ReplaceProblem { get; private set; }

    internal bool HasReplaceProblem => ReplaceProblem is not null;

    /// <summary>Opens the replace form for one row.</summary>
    /// <param name="row">The variable whose value is being replaced.</param>
    internal void BeginReplace(EnvVariableRow row)
    {
        ShowingItems = false;
        CloseEntryForms();
        ReplacementValue.Clear();
        Replacing = row;
        _report(null);
    }

    /// <summary>What the confirmation asks.</summary>
    internal string RemovePrompt => Removing is { } row
        ? $"Remove {row.DisplayKey} from {EntryNameSanitizer.Sanitize(row.Source.Entry.Title).Text}{ReadBy(row.Source.Entry)}?"
        : string.Empty;

    /// <summary>The other environments an entry serves, the open project's by name and another project's as <c>project/environment</c>.</summary>
    /// <param name="entry">The entry.</param>
    /// <param name="environment">The environment it is being shown in, left out.</param>
    internal IReadOnlyList<string> Elsewhere(EntryName entry, string environment) =>
        [.. (_catalog?.AlsoIn(entry, Name, environment) ?? []).Select(membership => membership.ShownFrom(Name))];

    /// <summary>", which billing/dev and billing/staging read" for an entry more than one environment reads; empty otherwise.</summary>
    private string ReadBy(EntryName entry)
    {
        var environments = (_catalog?.EnvironmentsOf(entry) ?? []).Select(membership => EntryNameSanitizer.SanitizePath(membership.ToString()).Text).ToArray();

        return environments.Length < 2
            ? string.Empty
            : $", which {string.Join(", ", environments[..^1])} and {environments[^1]} read";
    }

    /// <summary>Why the environment name typed cannot be used, or null; an empty name only once Add is pressed on it.</summary>
    internal string? NewProfileProblem =>
        (NewProfile.Trim().Length > 0 || _emptyProfileRefused) && !EnvProfileNames.IsValid(NewProfile.Trim(), out var invalid) ? invalid : null;

    internal bool HasNewProfileProblem => NewProfileProblem is not null;

    /// <summary>What leaving would lose: the first form here holding what was typed, or null.</summary>
    internal string? UnsavedDraft => EditingDraft ?? Setup.Draft;

    private string? EditingDraft => ProfileDraft() ?? Paste.Draft() ?? ReplaceDraft();

    // A first import can finish this choice in place. Any other work still goes through the discard question.
    internal ProjectFolderChoice? PendingDrop =>
        !IsFormOpen && EditingDraft is null && !Setup.IsLinking && Setup.Pending is { Waiting.IsCancellationRequested: false } choice ? choice : null;

    internal void ReviewDrop(ProjectFolderChoice choice, string path)
    {
        using var read = _session.Read();
        if (ReferenceEquals(choice, PendingDrop) && read.Vault is { } vault && choice.Matches(vault))
        {
            Folder.ReviewFile(path);
        }
    }

    internal Func<string?> ProfileDraft => () => IsAddingProfile && NewProfile.Trim().Length > 0 ? "this new stage" : null;

    internal Func<string?> ReplaceDraft => () =>
        IsReplacing && ReplacementValue.HasValue && !ReplacementValue.IsGenerated ? "this new value" : null;

    /// <summary>What Return does on the tag change's confirmation: nothing when the change takes keys away, which is its danger form.</summary>
    internal ICommand? TagChangeReturnCommand => TagChangeAdds ? ConfirmTagChangeCommand : null;

    internal AsyncRelayCommand ConfirmRemoveCommand { get; }

    internal RelayCommand CancelRemoveCommand { get; }

    /// <summary>Each environment of <see cref="Columns"/> with the entries tagged into it.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<EnvEnvironmentEntries> Environments { get; private set; } = [];

    /// <summary>Whether the form that tags an entry into an environment is open.</summary>
    internal bool IsAddingEntry => AddingEntryTo is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAddingEntry), nameof(AddEntryTitle), nameof(IsFormOpen))]
    [NotifyCanExecuteChangedFor(nameof(CancelAddEntryCommand))]
    private partial string? AddingEntryTo { get; set; }

    internal string AddEntryTitle => AddingEntryTo is { } environment
        ? $"Add an item to {EntryNameSanitizer.Sanitize(environment).Text}"
        : string.Empty;

    /// <summary>What the add form's list is narrowed to: part of an entry's path, in any case.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EntryCandidates), nameof(CandidateNote))]
    internal partial string EntryFilter { get; set; } = string.Empty;

    /// <summary>
    /// The entries the add form offers for <see cref="EntryFilter"/>: never one already in the
    /// environment, one in the recycle bin or one of keypaste's own.
    /// </summary>
    internal IReadOnlyList<EnvEntryCandidate> EntryCandidates => [.. Matching().Take(_shownCandidates)];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EntryCandidates), nameof(CandidateNote))]
    private partial IReadOnlyList<EnvEntryCandidate> Candidates { get; set; } = [];

    /// <summary>What the add form says under its list: that nothing matches, or how many more the filter hides.</summary>
    internal string CandidateNote
    {
        get
        {
            var count = Matching().Count();

            return count == 0 ? "No other item matches."
                : count > _shownCandidates ? $"{UseText.Count(count - _shownCandidates)} more. Type part of a title to narrow the list."
                : string.Empty;
        }
    }

    /// <summary>The entry chosen in the add form; choosing one says what tagging it does, before anything is written.</summary>
    internal EnvEntryCandidate? ChosenEntry
    {
        get => _chosenEntry;
        set
        {
            if (SetProperty(ref _chosenEntry, value))
            {
                PreviewAdd(value);
            }
        }
    }

    /// <summary>The tag change waiting for the person's answer, as the entry pane asks it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TagChangeReturnCommand))]
    [NotifyPropertyChangedFor(nameof(IsConfirmingTagChange), nameof(TagChangeLines), nameof(TagChangeAdds), nameof(TagChangeAction), nameof(IsFormOpen))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmTagChangeCommand), nameof(CancelTagChangeCommand))]
    internal partial ProjectTagChange? PendingTagChange { get; private set; }

    internal bool IsConfirmingTagChange => PendingTagChange is not null;

    /// <summary>What the change does: the stage it reaches and the fields that join or leave it, never a value; an item added is named by its title.</summary>
    internal IReadOnlyList<string> TagChangeLines => PendingTagChange switch
    {
        null => [],
        { Adding: true, Moves: true, ShownStage: { } stage } change => AddingLines(change, stage),
        var change => change.Describe(),
    };

    private static List<string> AddingLines(ProjectTagChange change, string stage)
    {
        var title = TitleOf(change.Entry);
        var adds = change.FieldNames is { } names
            ? UseText.AddsVariables(title, names, stage)
            : UseText.NoVariablesToAdd(title, stage);

        return change.Protects ? [adds, Resources.Strings.AgentsAreAskedEveryTimeForAProtectedStage] : [adds];
    }

    internal bool TagChangeAdds => PendingTagChange?.Adding ?? false;

    internal string TagChangeAction => PendingTagChange is { ShownStage: { } stage } change
        ? change.Adding
            ? $"Add to {stage}"
            : $"Remove from {stage}"
        : string.Empty;

    /// <summary>Writes the pending tag change.</summary>
    internal AsyncRelayCommand ConfirmTagChangeCommand { get; }

    internal RelayCommand CancelTagChangeCommand { get; }

    /// <summary>Reads the project again.</summary>
    internal void Reload()
    {
        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            Variables = [];
            _catalog = null;
            Environments = [];
            CloseEntryForms();
            Copy.Refresh([]);
            Seal.Refresh();
            Profiles = [];
            Matrix = null;
            Columns = [];
            Rows = [];
            RecordNotice = null;

            // A half-entered value is as much a secret as a stored one, and the screen is about to
            // be disposed anyway. Clearing here means the lock holds on whichever path runs.
            Paste.Forget();
            Folder.Forget();
            Setup.Forget();
            ReplacementValue.Clear();
            Replacing = null;
            return;
        }

        var matrix = EnvMatrix.Build(vault, Name, _session.Clock);
        Matrix = matrix;
        Profiles = matrix.Profiles;

        var listing = EnvResolution.List(vault, Name, SelectedProfile);
        IReadOnlyList<string> referenceKeys = [.. listing.Variables.Select(variable => variable.Key).Distinct(StringComparer.Ordinal)];
        var ids = ProjectRecords.IdsOf(vault, Name, listing.Sources);

        // A key two entries hold has no one value to copy, replace or remove; its cell says so,
        // and the entry pane edits each copy.
        var single = listing.Sources.GroupBy(source => source.Key, StringComparer.Ordinal)
            .Where(key => key.Count() == 1)
            .Select(key => key.Key)
            .ToHashSet(StringComparer.Ordinal);

        Variables =
        [
            .. listing.Variables
                .Zip(listing.Sources)
                .Where(pair => single.Contains(pair.Second.Key))
                .Select(pair => new EnvVariableRow(this, pair.Second, pair.First.Value.Length, SelectedProfile, ids.GetValueOrDefault(pair.Second.Key))),
        ];

        _catalog = ProjectCatalog.Read(vault);
        RecordNotice = Unmatched(vault);

        Layout();
        ListEnvironments(vault);
        Folder.Refresh([.. Columns.Select(column => column.Name)]);
        Copy.Refresh(referenceKeys, ids);
        Seal.Refresh();
    }

    /// <summary>Each finding of this project's record, then what settles it; null when there is none.</summary>
    private string? Unmatched(Core.Vault vault)
    {
        var findings = ProjectRecords.Findings(vault).Where(finding => string.Equals(finding.Project, Name, StringComparison.Ordinal)).ToList();

        return findings.Count == 0
            ? null
            : string.Join(" ", findings.Select(finding => finding.Text)) + " " + Strings.ProjectRecordUnmatchedFix;
    }

    /// <summary>
    /// What Copy reference copies: the row's reference with its variable's ID, which the project's record is given and saved the first
    /// time; a save that fails leaves the ID in the open vault, which the next save writes.
    /// </summary>
    internal async Task<string> ReferenceWithIdAsync(EnvVariableRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        var project = Name;
        await _session.WriteAsync(vault => ProjectRecords.Ensure(vault, project), update => update.Changed).ConfigureAwait(true);

        using var read = _session.Read();

        return read.Vault is { } vault && ProjectRecords.IdsOf(vault, Name, [row.Source]).GetValueOrDefault(row.Key) is { } id
            ? KpReferences.WithId(KpReferences.For(Name, row.Stage, row.Key), id)
            : row.Reference;
    }

    /// <summary>Reads the project again, and the screen's project list, since a write may have made this project or emptied it.</summary>
    private void ReloadWithProjects()
    {
        Reload();
        _projectsChanged();
    }

    /// <summary>The entries tagged into one of this project's environments.</summary>
    private IReadOnlyList<EntryName> MembersOf(string environment) =>
        _catalog?.Find(Name, environment)?.Members ?? [];

    private void ListEnvironments(Core.Vault vault)
    {
        Environments =
        [
            .. Columns.Select(column => new EnvEnvironmentEntries(
                column.Name,
                column.IsProtected,
                [.. MembersOf(column.Name).Select((entry, index) => new EnvMemberRow(
                    entry,
                    column.Name,
                    KeysOn(vault, entry, Name),
                    Elsewhere(entry, column.Name),
                    new RelayCommand(() => BeginRemoveEntry(entry, column.Name)))
                {
                    FollowsAnother = index > 0,
                })],
                new RelayCommand(() => BeginAddEntry(column.Name)))),
        ];
    }

    /// <summary>The names of an entry's fields a project releases; no value is read.</summary>
    private static IReadOnlyList<string> KeysOn(Core.Vault vault, EntryName entry, string project)
    {
        try
        {
            return [.. (vault.Fields(entry) ?? []).Select(field => field.Name).Where(name => EnvConvention.IsVariableField(name, entry.Title)).Order(StringComparer.Ordinal)];
        }
        catch (VaultException)
        {
            return [];
        }
    }

    private void Layout()
    {
        var profiles = Profiles.ToList();

        if (!profiles.Any(profile => string.Equals(profile.Name, SelectedProfile, StringComparison.Ordinal)))
        {
            var pending = new EnvProfileInfo(SelectedProfile, EnvProfileNames.IsProtected(SelectedProfile));
            var firstProtected = profiles.FindIndex(profile => profile.IsProtected);
            profiles.Insert(pending.IsProtected || firstProtected < 0 ? profiles.Count : firstProtected, pending);
        }

        var selected = Variables.ToDictionary(row => row.Key, StringComparer.Ordinal);
        var keys = (Matrix?.Rows.Select(row => row.Key) ?? []).Union(selected.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal);

        // The first row of a key wins, as EnvMatrix.Row finds it.
        var matrixRows = new Dictionary<string, EnvMatrixRow>(StringComparer.Ordinal);

        foreach (var matrixRow in Matrix?.Rows ?? [])
        {
            matrixRows.TryAdd(matrixRow.Key, matrixRow);
        }

        List<EnvKeyRow> rows = [.. keys.Select(key => new EnvKeyRow(key, [.. profiles.Select(profile => Cell(key, profile.Name))], SelectedProfile))];
        var common = rows
            .Select(row => row.Selected)
            .Where(cell => cell.Sources.Count == 1)
            .GroupBy(cell => cell.Sources[0], StringComparer.Ordinal)
            .OrderByDescending(held => held.Count())
            .ThenBy(held => held.Key, StringComparer.Ordinal)
            .FirstOrDefault();

        Rows = [.. rows.Select(row => row with { CommonSource = common?.Key })];

        Columns =
        [
            .. profiles.Select(profile => new EnvProfileColumn(
                profile.Name,
                profile.IsProtected,
                string.Equals(profile.Name, SelectedProfile, StringComparison.Ordinal),
                new RelayCommand(() => SelectedProfile = profile.Name))
            {
                ShowsDefault = _catalog?.Find(Name) is null && string.Equals(profile.Name, EnvProfileNames.Default, StringComparison.Ordinal),
                IsRenaming = string.Equals(profile.Name, RenamingStage, StringComparison.Ordinal),
                Rename = string.Equals(profile.Name, EnvProfileNames.Default, StringComparison.Ordinal) ? null : new RelayCommand(() => BeginRenameStage(profile.Name)),
                MissingCount = Rows.Count(row => row.Cells.Any(cell => cell.IsMissing && string.Equals(cell.Profile, profile.Name, StringComparison.Ordinal))),
            }),
        ];

        EnvProfileCell Cell(string key, string profile)
        {
            var known = matrixRows.GetValueOrDefault(key)?.Cells.FirstOrDefault(cell => string.Equals(cell.Profile, profile, StringComparison.Ordinal));
            var isSelected = string.Equals(profile, SelectedProfile, StringComparison.Ordinal);
            var variable = isSelected ? selected.GetValueOrDefault(key) : null;
            var state = known?.State ?? (variable is null ? EnvCellState.Missing : EnvCellState.Set);
            var sources = known?.Sources ?? [];

            return new EnvProfileCell(
                profile,
                state,
                known?.Problem,
                known?.SameValueAs ?? [],
                variable,
                new RelayCommand(() => Act(key, profile, state)))
            {
                Sources = [.. sources.Select(EntryName.Shown)],
                SourceTitles = [.. sources.Select(TitleOf)],
                Also = sources is [var only] ? Elsewhere(only, profile) : [],
                Picked = known?.Picked ?? false,
                Holders = known is { Holders: { Count: > 1 } holders }
                    ? [.. holders.Select((holder, index) => new EnvPickChoice(
                        TitleOf(holder.Source.Entry),
                        known.HolderOrigins.ElementAtOrDefault(index) ?? string.Empty,
                        new AsyncRelayCommand(() => PickItemAsync(new EnvClash(Name, profile, key, holders), index))))]
                    : [],
            };
        }
    }

    private static string TitleOf(EntryName entry) => EntryNameSanitizer.Sanitize(entry.Title).Text;

    /// <summary>Keeps the person's pick of which item answers for a variable several items in a stage hold, as a run's picker does.</summary>
    /// <remarks>Its line is written before the save; a pick whose line can't be written is taken back and not kept.</remarks>
    private async Task PickItemAsync(EnvClash clash, int holder)
    {
        var unrecorded = false;
        var write = await _session.WriteAsync(
            vault =>
            {
                var before = vault.Checkpoint();

                if (!ProjectRecords.Pick(vault, clash, holder))
                {
                    return false;
                }

                if (_session.RecordPick(clash, holder))
                {
                    return true;
                }

                unrecorded = true;
                vault.Restore(before);
                return false;
            },
            picked => picked).ConfigureAwait(true);
        _report(unrecorded ? "The pick wasn't kept: keypaste couldn't record it in its audit log." : write.Outcome == WriteOutcome.Saved ? null : write.Problem("pick it again"));
        Reload();
    }

    private void Act(string key, string profile, EnvCellState state)
    {
        SelectedProfile = profile;

        if (state == EnvCellState.Missing && string.Equals(SelectedProfile, profile, StringComparison.Ordinal))
        {
            Paste.BeginSet(key);
        }
    }

    private void BeginAddProfile()
    {
        ShowingItems = false;
        CloseEntryForms();
        NewProfile = string.Empty;
        _emptyProfileRefused = false;
        OnPropertyChanged(nameof(NewProfileProblem));
        OnPropertyChanged(nameof(HasNewProfileProblem));
        IsAddingProfile = true;
        _report(null);
    }

    private void ConfirmAddProfile()
    {
        var profile = NewProfile.Trim();

        if (!EnvProfileNames.IsValid(profile, out _))
        {
            _emptyProfileRefused = true;
            OnPropertyChanged(nameof(NewProfileProblem));
            OnPropertyChanged(nameof(HasNewProfileProblem));
            return;
        }

        IsAddingProfile = false;
        NewProfile = string.Empty;
        SelectedProfile = profile;
        Paste.AskForFocus();
    }

    private void OnCopyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(EnvCopyMenu.IsConfirmingCopy))
        {
            OnPropertyChanged(nameof(IsFormOpen));
        }
    }

    /// <summary>The names a stage holds, which the folder's <c>.env</c> is set against; no value is kept.</summary>
    private IReadOnlyList<string> KeysOf(string stage)
    {
        using var read = _session.Read();

        return read.Vault is { } vault
            ? [.. EnvResolution.List(vault, Name, stage).Variables.Select(variable => variable.Key).Distinct(StringComparer.Ordinal)]
            : [];
    }

    private void OnFolderChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ProjectFolderViewModel.IsReviewingMove) or nameof(ProjectFolderViewModel.IsReviewingUndo))
        {
            OnPropertyChanged(nameof(IsFormOpen));
        }
    }

    /// <summary>Told the environment's new name once a rename is saved, for the screen to open it under that name.</summary>
    internal Action<string>? Renamed { get; init; }

    /// <summary>Shows an outcome as a toast with a button, such as a conversion's Undo import; null to announce it alone.</summary>
    internal Action<string, ToastAction>? Offer
    {
        get => Folder.Offer;
        init => Folder.Offer = value;
    }

    /// <summary>Told once the environment is deleted, for the screen to leave it.</summary>
    internal Action? Deleted { get; init; }

    /// <summary>Whether Rename… waits for a new name.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFormOpen))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmRenameCommand), nameof(CancelRenameCommand))]
    internal partial bool IsRenaming { get; private set; }

    /// <summary>The new name as typed.</summary>
    internal string RenameTo
    {
        get => _renameTo;
        set
        {
            if (SetProperty(ref _renameTo, value ?? string.Empty))
            {
                PreviewRename();
            }
        }
    }

    /// <summary>What renaming does, a line each, before it is written; empty until a usable name is typed.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<string> RenameLines { get; private set; } = [];

    /// <summary>Why the name typed cannot be used, or null; nothing while the box is empty.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRenameProblem))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmRenameCommand))]
    internal partial string? RenameProblem { get; private set; }

    internal bool HasRenameProblem => RenameProblem is not null;

    /// <summary>"Update 3 references in ~/code/acme/.env.keypaste", when the folder's reference file names the environment; empty otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OffersReferenceUpdate))]
    internal partial string ReferenceUpdate { get; private set; } = string.Empty;

    internal bool OffersReferenceUpdate => ReferenceUpdate.Length > 0;

    /// <summary>Whether the folder's references follow the rename; on by default.</summary>
    [ObservableProperty]
    internal partial bool UpdatesReferences { get; set; } = true;

    internal RelayCommand BeginRenameCommand { get; }

    /// <summary>Asks the new name's box for the keyboard; the view focuses it each time this changes.</summary>
    [ObservableProperty]
    internal partial int RenameFocusRequests { get; private set; }

    internal AsyncRelayCommand ConfirmRenameCommand { get; }

    internal RelayCommand CancelRenameCommand { get; }

    /// <summary>Told the environment and a stage's old name once the stage is renamed, so a terminal allowed to load it asks again.</summary>
    internal Action<string, string>? StageRenamed { get; init; }

    /// <summary>Shows a folder's file against its verified copy in the app's seal window and answers whether the person sealed; null while the app answers nothing.</summary>
    internal Func<Core.Approval.FileSealPrompt, Task<bool>>? AskSeal { get; init; }

    /// <summary>The stage whose name is being edited in place, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRenamingStage), nameof(IsFormOpen))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmRenameStageCommand), nameof(CancelRenameStageCommand))]
    internal partial string? RenamingStage { get; private set; }

    internal bool IsRenamingStage => RenamingStage is not null;

    /// <summary>The stage's new name, in lower case with dashes as it is typed.</summary>
    internal string StageRenameTo
    {
        get => _stageRenameTo;
        set
        {
            if (SetProperty(ref _stageRenameTo, EnvNameTyping.Stage(value ?? string.Empty)))
            {
                PreviewStageRename();
            }
        }
    }

    /// <summary>What renaming the stage does, protection included, before it is written.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<string> StageRenameLines { get; private set; } = [];

    /// <summary>Why the name typed cannot be used, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStageRenameProblem))]
    internal partial string? StageRenameProblem { get; private set; }

    internal bool HasStageRenameProblem => StageRenameProblem is not null;

    /// <summary>"Update 2 references in …/.env.keypaste", when the folder's references name the stage; empty otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OffersStageReferenceUpdate))]
    internal partial string StageReferenceUpdate { get; private set; } = string.Empty;

    internal bool OffersStageReferenceUpdate => StageReferenceUpdate.Length > 0;

    /// <summary>Whether the folder's references follow the stage's rename; on by default.</summary>
    [ObservableProperty]
    internal partial bool UpdatesStageReferences { get; set; } = true;

    /// <summary>Asks the in-place name for the keyboard.</summary>
    [ObservableProperty]
    internal partial int StageRenameFocusRequests { get; private set; }

    /// <summary>Rename stage… from the ⋯ menu: the stage in view.</summary>
    internal RelayCommand BeginRenameSelectedStageCommand { get; }

    internal AsyncRelayCommand ConfirmRenameStageCommand { get; }

    internal RelayCommand CancelRenameStageCommand { get; }

    private StageRename? _stageRename;
    private string _stageRenameTo = string.Empty;

    /// <summary>How many lines of the folder's reference file a rename changes, and the file as it then reads, sealed again when it was sealed; none while locked.</summary>
    private (int Count, string Text) PlanReferences(Func<Core.Vault, (int Count, string Text)> plan) => _session.Read(plan, (0, string.Empty));

    internal void BeginRenameStage(string stage)
    {
        CloseKeyForms();
        CancelRename();
        CancelDelete();
        _stageRename = null;
        _stageRenameTo = stage;
        OnPropertyChanged(nameof(StageRenameTo));
        StageRenameLines = [];
        StageRenameProblem = null;
        UpdatesStageReferences = true;
        var references = Folder.ReferencePath is { } path ? PlanReferences(vault => (ProjectReferenceRename.PlanStage(vault, path, Name, stage, stage + "-", out var planned), planned)).Count : 0;
        StageReferenceUpdate = references > 0 && Folder.ReferencePath is { } shown ? UseText.UpdateReferences(references, ProjectFolderViewModel.ShownPath(shown)) : string.Empty;
        RenamingStage = stage;
        Layout();
        StageRenameFocusRequests++;
        _report(null);
    }

    private void PreviewStageRename()
    {
        var renamed = StageRenameTo;

        using var read = _session.Read();

        if (RenamingStage is not { } stage || read.Vault is not { } vault || renamed.Length == 0 || string.Equals(renamed, stage, StringComparison.Ordinal))
        {
            _stageRename = null;
            StageRenameLines = [];
            StageRenameProblem = null;
            ConfirmRenameStageCommand.NotifyCanExecuteChanged();
            return;
        }

        var rename = StageRename.Preview(vault, Name, stage, renamed);
        _stageRename = rename.Refusal is null ? rename : null;
        StageRenameLines = rename.Refusal is null ? rename.Describe() : [];
        StageRenameProblem = rename.Refusal is { } refusal ? EntryNameSanitizer.SanitizeProse(refusal, 1024).Text.TrimEnd('.') + "." : null;
        ConfirmRenameStageCommand.NotifyCanExecuteChanged();
    }

    private async Task ConfirmRenameStageAsync()
    {
        if (_stageRename is not { } rename)
        {
            return;
        }

        string? stopped = null;
        var write = await _session.WriteAsync(vault => rename.TryApply(vault, out stopped), changed => changed).ConfigureAwait(true);

        if (write.Outcome != WriteOutcome.Saved)
        {
            _report(stopped is { Length: > 0 } ? EntryNameSanitizer.SanitizeProse(stopped, 1024).Text.TrimEnd('.') + "." : write.Problem("rename it again"));
            PreviewStageRename();
            return;
        }

        var problems = new List<string>();

        if (stopped is { Length: > 0 })
        {
            problems.Add(EntryNameSanitizer.SanitizeProse(stopped, 1024).Text.TrimEnd('.') + ".");
        }

        if (OffersStageReferenceUpdate && UpdatesStageReferences && Folder.ReferencePath is { } path
            && PlanReferences(vault => (ProjectReferenceRename.PlanStage(vault, path, Name, rename.Stage, rename.Renamed, out var planned), planned)) is { Count: > 0 } stageFile
            && !ProjectReferenceRename.TryWrite(path, stageFile.Text, out var error))
        {
            problems.Add($"{path} was not updated: {error.TrimEnd('.')}.");
        }

        StageRenamed?.Invoke(Name, rename.Stage);
        RenamingStage = null;
        _stageRename = null;
        ReloadWithProjects();
        SelectedProfile = rename.Renamed;
        _report(problems.Count > 0 ? string.Join(" ", problems) : null);
        _announce(UseText.RenamedEnvironment(EntryNameSanitizer.Sanitize(rename.Stage).Text, EntryNameSanitizer.Sanitize(rename.Renamed).Text), ToastTone.Success);
    }

    private void CancelRenameStage()
    {
        RenamingStage = null;
        _stageRename = null;
        StageRenameLines = [];
        StageRenameProblem = null;
        Layout();
    }

    /// <summary>Whether Delete… waits for its answer.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFormOpen))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmDeleteCommand), nameof(CancelDeleteCommand))]
    internal partial bool IsConfirmingDelete { get; private set; }

    /// <summary>The question Delete… asks, naming the environment.</summary>
    internal string DeleteQuestion => UseText.DeleteEnvironment(DisplayName);

    /// <summary>What Delete project… lists as going (422a): the stages with how many there are and the variables, then the linked folder.</summary>
    internal IReadOnlyList<ProjectDeleteRow> DeleteRows =>
    [
        new("braces", string.Join(" · ", Profiles.Select(profile => EntryNameSanitizer.Sanitize(profile.Name).Text)), UseText.StagesAndVariables(Profiles.Count, Count)),
        .. Folder.Folder is not null ? [new ProjectDeleteRow("folder", Folder.FolderTip, Strings.LinkedFolder)] : Array.Empty<ProjectDeleteRow>(),
    ];

    /// <summary>Delete's button, naming the project it deletes.</summary>
    internal string DeleteAction => UseText.DeleteNamed(DisplayName);

    internal RelayCommand BeginDeleteCommand { get; }

    internal AsyncRelayCommand ConfirmDeleteCommand { get; }

    internal RelayCommand CancelDeleteCommand { get; }

    private ProjectRename? _rename;
    private ProjectDeletion? _deletion;
    private string _renameTo = string.Empty;

    private void BeginRename()
    {
        CloseKeyForms();
        CancelDelete();
        _renameTo = Name;
        OnPropertyChanged(nameof(RenameTo));
        _rename = null;
        RenameLines = [];
        RenameProblem = null;
        UpdatesReferences = true;
        var references = Folder.ReferencePath is { } path ? PlanReferences(vault => (ProjectReferenceRename.Plan(vault, path, Name, Name + "-", out var planned), planned)).Count : 0;
        ReferenceUpdate = references > 0 && Folder.ReferencePath is { } shown ? UseText.UpdateReferences(references, ProjectFolderViewModel.ShownPath(shown)) : string.Empty;
        IsRenaming = true;
        RenameFocusRequests++;
        _report(null);
    }

    private void PreviewRename()
    {
        var renamed = RenameTo.Trim();

        using var read = _session.Read();

        if (!IsRenaming || read.Vault is not { } vault || renamed.Length == 0 || string.Equals(renamed, Name, StringComparison.Ordinal))
        {
            _rename = null;
            RenameLines = [];
            RenameProblem = null;
            ConfirmRenameCommand.NotifyCanExecuteChanged();
            return;
        }

        var rename = ProjectRename.Preview(vault, Name, renamed);
        _rename = rename.Refusal is null ? rename : null;
        RenameLines = rename.Refusal is null ? rename.Describe() : [];
        RenameProblem = rename.Refusal is { } refusal ? EntryNameSanitizer.SanitizeProse(refusal, 1024).Text.TrimEnd('.') + "." : null;
        ConfirmRenameCommand.NotifyCanExecuteChanged();
    }

    private async Task ConfirmRenameAsync()
    {
        if (_rename is not { } rename)
        {
            return;
        }

        string? stopped = null;
        var write = await _session.WriteAsync(vault => rename.TryApply(vault, out stopped), changed => changed).ConfigureAwait(true);

        if (stopped is { Length: > 0 } || write.Outcome != WriteOutcome.Saved)
        {
            _report(stopped is { Length: > 0 } ? EntryNameSanitizer.SanitizeProse(stopped, 1024).Text.TrimEnd('.') + "." : write.Problem("rename it again"));
            PreviewRename();
            return;
        }

        var problems = new List<string>();

        if (OffersReferenceUpdate && UpdatesReferences && Folder.ReferencePath is { } path
            && PlanReferences(vault => (ProjectReferenceRename.Plan(vault, path, Name, rename.Renamed, out var planned), planned)) is { Count: > 0 } renamedFile
            && !ProjectReferenceRename.TryWrite(path, renamedFile.Text, out var error))
        {
            problems.Add($"{path} was not updated: {error.TrimEnd('.')}.");
        }

        IsRenaming = false;
        _report(problems.Count > 0 ? string.Join(" ", problems) : null);
        _announce(UseText.RenamedEnvironment(DisplayName, EntryNameSanitizer.Sanitize(rename.Renamed).Text), ToastTone.Success);
        Renamed?.Invoke(rename.Renamed);
    }

    private void CancelRename()
    {
        IsRenaming = false;
        _rename = null;
        RenameLines = [];
        RenameProblem = null;
    }

    private void BeginDelete()
    {
        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            _report("The vault is locked. Unlock it, then try again.");
            return;
        }

        CloseKeyForms();
        CancelRename();
        _deletion = ProjectDeletion.Preview(vault, Name);
        OnPropertyChanged(nameof(DeleteRows));
        IsConfirmingDelete = true;
        _report(null);
    }

    private async Task ConfirmDeleteAsync()
    {
        var deletion = _deletion;
        CancelDelete();

        if (deletion is not null && (deletion.ToTrash.Count > 0 || deletion.ToUntag.Count > 0))
        {
            string? stopped = null;
            var write = await _session.WriteAsync(vault => deletion.TryApply(vault, out stopped), changed => changed).ConfigureAwait(true);

            if (stopped is { Length: > 0 } || write.Outcome != WriteOutcome.Saved)
            {
                _report(stopped is { Length: > 0 } ? EntryNameSanitizer.SanitizeProse(stopped, 1024).Text.TrimEnd('.') + "." : write.Problem("delete it again"));
                return;
            }
        }

        _report(null);
        _announce(UseText.DeletedEnvironment(DisplayName), ToastTone.Success);
        Deleted?.Invoke();
    }

    private void CancelDelete()
    {
        IsConfirmingDelete = false;
        _deletion = null;
    }

    /// <summary>Hands a row its value, and takes it away from whichever row had it.</summary>
    internal string? Reveal(EnvVariableRow row)
    {
        Revealed = row;
        return Read(row);
    }

    /// <summary>Notes that a row's value was hidden.</summary>
    internal void Conceal(EnvVariableRow row)
    {
        if (ReferenceEquals(Revealed, row))
        {
            Revealed = null;
        }
    }

    /// <summary>Reads one value out of the open vault as it holds it, from the entry and field holding it, for a hold.</summary>
    internal string? Read(EnvVariableRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            return null;
        }

        try
        {
            return vault.ReadField(row.Source.Entry, row.Source.Field);
        }
        catch (VaultException e)
        {
            _report(e.Message);
            return null;
        }
    }

    /// <summary>
    /// Reads one value out of the open vault as it leaves keypaste, for a copy: its placeholders filled in
    /// from its entry's own fields, or why it cannot leave reported.
    /// </summary>
    /// <returns>The value, or null once what went wrong was reported.</returns>
    internal string? ReadFilled(EnvVariableRow row)
    {
        if (Read(row) is not { } value)
        {
            _report("That value could not be read. The vault may have locked: unlock it, then try again.");
            return null;
        }

        PlaceholderFill? fill;
        try
        {
            using var read = _session.Read();
            fill = read.Vault?.FillPlaceholders(row.Source.Entry, value);
        }
        catch (VaultException e)
        {
            _report(e.Message);
            return null;
        }

        if (fill?.Value is { } filled)
        {
            return filled;
        }

        _report(fill?.Refusal is { } refusal
            ? DisplayTextSanitizer.Sanitize($"{row.DisplayKey} {refusal}, so it was not copied.").Text + " Edit the item so keypaste can fill it in."
            : "That value could not be read. The vault may have locked: unlock it, then try again.");
        return null;
    }

    /// <summary>Asks to remove a variable.</summary>
    internal void BeginRemove(EnvVariableRow row)
    {
        ShowingItems = false;
        CloseEntryForms();
        Removing = row;
    }

    /// <summary>Nothing read out of the vault outlives this.</summary>
    public void Dispose()
    {
        Revealed = null;
        Variables = [];
        Profiles = [];
        Matrix = null;
        Columns = [];
        Rows = [];
        Removing = null;
        Replacing = null;
        CloseEntryForms();
        Environments = [];
        _catalog = null;
        Folder.PropertyChanged -= OnFolderChanged;
        Copy.PropertyChanged -= OnCopyChanged;
        Paste.PropertyChanged -= OnPasteChanged;
        CloseGenerator();
        Folder.Forget();
        Setup.Dispose();
        Paste.Dispose();
        ReplacementValue.Dispose();
    }

    private void CancelReplace()
    {
        CancelReplaceQuietly();
        _report(null);
    }

    private void CancelReplaceQuietly()
    {
        ReplaceProblem = null;
        Replacing = null;
        ReplacementValue.Clear();
    }

    /// <summary>
    /// Writes a new value over an existing variable on the entry holding it, keeping the old one in history.
    /// </summary>
    private async Task ConfirmReplaceAsync()
    {
        if (Replacing is not { } row)
        {
            return;
        }

        using var read = _session.Read();

        if (read.Vault is not { } open)
        {
            _report("The vault is locked. Unlock it, then try again.");
            return;
        }

        // Something may have removed it while this form was open; writing it elsewhere would be a
        // new key the person did not ask for.
        if (!EnvResolution.List(open, Name, SelectedProfile).Sources.Contains(row.Source))
        {
            _report($"{row.DisplayKey} is no longer on {EntryName.Shown(row.Source.Entry)}, so nothing was written. Check the list, then try again.");
            CancelReplaceQuietly();
            Reload();
            return;
        }

        var value = ReplacementValue.Compose();

        // Only a value the popover made, and nobody typed over, says which settings the variable's item last used.
        var usedRecipe = _replacementFromPopover && ReplacementValue.IsGenerated ? Generator.Recipe : null;
        var project = Name;
        var stage = SelectedProfile;
        var write = await _session.WriteAsync(
            vault =>
            {
                var plan = new EnvStore(vault).Set(project, stage, row.Key, value, row.Source.Entry);

                if (usedRecipe is { } recipe && plan.Refusal is null && plan.WritesAnything)
                {
                    vault.RememberGeneratorSettings(row.Source.Entry, recipe, keepRevision: false);
                }

                return plan;
            },
            plan => plan.Refusal is null && plan.WritesAnything).ConfigureAwait(true);

        if (write.Value?.Refusal is { } refusal)
        {
            ReplaceProblem = EntryNameSanitizer.SanitizeProse(refusal, 1024).Text;
            return;
        }

        if (write.Problem("replace this again") is { } problem)
        {
            ReplaceProblem = problem;
            return;
        }

        ReplaceProblem = null;

        // The one length that changed, rather than Reload, which reads every value in the project
        // back out of the vault to recompute lengths it already knows.
        row.Resize(value.Length);

        // Borrowed again, since a write that merged put another copy in place.
        using var written = _session.Read();

        if (written.Vault is { } current)
        {
            Matrix = EnvMatrix.Build(current, Name, _session.Clock);
            Layout();
        }

        Replacing = null;
        ReplacementValue.Clear();
    }

    private async Task ConfirmRemoveAsync()
    {
        if (Removing is not { } row)
        {
            return;
        }

        var project = Name;
        var stage = SelectedProfile;
        var write = await _session.WriteAsync(
            vault => new EnvStore(vault).Remove(project, stage, row.Key, row.Source.Entry),
            removal => removal.Outcome is not (EnvRemoveOutcome.NothingMatched or EnvRemoveOutcome.Ambiguous or EnvRemoveOutcome.Refused)).ConfigureAwait(true);

        if (write.Value is { Outcome: EnvRemoveOutcome.NothingMatched })
        {
            _report($"{row.DisplayKey} is not in {DisplayName} any more. Check the list, then try again.");
            Removing = null;
            Reload();
            return;
        }

        if (write.Value is { Outcome: EnvRemoveOutcome.Ambiguous or EnvRemoveOutcome.Refused } refused)
        {
            _report(EntryNameSanitizer.SanitizeProse(refused.Refusal, 1024).Text);
            return;
        }

        if (write.Problem("remove this again") is { } problem)
        {
            _report(problem);
            return;
        }

        Removing = null;
        _report(null);
        _announce($"Removed {row.DisplayKey} from {EntryName.Shown(row.Source.Entry)}. Its value stays in the item's history.", ToastTone.Success);

        Reload();
    }

    /// <summary>Opens the form that tags another entry into an environment.</summary>
    private void BeginAddEntry(string environment)
    {
        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            _report("The vault is locked. Unlock it, then try again.");
            return;
        }

        ShowingItems = true;
        CloseKeyForms();
        PendingTagChange = null;

        var members = MembersOf(environment).ToHashSet();
        Candidates =
        [
            .. vault.ReadEntries()
                .Select(EntryName.Of)
                .Distinct()
                .Where(entry => !members.Contains(entry))
                .Select(entry => new EnvEntryCandidate(entry, TitleOf(entry)))
                .OrderBy(candidate => candidate.Display, StringComparer.Ordinal),
        ];
        ChosenEntry = null;
        EntryFilter = string.Empty;
        AddingEntryTo = environment;
        _report(null);
    }

    [RelayCommand(CanExecute = nameof(IsAddingEntry))]
    private void CancelAddEntry()
    {
        CloseEntryForms();
        _report(null);
    }

    private void ShowKeys()
    {
        CloseEntryForms();
        ShowingItems = false;
    }

    private void ShowItems()
    {
        CloseKeyForms();
        ShowingItems = true;
    }

    private void CloseKeyForms()
    {
        IsAddingProfile = false;
        Removing = null;
        CancelReplaceQuietly();
    }

    private void CloseEntryForms()
    {
        PendingTagChange = null;

        if (AddingEntryTo is null)
        {
            return;
        }

        AddingEntryTo = null;
        Candidates = [];
        ChosenEntry = null;
        EntryFilter = string.Empty;
    }

    private IEnumerable<EnvEntryCandidate> Matching()
    {
        var filter = EntryFilter.Trim();

        return filter.Length == 0
            ? Candidates
            : Candidates.Where(candidate => candidate.Display.Contains(filter, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Says what tagging the chosen entry into the environment does; nothing is written until it is confirmed.</summary>
    private void PreviewAdd(EnvEntryCandidate? chosen)
    {
        using var read = _session.Read();

        if (chosen is null || AddingEntryTo is not { } environment || read.Vault is not { } vault)
        {
            PendingTagChange = null;
            return;
        }

        if (!ProjectTag.TryFor(Name, environment, out var tag, out var invalid))
        {
            PendingTagChange = null;
            _report(invalid);
            return;
        }

        Preview(vault, chosen.Entry, [tag], adding: true);
    }

    /// <summary>Asks to take an entry out of an environment by every tag of its own that puts it there; the entry and its fields stay.</summary>
    private void BeginRemoveEntry(EntryName entry, string environment)
    {
        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            _report("The vault is locked. Unlock it, then try again.");
            return;
        }

        IsAddingProfile = false;
        Removing = null;
        CancelReplaceQuietly();
        CloseEntryForms();

        IReadOnlyList<string> tags;

        try
        {
            tags =
            [
                .. (vault.Tags(entry) ?? []).Where(tag => ProjectTag.Read(tag) is { Kind: ProjectTagKind.Member } read
                    && string.Equals(read.Project, Name, StringComparison.Ordinal)
                    && string.Equals(read.Environment, environment, StringComparison.Ordinal)),
            ];
        }
        catch (VaultException e)
        {
            _report(e.Message);
            return;
        }

        if (tags.Count == 0)
        {
            _report($"{EntryName.Shown(entry)} is no longer in {DisplayName}/{EntryNameSanitizer.Sanitize(environment).Text}. Check the list, then try again.");
            Reload();
            return;
        }

        Preview(vault, entry, tags, adding: false);
    }

    private void Preview(Core.Vault vault, EntryName entry, IReadOnlyList<string> tags, bool adding)
    {
        try
        {
            PendingTagChange = ProjectTagChange.Preview(vault, entry, tags, adding);
            _report(null);
        }
        catch (VaultException e)
        {
            PendingTagChange = null;
            _report(e.Message);
        }
    }

    private void CancelTagChange()
    {
        PendingTagChange = null;
        ChosenEntry = null;
        _report(null);
    }

    private async Task ConfirmTagChangeAsync()
    {
        if (PendingTagChange is not { } change)
        {
            return;
        }

        var entry = EntryName.Shown(change.Entry);
        var environment = EntryNameSanitizer.SanitizePath(change.Environment ?? string.Empty).Text;
        var save = Setup.PrepareSave();
        var write = await save.WriteAsync(
            vault => change.Adding ? vault.AddTag(change.Entry, change.Tags[0]) : vault.RemoveTags(change.Entry, change.Tags)).ConfigureAwait(true);

        if (write.Outcome == WriteOutcome.NothingToSave)
        {
            _report(change.Adding
                ? $"{entry} is already in {environment} or no longer in this vault, so nothing was written. Check the list, then try again."
                : $"{entry} is no longer in {environment}, so nothing was written. Check the list, then try again.");
            CloseEntryForms();
            Reload();
            return;
        }

        if (write.Problem("make this change again") is { } problem)
        {
            _report(problem);
            return;
        }

        CloseEntryForms();
        _report(null);
        await Setup.SavedAsync(save).ConfigureAwait(true);
        _announce(change.Adding
            ? $"Added {entry} to {environment}."
            : $"Removed {entry} from {environment}. The item and its fields are kept.",
            ToastTone.Success);
        Reload();
        _projectsChanged();
    }
}
