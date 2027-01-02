using System.Globalization;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Recent;
using Keypaste.Infrastructure;

namespace Keypaste.Core.Settings;

/// <summary>
/// The desktop app's preferences and the chosen vault, as they sit in <c>app.toml</c>.
/// </summary>
/// <remarks>
/// <para>
/// Missing or unreadable settings default to a thirty-minute idle lock so a bad file cannot disable it.
/// </para>
/// <para>
/// Idle locking stays on even at the eight-hour maximum because someone can walk away from an unlocked vault.
/// </para>
/// <para>
/// <b>A number out of range is clamped, never rejected.</b> The clamp lives in
/// <see cref="IdleTimeoutSeconds"/> itself rather than in <see cref="Load"/>, so there is no way to
/// hold an <see cref="AppSettings"/> whose timeout does not lock — not from a file, not from a
/// <c>with</c> expression, not from a settings screen that forgot to validate.
/// </para>
/// <para>
/// <b>The boolean is written as 1 and 0.</b> <see cref="Toml"/> refuses <c>true</c> and <c>false</c>
/// outright, deliberately, so that a hand-written file cannot say yes in a shape keypaste had to guess at.
/// Rather than widen the reader for a window preference, this file writes a number and says so in a
/// comment beside it — the refusal is worth more than the ergonomics of one line.
/// </para>
/// <para>
/// <b>Fail closed, and do not clobber.</b> A file that will not parse is left exactly as it is
///. Rewriting it with the defaults would destroy a hand edit at the moment its author was
/// most likely to be part-way through making it.
/// </para>
/// </remarks>
public sealed record AppSettings
{
    /// <summary>The shortest idle timeout a file may ask for, in seconds.</summary>
    public const int MinimumIdleTimeoutSeconds = 60;

    /// <summary>The longest idle timeout a file may ask for, in seconds.</summary>
    public const int MaximumIdleTimeoutSeconds = 8 * 60 * 60;

    /// <summary>The section header the preferences are written under.</summary>
    public const string SectionName = "settings";

    /// <summary>The section the window's layout is written under, apart from the preferences: every reader of the file holds a section to eight keys, and the preferences already take seven.</summary>
    public const string WindowSectionName = "window";

    /// <summary>
    /// The keys the section carries.
    /// </summary>
    /// <remarks>
    /// <c>internal</c> rather than <c>private</c> for the reason <see cref="AuditText"/> gives: the
    /// naming rule in <c>.editorconfig</c> applies <c>_camelCase</c> to every private field,
    /// constants included, and this repository has no <c>private const</c> anywhere.
    /// </remarks>
    internal const string IdleTimeoutKey = "idle_timeout_seconds";

    /// <summary>Where an earlier app kept its light or dark choice; the app is dark only now, so the next save drops it.</summary>
    internal const string RetiredThemeKey = "theme";

    /// <inheritdoc cref="IdleTimeoutKey"/>
    internal const string StayInTrayKey = "stay_in_tray";
    internal const string VaultKey = "vault";
    internal const string CrashReportsKey = "send_crash_reports";

    // Continue on the terms screen once wrote 1 here, which is no yes of its own; a 0 was the person's no.
    internal const string EarlierCrashReportsKey = "crash_reports";
    internal const string TermsKey = "terms";
    internal const string WindowBoundsKey = "bounds";
    internal const string WindowStateKey = "state";
    internal const string WindowListShareKey = "list_share";
    internal const string WindowSidebarHiddenKey = "sidebar_hidden";
    internal const string WindowZoomKey = "zoom";
    internal const string WindowTableSortsKey = "table_sorts";
    /// <summary>Where an earlier app kept the widths of resized tables; no table is resized now, so the next save drops it.</summary>
    internal const string RetiredTableWidthsKey = "table_widths";
    internal const string LogSectionName = "log";
    internal const string LogKeepDaysKey = "keep_days";
    internal const string RecommendationsSectionName = "recommendations";
    internal const string ExpiryReminderDaysKey = "expiry_reminder_days";
    internal const string CertificateWarningDaysKey = "certificate_warning_days";
    internal const string AppearanceSectionName = "appearance";
    internal const string ReduceTransparencyKey = "reduce_transparency";
    internal const string AccountVaultSectionName = "account_vault";
    internal const string ShortcutSectionName = "shortcut";
    internal const string SearchShortcutKey = "search";

    internal const string RetiredSearchOpensKey = Upgrades.AppSettingsUpgrade.SearchOpensKey;

    internal const string RetiredSearchSectionName = Upgrades.AppSettingsUpgrade.SearchSectionName;

    internal const string AccountVaultPathKey = "path";
    internal const string QuickUnlockSectionName = "quick_unlock";
    internal const string QuickUnlockOnKey = "on";
    internal const string QuickUnlockOffKey = "off";
    internal const string HiddenSuggestionSectionName = "hidden_suggestion";
    internal const string HiddenSuggestionKindKey = "kind";
    internal const string UpdatesSectionName = "updates";
    internal const string CheckForUpdatesKey = "check_automatically";
    internal const string InstallUpdatesKey = "install_automatically";
    internal const string UpdateFoundKey = "found";
    internal const string UpdateFoundAtKey = "found_at";
    internal const string UpdateInstalledKey = "installed";
    internal const string TraySectionName = "tray";
    internal const string CloseAskedKey = "close_asked";
    internal const string ScreenSectionName = "screen";
    internal const string HideFromCaptureKey = "hide_from_capture";
    internal const string CardsSectionName = "cards";
    internal const string KeepTypingKey = "keep_typing";
    internal const string InternetSectionName = "internet";
    internal const string OfflineModeKey = "offline_mode";
    internal const string ProtectionSectionName = "protection";
    internal const string LockOnSleepKey = "lock_on_sleep";
    internal const string LockWithScreenKey = "lock_with_screen";
    internal const string ClearCopiedKey = "clear_copied_seconds";
    internal const string HideRevealedKey = "hide_revealed_seconds";

    internal const string RequestsSectionName = "requests";
    internal const string CardShownKey = "card_seconds";
    internal const string RequestKeptKey = "keep_minutes";
    internal const string DenialCooldownKey = "after_deny_minutes";
    internal const string QuietAfterDenialsKey = "quiet_after_denials";
    internal const string QuietAfterCardsKey = "quiet_after_cards";
    internal const string MostWaitingKey = "most_waiting";
    internal const string UntilLockedText = "until-locked";

    /// <summary>The shortest a copied or revealed value may be set to stay, in seconds: long enough to paste or read it.</summary>
    public const int MinimumExposureSeconds = 5;

    /// <summary>How long a copied value stays on the clipboard until chosen, in seconds.</summary>
    public const int DefaultClearCopiedSeconds = 15;

    /// <summary>The longest a copied value may be set to stay on the clipboard, in seconds.</summary>
    public const int MaximumClearCopiedSeconds = 60;

    /// <summary>How long a revealed value stays shown until chosen, in seconds.</summary>
    public const int DefaultHideRevealedSeconds = 60;

    /// <summary>The longest a revealed value may be set to stay shown, in seconds.</summary>
    public const int MaximumHideRevealedSeconds = 5 * 60;

    /// <summary>How many days before an item expires Recommendations lists it, until chosen.</summary>
    public const int DefaultExpiryReminderDays = 14;

    /// <summary>The most days before an expiry a file may ask to be reminded.</summary>
    public const int MaximumExpiryReminderDays = 365;

    /// <summary>How many days before a certificate expires its row turns the warning colour, until chosen (final F2-3).</summary>
    public const int DefaultCertificateWarningDays = 30;

    private const string _vaultComment = "the vault agents and the CLI use without --vault";
    private const string _denialCooldownComment = "how long a denied request is refused: 0, 1, 5 or 30, or until-locked";
    private const string _accountVaultComment = "a vault the local account holds";
    private const string _hiddenSuggestionComment = "a suggestion hidden in the desktop app";
    private const string _quickUnlockOnComment = "the vaults Settings turned Windows Hello or Touch ID on for, on this computer; one not listed is off";
    private const string _quickUnlockOffComment = "the vaults Settings turned it off for, so it isn't suggested again";
    private const string _searchShortcutComment = "the keys that bring keypaste forward to search from any app, or off";

    private static readonly string[] _knownKeys = [IdleTimeoutKey, RetiredThemeKey, Upgrades.AppSettingsUpgrade.LockWhenMinimizedKey, StayInTrayKey, VaultKey, CrashReportsKey, EarlierCrashReportsKey, TermsKey];
    private static readonly string[] _requestsKeys = [CardShownKey, RequestKeptKey, DenialCooldownKey, QuietAfterDenialsKey, QuietAfterCardsKey, MostWaitingKey];
    private static readonly string[] _knownWindowKeys = [WindowBoundsKey, WindowStateKey, WindowListShareKey, WindowSidebarHiddenKey, WindowZoomKey, WindowTableSortsKey, RetiredTableWidthsKey];

    private static readonly string[] _header =
    [
        "keypaste keeps the desktop app's preferences here, and the vault agents and the CLI use.",
        "Delete this file while keypaste is closed to go back to the defaults.",
    ];

    private readonly int _idleTimeoutSeconds;
    private readonly int _keepLogDays = AuditRetention.DefaultDays;
    private readonly int _expiryReminderDays = DefaultExpiryReminderDays;
    private readonly int _certificateWarningDays = DefaultCertificateWarningDays;
    private readonly int _clearCopiedSeconds = DefaultClearCopiedSeconds;
    private readonly int _hideRevealedSeconds = DefaultHideRevealedSeconds;

    /// <summary>What the app runs as when there is nothing usable to read.</summary>
    /// <remarks>
    /// Thirty minutes: it is the number a person who has never opened this file lives with.
    /// </remarks>
    public static AppSettings Default { get; } = new()
    {
        IdleTimeoutSeconds = 1800,
    };

    /// <summary>What the app runs as when a file is there and can't be read: the defaults, but nothing sent, since the file may say so.</summary>
    internal static AppSettings Unread { get; } = Default with { OfflineMode = true, SendCrashReports = false };

    /// <summary>How long the vault stays unlocked with nobody touching it.</summary>
    /// <value>
    /// Always between <see cref="MinimumIdleTimeoutSeconds"/> and
    /// <see cref="MaximumIdleTimeoutSeconds"/>; anything else is clamped on the way in.
    /// </value>
    public required int IdleTimeoutSeconds
    {
        get => _idleTimeoutSeconds;
        init => _idleTimeoutSeconds = Math.Clamp(value, MinimumIdleTimeoutSeconds, MaximumIdleTimeoutSeconds);
    }

    /// <summary>Whether closing the window leaves the app in the menu bar or tray, its open vaults unlocked; null until chosen, when the platform decides.</summary>
    public bool? StayInTray { get; init; }
    /// <summary>The vault agents and the CLI use when no <c>--vault</c> or <c>KEYPASTE_VAULT</c> names one, or null.</summary>
    /// <remarks>A full path and never anything read from the vault.</remarks>
    public string? Vault { get; init; }

    /// <summary>Whether the desktop app's crash reports are sent: the person's own answer in Settings; null until given, when they are.</summary>
    /// <remarks>
    /// Any value but <c>1</c> is a no, and so is a file that can't be read. An earlier <c>crash_reports</c> key reads as an answer
    /// only when it is no, and a save drops it.
    /// </remarks>
    public bool? SendCrashReports { get; init; }

    /// <summary>The version of the terms of use the person last agreed to, or null.</summary>
    public string? TermsAgreed { get; init; }

    /// <summary>The desktop generator's choices, or null until changed.</summary>
    public GeneratorOptions? Generator { get; init; }

    /// <summary>How the person left the desktop app's window, or null until it has been kept or when the file's bounds make no window.</summary>
    public WindowLayout? Window { get; init; }

    /// <summary>Whether the person left the sidebar hidden; false until a window layout is kept.</summary>
    public bool SidebarHidden => Window?.SidebarHidden ?? false;

    /// <summary>How large the interface is drawn, in percent; actual size until a window layout is kept.</summary>
    public int ZoomPercent => Window?.ZoomPercent ?? WindowLayout.ActualSizePercent;

    /// <summary>The column each sorted table runs by, as the window layout keeps it, or null.</summary>
    public string? TableSorts => Window?.TableSorts;

    /// <summary>How many days the vault's owner keeps the agent log for, or <see cref="AuditRetention.Forever"/>; a year until chosen.</summary>
    /// <value>Never below <see cref="AuditRetention.MinimumDays"/>; a shorter period is lengthened on the way in.</value>
    /// <remarks>In its own section, <c>[[log]]</c>, since <c>[[settings]]</c> already holds seven of the eight keys a section may.</remarks>
    public int KeepLogDays
    {
        get => _keepLogDays;
        init => _keepLogDays = AuditRetention.Clamp(value);
    }

    /// <summary>The vaults the local account holds, in the order the person first opened them, each a full path; none until one is opened.</summary>
    /// <remarks>One <c>[[account_vault]]</c> section each, since a section's line cannot hold several paths. Nothing in it is an authorization.</remarks>
    public IReadOnlyList<string> AccountVaults { get; init; } = [];

    /// <summary>What the person chose for Windows Hello or Touch ID, for each vault they turned it on or off for on this computer; any other vault's is off.</summary>
    /// <remarks>
    /// One <c>[[quick_unlock]]</c> section holds them all, each vault by its key, since a file holds few sections and a line only so many paths. The
    /// vault's own file holds none of it, and the key is this home's alone, so turning it on reaches no other computer.
    /// </remarks>
    public IReadOnlyList<QuickUnlockChoice> QuickUnlock { get; init; } = [];

    /// <summary>The kinds of suggestion the person hid from the desktop's Suggestions, each once; a kind this version doesn't know is among them.</summary>
    /// <remarks>One <c>[[hidden_suggestion]]</c> section each. Saving adds sections and never drops or changes one, since a line is hidden for good.</remarks>
    public IReadOnlyList<string> HiddenSuggestions { get; init; } = [];

    /// <summary>How many days before an item expires Recommendations lists it, 0 for never.</summary>
    /// <value>Never above <see cref="MaximumExpiryReminderDays"/>; a longer period is shortened on the way in.</value>
    /// <remarks>In its own section, <c>[[recommendations]]</c>, since <c>[[settings]]</c> already holds seven of the eight keys a section may.</remarks>
    public int ExpiryReminderDays
    {
        get => _expiryReminderDays;
        init => _expiryReminderDays = Math.Clamp(value, 0, MaximumExpiryReminderDays);
    }

    /// <summary>How many days before a certificate field expires its row warns, 0 for never.</summary>
    /// <value>Never above <see cref="MaximumExpiryReminderDays"/>; a longer period is shortened on the way in.</value>
    /// <remarks>In <c>[[recommendations]]</c> beside <see cref="ExpiryReminderDays"/>, the other expiry warning.</remarks>
    public int CertificateWarningDays
    {
        get => _certificateWarningDays;
        init => _certificateWarningDays = Math.Clamp(value, 0, MaximumExpiryReminderDays);
    }

    /// <summary>Whether the desktop draws its sidebar and rail solid on macOS rather than over the system's vibrancy; off until chosen.</summary>
    /// <remarks>In its own section, <c>[[appearance]]</c>, since <c>[[settings]]</c> already holds seven of the eight keys a section may.</remarks>
    public bool ReduceTransparency { get; init; }

    /// <summary>The chord that brings the desktop forward to search from any app, as the app writes it, such as <c>ctrl+cmd+k</c>, or <c>off</c>; null until chosen, when the app's default holds.</summary>
    /// <remarks>Kept as text, since which chords a platform offers is the app's to say. In its own section, <c>[[shortcut]]</c>, since <c>[[settings]]</c> already holds seven of the eight keys a section may.</remarks>
    public string? SearchShortcut { get; init; }

    /// <summary>Whether the desktop app asks dl.keypaste.com for a new version at launch and once a day; on until turned off.</summary>
    /// <remarks>In its own section, <c>[[updates]]</c>, written only once turned off, since <c>[[settings]]</c> already holds seven of the eight keys a section may.</remarks>
    public bool CheckForUpdates { get; init; } = true;

    /// <summary>Whether the desktop app installs a verified update at a quit 48 hours after this computer found it; off until turned on, so only Update now installs.</summary>
    /// <remarks>In <c>[[updates]]</c>, written only once turned on.</remarks>
    public bool InstallUpdatesAutomatically { get; init; }

    /// <summary>The release this computer last found offered and when it first did, which starts its 48 hours; null until one is found.</summary>
    /// <remarks>In <c>[[updates]]</c>; kept here, not in a vault, since it is this computer's.</remarks>
    public FoundRelease? UpdateFound { get; init; }

    /// <summary>The version an update installed at the last quit, until the desktop app's first start on it says so; null otherwise.</summary>
    public string? UpdateInstalled { get; init; }

    /// <summary>Whether the desktop app has asked, at a close of its window, whether closing keeps it running in the menu bar or tray; off until asked.</summary>
    /// <remarks>In its own section, <c>[[tray]]</c>, since a section holds eight keys and <c>[[settings]]</c> can already carry eight from an earlier version's file; the answer itself is <see cref="StayInTray"/>.</remarks>
    public bool CloseAsked { get; init; }

    /// <summary>Whether the desktop app asks Windows to leave its windows out of the system's screen captures; off until chosen.</summary>
    /// <remarks>In its own section, <c>[[screen]]</c>, since a section holds eight keys and <c>[[settings]]</c> can already carry eight from an earlier version's file.</remarks>
    public bool HideFromCapture { get; init; }

    /// <summary>Whether a request's card appears without taking the keyboard from the app in use; on until turned off, and only a 0 in the file turns it off.</summary>
    /// <remarks>In its own section, <c>[[cards]]</c>, written only once turned off. The unlock card, which asks for the master password, always takes the keyboard.</remarks>
    public bool KeepTyping { get; init; } = true;

    /// <summary>How long and how often agents' requests may ask for the person's attention, on this computer and for every vault.</summary>
    /// <remarks>In its own section, <c>[[requests]]</c>, written only once one differs. A value that can't be read, or is none of its choices, is its default.</remarks>
    public ApprovalLimits Requests { get; init; } = ApprovalLimits.Default;

    /// <summary>Whether keypaste sends nothing over the internet, whatever its other settings say, which it leaves as they are; off until turned on.</summary>
    /// <remarks>
    /// In its own section, <c>[[internet]]</c>. Only a 0 in the file is off: a value this version doesn't know is on and is written back as it was, and so is a
    /// file that can't be read.
    /// </remarks>
    public bool OfflineMode { get; init; }

    /// <summary>Whether every vault locks as the computer goes to sleep; on until turned off, and only a 0 in the file turns it off.</summary>
    /// <remarks>In its own section, <c>[[protection]]</c>, with the three beside it, since a section holds eight keys and <c>[[settings]]</c> can already carry eight from an earlier version's file.</remarks>
    public bool LockOnSleep { get; init; } = true;

    /// <summary>Whether every vault locks when the computer's screen locks; on until turned off, and only a 0 in the file turns it off.</summary>
    /// <remarks>In <c>[[protection]]</c>.</remarks>
    public bool LockWithScreen { get; init; } = true;

    /// <summary>How long the desktop leaves a copied value on the clipboard, in seconds.</summary>
    /// <value>Always between <see cref="MinimumExposureSeconds"/> and <see cref="MaximumClearCopiedSeconds"/>, so no file turns the clear off.</value>
    /// <remarks>In <c>[[protection]]</c>.</remarks>
    public int ClearCopiedSeconds
    {
        get => _clearCopiedSeconds;
        init => _clearCopiedSeconds = Math.Clamp(value, MinimumExposureSeconds, MaximumClearCopiedSeconds);
    }

    /// <summary>How long the desktop leaves a revealed value shown, in seconds.</summary>
    /// <value>Always between <see cref="MinimumExposureSeconds"/> and <see cref="MaximumHideRevealedSeconds"/>, so no file leaves one shown for good.</value>
    /// <remarks>In <c>[[protection]]</c>.</remarks>
    public int HideRevealedSeconds
    {
        get => _hideRevealedSeconds;
        init => _hideRevealedSeconds = Math.Clamp(value, MinimumExposureSeconds, MaximumHideRevealedSeconds);
    }

    /// <summary>Whether the person turned Windows Hello or Touch ID on for <paramref name="vault"/> on this computer, off, or neither, which is null and as good as off.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="vault"/> is null.</exception>
    public bool? QuickUnlockChoiceFor(VaultIdentity vault)
    {
        ArgumentNullException.ThrowIfNull(vault);
        return QuickUnlock.FirstOrDefault(choice => string.Equals(choice.Key, vault.Key, StringComparison.Ordinal))?.On;
    }

    /// <summary>These preferences with Windows Hello or Touch ID turned on or off for <paramref name="vault"/>, or with no choice kept for it.</summary>
    /// <param name="vault">The vault.</param>
    /// <param name="on">What the person chose, or null to forget the vault.</param>
    /// <exception cref="ArgumentNullException"><paramref name="vault"/> is null.</exception>
    public AppSettings WithQuickUnlock(VaultIdentity vault, bool? on)
    {
        ArgumentNullException.ThrowIfNull(vault);
        List<QuickUnlockChoice> kept = [.. QuickUnlock.Where(known => !string.Equals(known.Key, vault.Key, StringComparison.Ordinal))];

        if (on is { } chosen)
        {
            kept.Add(new QuickUnlockChoice(vault.Key, chosen));
        }

        return this with { QuickUnlock = kept };
    }

    /// <summary>These preferences with what was chosen for <paramref name="from"/> kept for <paramref name="to"/> instead, as a vault found elsewhere keeps it.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="from"/> or <paramref name="to"/> is null.</exception>
    public AppSettings WithQuickUnlockMoved(VaultIdentity from, VaultIdentity to) =>
        QuickUnlockChoiceFor(from) is { } on ? WithQuickUnlock(from, null).WithQuickUnlock(to, on) : this;

    /// <summary>Reads the preferences.</summary>
    /// <param name="path">The file, from <see cref="KeypasteHome.SettingsPath"/>.</param>
    /// <returns>What the file asked for, <see cref="Default"/> when there is none, or the defaults with nothing sent when it can't be read.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is null.</exception>
    /// <remarks>
    /// <para>
    /// This never throws and never writes. A key the file omits takes its default on its own,
    /// because a person who set only the idle timeout meant to set only the idle timeout; a file the parser
    /// cannot read whole takes the defaults whole, because past the first syntax error nothing in
    /// it can be trusted to mean what it looks like.
    /// </para>
    /// </remarks>
    public static AppSettings Load(string path)
    {
        TryLoad(path, out var settings);
        return settings;
    }

    /// <summary>Reads the preferences, saying whether a file that exists could not be read.</summary>
    /// <param name="path">The file, from <see cref="KeypasteHome.SettingsPath"/>.</param>
    /// <param name="settings">What <see cref="Load"/> returns.</param>
    /// <returns><see langword="false"/> when the file exists and could not be read or parsed, so a writer knows it would clobber it.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is null.</exception>
    public static bool TryLoad(string path, out AppSettings settings) => TryLoad(path, out settings, out _);

    /// <summary>Reads the preferences, saying why a file that exists could not be read.</summary>
    /// <param name="path">The file, from <see cref="KeypasteHome.SettingsPath"/>.</param>
    /// <param name="settings">What <see cref="Load"/> returns.</param>
    /// <param name="problem">Why the file could not be read or parsed, such as <c>line 3: …</c>; empty otherwise.</param>
    /// <returns><see langword="false"/> when the file exists and could not be read or parsed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is null.</exception>
    public static bool TryLoad(string path, out AppSettings settings, out string problem) => TryLoad(path, out settings, out _, out problem);

    /// <summary>Reads the preferences and which answers on what keypaste sends the file itself holds, saying why a file that exists could not be read.</summary>
    /// <param name="path">The file, from <see cref="KeypasteHome.SettingsPath"/>.</param>
    /// <param name="settings">What <see cref="Load"/> returns.</param>
    /// <param name="answers">The file's own answers; none when it isn't there or can't be read.</param>
    /// <param name="problem">Why the file could not be read or parsed, such as <c>line 3: …</c>; empty otherwise.</param>
    /// <returns><see langword="false"/> when the file exists and could not be read or parsed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is null.</exception>
    public static bool TryLoad(string path, out AppSettings settings, out SendingAnswers answers, out string problem)
    {
        ArgumentNullException.ThrowIfNull(path);

        settings = Default;
        answers = default;
        problem = string.Empty;
        byte[] bytes;

        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            settings = Unread;
            problem = ex.Message;
            return false;
        }

        if (!Toml.TryDecode(bytes, TomlLimits.Paths, out var text, out problem)
            || !Toml.TryParse(text, TomlLimits.Paths, out var document, out problem))
        {
            settings = Unread;
            return false;
        }

        foreach (var table in document.Tables)
        {
            if (IsSettingsSection(table))
            {
                settings = Read(table);
                answers = answers with { SendCrashReports = settings.SendCrashReports };
                break;
            }
        }

        if (document.Tables.FirstOrDefault(IsGeneratorSection) is { } generator)
        {
            settings = settings with { Generator = GeneratorOptions.Read(generator) };
        }

        if (document.Tables.FirstOrDefault(IsWindowSection) is { } window)
        {
            settings = settings with { Window = ReadWindow(window) };
        }

        if (document.Tables.FirstOrDefault(IsLogSection) is { } log
            && log.TryGet(LogKeepDaysKey, out var keep) && keep.Value.Kind == TomlValueKind.Number)
        {
            settings = settings with { KeepLogDays = keep.Value.Number };
        }

        if (document.Tables.FirstOrDefault(IsRecommendationsSection) is { } recommendations)
        {
            if (recommendations.TryGet(ExpiryReminderDaysKey, out var remind) && remind.Value.Kind == TomlValueKind.Number)
            {
                settings = settings with { ExpiryReminderDays = remind.Value.Number };
            }

            if (recommendations.TryGet(CertificateWarningDaysKey, out var warn) && warn.Value.Kind == TomlValueKind.Number)
            {
                settings = settings with { CertificateWarningDays = warn.Value.Number };
            }
        }

        if (document.Tables.FirstOrDefault(IsAppearanceSection) is { } appearance
            && appearance.TryGet(ReduceTransparencyKey, out var reduce) && reduce.Value.Kind == TomlValueKind.Number)
        {
            settings = settings with { ReduceTransparency = reduce.Value.Number != 0 };
        }

        if (document.Tables.FirstOrDefault(IsUpdatesSection) is { } updates
            && updates.TryGet(CheckForUpdatesKey, out var check))
        {
            settings = settings with { CheckForUpdates = IsYes(check.Value) };
            answers = answers with { CheckForUpdates = settings.CheckForUpdates };
        }

        if (document.Tables.FirstOrDefault(IsUpdatesSection) is { } updatesRead)
        {
            settings = ReadUpdates(updatesRead, settings);
        }

        if (document.Tables.FirstOrDefault(IsTraySection) is { } tray
            && tray.TryGet(CloseAskedKey, out var asked) && asked.Value.Kind == TomlValueKind.Number)
        {
            settings = settings with { CloseAsked = asked.Value.Number != 0 };
        }

        if (document.Tables.FirstOrDefault(IsScreenSection) is { } screen
            && screen.TryGet(HideFromCaptureKey, out var hide) && hide.Value.Kind == TomlValueKind.Number)
        {
            settings = settings with { HideFromCapture = hide.Value.Number != 0 };
        }

        if (document.Tables.FirstOrDefault(IsInternetSection) is { } internet && internet.TryGet(OfflineModeKey, out var offline))
        {
            settings = settings with { OfflineMode = IsOffline(offline.Value) };
            answers = answers with { OfflineMode = settings.OfflineMode };
        }

        if (document.Tables.FirstOrDefault(IsCardsSection) is { } cards)
        {
            settings = settings with { KeepTyping = NumberOf(cards, KeepTypingKey) != 0 };
        }

        if (document.Tables.FirstOrDefault(IsRequestsSection) is { } requests)
        {
            settings = settings with { Requests = RequestsIn(requests) };
        }

        if (document.Tables.FirstOrDefault(IsProtectionSection) is { } protection)
        {
            settings = settings with
            {
                LockOnSleep = NumberOf(protection, LockOnSleepKey) != 0,
                LockWithScreen = NumberOf(protection, LockWithScreenKey) != 0,
                ClearCopiedSeconds = NumberOf(protection, ClearCopiedKey) ?? DefaultClearCopiedSeconds,
                HideRevealedSeconds = NumberOf(protection, HideRevealedKey) ?? DefaultHideRevealedSeconds,
            };
        }

        if (document.Tables.FirstOrDefault(IsShortcutSection) is { } shortcut)
        {
            if (TextOf(shortcut, SearchShortcutKey) is { } search)
            {
                settings = settings with { SearchShortcut = search };
            }

        }

        List<string> held = [];

        foreach (var table in document.Tables.Where(IsAccountVaultSection))
        {
            if (TextOf(table, AccountVaultPathKey) is { } written && ChosenVault.FullPath(written) is { } vault && !held.Exists(known => ChosenVault.Same(known, vault)))
            {
                held.Add(vault);
            }
        }

        if (held.Count > 0)
        {
            settings = settings with { AccountVaults = held };
        }

        // A vault in both lists is off, and what isn't a vault's key says nothing about the rest.
        var off = QuickUnlockKeysIn(document, QuickUnlockOffKey);
        List<QuickUnlockChoice> choices =
        [
            .. QuickUnlockKeysIn(document, QuickUnlockOnKey).Except(off, StringComparer.Ordinal).Select(key => new QuickUnlockChoice(key, true)),
            .. off.Select(key => new QuickUnlockChoice(key, false)),
        ];

        if (choices.Count > 0)
        {
            settings = settings with { QuickUnlock = choices };
        }

        if (HiddenSuggestionsIn(document) is { Count: > 0 } hidden)
        {
            settings = settings with { HiddenSuggestions = hidden };
        }

        return true;
    }

    /// <summary>Held by whoever in this process reads the file to write it back changed, so two changes made at once are both kept.</summary>
    /// <remarks>Another process, such as the <c>keypaste</c> command beside the app, takes no turn, and the last to write wins.</remarks>
    public static Lock Writing { get; } = new();

    /// <summary>Writes the preferences, keeping every other key and section the file holds.</summary>
    /// <param name="path">The file, from <see cref="KeypasteHome.SettingsPath"/>.</param>
    /// <param name="settings">What to write.</param>
    /// <returns><see langword="true"/> when the file was written.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> or <paramref name="settings"/> is null.</exception>
    /// <remarks>
    /// <para>
    /// A key of <c>[[settings]]</c> or a section this version does not read is written back as it was read,
    /// after the preferences, so a version older than the one that wrote it does not drop it. A
    /// file that is there and can't be read is never replaced, since it holds choices nobody has seen. When it is, when what is kept cannot be written back as itself, or
    /// the file would no longer read whole, nothing is written and this returns <see langword="false"/>.
    /// </para>
    /// <para>
    /// Owner-only on Unix. On Windows the file inherits the profile's ACL, which is the protection
    /// <c>audit.jsonl</c> and <c>recent.toml</c> already rely on and is stated rather than implied.
    /// A failure to write is swallowed and reported in the return value: losing a preference is not
    /// worth interrupting anybody.
    /// </para>
    /// </remarks>
    public static bool Save(string path, AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(settings);

        var writer = new TomlWriter(TomlLimits.Paths);

        if (Existing(path) is not { } existing)
        {
            return false;
        }

        foreach (var line in _header)
        {
            writer.Comment(line);
        }

        writer
            .BlankLine()
            .Table(SectionName)
            .Number(IdleTimeoutKey, settings.IdleTimeoutSeconds);

        if (settings.StayInTray is { } tray)
        {
            writer.Number(StayInTrayKey, tray ? 1 : 0);
        }

        if (settings.Vault is { } vault && CanRecord(vault))
        {
            writer.Text(VaultKey, RecentVaults.Portable(vault), _vaultComment);
        }

        if (settings.SendCrashReports is { } crashReports)
        {
            var kept = existing.Tables.FirstOrDefault(IsSettingsSection);

            if (!TryKeepAnswer(writer, kept, CrashReportsKey, value => IsYes(value) == crashReports))
            {
                writer.Number(CrashReportsKey, crashReports ? 1 : 0, "0 stops the app's crash reports to api.keypaste.com");
            }
        }

        if (settings.TermsAgreed is { } terms && writer.CanWrite(TermsKey, terms))
        {
            writer.Text(TermsKey, terms, "the terms of use agreed to");
        }

        if (!TryKeep(writer, existing, settings))
        {
            return false;
        }

        var bytes = Encoding.UTF8.GetBytes(writer.ToString());

        if (!Toml.TryDecode(bytes, TomlLimits.Paths, out var text, out _) || !Toml.TryParse(text, TomlLimits.Paths, out _, out _))
        {
            return false;
        }

        try
        {
            HomeFiles.Replace(path, bytes);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The sections the file at <paramref name="path"/> holds, or null when it is there and does not read whole.</summary>
    private static TomlDocument? Existing(string path)
    {
        try
        {
            return Toml.TryDecode(File.ReadAllBytes(path), TomlLimits.Paths, out var text, out _)
                && Toml.TryParse(text, TomlLimits.Paths, out var document, out _)
                    ? document
                    : null;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return TomlDocument.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Writes back what <paramref name="existing"/> holds beyond the preferences: the other keys of its first <c>[[settings]]</c>, then every other section.</summary>
    /// <returns><see langword="false"/> when something kept cannot be written so that it reads back as itself.</returns>
    private static bool TryKeep(TomlWriter writer, TomlDocument existing, AppSettings settings)
    {
        var layout = settings.Window;
        var section = existing.Tables.FirstOrDefault(IsSettingsSection);

        // With no layout to write, a [[window]] whose bounds did not read stays as a hand edit left it, among the other sections.
        var generator = settings.Generator is null ? null : existing.Tables.FirstOrDefault(IsGeneratorSection);
        var window = layout is null ? null : existing.Tables.FirstOrDefault(IsWindowSection);
        var log = existing.Tables.FirstOrDefault(IsLogSection);
        var recommendations = existing.Tables.FirstOrDefault(IsRecommendationsSection);
        var appearance = existing.Tables.FirstOrDefault(IsAppearanceSection);
        var shortcut = existing.Tables.FirstOrDefault(IsShortcutSection);
        var updates = existing.Tables.FirstOrDefault(IsUpdatesSection);
        var tray = existing.Tables.FirstOrDefault(IsTraySection);
        var screen = existing.Tables.FirstOrDefault(IsScreenSection);
        var cards = existing.Tables.FirstOrDefault(IsCardsSection);
        var requests = existing.Tables.FirstOrDefault(IsRequestsSection);
        var internet = existing.Tables.FirstOrDefault(IsInternetSection);
        var protection = existing.Tables.FirstOrDefault(IsProtectionSection);
        var searches = existing.Tables.FirstOrDefault(IsRetiredSearchSection);

        try
        {
            if (section is not null && !TryWrite(writer, section.Pairs.Where(pair => !_knownKeys.Contains(pair.Key, StringComparer.Ordinal))))
            {
                return false;
            }

            if (settings.Generator is { } options)
            {
                options.Write(writer);
                if (generator is not null && !TryWrite(writer, generator.Pairs.Where(pair => !GeneratorOptions.Known(pair.Key))))
                {
                    return false;
                }
            }

            if (layout is not null)
            {
                Write(writer, layout);

                if (window is not null && !TryWrite(writer, window.Pairs.Where(pair => !_knownWindowKeys.Contains(pair.Key, StringComparer.Ordinal))))
                {
                    return false;
                }
            }

            if (log is not null || settings.KeepLogDays != AuditRetention.DefaultDays)
            {
                writer.BlankLine().Table(LogSectionName).Number(LogKeepDaysKey, settings.KeepLogDays, "how many days the agent log keeps its lines, at least 30; 0 keeps them forever");

                if (log is not null && !TryWrite(writer, log.Pairs.Where(pair => !string.Equals(pair.Key, LogKeepDaysKey, StringComparison.Ordinal))))
                {
                    return false;
                }
            }

            if (recommendations is not null || settings.ExpiryReminderDays != DefaultExpiryReminderDays || settings.CertificateWarningDays != DefaultCertificateWarningDays)
            {
                writer.BlankLine().Table(RecommendationsSectionName)
                    .Number(ExpiryReminderDaysKey, settings.ExpiryReminderDays, "how many days before an item expires Recommendations lists it; 0 never does")
                    .Number(CertificateWarningDaysKey, settings.CertificateWarningDays, "how many days before a certificate expires its row warns; 0 never does");

                if (recommendations is not null && !TryWrite(writer, recommendations.Pairs.Where(pair => pair.Key is not (ExpiryReminderDaysKey or CertificateWarningDaysKey))))
                {
                    return false;
                }
            }

            if (appearance is not null || settings.ReduceTransparency)
            {
                writer.BlankLine().Table(AppearanceSectionName).Number(ReduceTransparencyKey, settings.ReduceTransparency ? 1 : 0, "1 draws the app's window on a plain ground, nothing showing through");

                if (appearance is not null && !TryWrite(writer, appearance.Pairs.Where(pair => !string.Equals(pair.Key, ReduceTransparencyKey, StringComparison.Ordinal))))
                {
                    return false;
                }
            }

            if (shortcut is not null || settings.SearchShortcut is not null)
            {
                writer.BlankLine().Table(ShortcutSectionName);

                if (settings.SearchShortcut is { } search && writer.CanWrite(SearchShortcutKey, search, _searchShortcutComment))
                {
                    writer.Text(SearchShortcutKey, search, _searchShortcutComment);
                }

                if (shortcut is not null && !TryWrite(writer, shortcut.Pairs.Where(pair => !string.Equals(pair.Key, SearchShortcutKey, StringComparison.Ordinal) && !string.Equals(pair.Key, RetiredSearchOpensKey, StringComparison.Ordinal))))
                {
                    return false;
                }
            }

            if (updates is not null || !settings.CheckForUpdates || settings.InstallUpdatesAutomatically || settings.UpdateFound is not null || settings.UpdateInstalled is not null)
            {
                writer.BlankLine().Table(UpdatesSectionName).Number(CheckForUpdatesKey, settings.CheckForUpdates ? 1 : 0, "0 stops the desktop app asking dl.keypaste.com for a new version");
                writer.Number(InstallUpdatesKey, settings.InstallUpdatesAutomatically ? 1 : 0, "1 lets the desktop app install an update at a quit without Update now");

                if (settings.UpdateFound is { } found && writer.CanWrite(UpdateFoundKey, found.Version))
                {
                    writer.Text(UpdateFoundKey, found.Version, "the release this computer last found offered")
                        .Text(UpdateFoundAtKey, found.At.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture), "when it first found it");
                }

                if (settings.UpdateInstalled is { } installed && writer.CanWrite(UpdateInstalledKey, installed))
                {
                    writer.Text(UpdateInstalledKey, installed, "the version an update installed, until keypaste says so once");
                }

                if (updates is not null && !TryWrite(writer, updates.Pairs.Where(pair => !_updatesKeys.Contains(pair.Key))))
                {
                    return false;
                }
            }

            var trayKept = tray?.Pairs.Where(pair => pair.Key is not (Upgrades.AppSettingsUpgrade.MinimizeKey or CloseAskedKey)).ToList() ?? [];

            if (trayKept.Count > 0 || settings.CloseAsked)
            {
                writer.BlankLine().Table(TraySectionName);

                if (settings.CloseAsked)
                {
                    writer.Number(CloseAskedKey, 1, "1 once the desktop app asked what closing its window does");
                }

                if (!TryWrite(writer, trayKept))
                {
                    return false;
                }
            }

            if (screen is not null || settings.HideFromCapture)
            {
                writer.BlankLine().Table(ScreenSectionName).Number(HideFromCaptureKey, settings.HideFromCapture ? 1 : 0, "1 asks Windows to hide the desktop app from supported capture tools");

                if (screen is not null && !TryWrite(writer, screen.Pairs.Where(pair => !string.Equals(pair.Key, HideFromCaptureKey, StringComparison.Ordinal))))
                {
                    return false;
                }
            }

            if (internet is not null || settings.OfflineMode)
            {
                writer.BlankLine().Table(InternetSectionName);

                if (!TryKeepAnswer(writer, internet, OfflineModeKey, value => IsOffline(value) == settings.OfflineMode))
                {
                    writer.Number(OfflineModeKey, settings.OfflineMode ? 1 : 0, "1 is Offline mode: keypaste sends nothing over the internet");
                }

                if (internet is not null && !TryWrite(writer, internet.Pairs.Where(pair => !string.Equals(pair.Key, OfflineModeKey, StringComparison.Ordinal))))
                {
                    return false;
                }
            }

            if (cards is not null || !settings.KeepTyping)
            {
                writer.BlankLine().Table(CardsSectionName).Number(KeepTypingKey, settings.KeepTyping ? 1 : 0, "0 lets a request's card take the keyboard as it appears");

                if (cards is not null && !TryWrite(writer, cards.Pairs.Where(pair => pair.Key is not KeepTypingKey)))
                {
                    return false;
                }
            }

            if (requests is not null || settings.Requests != ApprovalLimits.Default)
            {
                Write(writer, settings.Requests);

                if (requests is not null && !TryWrite(writer, requests.Pairs.Where(pair => !_requestsKeys.Contains(pair.Key, StringComparer.Ordinal))))
                {
                    return false;
                }
            }

            if (protection is not null || !settings.LockOnSleep || !settings.LockWithScreen
                || settings.ClearCopiedSeconds != DefaultClearCopiedSeconds || settings.HideRevealedSeconds != DefaultHideRevealedSeconds)
            {
                writer.BlankLine().Table(ProtectionSectionName)
                    .Number(LockOnSleepKey, settings.LockOnSleep ? 1 : 0, "0 leaves the vaults unlocked when the computer sleeps")
                    .Number(LockWithScreenKey, settings.LockWithScreen ? 1 : 0, "0 leaves the vaults unlocked when the screen locks")
                    .Number(ClearCopiedKey, settings.ClearCopiedSeconds, "how long the desktop app leaves a copied value on the clipboard, 5 to 60")
                    .Number(HideRevealedKey, settings.HideRevealedSeconds, "how long the desktop app leaves a revealed value shown, 5 to 300");

                if (protection is not null && !TryWrite(writer, protection.Pairs.Where(pair => pair.Key is not (LockOnSleepKey or LockWithScreenKey or ClearCopiedKey or HideRevealedKey))))
                {
                    return false;
                }
            }

            foreach (var vault in settings.AccountVaults.Where(CanRecord))
            {
                writer.BlankLine().Table(AccountVaultSectionName).Text(AccountVaultPathKey, RecentVaults.Portable(vault), _accountVaultComment);
            }

            List<TomlPair> keptAnswers = [.. existing.Tables.Where(IsQuickUnlockSection).SelectMany(table => table.Pairs)
                .Where(pair => pair.Key is not (QuickUnlockOnKey or QuickUnlockOffKey)).DistinctBy(pair => pair.Key, StringComparer.Ordinal)];

            if (settings.QuickUnlock.Count > 0 || keptAnswers.Count > 0)
            {
                writer.BlankLine().Table(QuickUnlockSectionName);
                WriteQuickUnlock(writer, QuickUnlockOnKey, settings.QuickUnlock.Where(choice => choice.On), _quickUnlockOnComment);
                WriteQuickUnlock(writer, QuickUnlockOffKey, settings.QuickUnlock.Where(choice => !choice.On), _quickUnlockOffComment);

                if (!TryWrite(writer, keptAnswers))
                {
                    return false;
                }
            }

            foreach (var kind in settings.HiddenSuggestions.Except(HiddenSuggestionsIn(existing), StringComparer.Ordinal).Where(kind => writer.CanWrite(HiddenSuggestionKindKey, kind, _hiddenSuggestionComment)))
            {
                writer.BlankLine().Table(HiddenSuggestionSectionName).Text(HiddenSuggestionKindKey, kind, _hiddenSuggestionComment);
            }

            foreach (var table in existing.Tables.Where(other => !ReferenceEquals(other, section) && !ReferenceEquals(other, generator) && !ReferenceEquals(other, window) && !ReferenceEquals(other, log) && !ReferenceEquals(other, recommendations) && !ReferenceEquals(other, appearance) && !ReferenceEquals(other, shortcut) && !ReferenceEquals(other, updates) && !ReferenceEquals(other, tray) && !ReferenceEquals(other, screen) && !ReferenceEquals(other, internet) && !ReferenceEquals(other, protection) && !ReferenceEquals(other, searches) && !ReferenceEquals(other, cards) && !ReferenceEquals(other, requests) && !IsAccountVaultSection(other) && !IsRetiredKindsUsedSection(other) && !IsQuickUnlockSection(other)))
            {
                var kept = table.Pairs.Where(pair => !IsRetiredNotice(table, pair)).ToList();

                if (kept.Count == 0 && table.Pairs.Count > 0)
                {
                    continue;
                }

                writer.BlankLine().Table(table.Name);

                if (!TryWrite(writer, kept))
                {
                    return false;
                }
            }
        }
        catch (ArgumentException)
        {
            return false;
        }

        return true;
    }

    private static void Write(TomlWriter writer, ApprovalLimits requests)
    {
        writer.BlankLine().Table(RequestsSectionName)
            .Number(CardShownKey, (int)requests.Window.TotalSeconds, "how long a request's card is shown: 15, 30, 45 or 55")
            .Number(RequestKeptKey, (int)requests.KeptFor.TotalMinutes, "how long a request waits: 15, 30, 60 or 240");

        if (requests.DenialCooldown == ApprovalLimits.UntilLocked)
        {
            writer.Text(DenialCooldownKey, UntilLockedText, _denialCooldownComment);
        }
        else
        {
            writer.Number(DenialCooldownKey, (int)requests.DenialCooldown.TotalMinutes, _denialCooldownComment);
        }

        writer.Number(QuietAfterDenialsKey, CountOf(requests.QuietAfterDenials), "denials before the same request shows no card: 1, 2, 3 or 5, or 0 for never")
            .Number(QuietAfterCardsKey, CountOf(requests.QuietAfterCards), "cards denied or left in 10 minutes before an agent's next show none: 3, 5 or 10, or 0 for never")
            .Number(MostWaitingKey, requests.MostWaiting, "how many requests may wait: 3, 6 or 12");

        static int CountOf(int count) => count == ApprovalLimits.Never ? 0 : count;
    }

    private static void Write(TomlWriter writer, WindowLayout layout)
    {
        writer
            .BlankLine()
            .Table(WindowSectionName)
            .Text(WindowBoundsKey, layout.BoundsText, "left, top, width, height, at the window's own size")
            .Text(WindowStateKey, layout.ModeText);

        writer.Number(WindowSidebarHiddenKey, layout.SidebarHidden ? 1 : 0);

        if (layout.ZoomPercent != WindowLayout.ActualSizePercent)
        {
            writer.Text(WindowZoomKey, layout.ZoomText, "how large the interface is drawn, from 100% to 200%");
        }

        if (layout.TableSorts is { } sorts)
        {
            writer.Text(WindowTableSortsKey, sorts, "the column each sorted table runs by");
        }
    }

    /// <summary>Writes a value this version doesn't know back as it was, while the setting still means what that value reads as here.</summary>
    /// <returns><see langword="false"/> when there is none to keep, or the person has chosen otherwise since.</returns>
    private static bool TryKeepAnswer(TomlWriter writer, TomlTable? table, string key, Func<TomlValue, bool> meansTheSame) =>
        table is not null && table.TryGet(key, out var pair)
        && !(pair.Value.Kind == TomlValueKind.Number && pair.Value.Number is 0 or 1)
        && meansTheSame(pair.Value) && TryWrite(writer, [pair]);

    private static bool IsYes(TomlValue value) => value.Kind == TomlValueKind.Number && value.Number == 1;

    // A value a later version wrote is not known to allow sending, so only a 0 is off.
    private static bool IsOffline(TomlValue value) => value.Kind != TomlValueKind.Number || value.Number != 0;

    private static bool TryWrite(TomlWriter writer, IEnumerable<TomlPair> pairs)
    {
        foreach (var pair in pairs)
        {
            switch (pair.Value.Kind)
            {
                case TomlValueKind.Text when writer.CanWrite(pair.Key, pair.Value.Text):
                    writer.Text(pair.Key, pair.Value.Text);
                    break;
                case TomlValueKind.Number:
                    writer.Number(pair.Key, pair.Value.Number);
                    break;
                case TomlValueKind.Array when writer.CanWriteStrings(pair.Key, pair.Value.Items):
                    writer.Strings(pair.Key, pair.Value.Items);
                    break;
                default:
                    return false;
            }
        }

        return true;
    }

    /// <summary>Whether <paramref name="vaultPath"/> can be written as <see cref="Vault"/> and read back as itself.</summary>
    /// <remarks>A path holding a quote, a control character or, on Unix, a backslash cannot; nor can one longer than the file's strings.</remarks>
    internal static bool CanRecord(string vaultPath) =>
        new TomlWriter(TomlLimits.Paths).CanWrite(VaultKey, RecentVaults.Portable(vaultPath), _vaultComment);

    private static bool IsSettingsSection(TomlTable table) => string.Equals(table.Name, SectionName, StringComparison.Ordinal);

    private static bool IsGeneratorSection(TomlTable table) => string.Equals(table.Name, GeneratorOptions.Section, StringComparison.Ordinal);

    private static bool IsWindowSection(TomlTable table) => string.Equals(table.Name, WindowSectionName, StringComparison.Ordinal);


    private static bool IsLogSection(TomlTable table) => string.Equals(table.Name, LogSectionName, StringComparison.Ordinal);

    private static bool IsRecommendationsSection(TomlTable table) => string.Equals(table.Name, RecommendationsSectionName, StringComparison.Ordinal);

    private static bool IsAppearanceSection(TomlTable table) => string.Equals(table.Name, AppearanceSectionName, StringComparison.Ordinal);

    private static readonly HashSet<string> _updatesKeys = new(StringComparer.Ordinal) { CheckForUpdatesKey, InstallUpdatesKey, UpdateFoundKey, UpdateFoundAtKey, UpdateInstalledKey };

    private static AppSettings ReadUpdates(TomlTable updates, AppSettings settings)
    {
        if (updates.TryGet(InstallUpdatesKey, out var install) && install.Value.Kind == TomlValueKind.Number)
        {
            settings = settings with { InstallUpdatesAutomatically = install.Value.Number != 0 };
        }

        if (updates.TryGet(UpdateFoundKey, out var found) && found.Value.Kind == TomlValueKind.Text
            && updates.TryGet(UpdateFoundAtKey, out var at) && at.Value.Kind == TomlValueKind.Text
            && DateTimeOffset.TryParseExact(at.Value.Text, "yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var when))
        {
            settings = settings with { UpdateFound = new FoundRelease(found.Value.Text, when) };
        }

        if (updates.TryGet(UpdateInstalledKey, out var installed) && installed.Value.Kind == TomlValueKind.Text)
        {
            settings = settings with { UpdateInstalled = installed.Value.Text };
        }

        return settings;
    }

    private static bool IsUpdatesSection(TomlTable table) => string.Equals(table.Name, UpdatesSectionName, StringComparison.Ordinal);

    private static bool IsTraySection(TomlTable table) => string.Equals(table.Name, TraySectionName, StringComparison.Ordinal);

    private static bool IsInternetSection(TomlTable table) => string.Equals(table.Name, InternetSectionName, StringComparison.Ordinal);

    private static bool IsProtectionSection(TomlTable table) => string.Equals(table.Name, ProtectionSectionName, StringComparison.Ordinal);

    private static int? NumberOf(TomlTable table, string key) =>
        table.TryGet(key, out var pair) && pair.Value.Kind == TomlValueKind.Number ? pair.Value.Number : null;

    private static bool IsRequestsSection(TomlTable table) => string.Equals(table.Name, RequestsSectionName, StringComparison.Ordinal);

    // Each missing or unreadable value is read as one that is no choice, which the limits turn into their default.
    private static ApprovalLimits RequestsIn(TomlTable table)
    {
        const int none = -1;

        return new ApprovalLimits
        {
            Window = TimeSpan.FromSeconds(NumberOf(table, CardShownKey) ?? none),
            KeptFor = TimeSpan.FromMinutes(NumberOf(table, RequestKeptKey) ?? none),
            DenialCooldown = TextOf(table, DenialCooldownKey) == UntilLockedText ? ApprovalLimits.UntilLocked : TimeSpan.FromMinutes(NumberOf(table, DenialCooldownKey) ?? none),
            QuietAfterDenials = CountIn(QuietAfterDenialsKey),
            QuietAfterCards = CountIn(QuietAfterCardsKey),
            MostWaiting = NumberOf(table, MostWaitingKey) ?? none,
        };

        int CountIn(string key) => NumberOf(table, key) switch
        {
            0 => ApprovalLimits.Never,
            { } count and not ApprovalLimits.Never => count,
            _ => none,
        };
    }

    private static bool IsCardsSection(TomlTable table) => string.Equals(table.Name, CardsSectionName, StringComparison.Ordinal);

    private static bool IsScreenSection(TomlTable table) => string.Equals(table.Name, ScreenSectionName, StringComparison.Ordinal);

    private static bool IsRetiredSearchSection(TomlTable table) => string.Equals(table.Name, RetiredSearchSectionName, StringComparison.Ordinal);

    private static bool IsRetiredNotice(TomlTable table, TomlPair pair) =>
        string.Equals(table.Name, Upgrades.AppSettingsUpgrade.AgentsSectionName, StringComparison.Ordinal) && string.Equals(pair.Key, Upgrades.AppSettingsUpgrade.LastsNoticeKey, StringComparison.Ordinal);

    private static bool IsShortcutSection(TomlTable table) => string.Equals(table.Name, ShortcutSectionName, StringComparison.Ordinal);

    private static bool IsAccountVaultSection(TomlTable table) => string.Equals(table.Name, AccountVaultSectionName, StringComparison.Ordinal);

    private static List<string> QuickUnlockKeysIn(TomlDocument document, string list) =>
        [.. document.Tables.Where(IsQuickUnlockSection)
            .SelectMany(table => (TextOf(table, list) ?? string.Empty).Split(' '))
            .Where(VaultKeys.IsValid)
            .Distinct(StringComparer.Ordinal)];

    private static void WriteQuickUnlock(TomlWriter writer, string list, IEnumerable<QuickUnlockChoice> choices, string comment)
    {
        if (string.Join(' ', choices.Select(choice => choice.Key)) is { Length: > 0 } keys)
        {
            writer.Text(list, keys, comment);
        }
    }

    private static bool IsQuickUnlockSection(TomlTable table) => string.Equals(table.Name, QuickUnlockSectionName, StringComparison.Ordinal);

    private static List<string> HiddenSuggestionsIn(TomlDocument document) =>
    [
        .. document.Tables.Where(table => string.Equals(table.Name, HiddenSuggestionSectionName, StringComparison.Ordinal))
            .Select(table => TextOf(table, HiddenSuggestionKindKey))
            .OfType<string>()
            .Distinct(StringComparer.Ordinal),
    ];

    private static bool IsRetiredKindsUsedSection(TomlTable table) => string.Equals(table.Name, Upgrades.AppSettingsUpgrade.KindsUsedSectionName, StringComparison.Ordinal);

    private static string? TextOf(TomlTable table, string key) =>
        table.TryGet(key, out var pair) && pair.Value.Kind == TomlValueKind.Text ? pair.Value.Text : null;

    private static WindowLayout? ReadWindow(TomlTable table) =>
        table.TryGet(WindowBoundsKey, out var bounds) && bounds.Value.Kind == TomlValueKind.Text
            ? WindowLayout.Read(
                bounds.Value.Text,
                table.TryGet(WindowStateKey, out var state) && state.Value.Kind == TomlValueKind.Text ? state.Value.Text : null,
                table.TryGet(WindowSidebarHiddenKey, out var hidden) && hidden.Value.Kind == TomlValueKind.Number && hidden.Value.Number != 0,
                ZoomText(table),
                Upgrades.AppSettingsUpgrade.TableSorts(TextOf(table, WindowTableSortsKey)))
            : null;

    // Written as a string, as the bounds are, so a hand edit such as "-50" stays this key's own problem: the file's reader refuses a bare negative number, and with it the whole file.
    private static string? ZoomText(TomlTable table)
    {
        if (!table.TryGet(WindowZoomKey, out var zoom))
        {
            return null;
        }

        return zoom.Value.Kind switch
        {
            TomlValueKind.Text => zoom.Value.Text,
            TomlValueKind.Number => zoom.Value.Number.ToString(CultureInfo.InvariantCulture),
            _ => null,
        };
    }

    private static AppSettings Read(TomlTable table) => new()
    {
        IdleTimeoutSeconds =
            table.TryGet(IdleTimeoutKey, out var idle) && idle.Value.Kind == TomlValueKind.Number
                ? idle.Value.Number
                : Default.IdleTimeoutSeconds,
        StayInTray =
            table.TryGet(StayInTrayKey, out var tray) && tray.Value.Kind == TomlValueKind.Number
                ? tray.Value.Number != 0
                : Default.StayInTray,
        Vault = table.TryGet(VaultKey, out var vault) && vault.Value.Kind == TomlValueKind.Text
            ? ChosenVault.FullPath(vault.Value.Text)
            : null,
        SendCrashReports = table.TryGet(CrashReportsKey, out var crashReports)
            ? IsYes(crashReports.Value)
            : table.TryGet(EarlierCrashReportsKey, out var earlier) && !IsYes(earlier.Value)
                ? false
                : null,
        TermsAgreed = table.TryGet(TermsKey, out var terms) && terms.Value.Kind == TomlValueKind.Text ? terms.Value.Text : null,
    };
}

/// <summary>The answers <c>app.toml</c> itself holds on what keypaste sends over the internet by itself, each null where it says nothing and the default stands.</summary>
/// <param name="SendCrashReports">Whether crash reports are sent.</param>
/// <param name="CheckForUpdates">Whether updates are looked for by themselves.</param>
/// <param name="OfflineMode">Whether Offline mode is on.</param>
public readonly record struct SendingAnswers(bool? SendCrashReports, bool? CheckForUpdates, bool? OfflineMode);

/// <summary>A release a check found offered, and when this computer first found it.</summary>
/// <param name="Version">The release's version, as the feed named it.</param>
/// <param name="At">When a check on this computer first found it offered.</param>
public sealed record FoundRelease(string Version, DateTimeOffset At);
