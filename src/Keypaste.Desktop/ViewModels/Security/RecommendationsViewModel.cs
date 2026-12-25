using Keypaste.Core;
using Keypaste.Core.Home;
using Keypaste.Core.Recommendations;
using Keypaste.Core.Settings;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Security;

/// <summary>Security: keys left in notes, project tags another app dropped, weak, reused or expired passwords, items expiring soon or marked as needing an update, and a key derivation weaker than keypaste's, for review.</summary>
/// <remarks>
/// <para>
/// Owned by the shell for one unlock, because the Settings screen is rebuilt on every visit. It is
/// checked when the shell is built, which is on unlock, again after each save, and when an item's
/// expiry passes or comes within the reminder days. Nothing here is
/// shown anywhere else: no banner, no toast, only a quiet count on its sidebar row.
/// </para>
/// <para>
/// A check reads every live entry under the vault's lock and rates each password against a
/// 10,000-word list, so it runs on the thread pool and its findings are shown on the UI thread once
/// it finishes, unless a later check, a lock or <see cref="Dispose"/> came first. Until then the
/// list shows the findings it had.
/// </para>
/// <para>
/// A row names its entry and key or problem, never the value. Moving goes through
/// <see cref="Vault.MoveNoteKeys"/>, which reads the values again under the vault's lock and
/// refuses once the notes have changed since this check.
/// </para>
/// </remarks>
internal sealed partial class RecommendationsViewModel : ObservableObject, IDisposable
{
    private readonly AppVaultSession _session;
    private readonly Action<EntryName>? _open;
    private readonly Action<EntryName>? _changePassword;
    private readonly Action<Action>? _post;
    private readonly DesktopPreferences? _preferences;
    private readonly IWebLauncher? _web;
    private readonly string _dismissalsPath;
    private readonly bool _dismissalsReadable;
    private readonly NoteKeyCheck _check = new();

    // Bounds how late a recheck comes after the computer sleeps, since the timer runs on the monotonic clock.
    private static readonly TimeSpan _longestRecheck = TimeSpan.FromHours(1);

    private readonly RecommendationDismissals _dismissals;
    private IReadOnlyList<NoteKeyFinding> _noteKeys = [];
    private IReadOnlyList<LostProjectTag> _lost = [];
    private IReadOnlyList<PasswordFinding> _weakReusedExpired = [];
    private IReadOnlyList<CheckedItem> _leftOut = [];
    private IReadOnlySet<string> _strong = new HashSet<string>(StringComparer.Ordinal);
    private IReadOnlyList<ItemReminder> _reminders = [];
    private IReadOnlyList<GuessedField> _guessed = [];
    private int _expiryDays;
    private SameNameTells? _tells;
    private IReadOnlyDictionary<string, EntryKind> _kinds = new Dictionary<string, EntryKind>(StringComparer.Ordinal);
    private bool _disposed;
    private int _generation;
    private ITimer? _recheck;

    /// <param name="session">The session whose vault is checked.</param>
    /// <param name="home">The keypaste home dismissals are kept in.</param>
    /// <param name="open">Shows an item in Items.</param>
    /// <param name="post">Runs an action on the UI thread; null shows a check's findings on the context that asked for it, or, with none, checks on the asking thread.</param>
    /// <param name="preferences">Where the days to remind before an expiry are set; null reminds at <see cref="AppSettings.DefaultExpiryReminderDays"/>.</param>
    /// <param name="web">Opens a reminder's page in the browser.</param>
    /// <param name="changePassword">Opens an item in Items to change its password.</param>
    internal RecommendationsViewModel(
        AppVaultSession session,
        string? home,
        Action<EntryName>? open = null,
        Action<Action>? post = null,
        DesktopPreferences? preferences = null,
        IWebLauncher? web = null,
        Action<EntryName>? changePassword = null)
    {
        ArgumentNullException.ThrowIfNull(session);

        _session = session;
        _open = open;
        _changePassword = changePassword;
        _post = post;
        _preferences = preferences;
        _web = web;
        _expiryDays = ExpiryDays;
        _dismissalsPath = KeypasteHome.RecommendationsPath(home);
        _dismissalsReadable = RecommendationDismissals.TryLoad(_dismissalsPath, out _dismissals);

        MoveSelectedCommand = Changes.Command(() => MoveAsync([.. Rows.Where(row => row.IsSelected && !row.IsDismissed)]));
        SelectAllCommand = new RelayCommand(SelectAll);
        Changes.Follow(DismissFragileKeyFileCommand);
        Changes.Follow(DismissKeyDerivationCommand);
        Changes.Follow(AskStrengthenCommand);

        if (_preferences is not null)
        {
            _preferences.Changed += OnPreferencesChanged;
        }

        _session.ConflictedCopies.Changed += OnConflictedCopiesChanged;
        Check();
    }

    /// <summary>The session whose vault is checked.</summary>
    internal AppVaultSession Session => _session;

    /// <summary>The filter Security offers with several vaults open: every vault, then each; none where one is open.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OffersVaultChoice), nameof(ShownVault), nameof(VaultMenu))]
    internal partial IReadOnlyList<VaultChoice> VaultChoices { get; set; } = [];

    /// <summary>Whether Security starts with its vault filter.</summary>
    internal bool OffersVaultChoice => VaultChoices.Count > 2;

    /// <summary>Whether this check is drawn under another vault's, which heads the page, as every vault's are.</summary>
    [ObservableProperty]
    internal partial bool IsListedUnderAnother { get; set; }

    /// <summary>The filter's choice: every vault, while others are drawn under this one, or this vault alone.</summary>
    internal VaultChoice? ShownVault
    {
        get => VaultChoices.FirstOrDefault(choice => AlsoShown.Count > 0 ? choice.Vault is null : ReferenceEquals(choice.Vault, _session));
        set
        {
            if (value is not null && !Equals(value, ShownVault))
            {
                ShowVault?.Invoke(value);
            }
        }
    }

    /// <summary>The vault menu's rows, the vault shown checked.</summary>
    internal IReadOnlyList<VaultMenuChoice> VaultMenu => VaultMenuChoice.For(VaultChoices, ShownVault, choice => ShownVault = choice);

    /// <summary>Shows Security for another choice of the filter, set by the shell.</summary>
    internal Action<VaultChoice>? ShowVault { get; set; }

    /// <summary>The vault's title over its findings while every vault's are listed, or empty.</summary>
    [ObservableProperty]
    internal partial string VaultHeading { get; set; } = string.Empty;

    /// <summary>Whether this check's findings are listed with other vaults', each naming its vault.</summary>
    internal bool IsListedAcross => VaultHeading.Length > 0;

    /// <summary>The vault's title, as a finding listed with other vaults' names it.</summary>
    internal string VaultTitle => VaultHeading;

    partial void OnVaultHeadingChanged(string value) => ListFindings();

    partial void OnAlsoShownChanging(IReadOnlyList<RecommendationsViewModel> value)
    {
        foreach (var other in AlsoShown)
        {
            other.PropertyChanged -= OnOtherListed;
        }
    }

    partial void OnAlsoShownChanged(IReadOnlyList<RecommendationsViewModel> value)
    {
        foreach (var other in value)
        {
            other.PropertyChanged += OnOtherListed;
        }

        ListFindings();
    }

    private void OnOtherListed(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FindingRows))
        {
            ListFindings();
        }
    }

    /// <summary>This vault's findings, each a row of Security's list under its kind, those to review before those dismissed (210).</summary>
    internal IReadOnlyList<FindingRow> FindingRows { get; private set; } = [];

    /// <summary>
    /// Security's list (210, A41): each finding under its kind, this vault's and, while every vault's are listed, the others' beside them;
    /// Findings alone where there is none; then Shared links and the activity log.
    /// </summary>
    internal IReadOnlyList<PlaceSection> Sections { get; private set; } = SecuritySectionChoice.All;

    /// <summary>The section open in Security: a finding, or Findings where there is none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Chosen), nameof(ChosenPage), nameof(HasChosen))]
    internal partial PlaceSection? ChosenSection { get; set; }

    /// <summary>The finding open, or null.</summary>
    internal FindingRow? Chosen => ChosenSection?.Finding;

    /// <summary>What the open finding's page shows and acts on.</summary>
    internal object? ChosenPage => Chosen?.Page;

    internal bool HasChosen => Chosen is not null;

    /// <summary>Opens a finding of Security's list, found again by its vault and key after a check.</summary>
    internal void Open(FindingRow finding)
    {
        ArgumentNullException.ThrowIfNull(finding);

        ChosenSection = Sections.FirstOrDefault(section => section.Finding is { } listed && ReferenceEquals(listed.Owner, finding.Owner) && listed.Key == finding.Key)
            ?? ChosenSection;
    }

    /// <summary>Each password several logins share, as one finding over those logins.</summary>
    private IReadOnlyList<ReusedPassword> Reused() =>
    [
        .. Passwords.Where(row => row.Finding.Shared is not null)
            .GroupBy(row => row.Finding.Shared)
            .Select(cluster => new ReusedPassword(this, [.. cluster])),
    ];

    // The kinds in the order one vault's list builds them.
    private static readonly List<string> _kindOrder =
    [
        Resources.Strings.Reused,
        Resources.Strings.Weak,
        Resources.Strings.Expired,
        Resources.Strings.KeysLeftInNotes,
        .. Enum.GetValues<ReminderReason>().Select(ReminderRow.Heading),
        Resources.Strings.ProjectTagsDropped,
        Resources.Strings.GuessedTypes,
        Resources.Strings.ChangesFromAnotherDevice,
        Resources.Strings.ThisVault,
        Resources.Strings.LeftOutOfChecksHeading,
    ];

    /// <summary>Lists this vault's findings, and Security's list over them and the other vaults' listed with it.</summary>
    private void ListFindings()
    {
        List<FindingRow> found =
        [
            .. Reused()
                .Select(reused => new FindingRow(this, Resources.Strings.Reused, reused.Title, "key", reused, "reused:" + string.Join(',', reused.Logins.Select(login => login.Finding.EntryUuid).Order(StringComparer.Ordinal))) { IsDismissed = reused.IsDismissed }),
            .. Passwords.Where(row => row.Finding.Problem == PasswordProblem.Weak)
                .Select(row => new FindingRow(this, Resources.Strings.Weak, row.Entry, row.Icon, row, "weak:" + row.Finding.EntryUuid) { IsDismissed = row.IsDismissed }),
            .. Passwords.Where(row => row.Finding.Problem == PasswordProblem.Expired)
                .Select(row => new FindingRow(this, Resources.Strings.Expired, row.Entry, row.Icon, row, "expired:" + row.Finding.EntryUuid) { IsDismissed = row.IsDismissed }),
            .. Rows.Select(row => new FindingRow(this, Resources.Strings.KeysLeftInNotes, row.Heading, "sticky-note", row, "note:" + row.EntryUuid) { IsMachineName = row.HasOneKey, IsDismissed = row.IsDismissed }),
            .. Reminders.Select(row => new FindingRow(this, ReminderRow.Heading(row.Finding.Reason), row.Entry, row.Icon, row, $"reminder:{row.Finding.Reason}:{row.Finding.EntryUuid}") { IsDismissed = row.IsDismissed }),
            .. LostTags.Select(row => new FindingRow(this, Resources.Strings.ProjectTagsDropped, row.Tag, "tag", row, $"tag:{row.Finding.EntryUuid}:{row.Tag}") { IsMachineName = true, IsDismissed = row.IsDismissed }),
            .. GuessedFields.Select(row => new FindingRow(this, Resources.Strings.GuessedTypes, $"{row.Entry} · {row.Field}", row.Icon, row, $"guessed:{row.Finding.EntryUuid}:{row.Field}")),
            .. ConflictedCopies.Select(row => new FindingRow(this, Resources.Strings.ChangesFromAnotherDevice, row.Name, "copy", row, "copy:" + row.Path)),
            .. HasFragileKeyFile ? [new FindingRow(this, Resources.Strings.ThisVault, Resources.Strings.KeyFile, "file-key", new VaultFinding(this, IsKeyFile: true), "keyfile") { IsDismissed = FragileKeyFileDismissed }] : Array.Empty<FindingRow>(),
            .. HasWeakKeyDerivation ? [new FindingRow(this, Resources.Strings.ThisVault, Resources.Strings.PasswordProtection, "shield", new VaultFinding(this, IsKeyFile: false), "derivation") { IsDismissed = KeyDerivationDismissed }] : Array.Empty<FindingRow>(),
            .. HasLeftOutItems ? [new FindingRow(this, Resources.Strings.LeftOutOfChecksHeading, UseText.Items(LeftOutItems.Count), "eye-off", new LeftOutFinding(LeftOutItems), "left-out")] : Array.Empty<FindingRow>(),
        ];

        // Within each kind, those still to review first, as the check lists them.
        FindingRows = [.. found.Select((finding, at) => (finding, at)).OrderBy(pair => pair.finding.IsDismissed).ThenBy(pair => pair.at).Select(pair => pair.finding)];
        OnPropertyChanged(nameof(FindingRows));

        var everyone = FindingRows.Concat(AlsoShown.SelectMany(other => other.FindingRows)).ToList();
        List<PlaceSection> sections = [];

        // One order of kinds whichever vaults hold them, so another vault's findings never move this one's headings.
        foreach (var kind in everyone.Select(finding => finding.Kind).Distinct(StringComparer.Ordinal).OrderBy(kind => _kindOrder.IndexOf(kind)))
        {
            sections.Add(PlaceSection.Heading(kind));
            sections.AddRange(everyone.Where(finding => finding.Kind == kind).Select(PlaceSection.Of));
        }

        var open = Chosen;
        Sections = [.. sections.Count > 0 ? sections : [SecuritySectionChoice.Findings], SecuritySectionChoice.SharedLinks, SecuritySectionChoice.ActivityLog];
        OnPropertyChanged(nameof(Sections));

        // The finding open stays open after a check, found again by its vault and key; else the first is.
        ChosenSection = Sections.FirstOrDefault(section => section.Finding is { } listed && open is not null && ReferenceEquals(listed.Owner, open.Owner) && listed.Key == open.Key)
            ?? Sections.FirstOrDefault(section => section.Finding is not null)
            ?? SecuritySectionChoice.Findings;
    }

    /// <summary>The other vaults' checks drawn under this one while the filter shows every vault.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShownVault), nameof(VaultMenu))]
    internal partial IReadOnlyList<RecommendationsViewModel> AlsoShown { get; set; } = [];

    /// <summary>The keys left in notes, one row for each item's: those needing review first, then those dismissed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsReview), nameof(IsEmpty), nameof(HasNoteKeys), nameof(OffersBulkMove))]
    internal partial IReadOnlyList<RecommendationRow> Rows { get; private set; } = [];

    /// <summary>Every project tag an entry lost in another app: those needing review first, then those dismissed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsReview), nameof(IsEmpty), nameof(HasLostTags))]
    internal partial IReadOnlyList<LostTagRow> LostTags { get; private set; } = [];

    /// <summary>Every weak, reused or expired password: those needing review first, then those dismissed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsReview), nameof(IsEmpty))]
    internal partial IReadOnlyList<PasswordRow> Passwords { get; private set; } = [];

    /// <summary>Every item expiring soon or marked as needing an update: those needing review first, then those dismissed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsReview), nameof(IsEmpty), nameof(ReminderGroups))]
    internal partial IReadOnlyList<ReminderRow> Reminders { get; private set; } = [];

    /// <summary>The reminders by reason, in the order the reasons are declared.</summary>
    internal IReadOnlyList<ReminderGroup> ReminderGroups =>
    [
        .. Reminders
            .GroupBy(row => row.Finding.Reason)
            .OrderBy(group => group.Key)
            .Select(group => new ReminderGroup(ReminderRow.Heading(group.Key), ReminderRow.Reason(group.Key, _expiryDays), [.. group])),
    ];

    /// <summary>Every field whose type keypaste guessed and the person has not confirmed, which an agent now gets without asking.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsReview), nameof(IsEmpty))]
    internal partial IReadOnlyList<GuessedFieldRow> GuessedFields { get; private set; } = [];

    /// <summary>The confirmation a guessed type that gives agents more waits on, or null while none does.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsLoosening))]
    internal partial LooseningForm? Loosening { get; private set; }

    internal bool ShowsLoosening => Loosening is not null;

    /// <summary>Every item left out of Security's checks by its mark in the vault, in one place, each with Put back.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(HasLeftOutItems))]
    internal partial IReadOnlyList<LeftOutRow> LeftOutItems { get; private set; } = [];

    internal bool HasLeftOutItems => LeftOutItems.Count > 0;

    /// <summary>Sync tools' conflicted copies beside the vault, each to review and merge.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsReview), nameof(IsEmpty))]
    internal partial IReadOnlyList<ConflictedCopyRow> ConflictedCopies { get; private set; } = [];

    /// <summary>Shows the conflicted copies the vault's owner last found, keeping the rows of those still there.</summary>
    internal void ShowConflictedCopies()
    {
        var found = _disposed || _session.Unlocked is null ? [] : _session.ConflictedCopies.Found;

        if (!found.SequenceEqual(ConflictedCopies.Select(row => row.Path), StringComparer.Ordinal))
        {
            ConflictedCopies = [.. found.Select(path => ConflictedCopies.FirstOrDefault(row => row.Path == path) ?? new ConflictedCopyRow(this, path))];
        }
    }

    private void OnConflictedCopiesChanged(object? sender, EventArgs e) => Post(ShowConflictedCopies);

    /// <summary>Works out what merging a copy would change, which writes nothing.</summary>
    internal async Task ReviewAsync(ConflictedCopyRow row)
    {
        if (await RunMerge(row, save: false).ConfigureAwait(true) is not { Report: { } report })
        {
            return;
        }

        List<string> names = [.. report.Taken.Take(20).Select(EntryName.Shown)];
        var more = report.Taken.Count > names.Count ? $", and {UseText.Count(report.Taken.Count - names.Count)} more" : string.Empty;
        var differences = MergeNotice.DifferencesOfConflictedCopy(report);
        var taken = $"{UseText.Items(report.Taken.Count)} from this copy will come in: {string.Join(", ", names)}{more}. Anything that replaces a value keeps the other in that item's history.";
        row.Review = (report.Taken.Count, differences) switch
        {
            (0, "") when report.TookFromOpenCopy => Resources.Strings.ConflictedCopyHoldsOnlyDetails,
            (0, "") => Resources.Strings.ConflictedCopyHoldsNothingNew,
            (0, _) => differences,
            (_, "") => taken,
            _ => $"{taken} {differences}",
        };
    }

    /// <summary>Merges a copy into the vault's file and moves the copy in with the backups.</summary>
    internal async Task MergeAsync(ConflictedCopyRow row)
    {
        if (await RunMerge(row, save: true).ConfigureAwait(true) is { Outcome: VaultMergeSaveOutcome.Saved } merged)
        {
            row.Review = null;
            var said = $"Merged {row.Name} and moved it in with this vault's backups.";

            if (merged.Report is { } report && MergeNotice.DifferencesOfConflictedCopy(report) is { Length: > 0 } differences)
            {
                said = $"{said} {differences}";
            }

            if (merged.LeftBehind is { } leftBehind)
            {
                said = $"{said} {leftBehind.Text}";
            }

            if (merged.Unflushed)
            {
                said = $"{said} {Vault.UnflushedText}";
            }

            Tell(said, merged.LeftBehind is null && !merged.Unflushed ? ToastTone.Success : ToastTone.Warning);

            using (var read = _session.Read())
            {
                if (read.Vault is { } vault)
                {
                    await Task.Run(() => _session.ConflictedCopies.Look(vault)).ConfigureAwait(true);
                }
            }

            ShowConflictedCopies();
        }
    }

    private async Task<VaultMergeSave?> RunMerge(ConflictedCopyRow row, bool save)
    {
        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            return null;
        }

        row.Busy = true;
        row.Message = null;

        try
        {
            var result = await (save
                ? _session.MergeConflictedCopyAsync(row.Path)
                : _session.WritingAsync(() => vault.MergeConflictedCopy(row.Path, save: false))).ConfigureAwait(true);

            if (result.Outcome is VaultMergeSaveOutcome.Saved or VaultMergeSaveOutcome.Unchanged)
            {
                return result;
            }

            row.Message = result.Outcome == VaultMergeSaveOutcome.KeyRefused
                ? "This copy doesn't open with the password and key file you unlocked with. Open it in KeePassXC to merge it."
                : $"This copy can't be merged: {MergeNotice.Refused(new MergeResult(result.Outcome, result.Reason, null, [], false, DateTimeOffset.MinValue))}.";
            return null;
        }
        finally
        {
            row.Busy = false;
        }
    }

    /// <summary>The vault's key file, when it is one keyed by its exact bytes (T-28).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsReview), nameof(IsEmpty), nameof(HasFragileKeyFile), nameof(FragileKeyFileWarning))]
    internal partial string? FragileKeyFile { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsReview), nameof(FragileKeyFileNeedsReview))]
    internal partial bool FragileKeyFileDismissed { get; private set; }

    internal bool HasFragileKeyFile => FragileKeyFile is not null;

    internal bool FragileKeyFileNeedsReview => !FragileKeyFileDismissed;

    internal string FragileKeyFileWarning => UseText.FragileKeyFile(FragileKeyFile ?? string.Empty);

    /// <summary>How the vault derives its key, while that is weaker than keypaste's, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsReview), nameof(IsEmpty), nameof(HasWeakKeyDerivation), nameof(KeyDerivationDetails))]
    internal partial VaultKeyDerivation? WeakKeyDerivation { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsReview), nameof(KeyDerivationNeedsReview), nameof(OffersStrengthen))]
    internal partial bool KeyDerivationDismissed { get; private set; }

    /// <summary>Whether Strengthen's confirmation is showing.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OffersStrengthen), nameof(StrengthenConfirmation))]
    internal partial bool ConfirmsStrengthen { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OffersStrengthen))]
    internal partial bool Strengthening { get; private set; }

    internal bool HasWeakKeyDerivation => WeakKeyDerivation is not null;

    internal bool KeyDerivationNeedsReview => !KeyDerivationDismissed;

    internal bool OffersStrengthen => !KeyDerivationDismissed && !ConfirmsStrengthen && !Strengthening;

    internal string KeyDerivationDetails => WeakKeyDerivation is { } derivation ? UseText.KeyDerivationNowAndAfter(derivation, _session.KeyDerivation.Strengthened(derivation)) : string.Empty;

    /// <summary>What strengthening does to the file and who can still open it, and the touch it asks of a hardware key.</summary>
    internal string StrengthenConfirmation
    {
        get
        {
            using var read = _session.Read();

            return read.Vault?.HardwareKey is null
                ? Resources.Strings.StrengtheningSavesTheVaultWithKeypastesSettings
                : Resources.Strings.StrengtheningSavesTheVaultWithKeypastesSettings + " " + Resources.Strings.YourHardwareKeyAsksForATouchWhenItSaves;
        }
    }

    /// <summary>How many findings still need review; the Settings row shows this.</summary>
    internal int NeedsReview =>
        Rows.Count(row => !row.IsDismissed) + LostTags.Count(row => !row.IsDismissed)
        + Passwords.Count(row => !row.IsDismissed && row.Finding.Problem != PasswordProblem.Reused) + Reused().Count(reused => reused.NeedsReview)
        + Reminders.Count(row => !row.IsDismissed) + (HasFragileKeyFile && !FragileKeyFileDismissed ? 1 : 0)
        + (HasWeakKeyDerivation && !KeyDerivationDismissed ? 1 : 0) + ConflictedCopies.Count + GuessedFields.Count;

    internal bool IsEmpty => Rows.Count == 0 && LostTags.Count == 0 && Passwords.Count == 0 && Reminders.Count == 0 && !HasFragileKeyFile
        && !HasWeakKeyDerivation && ConflictedCopies.Count == 0 && LeftOutItems.Count == 0 && GuessedFields.Count == 0;

    internal bool HasNoteKeys => Rows.Count > 0;

    /// <summary>Whether Select all and Move selected are offered: only while two or more items' keys need review.</summary>
    internal bool OffersBulkMove => Rows.Count(row => row.NeedsReview) > 1;

    /// <summary>Whether Move selected has anything to move.</summary>
    internal bool HasSelectedKeys => Rows.Any(row => row.IsSelected && !row.IsDismissed);

    internal bool HasLostTags => LostTags.Count > 0;

    /// <summary>Where what an act here did, or why it was refused, is said: the window's floating notice.</summary>
    internal Action<string, ToastTone>? Toast { get; init; }

    private void Tell(string said, ToastTone tone = ToastTone.Warning)
    {
        if (said.Length > 0)
        {
            Toast?.Invoke(said, tone);
        }
    }

    internal AsyncRelayCommand MoveSelectedCommand { get; }

    internal RelayCommand SelectAllCommand { get; }

    /// <summary>The latest check, complete once its findings are shown, or handed to the UI thread, or dropped.</summary>
    internal Task Checking { get; private set; } = Task.CompletedTask;

    /// <summary>Checks the open vault's notes, tags, passwords and expiries again, off the UI thread.</summary>
    internal void Check()
    {
        var generation = ++_generation;
        _expiryDays = ExpiryDays;
        _recheck?.Dispose();
        _recheck = null;

        if (_disposed || _session.Unlocked is not { } vault)
        {
            _noteKeys = [];
            _lost = [];
            _weakReusedExpired = [];
            _leftOut = [];
            _strong = new HashSet<string>(StringComparer.Ordinal);
            _reminders = [];
            _guessed = [];
            _tells = null;
            _kinds = new Dictionary<string, EntryKind>(StringComparer.Ordinal);
            Show();
            Checking = Task.CompletedTask;
            return;
        }

        // With no UI thread to come back to, a finished scan would be shown on a pool thread while its owner goes on.
        if (_post is null && SynchronizationContext.Current is null)
        {
            Show(generation, vault, Task.FromResult(Scan(_check, _session, vault, _session.Clock.GetUtcNow(), _expiryDays)));
            Checking = _moving;
            return;
        }

        Checking = CheckAsync(generation, vault, _session.Clock.GetUtcNow(), _expiryDays);
    }

    private async Task CheckAsync(int generation, Vault vault, DateTimeOffset now, int expiryDays)
    {
        var check = _check;
        var session = _session;
        var scan = Task.Run(() => Scan(check, session, vault, now, expiryDays));
        await ((Task)scan).ConfigureAwait(_post is null
            ? ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing
            : ConfigureAwaitOptions.SuppressThrowing);

        if (_post is { } post)
        {
            post(() => Show(generation, vault, scan));
        }
        else
        {
            Show(generation, vault, scan);
        }

        await _moving.ConfigureAwait(true);
    }

    // The move of weak-password dismissals the last shown check started.
    private Task _moving = Task.CompletedTask;

    /// <summary>Every finding in <paramref name="vault"/>, or null once another copy, or none, is open, or <see cref="Dispose"/> stopped the check, mid-scan.</summary>
    private static Findings? Scan(NoteKeyCheck check, AppVaultSession session, Vault vault, DateTimeOffset now, int expiryDays)
    {
        using var read = session.Read();

        if (!ReferenceEquals(read.Vault, vault))
        {
            return null;
        }

        try
        {
            var entries = vault.ReadEntries();
            var passwords = PasswordHealthCheck.Check(vault, now);
            return new Findings(
                check.Scan(vault),
                LostProjectTagCheck.Scan(vault),
                passwords,
                ItemReminderCheck.Scan(vault, now, expiryDays),
                SameNameTells.Of(entries),
                KindsOf(entries),
                ItemReminderCheck.NextChange(vault, now, expiryDays),
                GuessedField.Scan(vault, entries, session.ReadAgentRules(vault)));
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
    }

    /// <summary>Shows a finished scan's findings, unless a later check, a lock or <see cref="Dispose"/> came first.</summary>
    private void Show(int generation, Vault vault, Task<Findings?> scan)
    {
        if (generation != _generation || _disposed || !ReferenceEquals(_session.Unlocked, vault))
        {
            return;
        }

        // A scan that failed fails here, on the UI thread, as a check run there did.
        if (scan.GetAwaiter().GetResult() is not { } found)
        {
            return;
        }

        _noteKeys = found.NoteKeys;
        _lost = found.Lost;
        _weakReusedExpired = found.Passwords.Findings;
        _leftOut = [.. found.Passwords.Items.Where(item => item.LeftOut)];
        _strong = found.Passwords.StrongUuids;
        _reminders = found.Reminders;
        _guessed = found.Guessed;
        _tells = found.Tells;
        _kinds = found.Kinds;
        Show();
        // Once a check has shown its findings, without holding the window for the save it may need; the check ends with it.
        _moving = MoveWeakPasswordDismissalsAsync(found.Passwords.Items);

        if (found.NextChange is { } next)
        {
            var due = next - _session.Clock.GetUtcNow();
            due = due < TimeSpan.Zero ? TimeSpan.Zero : due > _longestRecheck ? _longestRecheck : due;
            _recheck = _session.Clock.CreateTimer(_ => Post(Check), null, due, Timeout.InfiniteTimeSpan);
        }
    }

    private void Post(Action action)
    {
        if (_post is { } post)
        {
            post(action);
        }
        else
        {
            action();
        }
    }

    /// <summary>Shows the last check's findings, each dismissed or not, without reading the vault again.</summary>
    private void Show()
    {
        // A lock ends the question, and what a check finds can change what it asked.
        Loosening = null;

        byte[]? key;
        string? keyfile;
        VaultKeyDerivation? derivation;

        using (var read = _session.Read())
        {
            key = RecommendationDismissals.KeyOf(read.Vault);
            keyfile = read.Vault?.KeyfilePath;
            derivation = read.Vault?.KeyDerivation;
        }

        if (_disposed || derivation is null)
        {
            Rows = [];
            LostTags = [];
            Passwords = [];
            Reminders = [];
            LeftOutItems = [];
            GuessedFields = [];
            FragileKeyFile = null;
            WeakKeyDerivation = null;
            ConfirmsStrengthen = false;
            ConflictedCopies = [];
            return;
        }

        var vaultKey = VaultKey();
        FragileKeyFile = keyfile is not null && VaultKeyfile.Inspect(keyfile).IsFragile ? Path.GetFileName(keyfile) : null;
        FragileKeyFileDismissed = FragileKeyFile is not null && _dismissals.IsDismissed(FragileKeyFileDismissal(vaultKey), key);
        WeakKeyDerivation = _session.KeyDerivation.IsWeak(derivation) ? derivation : null;
        KeyDerivationDismissed = WeakKeyDerivation is not null && _dismissals.IsDismissed(KeyDerivationDismissal(vaultKey), key);

        if (WeakKeyDerivation is null || KeyDerivationDismissed)
        {
            ConfirmsStrengthen = false;
        }

        ShowConflictedCopies();
        Rows = [.. _noteKeys
            .GroupBy(finding => (finding.EntryUuid, finding.Entry, Dismissed: IsDismissed(vaultKey, key, finding)))
            .Select(item => new RecommendationRow(this, [.. item.OrderBy(finding => finding.Line)], item.Key.Dismissed))
            .OrderBy(row => row.IsDismissed)
            .ThenBy(row => row.Entry, StringComparer.Ordinal)];
        LostTags = [.. _lost
            .Select(finding => new LostTagRow(this, finding, IsDismissed(vaultKey, key, finding)))
            .OrderBy(row => row.IsDismissed)
            .ThenBy(row => row.Entry, StringComparer.Ordinal)
            .ThenBy(row => row.Tag, StringComparer.Ordinal)];
        var sharers = _weakReusedExpired.Select(finding => finding.Shared).OfType<SharedPassword>().Distinct()
            .ToDictionary(shared => shared, shared => new SharerNames(shared, Named));
        Passwords = [.. _weakReusedExpired
            .Select(finding => new PasswordRow(this, finding, IsDismissed(vaultKey, key, finding), finding.Shared is { } shared ? sharers[shared] : null))
            .OrderBy(row => row.IsDismissed)
            .ThenBy(row => row.Entry, StringComparer.Ordinal)
            .ThenBy(row => row.Finding.Problem)];
        Reminders = [.. _reminders
            .Select(finding => new ReminderRow(this, finding, IsDismissed(vaultKey, key, finding)))
            .OrderBy(row => row.IsDismissed)
            .ThenBy(row => row.Finding.When ?? DateTimeOffset.MaxValue)
            .ThenBy(row => row.Entry, StringComparer.Ordinal)];
        LeftOutItems = [.. _leftOut.Select(item => new LeftOutRow(this, item)).OrderBy(row => row.Entry, StringComparer.Ordinal)];
        GuessedFields = [.. _guessed.Select(field => new GuessedFieldRow(this, field))];
        ListFindings();
    }

    /// <summary>What the last check found about one item's password, by its UUID as hex: its problems not dismissed, or that it is strong, or null when it found neither.</summary>
    /// <remarks>Read from the check already made, so opening an item reads no password; <see cref="Passwords"/> changing says it may have moved on.</remarks>
    internal ItemSecurity? SecurityOf(string? uuid)
    {
        if (uuid is null || _disposed)
        {
            return null;
        }

        if (Passwords.Where(row => row.Finding.EntryUuid == uuid && !row.IsDismissed).ToList() is { Count: > 0 } problems)
        {
            return new ItemSecurity(problems);
        }

        return _strong.Contains(uuid) ? new ItemSecurity([]) : null;
    }

    /// <summary>Shows what putting a lost tag back does, before it is written.</summary>
    internal void AskRestore(LostTagRow row)
    {
        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            Tell("The vault is locked. Unlock it, then try again.");
            return;
        }

        try
        {
            row.Confirmation = ProjectTagChange.Preview(vault, row.Finding.Entry, [row.Finding.Tag], adding: true)?.Describe() ?? [];
        }
        catch (VaultException e)
        {
            Tell(e.Message);
        }
    }

    /// <summary>Puts a lost tag back on its entry, in one revision, and saves.</summary>
    internal async Task RestoreAsync(LostTagRow row)
    {
        row.Confirmation = [];

        var entry = row.Finding.Entry;
        var tag = row.Finding.Tag;
        var write = await _session.WriteAsync(vault => vault.AddTag(entry, tag), added => added, DroppedEdit.Of(_session.Identity, entry)).ConfigureAwait(true);

        if (write.Problem("restore the tag again") is { } problem)
        {
            Tell(problem);
            return;
        }

        Tell(
            write.Outcome == WriteOutcome.NothingToSave
                ? $"{row.Entry} already has {row.Tag}."
                : $"Put {row.Tag} back on {row.Entry}. The item as it was stays in its history.",
            write.Outcome == WriteOutcome.NothingToSave ? ToastTone.Information : ToastTone.Success);
        Check();
    }

    /// <summary>Moves the keys ticked on the given items into protected fields on each item, and saves.</summary>
    internal async Task MoveAsync(IReadOnlyList<RecommendationRow> rows)
    {
        List<NoteKeyFinding> findings = [.. rows.SelectMany(row => row.Included)];

        if (findings.Count == 0)
        {
            Tell("Choose a key to move first.");
            return;
        }

        var check = _check;
        await WriteAsync(vault => vault.MoveNoteKeys(check, findings), findings.Count, stage: null).ConfigureAwait(true);
    }

    /// <summary>Opens the choice of a project stage for an item's ticked keys, every stage of every project listed.</summary>
    internal void AskMoveToStage(RecommendationRow row)
    {
        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            Tell("The vault is locked. Unlock it, then try again.");
            return;
        }

        List<ProjectMembership> stages = [.. ProjectCatalog.Read(vault).Stages];

        if (stages.Count == 0)
        {
            Tell(Resources.Strings.NoProjectYetCreateOneInProjects);
            return;
        }

        row.Stages = stages;
        row.ChosenStage = stages[0];
    }

    /// <summary>What moving an item's ticked keys into its chosen stage does: the stage it joins and every variable it brings, the item's own included.</summary>
    internal string StagePreview(RecommendationRow row)
    {
        using var read = _session.Read();

        if (row.ChosenStage is not { } stage || read.Vault is not { } vault || !row.HasIncludedKeys)
        {
            return string.Empty;
        }

        var listing = ProjectCatalog.Read(vault).Find(stage.Project, stage.Environment);
        var variables = (vault.Fields(row.Keys[0].Finding.Entry) ?? [])
            .Select(field => field.Name)
            .Where(EnvConvention.IsEnvNamedField)
            .Concat(row.Included.Select(finding => finding.Field))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Select(name => EntryNameSanitizer.Sanitize(name).Text);
        var joins = UseText.JoinsStage(row.Entry, Shown(stage), string.Join(", ", variables));

        return listing?.IsProtected == true ? joins + " " + Resources.Strings.AgentsAreAskedEveryTimeForAProtectedStage : joins;
    }

    /// <summary>Moves an item's ticked keys into fields on it and puts it in the chosen stage, in one revision, and saves.</summary>
    internal async Task MoveToStageAsync(RecommendationRow row)
    {
        if (row.ChosenStage is not { } stage || row.Included is not { Count: > 0 } findings)
        {
            return;
        }

        row.Stages = [];

        try
        {
            var check = _check;
            await WriteAsync(vault => vault.MoveNoteKeysInto(check, findings, stage.Project, stage.Environment), findings.Count, stage).ConfigureAwait(true);
        }
        catch (VaultException e)
        {
            Tell(e.Message);
        }
    }

    private static string Shown(ProjectMembership stage) => EntryNameSanitizer.SanitizePath(stage.ToString()).Text;

    private async Task WriteAsync(Func<Vault, NoteKeyMove> act, int keys, ProjectMembership? stage)
    {
        var write = await _session.WriteAsync(act, result => result.Moved).ConfigureAwait(true);

        if (write.Problem("move the keys again") is { } problem)
        {
            Tell(problem);
            return;
        }

        var move = write.Value!;

        if (!move.Moved)
        {
            Tell(Refused(move.Refusals));

            if (move.Refusals.Any(refusal => refusal.Reason == NoteKeyRefusalReason.NotesChanged))
            {
                Check();
            }

            return;
        }

        Tell(Moved(keys, move.Entries, stage), ToastTone.Success);
        Check();
    }

    /// <summary>Shows the item a password finding names in Items, found again by its UUID so a rename since the check still finds it.</summary>
    internal void Open(PasswordRow row) => Open(row.Finding.EntryUuid, row.Entry);

    /// <summary>Opens the item a weak password finding names in Items, in its edit with the generator open for a new password.</summary>
    internal void ChangePassword(PasswordRow row)
    {
        if (Find(row.Finding.EntryUuid, row.Entry) is { } name)
        {
            _changePassword?.Invoke(name);
        }
    }

    /// <summary>Shows the item a reminder names in Items, found again by its UUID.</summary>
    internal void Open(ReminderRow row) => Open(row.Finding.EntryUuid, row.Entry);

    /// <summary>Shows the item a guessed field is on in Items, found again by its UUID.</summary>
    internal void Open(GuessedFieldRow row) => Open(row.Finding.EntryUuid, row.Entry);

    /// <summary>
    /// Confirms a guessed field's type as it is, so it is no longer marked guessed, and records it as set in this computer's app, so a
    /// looser type written there later keeps this one until confirmed again; then checks again. One that gives agents more than the type
    /// held here is asked about first.
    /// </summary>
    internal async Task ConfirmTypeAsync(GuessedFieldRow row, bool confirmed = false)
    {
        if (Find(row.Finding.EntryUuid, row.Entry) is not { } name)
        {
            return;
        }

        var field = row.Finding.Field;
        var type = row.Finding.Type;

        if (!confirmed && TypeLoosening.From(_session, row.Finding.EntryUuid, field, type, type) is { } from)
        {
            Loosening = TypeLoosening.Ask(
                _session,
                row.Finding.Projects,
                [(field, from, type)],
                new RelayCommand(() =>
                {
                    Loosening = null;
                    _ = ConfirmTypeAsync(row, confirmed: true);
                }),
                new RelayCommand(() => Loosening = null));
            return;
        }

        // Only the type the finding showed is confirmed: one changed since, here or by another program, is checked again instead.
        var write = await _session.WriteAsync(
            vault => vault.Fields(name)?.SingleOrDefault(each => each.Name == field) is { IsTypeGuessed: true } held && held.Type == type
                ? vault.EditItem(name, new ItemEdit { Fields = [new FieldEdit(field, field, Type: type)] })
                : new ItemEditResult(ItemEditOutcome.Unchanged),
            edited => edited.Outcome == ItemEditOutcome.Edited,
            DroppedEdit.Of(_session.Identity, name)).ConfigureAwait(true);

        if (write.Value is { Outcome: ItemEditOutcome.Unchanged })
        {
            Tell($"{row.Field} on {row.Entry} changed since this check, so nothing was confirmed. Check its type on the item.");
            Check();
            return;
        }

        if (write.Problem("confirm the type again") is { } problem)
        {
            Tell(problem);
            return;
        }

        var saved = write.Value?.Name ?? name;
        var unrecorded = await _session.WritingAsync(() => _session.ConfirmTypes(saved, [(field, type)])).ConfigureAwait(true);
        Tell(unrecorded ?? $"{row.Field} on {row.Entry} is confirmed as {FieldTypes.Word(type)}. Change its type on the item to have agents asked.", unrecorded is null ? ToastTone.Success : ToastTone.Warning);
        Check();
    }

    /// <summary>Opens a reminder's page in the browser, which makes the only request; nothing changes at the provider or in the vault.</summary>
    internal async Task OpenPageAsync(ReminderRow row)
    {
        if (row.Finding.Page is not { } page)
        {
            return;
        }

#pragma warning disable RS0030 // The reminder's page, which the person asked to open.
        if (_web is null || !await _web.OpenAsync(page.Address).ConfigureAwait(true))
#pragma warning restore RS0030
        {
            Tell($"Your system didn't open {row.PageAddress}. Copy it and paste it into your browser.");
        }
    }

    private void Open(string entryUuid, string shown)
    {
        if (Find(entryUuid, shown) is { } name)
        {
            _open?.Invoke(name);
        }
    }

    /// <summary>The item by its UUID, so a rename since the check still finds it, or null with the reason said.</summary>
    private EntryName? Find(string entryUuid, string shown)
    {
        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            Tell("The vault is locked. Unlock it, then try again.");
            return null;
        }

        if (vault.EntryNameOf(entryUuid) is not { } name)
        {
            Tell($"{shown} is no longer in this vault. Check the list, then try again.");
            return null;
        }

        return name;
    }

    [RelayCommand(CanExecute = nameof(CanDismiss))]
    private Task DismissFragileKeyFileAsync() => DismissAsync(FragileKeyFileDismissal(VaultKey()));

    [RelayCommand]
    private void ReviewFragileKeyFileAgain() => ReviewAgain(FragileKeyFileDismissal(VaultKey()));

    private Dismissal FragileKeyFileDismissal(string vaultKey) =>
        new(vaultKey, RecommendationDismissals.FragileKeyFile, RecommendationDismissals.FragileKeyFile, FragileKeyFile ?? string.Empty);

    [RelayCommand(CanExecute = nameof(CanDismiss))]
    private Task DismissKeyDerivationAsync() => DismissAsync(KeyDerivationDismissal(VaultKey()));

    [RelayCommand]
    private void ReviewKeyDerivationAgain() => ReviewAgain(KeyDerivationDismissal(VaultKey()));

    private Dismissal KeyDerivationDismissal(string vaultKey) =>
        new(vaultKey, RecommendationDismissals.KeyDerivation, RecommendationDismissals.KeyDerivation, WeakKeyDerivation?.Name ?? string.Empty);

    private bool CanStrengthen => Changes.Allowed;

    [RelayCommand(CanExecute = nameof(CanStrengthen))]
    private void AskStrengthen()
    {
        ConfirmsStrengthen = true;
    }

    [RelayCommand]
    private void CancelStrengthen() => ConfirmsStrengthen = false;

    /// <summary>Gives the vault keypaste's key derivation and saves it, keeping a copy of the file it replaces.</summary>
    [RelayCommand]
    internal async Task StrengthenAsync()
    {
        ConfirmsStrengthen = false;
        Strengthening = true;

        try
        {
            var write = await _session.WriteAsync(vault => vault.StrengthenKeyDerivation(_session.KeyDerivation), strengthened => strengthened).ConfigureAwait(true);

            if (write.Problem("strengthen again") is { } problem)
            {
                Tell(problem);
            }
            else if (write.Outcome == WriteOutcome.Saved)
            {
                // A save another program made meanwhile is merged into a copy of the file, which keeps the file's key derivation.
                using var read = _session.Read();

                var weak = read.Vault?.KeyDerivation is { } now && _session.KeyDerivation.IsWeak(now);
                Tell(
                    weak ? Resources.Strings.AnotherProgramSavedThisVaultSoItWasntStrengthened : Resources.Strings.StrengthenedThisVaultsPasswordProtection,
                    weak ? ToastTone.Warning : ToastTone.Success);
            }
        }
        finally
        {
            Strengthening = false;
        }

        Show();
    }

    /// <summary>Shows the item whose notes hold the keys in Items, found again by its UUID.</summary>
    internal void Open(RecommendationRow row) => Open(row.EntryUuid, row.Entry);

    /// <summary>Shows the item that lost the tag in Items, found again by its UUID.</summary>
    internal void Open(LostTagRow row) => Open(row.Finding.EntryUuid, row.Entry);

    internal Task DismissAsync(RecommendationRow row) =>
        DismissAsync([.. row.Keys.Select(key => new Dismissal(VaultKey(), row.EntryUuid, RecommendationDismissals.NoteKey, key.Key))]);

    internal void ReviewAgain(RecommendationRow row) =>
        ReviewAgain([.. row.Keys.Select(key => new Dismissal(VaultKey(), row.EntryUuid, RecommendationDismissals.NoteKey, key.Key))]);

    internal Task DismissAsync(LostTagRow row) =>
        DismissAsync(new Dismissal(VaultKey(), row.Finding.EntryUuid, RecommendationDismissals.LostProjectTag, row.Finding.Key));

    internal void ReviewAgain(LostTagRow row) =>
        ReviewAgain(new Dismissal(VaultKey(), row.Finding.EntryUuid, RecommendationDismissals.LostProjectTag, row.Finding.Key));

    /// <summary>Dismisses a reused or expired password on this machine; a weak one leaves its item out of Security's checks in the vault, as KeePassXC reads it.</summary>
    internal async Task DismissAsync(PasswordRow row)
    {
        if (row.Finding.Problem == PasswordProblem.Weak)
        {
            await LeaveOutAsync(row.Finding.EntryUuid, row.Entry, leftOut: true).ConfigureAwait(true);
            return;
        }

        await DismissAsync(new Dismissal(VaultKey(), row.Finding.EntryUuid, RecommendationDismissals.Password, row.Finding.Key)).ConfigureAwait(true);
    }

    internal void ReviewAgain(PasswordRow row) =>
        ReviewAgain(new Dismissal(VaultKey(), row.Finding.EntryUuid, RecommendationDismissals.Password, row.Finding.Key));

    /// <summary>Puts an item left out of Security's checks back in them.</summary>
    internal Task PutBackAsync(LeftOutRow row) => LeaveOutAsync(row.Item.Uuid, row.Entry, leftOut: false);

    private async Task LeaveOutAsync(string uuid, string shown, bool leftOut)
    {
        if (Find(uuid, shown) is not { } name)
        {
            return;
        }

        var write = await _session.WriteAsync(vault => vault.SetLeftOutOfChecks(name, leftOut), changed => changed, DroppedEdit.Of(_session.Identity, name)).ConfigureAwait(true);

        if (write.Problem(leftOut ? "leave it out again" : "check it again") is { } problem)
        {
            Tell(problem);
            return;
        }

        Tell(leftOut ? UseText.LeftOutOfChecks(shown) : string.Empty, ToastTone.Success);
        Check();
    }

    /// <summary>
    /// Moves each weak-password dismissal this machine kept for the vault onto its item, as left out of Security's checks, then drops it
    /// here, so it moves once; another computer's own dismissal of the same item finds the item already left out and is dropped the same way.
    /// </summary>
    /// <remarks>A dismissal stays where the vault could not be saved, and moves at a later check. Reused and expired dismissals stay on this machine.</remarks>
    private async Task MoveWeakPasswordDismissalsAsync(IReadOnlyList<CheckedItem> items)
    {
        var vaultKey = VaultKey();
        byte[]? key;
        IReadOnlyList<(CheckedItem Item, Dismissal Dismissal)> moving;

        // The read ends before the save, which runs off this thread.
        using (var read = _session.Read())
        {
            if (!_dismissalsReadable || read.Vault is not { } vault)
            {
                return;
            }

            key = RecommendationDismissals.KeyOf(vault);
            moving = _dismissals.WeakPasswordDismissals(items, vaultKey, key);
        }

        if (moving.Count == 0)
        {
            return;
        }

        List<EntryName> leaving = [.. moving.Where(found => !found.Item.LeftOut).Select(found => found.Item.Entry)];

        if (leaving.Count > 0)
        {
            var write = await _session.WriteAsync(open => leaving.Aggregate(false, (changed, name) => open.SetLeftOutOfChecks(name, leftOut: true) | changed), changed => changed).ConfigureAwait(true);

            if (write.Outcome is not (WriteOutcome.Saved or WriteOutcome.NothingToSave))
            {
                return;
            }
        }

        _dismissals.ReviewAgain([.. moving.Select(found => found.Dismissal)], key);
        _dismissals.Save(_dismissalsPath);

        if (leaving.Count > 0)
        {
            // Said once, here: the move widens a dismissal of one finding to every check of the item.
            Tell(UseText.MovedWeakDismissals(string.Join(", ", leaving.Select(Named).Order(StringComparer.Ordinal))), ToastTone.Information);
            Check();
        }
    }

    internal Task DismissAsync(ReminderRow row) =>
        DismissAsync(new Dismissal(VaultKey(), row.Finding.EntryUuid, RecommendationDismissals.Reminder, row.Finding.Key));

    internal void ReviewAgain(ReminderRow row) =>
        ReviewAgain(new Dismissal(VaultKey(), row.Finding.EntryUuid, RecommendationDismissals.Reminder, row.Finding.Key));

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _generation++;

        if (_preferences is not null)
        {
            _preferences.Changed -= OnPreferencesChanged;
        }

        _session.ConflictedCopies.Changed -= OnConflictedCopiesChanged;
        Rows = [];
        LostTags = [];
        Passwords = [];
        Reminders = [];
        _recheck?.Dispose();
        _check.Dispose();
    }

    /// <summary>Whether the vault can be changed, and the commands here that change it.</summary>
    internal VaultChanges Changes => _session.Changes;

    // A dismissal is kept on this computer; only the first one changes the vault, which is given the key it is kept under.
    private bool CanDismiss => Changes.Allowed || KeyNow() is not null;

    internal AsyncRelayCommand Dismisses(Func<Task> dismiss) => Changes.Follow(new AsyncRelayCommand(dismiss, () => CanDismiss));

    private async Task DismissAsync(params IReadOnlyList<Dismissal> dismissals)
    {
        if (await DismissalKeyAsync().ConfigureAwait(true) is not { } key)
        {
            return;
        }

        _dismissals.Dismiss(dismissals, key);
        Tell(Remember());
        Show();
    }

    private void ReviewAgain(params IReadOnlyList<Dismissal> dismissals)
    {
        _dismissals.ReviewAgain(dismissals, KeyNow());
        Tell(Remember());
        Show();
    }

    /// <summary>The vault's key for dismissals, saved in the vault first when it holds none, or null with the floating notice saying why.</summary>
    private async Task<byte[]?> DismissalKeyAsync()
    {
        if (KeyNow() is { } key)
        {
            return key;
        }

        var write = await _session.WriteAsync(RecommendationDismissals.WriteKey, made => made).ConfigureAwait(true);
        key = write.Outcome is WriteOutcome.Saved or WriteOutcome.NothingToSave ? KeyNow() : null;

        if (key is null)
        {
            Tell(write.Problem("dismiss it again") ?? "This could not be dismissed, because the vault could not be saved.");
        }

        return key;
    }

    private void SelectAll()
    {
        var select = Rows.Any(row => !row.IsDismissed && !row.IsSelected);

        foreach (var row in Rows.Where(row => !row.IsDismissed))
        {
            row.IsSelected = select;
        }
    }

    /// <summary>Writes the dismissals, and says so when they will not outlive this unlock.</summary>
    private string Remember()
    {
        if (!_dismissalsReadable)
        {
            return "Your earlier dismissals could not be read, so this change lasts until you lock. Check that keypaste's folder can be read.";
        }

        return _dismissals.Save(_dismissalsPath)
            ? string.Empty
            : "This change could not be saved on this machine, so it lasts until you lock. Check that keypaste's folder can be written.";
    }

    private bool IsDismissed(string vaultKey, byte[]? key, NoteKeyFinding finding) =>
        _dismissals.IsDismissed(new Dismissal(vaultKey, finding.EntryUuid, RecommendationDismissals.NoteKey, finding.Field), key);

    private bool IsDismissed(string vaultKey, byte[]? key, LostProjectTag finding) =>
        _dismissals.IsDismissed(new Dismissal(vaultKey, finding.EntryUuid, RecommendationDismissals.LostProjectTag, finding.Key), key);

    private bool IsDismissed(string vaultKey, byte[]? key, PasswordFinding finding) =>
        _dismissals.IsDismissed(new Dismissal(vaultKey, finding.EntryUuid, RecommendationDismissals.Password, finding.Key), key);

    private bool IsDismissed(string vaultKey, byte[]? key, ItemReminder finding) =>
        _dismissals.IsDismissed(new Dismissal(vaultKey, finding.EntryUuid, RecommendationDismissals.Reminder, finding.Key), key);

    private int ExpiryDays => _preferences?.Current.ExpiryReminderDays ?? AppSettings.DefaultExpiryReminderDays;

    private void OnPreferencesChanged(object? sender, EventArgs e)
    {
        if (ExpiryDays != _expiryDays)
        {
            Check();
        }
    }

    private string VaultKey() => _session.Identity?.Key ?? string.Empty;

    /// <summary>The open vault's key for dismissals, or null when it holds none or is locked.</summary>
    private byte[]? KeyNow()
    {
        using var read = _session.Read();

        return RecommendationDismissals.KeyOf(read.Vault);
    }

    private string Moved(int keys, IReadOnlyList<EntryName> entries, ProjectMembership? stage)
    {
        var what = UseText.Keys(keys);

        if (stage is not null)
        {
            return UseText.MovedIntoStage(what, Named(entries[0]), Shown(stage));
        }

        return entries.Count == 1
            ? $"Moved {what} from the notes of {Named(entries[0])} into protected fields. The notes as they were stay in its history."
            : $"Moved {what} from the notes of {UseText.Items(entries.Count)} into protected fields. The notes as they were stay in each item's history.";
    }

    private string Refused(IReadOnlyList<NoteKeyRefusal> refusals)
    {
        var refusal = refusals[0];
        var entry = Named(refusal.Finding.Entry);
        var key = refusal.Finding.Field;

        return refusal.Reason switch
        {
            NoteKeyRefusalReason.NotesChanged => $"The notes of {entry} changed after they were checked, so nothing was moved. They have been checked again.",
            NoteKeyRefusalReason.FieldHoldsOtherValue => $"{entry} already has a {key} field with a different value, so nothing was moved. Remove or rename that field, or dismiss this key.",
            NoteKeyRefusalReason.KeyRepeated => $"The notes of {entry} set {key} on more than one line, so nothing was moved. Edit the notes to keep one.",
            _ => $"{entry} is no longer in this vault under that name, so nothing was moved. Check the list, then try again.",
        };
    }

    internal string IconOf(string entryUuid) => EntryKinds.Icon(_kinds.GetValueOrDefault(entryUuid));

    private static Dictionary<string, EntryKind> KindsOf(IReadOnlyList<VaultEntry> entries)
    {
        Dictionary<string, EntryKind> kinds = new(StringComparer.Ordinal);

        foreach (var entry in entries)
        {
            kinds.TryAdd(entry.Uuid!, EntryKinds.Of(entry));
        }

        return kinds;
    }

    /// <summary>A finding's item by its title, as a sentence names it, with the tell two items of one name need to read apart.</summary>
    internal string Named(EntryName entry) => SameNameTells.WithTell(EntryNameSanitizer.Sanitize(entry.Title).Text, _tells?.Of(entry));

    internal static string Shown(EntryName entry) =>
        EntryNameSanitizer.SanitizePath(entry.GroupPath.Length == 0 ? entry.Title : entry.GroupPath + "/" + entry.Title).Text;

    private sealed record Findings(
        IReadOnlyList<NoteKeyFinding> NoteKeys,
        IReadOnlyList<LostProjectTag> Lost,
        PasswordHealthReport Passwords,
        IReadOnlyList<ItemReminder> Reminders,
        SameNameTells Tells,
        IReadOnlyDictionary<string, EntryKind> Kinds,
        DateTimeOffset? NextChange,
        IReadOnlyList<GuessedField> Guessed);
}
