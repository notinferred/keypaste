using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Settings;
using Keypaste.Infrastructure;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// What the settings file promises: it round-trips, and every way of failing to read it leaves a
/// timeout that still locks.
/// </summary>
[Trait("Level", "Integration")]
public sealed class AppSettingsTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "keypaste-settings-tests", Guid.NewGuid().ToString("n"));

    private string SettingsFile => Path.Combine(_directory, "app.toml");

    public AppSettingsTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void Generator_options_keep_sets_without_pasted_sequences_or_duplicates()
    {
        const string pasted = "zZ11!a_#zA¶";
        const string punctuation = "~!~#!";
        var initial = SecretRecipe.For(PasswordRecipe.Default with
        {
            Length = 48,
            SymbolSet = punctuation,
            Excluded = pasted,
            MinimumDigits = 2,
            MinimumSymbols = 1,
        });
        var words = SecretRecipe.For(PassphraseRecipe.Default with { WordCount = 9, Separator = '·', Capitalize = true, AddNumber = true });
        var choices = GeneratorOptions.Default.WithRecipe(initial).WithRecipe(words);
        Assert.True(AppSettings.Save(SettingsFile, AppSettings.Default with { Generator = choices }));
        var body = File.ReadAllText(SettingsFile);
        Assert.DoesNotContain(pasted, body, StringComparison.Ordinal);
        Assert.DoesNotContain(punctuation, body, StringComparison.Ordinal);
        Assert.DoesNotContain("!#1AZ_az", body, StringComparison.Ordinal);

        Assert.Equal(ChooseOutcome.Chosen, ChosenVault.Choose(_directory, Path.Combine(_directory, "one.kdbx"), onlyIfNone: true));
        var read = Assert.IsType<GeneratorOptions>(AppSettings.Load(SettingsFile).Generator);
        Assert.Equal(choices, read);
        Assert.True(read.UseWords);
        Assert.Equal(words.Words, read.Passphrase);
        Assert.Equal("!#~", read.Password.SymbolSet);
        Assert.Equal("!#1AZ_az", read.Password.Excluded);
        Assert.Equal(initial.Characters.Characters().Order(), read.Password.Characters().Order());
        Assert.Equal(48, read.Password.Length);
        Assert.Equal(2, read.Password.MinimumDigits);
        Assert.Equal(1, read.Password.MinimumSymbols);
        Assert.Same(read, read.WithRecipe(SecretRecipe.For(PasswordRecipe.Default with { Length = 0 })));
    }

    [Theory]
    [InlineData("length = 48", "length = 0")]
    [InlineData("uppercase", "unknown")]
    [InlineData("words = 6", "words = 0")]
    [InlineData("separator = 46", "separator = 999999")]
    [InlineData("minimum_digits = 0", "minimum_digits = 49")]
    [InlineData("minimum_symbols = 0", "minimum_symbols = 2147483647")]
    [InlineData("separator = 46", "separator = 55296")]
    [InlineData("length = 48", "length = 48\nleave_out = \"FFFFFFFFFFFFFFFFFFFFFFFF\"")]
    [InlineData("length = 48", "length = 48\nsymbols = \"not a set\"")]
    public void Broken_generator_preferences_leave_the_rest_of_the_file_intact(string before, string after)
    {
        var choices = GeneratorOptions.Default.WithRecipe(SecretRecipe.For(PasswordRecipe.Default with { Length = 48 }));
        Assert.True(AppSettings.Save(SettingsFile, AppSettings.Default with { IdleTimeoutSeconds = 600, Generator = choices }));
        var file = File.ReadAllText(SettingsFile);
        file = file.Replace(before, after, StringComparison.Ordinal);
        File.WriteAllText(SettingsFile, file);
        Assert.True(AppSettings.TryLoad(SettingsFile, out var read));
        Assert.Null(read.Generator);
        Assert.Equal(600, read.IdleTimeoutSeconds);
        Assert.Equal(file, File.ReadAllText(SettingsFile));
    }

    /// <summary>The local account holds each vault opened once, in order, beside the chosen vault and every preference, which it leaves as they were.</summary>
    [Fact]
    public void The_local_account_holds_each_vault_opened_and_keeps_the_rest_of_the_file()
    {
        var personal = Path.Combine(_directory, "Personal.kdbx");
        var acme = Path.Combine(_directory, "Acme.kdbx");
        Assert.Equal(ChooseOutcome.Chosen, ChosenVault.Choose(_directory, personal, onlyIfNone: true));
        Assert.True(AppSettings.Save(SettingsFile, AppSettings.Load(SettingsFile) with { IdleTimeoutSeconds = 600 }));

        Assert.True(LocalAccount.Hold(_directory, personal));
        Assert.True(LocalAccount.Hold(_directory, acme));
        Assert.True(LocalAccount.Hold(_directory, personal));

        Assert.Equal([personal, acme], LocalAccount.Vaults(_directory));
        Assert.Equal((personal, 600), (ChosenVault.Read(_directory), AppSettings.Load(SettingsFile).IdleTimeoutSeconds));

        Assert.True(LocalAccount.Release(_directory, personal));
        Assert.Equal([acme], LocalAccount.Vaults(_directory));
        Assert.Equal(personal, ChosenVault.Read(_directory));
    }

    [Fact]
    public void An_absent_file_reads_as_the_defaults()
    {
        var settings = AppSettings.Load(SettingsFile);

        Assert.Equal(AppSettings.Default, settings);
        Assert.Equal(1800, settings.IdleTimeoutSeconds);
    }

    [Fact]
    public void Keep_typing_is_on_until_a_0_turns_it_off_and_keeps_what_else_its_section_holds()
    {
        File.WriteAllText(SettingsFile, "[[settings]]\nidle_timeout_seconds = 900\n");
        Assert.True(AppSettings.Load(SettingsFile).KeepTyping);

        File.WriteAllText(SettingsFile, "[[cards]]\nkeep_typing = 0\nlater = 1\n");
        Assert.False(AppSettings.Load(SettingsFile).KeepTyping);
        Assert.True(AppSettings.Save(SettingsFile, AppSettings.Load(SettingsFile) with { KeepTyping = true }));

        Assert.True(AppSettings.Load(SettingsFile).KeepTyping);
        Assert.Contains("later = 1", File.ReadAllText(SettingsFile), StringComparison.Ordinal);
    }

    [Fact]
    public void It_round_trips()
    {
        var written = AppSettings.Default with
        {
            IdleTimeoutSeconds = 900,
            LockOnSleep = false,
        };

        Assert.True(AppSettings.Save(SettingsFile, written));
        Assert.Equal(written, AppSettings.Load(SettingsFile));
    }

    [Fact]
    public void An_earlier_apps_theme_is_read_past_and_dropped_at_the_next_save()
    {
        File.WriteAllText(SettingsFile, "[[settings]]\nidle_timeout_seconds = 900\ntheme = \"light\"\n");

        Assert.True(AppSettings.Save(SettingsFile, AppSettings.Load(SettingsFile)));

        Assert.Equal(900, AppSettings.Load(SettingsFile).IdleTimeoutSeconds);
        Assert.DoesNotContain("theme", File.ReadAllText(SettingsFile), StringComparison.Ordinal);
    }

    [Fact]
    public void The_kinds_an_earlier_app_kept_for_New_are_dropped_at_the_next_save()
    {
        File.WriteAllText(SettingsFile, "[[settings]]\nidle_timeout_seconds = 900\n\n[[new_item]]\nvault = \"/v/Personal.kdbx\"\nkinds = [\"Wifi\"]\n\n[[new_item]]\nvault = \"/v/Acme.kdbx\"\nkinds = [\"Server\"]\n\n[[later]]\nkept = 1\n");

        Assert.True(AppSettings.Save(SettingsFile, AppSettings.Load(SettingsFile)));

        var text = File.ReadAllText(SettingsFile);
        Assert.Equal(900, AppSettings.Load(SettingsFile).IdleTimeoutSeconds);
        Assert.DoesNotContain("new_item", text, StringComparison.Ordinal);
        Assert.DoesNotContain("kdbx", text, StringComparison.Ordinal);
        Assert.Contains("[[later]]", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_flag_round_trips_as_a_number(bool locked)
    {
        AppSettings.Save(SettingsFile, AppSettings.Default with { StayInTray = locked });

        var text = File.ReadAllText(SettingsFile);

        Assert.Contains($"stay_in_tray = {(locked ? 1 : 0)}", text, StringComparison.Ordinal);
        Assert.Equal(locked, AppSettings.Load(SettingsFile).StayInTray);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_tray_choice_round_trips_and_is_absent_until_made(bool stays)
    {
        AppSettings.Save(SettingsFile, AppSettings.Default);

        Assert.DoesNotContain("stay_in_tray", File.ReadAllText(SettingsFile), StringComparison.Ordinal);
        Assert.Null(AppSettings.Load(SettingsFile).StayInTray);

        AppSettings.Save(SettingsFile, AppSettings.Default with { StayInTray = stays });

        Assert.Contains($"stay_in_tray = {(stays ? 1 : 0)}", File.ReadAllText(SettingsFile), StringComparison.Ordinal);
        Assert.Equal(stays, AppSettings.Load(SettingsFile).StayInTray);
    }

    /// <summary>An app.toml from a keypaste that minimized into the tray reads whole, and its next save drops that choice and keeps the rest.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("close_asked = 1\n")]
    [InlineData("note = \"kept\"\n")]
    public void An_earlier_files_choice_to_minimize_into_the_tray_is_read_past_and_dropped_on_the_next_save(string beside)
    {
        File.WriteAllText(SettingsFile, "[[settings]]\nidle_timeout_seconds = 900\nstay_in_tray = 1\n\n[[tray]]\nminimize = 1\n" + beside);

        Assert.True(AppSettings.TryLoad(SettingsFile, out var settings));
        Assert.Equal(900, settings.IdleTimeoutSeconds);
        Assert.True(settings.StayInTray);
        Assert.Equal(beside.StartsWith("close_asked", StringComparison.Ordinal), settings.CloseAsked);

        Assert.True(AppSettings.Save(SettingsFile, settings));
        var text = File.ReadAllText(SettingsFile);
        Assert.DoesNotContain("minimize = ", text, StringComparison.Ordinal);
        Assert.Equal(beside.Length > 0, text.Contains("[[tray]]", StringComparison.Ordinal));
        Assert.Contains(beside.Split(" = ")[0], text, StringComparison.Ordinal);
        Assert.Equal(settings, AppSettings.Load(SettingsFile));
    }

    [Fact]
    public void Hiding_from_screen_capture_is_off_until_chosen_and_kept_in_its_own_section()
    {
        AppSettings.Save(SettingsFile, AppSettings.Default);

        Assert.DoesNotContain("[[screen]]", File.ReadAllText(SettingsFile), StringComparison.Ordinal);
        Assert.False(AppSettings.Load(SettingsFile).HideFromCapture);

        AppSettings.Save(SettingsFile, AppSettings.Default with { HideFromCapture = true });

        Assert.Contains("[[screen]]\nhide_from_capture = 1", File.ReadAllText(SettingsFile).ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.True(AppSettings.Load(SettingsFile).HideFromCapture);

        AppSettings.Save(SettingsFile, AppSettings.Default with { HideFromCapture = false });

        Assert.False(AppSettings.Load(SettingsFile).HideFromCapture);
    }

    /// <summary>An app.toml from before the four existed says nothing of them, so it runs at the defaults: both locks on, 15 seconds, a minute.</summary>
    [Fact]
    public void An_earlier_files_vaults_lock_on_sleep_and_with_the_screen_and_its_copies_and_reveals_keep_their_times()
    {
        File.WriteAllText(SettingsFile, "[[settings]]\nidle_timeout_seconds = 900\nlock_when_minimized = 1\n");

        Assert.True(AppSettings.TryLoad(SettingsFile, out var settings));
        Assert.Equal((true, true, 15, 60), Protection(settings));

        Assert.True(AppSettings.Save(SettingsFile, settings));
        var text = File.ReadAllText(SettingsFile);
        Assert.DoesNotContain("[[protection]]", text, StringComparison.Ordinal);
        Assert.DoesNotContain("lock_when_minimized", text, StringComparison.Ordinal);
        Assert.Equal((true, true, 15, 60), Protection(AppSettings.Load(SettingsFile)));
    }

    [Fact]
    public void The_locks_and_times_round_trip_in_their_own_section_beside_a_key_a_later_version_wrote()
    {
        File.WriteAllText(SettingsFile, "[[protection]]\nlater = 7\n");

        Assert.True(AppSettings.Save(SettingsFile, AppSettings.Default with { LockOnSleep = false, LockWithScreen = false, ClearCopiedSeconds = 30, HideRevealedSeconds = 15 }));

        var text = File.ReadAllText(SettingsFile);
        Assert.Contains("lock_on_sleep = 0", text, StringComparison.Ordinal);
        Assert.Contains("lock_with_screen = 0", text, StringComparison.Ordinal);
        Assert.Contains("later = 7", text, StringComparison.Ordinal);
        Assert.Equal((false, false, 30, 15), Protection(AppSettings.Load(SettingsFile)));

        Assert.True(AppSettings.Save(SettingsFile, AppSettings.Load(SettingsFile) with { LockOnSleep = true, LockWithScreen = true }));
        Assert.Equal((true, true, 30, 15), Protection(AppSettings.Load(SettingsFile)));
    }

    /// <summary>No file turns a clear or a hide off, and only a 0 turns a lock off: anything keypaste can't read as an answer keeps the protection.</summary>
    [Theory]
    [InlineData("lock_on_sleep = \"0\"\nlock_with_screen = \"off\"", 15, 60)]
    [InlineData("clear_copied_seconds = 0\nhide_revealed_seconds = 0", 5, 5)]
    [InlineData("clear_copied_seconds = 86400\nhide_revealed_seconds = 86400", 60, 300)]
    [InlineData("clear_copied_seconds = \"never\"\nhide_revealed_seconds = \"never\"", 15, 60)]
    public void No_value_in_the_file_leaves_a_secret_out_for_good(string written, int clear, int hide)
    {
        File.WriteAllText(SettingsFile, "[[protection]]\n" + written + "\n");

        Assert.Equal((true, true, clear, hide), Protection(AppSettings.Load(SettingsFile)));
    }

    private static (bool Sleep, bool Screen, int Clear, int Hide) Protection(AppSettings settings) =>
        (settings.LockOnSleep, settings.LockWithScreen, settings.ClearCopiedSeconds, settings.HideRevealedSeconds);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_crash_report_switch_and_the_terms_agreed_round_trip_and_are_absent_until_made(bool send)
    {
        AppSettings.Save(SettingsFile, AppSettings.Default);

        Assert.DoesNotContain("crash_reports", File.ReadAllText(SettingsFile), StringComparison.Ordinal);
        Assert.Null(AppSettings.Load(SettingsFile).SendCrashReports);
        Assert.Null(AppSettings.Load(SettingsFile).TermsAgreed);

        AppSettings.Save(SettingsFile, AppSettings.Default with { SendCrashReports = send, TermsAgreed = "2026-10-28" });

        var text = File.ReadAllText(SettingsFile);
        Assert.Contains($"\nsend_crash_reports = {(send ? 1 : 0)}", text, StringComparison.Ordinal);
        Assert.Contains("terms = \"2026-10-28\"", text, StringComparison.Ordinal);
        Assert.Equal((send, "2026-10-28"), (AppSettings.Load(SettingsFile).SendCrashReports, AppSettings.Load(SettingsFile).TermsAgreed));
    }

    /// <summary>A later version may write more than on and off here: it never makes this one send, and saving another setting leaves it as it was.</summary>
    [Theory]
    [InlineData("internet", "offline_mode", "2")]
    [InlineData("internet", "offline_mode", "\"until 2027-01-01\"")]
    [InlineData("internet", "offline_mode", "[\"updates\", \"icons\"]")]
    [InlineData("settings", "send_crash_reports", "2")]
    [InlineData("settings", "send_crash_reports", "\"ask\"")]
    public void A_later_versions_answer_about_sending_reads_as_no_and_is_written_back_unchanged(string section, string key, string value)
    {
        File.WriteAllText(SettingsFile, $"[[{section}]]\n{key} = {value}\n");
        var read = AppSettings.Load(SettingsFile);
        Assert.Equal(section == "internet", read.OfflineMode);
        Assert.Equal(section == "internet" ? null : false, read.SendCrashReports);

        Assert.True(AppSettings.Save(SettingsFile, read with { IdleTimeoutSeconds = 900 }));
        Assert.Contains($"\n{key} = {value}\n", File.ReadAllText(SettingsFile), StringComparison.Ordinal);
        Assert.Equal(read with { IdleTimeoutSeconds = 900 }, AppSettings.Load(SettingsFile));

        // The person's own choice here replaces it.
        Assert.True(AppSettings.Save(SettingsFile, section == "internet" ? read with { OfflineMode = false } : read with { SendCrashReports = true }));
        Assert.Contains($"\n{key} = {(section == "internet" ? 0 : 1)}", File.ReadAllText(SettingsFile), StringComparison.Ordinal);
    }

    [Fact]
    public void Offline_mode_round_trips_in_a_section_of_its_own_absent_until_turned_on_and_keeps_what_a_later_version_wrote_there()
    {
        AppSettings.Save(SettingsFile, AppSettings.Default);
        Assert.DoesNotContain("internet", File.ReadAllText(SettingsFile), StringComparison.Ordinal);
        Assert.False(AppSettings.Load(SettingsFile).OfflineMode);

        File.WriteAllText(SettingsFile, "[[internet]]\noffline_mode = 0\nlater_key = 7\n");
        Assert.True(AppSettings.Save(SettingsFile, AppSettings.Load(SettingsFile) with { OfflineMode = true }));

        Assert.True(AppSettings.Load(SettingsFile).OfflineMode);
        Assert.Contains("\nlater_key = 7", File.ReadAllText(SettingsFile), StringComparison.Ordinal);

        Assert.True(AppSettings.Save(SettingsFile, AppSettings.Load(SettingsFile) with { OfflineMode = false }));
        Assert.False(AppSettings.Load(SettingsFile).OfflineMode);
        Assert.Single(File.ReadAllLines(SettingsFile), line => line == "[[internet]]");
    }

    [Fact]
    public void A_terms_linked_section_an_earlier_build_wrote_is_kept_as_any_unread_section_is()
    {
        File.WriteAllText(SettingsFile, "[[terms_linked]]\ncrash_choice = \"2026-10-28\"\nshare = \"2026-10-28\"\n");

        Assert.True(AppSettings.Save(SettingsFile, AppSettings.Default with { SendCrashReports = false, TermsAgreed = "2026-11-06" }));

        var text = File.ReadAllText(SettingsFile);
        Assert.Contains("[[terms_linked]]", text, StringComparison.Ordinal);
        Assert.Contains("share = \"2026-10-28\"", text, StringComparison.Ordinal);
        Assert.Equal((false, "2026-11-06"), (AppSettings.Load(SettingsFile).SendCrashReports, AppSettings.Load(SettingsFile).TermsAgreed));
    }

    [Fact]
    public void The_share_section_an_earlier_version_wrote_is_kept_as_it_was()
    {
        File.WriteAllText(SettingsFile, "[[share]]\nterms_line_shown = 1\n");

        Assert.True(AppSettings.Save(SettingsFile, AppSettings.Default with { IdleTimeoutSeconds = 900 }));

        Assert.True(Toml.TryParse(File.ReadAllText(SettingsFile), TomlLimits.Paths, out var document, out var error), error);
        Assert.True(Assert.Single(document.Tables, table => string.Equals(table.Name, "share", StringComparison.Ordinal)).TryGet("terms_line_shown", out _));
        Assert.Equal(900, AppSettings.Load(SettingsFile).IdleTimeoutSeconds);
    }

    /// <summary>
    /// Only 1 is a yes to crash reports: any other value is a no. The earlier key's 1
    /// came with agreeing to the terms, so it is no answer, while its other numbers stay a no.
    /// </summary>
    [Theory]
    [InlineData("send_crash_reports = 1", true)]
    [InlineData("send_crash_reports = 0", false)]
    [InlineData("send_crash_reports = 2", false)]
    [InlineData("send_crash_reports = \"no\"", false)]
    [InlineData("crash_reports = 1", null)]
    [InlineData("crash_reports = 0", false)]
    [InlineData("crash_reports = \"off\"", false)]
    [InlineData("crash_reports = [\"off\"]", false)]
    [InlineData("crash_reports = 1\nsend_crash_reports = 1", true)]
    public void Only_a_one_is_a_yes_to_crash_reports(string line, bool? send)
    {
        File.WriteAllText(SettingsFile, $"[[settings]]\n{line}\n");

        Assert.Equal(send, AppSettings.Load(SettingsFile).SendCrashReports);
    }

    /// <summary>A value nobody can read as a yes sends nothing.</summary>
    [Theory]
    [InlineData("1", true)]
    [InlineData("0", false)]
    [InlineData("2", false)]
    [InlineData("\"off\"", false)]
    public void Only_a_one_checks_for_updates_automatically(string value, bool checks)
    {
        File.WriteAllText(SettingsFile, $"[[updates]]\ncheck_automatically = {value}\n");

        Assert.Equal(checks, AppSettings.Load(SettingsFile).CheckForUpdates);
    }

    /// <summary>What agents' requests may do is absent until one of the six differs, and then each of its choices round-trips beside what a later version wrote.</summary>
    [Fact]
    public void Each_choice_for_agents_requests_round_trips_and_is_absent_until_one_differs()
    {
        Assert.True(AppSettings.Save(SettingsFile, AppSettings.Default));
        Assert.DoesNotContain("[[requests]]", File.ReadAllText(SettingsFile), StringComparison.Ordinal);
        File.AppendAllText(SettingsFile, "\n[[requests]]\nlater = 7\n");

        List<ApprovalLimits> each =
        [
            .. ApprovalLimits.Windows.Select(window => ApprovalLimits.Default with { Window = window }),
            .. ApprovalLimits.Keeps.Select(kept => ApprovalLimits.Default with { KeptFor = kept }),
            .. ApprovalLimits.DenialCooldowns.Select(cooldown => ApprovalLimits.Default with { DenialCooldown = cooldown }),
            .. ApprovalLimits.DenialCounts.Select(count => ApprovalLimits.Default with { QuietAfterDenials = count }),
            .. ApprovalLimits.CardCounts.Select(count => ApprovalLimits.Default with { QuietAfterCards = count }),
            .. ApprovalLimits.WaitingCounts.Select(count => ApprovalLimits.Default with { MostWaiting = count }),
        ];

        Assert.Equal(25, each.Count);

        foreach (var limits in each)
        {
            Assert.True(AppSettings.Save(SettingsFile, AppSettings.Load(SettingsFile) with { Requests = limits }));
            Assert.Equal(limits, AppSettings.Load(SettingsFile).Requests);
            Assert.Contains("later = 7", File.ReadAllText(SettingsFile), StringComparison.Ordinal);
        }
    }

    /// <summary>A value that is none of its choices, or can't be read, is its default and leaves the others as they are.</summary>
    [Theory]
    [InlineData("card_seconds = 46")]
    [InlineData("card_seconds = 60")]
    [InlineData("card_seconds = \"long\"")]
    [InlineData("keep_minutes = 0")]
    [InlineData("keep_minutes = 241")]
    [InlineData("after_deny_minutes = 2147483647")]
    [InlineData("after_deny_minutes = \"forever\"")]
    [InlineData("quiet_after_denials = 4")]
    [InlineData("quiet_after_denials = 2147483647")]
    [InlineData("quiet_after_cards = 1")]
    [InlineData("quiet_after_cards = 2147483647")]
    [InlineData("most_waiting = 13")]
    [InlineData("most_waiting = 0")]
    [InlineData("other = 1")]
    public void A_value_for_agents_requests_that_is_no_choice_is_its_default(string line)
    {
        File.WriteAllText(SettingsFile, $"[[requests]]\n{line}\n{(line.StartsWith("most", StringComparison.Ordinal) ? "card_seconds = 15" : "most_waiting = 3")}\n");

        var read = AppSettings.Load(SettingsFile).Requests;

        Assert.Equal(line.StartsWith("most", StringComparison.Ordinal) ? ApprovalLimits.Default with { Window = TimeSpan.FromSeconds(15) } : ApprovalLimits.Default with { MostWaiting = 3 }, read);
    }

    [Fact]
    public void Agents_requests_start_at_what_the_person_is_told()
    {
        var start = AppSettings.Default.Requests;

        Assert.Equal(
            (TimeSpan.FromSeconds(45), TimeSpan.FromHours(1), TimeSpan.FromMinutes(1), 2, 3, 12),
            (start.Window, start.KeptFor, start.DenialCooldown, start.QuietAfterDenials, start.QuietAfterCards, start.MostWaiting));
    }

    [Fact]
    public void A_file_that_cannot_be_read_is_never_replaced()
    {
        const string Broken = "[[internet]]\noffline_mode = 1\n[[settings]]\nvault = ";
        File.WriteAllText(SettingsFile, Broken);

        Assert.False(AppSettings.Save(SettingsFile, AppSettings.Load(SettingsFile) with { IdleTimeoutSeconds = 900 }));

        Assert.Equal(Broken, File.ReadAllText(SettingsFile));
    }

    [Fact]
    public void A_save_drops_the_earlier_crash_reports_key()
    {
        File.WriteAllText(SettingsFile, "[[settings]]\ncrash_reports = 1\nterms = \"2026-11-06\"\n");

        Assert.True(AppSettings.Save(SettingsFile, AppSettings.Load(SettingsFile) with { SendCrashReports = false }));

        Assert.DoesNotContain("\ncrash_reports", File.ReadAllText(SettingsFile), StringComparison.Ordinal);
        Assert.False(AppSettings.Load(SettingsFile).SendCrashReports);
    }

    /// <summary>
    /// The reason the flag is a number: the reader refuses <c>true</c> and <c>false</c> so that a
    /// policy file cannot say yes in a shape keypaste had to guess at.
    /// </summary>
    [Fact]
    public void The_agent_log_is_kept_a_year_until_chosen_never_under_30_days_and_0_keeps_it_forever()
    {
        Assert.Equal(AuditRetention.DefaultDays, AppSettings.Load(SettingsFile).KeepLogDays);

        foreach (var (written, kept) in new[] { (90, 90), (7, AuditRetention.MinimumDays), (0, AuditRetention.Forever), (730, 730) })
        {
            File.WriteAllText(SettingsFile, $"[[settings]]\nidle_timeout_seconds = 900\n\n[[log]]\nkeep_days = {written}\nnote = \"kept\"\n");

            Assert.Equal(kept, AppSettings.Load(SettingsFile).KeepLogDays);
        }

        Assert.True(AppSettings.Save(SettingsFile, AppSettings.Load(SettingsFile) with { KeepLogDays = AuditRetention.DefaultDays }));
        var text = File.ReadAllText(SettingsFile);
        Assert.Equal(AuditRetention.DefaultDays, AppSettings.Load(SettingsFile).KeepLogDays);
        Assert.Contains("note = \"kept\"", text, StringComparison.Ordinal);
        Assert.Single(text.Split('\n'), line => line == "[[log]]");
    }

    [Fact]
    public void A_certificate_warns_30_days_ahead_until_chosen_and_keeps_its_section_mate()
    {
        Assert.Equal(AppSettings.DefaultCertificateWarningDays, AppSettings.Load(SettingsFile).CertificateWarningDays);

        File.WriteAllText(SettingsFile, "[[recommendations]]\nexpiry_reminder_days = 7\ncertificate_warning_days = 60\n");
        Assert.Equal((7, 60), (AppSettings.Load(SettingsFile).ExpiryReminderDays, AppSettings.Load(SettingsFile).CertificateWarningDays));

        Assert.True(AppSettings.Save(SettingsFile, AppSettings.Load(SettingsFile) with { CertificateWarningDays = 0 }));
        Assert.Equal((7, 0), (AppSettings.Load(SettingsFile).ExpiryReminderDays, AppSettings.Load(SettingsFile).CertificateWarningDays));
        Assert.Single(File.ReadAllText(SettingsFile).Split('\n'), line => line.StartsWith("certificate_warning_days", StringComparison.Ordinal));
    }

    [Fact]
    public void Expiry_reminders_are_14_days_until_chosen_0_turns_them_off_and_a_year_is_the_longest()
    {
        Assert.Equal(AppSettings.DefaultExpiryReminderDays, AppSettings.Load(SettingsFile).ExpiryReminderDays);

        foreach (var (written, kept) in new[] { (7, 7), (0, 0), (30, 30), (1000, AppSettings.MaximumExpiryReminderDays) })
        {
            File.WriteAllText(SettingsFile, $"[[settings]]\nidle_timeout_seconds = 900\n\n[[recommendations]]\nexpiry_reminder_days = {written}\nnote = \"kept\"\n");

            Assert.Equal(kept, AppSettings.Load(SettingsFile).ExpiryReminderDays);
        }

        Assert.True(AppSettings.Save(SettingsFile, AppSettings.Load(SettingsFile) with { ExpiryReminderDays = 7 }));
        var text = File.ReadAllText(SettingsFile);
        Assert.Equal(7, AppSettings.Load(SettingsFile).ExpiryReminderDays);
        Assert.Equal(900, AppSettings.Load(SettingsFile).IdleTimeoutSeconds);
        Assert.Contains("note = \"kept\"", text, StringComparison.Ordinal);
        Assert.Single(text.Split('\n'), line => line == "[[recommendations]]");

        File.Delete(SettingsFile);
        Assert.True(AppSettings.Save(SettingsFile, AppSettings.Default));
        Assert.DoesNotContain("[[recommendations]]", File.ReadAllText(SettingsFile), StringComparison.Ordinal);
    }

    /// <summary>Checking for updates is on until turned off, kept beside what its section holds, and written only once turned off.</summary>
    [Fact]
    public void Checking_for_updates_is_on_until_a_0_turns_it_off()
    {
        Assert.True(AppSettings.Load(SettingsFile).CheckForUpdates);

        File.WriteAllText(SettingsFile, "[[settings]]\nidle_timeout_seconds = 900\n\n[[updates]]\ncheck_automatically = 0\nnote = \"kept\"\n");
        Assert.False(AppSettings.Load(SettingsFile).CheckForUpdates);

        Assert.True(AppSettings.Save(SettingsFile, AppSettings.Load(SettingsFile) with { CheckForUpdates = true }));
        var text = File.ReadAllText(SettingsFile);
        Assert.True(AppSettings.Load(SettingsFile).CheckForUpdates);
        Assert.Contains("note = \"kept\"", text, StringComparison.Ordinal);
        Assert.Single(text.Split('\n'), line => line == "[[updates]]");

        File.Delete(SettingsFile);
        Assert.True(AppSettings.Save(SettingsFile, AppSettings.Default));
        Assert.DoesNotContain("[[updates]]", File.ReadAllText(SettingsFile), StringComparison.Ordinal);
        Assert.True(AppSettings.Save(SettingsFile, AppSettings.Default with { CheckForUpdates = false }));
        Assert.False(AppSettings.Load(SettingsFile).CheckForUpdates);
    }

    /// <summary>Installing updates at a quit is off until a 1 turns it on, and the updater's records read back as written, beside what the section holds.</summary>
    [Fact]
    public void Installing_updates_is_off_until_a_1_and_the_updaters_records_read_back()
    {
        Assert.False(AppSettings.Default.InstallUpdatesAutomatically);
        Assert.False(AppSettings.Load(SettingsFile).InstallUpdatesAutomatically);
        Assert.Null(AppSettings.Load(SettingsFile).UpdateFound);

        File.WriteAllText(SettingsFile, "[[updates]]\ncheck_automatically = 1\nnote = \"kept\"\n");
        Assert.False(AppSettings.Load(SettingsFile).InstallUpdatesAutomatically);
        File.WriteAllText(SettingsFile, "[[updates]]\ncheck_automatically = 1\ninstall_automatically = 1\nnote = \"kept\"\n");
        Assert.True(AppSettings.Load(SettingsFile).InstallUpdatesAutomatically);
        File.WriteAllText(SettingsFile, "[[updates]]\ncheck_automatically = 1\ninstall_automatically = 0\nnote = \"kept\"\n");
        Assert.False(AppSettings.Load(SettingsFile).InstallUpdatesAutomatically);

        var found = new FoundRelease("1.0.2", new DateTimeOffset(2026, 12, 8, 10, 30, 0, TimeSpan.Zero));
        Assert.True(AppSettings.Save(SettingsFile, AppSettings.Load(SettingsFile) with { InstallUpdatesAutomatically = true, UpdateFound = found, UpdateInstalled = "1.0.1" }));
        var read = AppSettings.Load(SettingsFile);
        Assert.True(read.InstallUpdatesAutomatically);
        Assert.Equal(found, read.UpdateFound);
        Assert.Equal("1.0.1", read.UpdateInstalled);
        var text = File.ReadAllText(SettingsFile);
        Assert.Contains("note = \"kept\"", text, StringComparison.Ordinal);
        Assert.Single(text.Split('\n'), line => line == "[[updates]]");

        Assert.True(AppSettings.Save(SettingsFile, read with { UpdateFound = null, UpdateInstalled = null }));
        Assert.Null(AppSettings.Load(SettingsFile).UpdateFound);
        Assert.Null(AppSettings.Load(SettingsFile).UpdateInstalled);

        File.Delete(SettingsFile);
        Assert.True(AppSettings.Save(SettingsFile, AppSettings.Default));
        Assert.DoesNotContain("[[updates]]", File.ReadAllText(SettingsFile), StringComparison.Ordinal);
        Assert.True(AppSettings.Save(SettingsFile, AppSettings.Default with { InstallUpdatesAutomatically = true }));
        Assert.Contains("install_automatically = 1", File.ReadAllText(SettingsFile), StringComparison.Ordinal);
        Assert.True(AppSettings.Load(SettingsFile).InstallUpdatesAutomatically);
        Assert.True(AppSettings.Save(SettingsFile, AppSettings.Default));
        Assert.False(AppSettings.Load(SettingsFile).InstallUpdatesAutomatically);
    }

    /// <summary>
    /// The sections earlier desktop builds wrote for the tour shown on its own and for the Terminal offer, both gone with first run,
    /// are read as nothing this build knows and left in the file as written, as any section another build wrote is.
    /// </summary>
    [Fact]
    public void Hidden_suggestions_are_kept_one_section_each_and_a_kind_a_later_version_wrote_stays_as_it_was()
    {
        File.WriteAllText(SettingsFile, "[[settings]]\nidle_timeout_seconds = 900\n\n[[hidden_suggestion]]\nkind = \"from-later\"\nsince = \"2.0\"\n");
        var read = AppSettings.Load(SettingsFile);
        Assert.Equal(["from-later"], read.HiddenSuggestions);

        Assert.True(AppSettings.Save(SettingsFile, read with { HiddenSuggestions = [.. read.HiddenSuggestions, "import"] }));
        // A form's older copy, which holds neither, drops neither.
        Assert.True(AppSettings.Save(SettingsFile, AppSettings.Default));

        Assert.Equal(["from-later", "import"], AppSettings.Load(SettingsFile).HiddenSuggestions.Order(StringComparer.Ordinal));
        var lines = File.ReadAllText(SettingsFile).Split('\n');
        Assert.Equal(2, lines.Count(line => line == "[[hidden_suggestion]]"));
        Assert.Single(lines, line => line.StartsWith("since = \"2.0\"", StringComparison.Ordinal));
    }

    [Fact]
    public void A_tour_or_terminal_section_an_earlier_build_wrote_is_left_as_it_was_written()
    {
        File.WriteAllText(SettingsFile, "[[settings]]\nidle_timeout_seconds = 900\n\n[[tour]]\nseen = 1\n\n[[terminal]]\nlink_answered = 1\n");

        Assert.True(AppSettings.Save(SettingsFile, AppSettings.Load(SettingsFile) with { IdleTimeoutSeconds = 1200 }));
        var text = File.ReadAllText(SettingsFile);
        Assert.Equal(1200, AppSettings.Load(SettingsFile).IdleTimeoutSeconds);
        Assert.Single(text.Split('\n'), line => line == "[[tour]]");
        Assert.Single(text.Split('\n'), line => line == "[[terminal]]");
        Assert.Contains("seen = 1", text, StringComparison.Ordinal);
        Assert.Contains("link_answered = 1", text, StringComparison.Ordinal);

        File.Delete(SettingsFile);
        Assert.True(AppSettings.Save(SettingsFile, AppSettings.Default));
        Assert.DoesNotContain("[[tour]]", File.ReadAllText(SettingsFile), StringComparison.Ordinal);
        Assert.DoesNotContain("[[terminal]]", File.ReadAllText(SettingsFile), StringComparison.Ordinal);
    }

    /// <summary>The search shortcut is kept as the app writes it, in a section of its own; with nothing chosen the file has no section, and the app's default holds.</summary>
    [Fact]
    public void The_search_shortcut_round_trips_as_text_beside_what_its_section_holds_and_is_absent_until_chosen()
    {
        Assert.Null(AppSettings.Load(SettingsFile).SearchShortcut);

        File.WriteAllText(SettingsFile, "[[settings]]\nidle_timeout_seconds = 900\n\n[[shortcut]]\nsearch = \"ctrl+cmd+k\"\nnote = \"kept\"\n");
        Assert.Equal("ctrl+cmd+k", AppSettings.Load(SettingsFile).SearchShortcut);

        Assert.True(AppSettings.Save(SettingsFile, AppSettings.Load(SettingsFile) with { SearchShortcut = "off" }));
        var text = File.ReadAllText(SettingsFile);
        Assert.Equal("off", AppSettings.Load(SettingsFile).SearchShortcut);
        Assert.Equal(900, AppSettings.Load(SettingsFile).IdleTimeoutSeconds);
        Assert.Contains("note = \"kept\"", text, StringComparison.Ordinal);
        Assert.Single(text.Split('\n'), line => line == "[[shortcut]]");

        File.Delete(SettingsFile);
        Assert.True(AppSettings.Save(SettingsFile, AppSettings.Default));
        Assert.DoesNotContain("[[shortcut]]", File.ReadAllText(SettingsFile), StringComparison.Ordinal);
    }

    /// <summary>An app.toml an earlier keypaste wrote reads whole, and its next save drops what it kept of searches: the retired quick search choice and any recent search, which named items in plain text.</summary>
    [Fact]
    public void An_earlier_files_search_choice_and_recent_searches_are_read_and_dropped_on_the_next_save()
    {
        File.WriteAllText(SettingsFile, "[[shortcut]]\nsearch = \"ctrl+cmd+k\"\nopens = \"window\"\nnote = \"kept\"\n\n[[search]]\nrecent = [\"github\", \"aws root\"]\n");
        var settings = AppSettings.Load(SettingsFile);
        Assert.Equal("ctrl+cmd+k", settings.SearchShortcut);

        Assert.True(AppSettings.Save(SettingsFile, settings));
        var text = File.ReadAllText(SettingsFile);
        Assert.Contains("note = \"kept\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("opens = ", text, StringComparison.Ordinal);
        Assert.DoesNotContain("[[search]]", text, StringComparison.Ordinal);
        Assert.DoesNotContain("github", text, StringComparison.Ordinal);
    }

    [Fact]
    public void An_earlier_files_record_of_the_Always_allow_notice_is_read_past_and_dropped_on_the_next_save()
    {
        File.WriteAllText(SettingsFile, "[[settings]]\nidle_timeout = \"10m\"\n\n[[agents]]\nlasts_notice = 1\n\n[[agents]]\nnote = \"kept\"\nlasts_notice = 1\n");

        Assert.True(AppSettings.TryLoad(SettingsFile, out var settings));
        Assert.True(AppSettings.Save(SettingsFile, settings));

        var text = File.ReadAllText(SettingsFile);
        Assert.DoesNotContain("lasts_notice", text, StringComparison.Ordinal);
        Assert.Contains("[[agents]]\nnote = \"kept\"", text, StringComparison.Ordinal);
        Assert.Equal(1, text.Split("[[agents]]").Length - 1);
        Assert.Equal(settings, AppSettings.Load(SettingsFile));
    }

    [Fact]
    public void The_file_it_writes_contains_no_true_or_false()
    {
        AppSettings.Save(SettingsFile, AppSettings.Default with { LockOnSleep = false });

        var text = File.ReadAllText(SettingsFile);

        Assert.DoesNotContain("true", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("false", text, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Fail closed, and do not clobber. A file somebody is part-way through editing by hand must
    /// survive being read.
    /// </summary>
    [Fact]
    public void A_malformed_file_reads_as_the_defaults_with_nothing_sent_and_is_left_alone()
    {
        const string Broken = "[[settings]]\nthis is not a pair at all\n";
        File.WriteAllText(SettingsFile, Broken);

        Assert.Equal(AppSettings.Default with { OfflineMode = true, SendCrashReports = false }, AppSettings.Load(SettingsFile));
        Assert.Equal(Broken, File.ReadAllText(SettingsFile));
    }

    [Fact]
    public void TryLoad_names_the_line_a_malformed_file_goes_wrong_on_and_says_nothing_of_an_absent_or_good_one()
    {
        Assert.True(AppSettings.TryLoad(SettingsFile, out _, out var absent));
        Assert.Empty(absent);

        File.WriteAllText(SettingsFile, "[[settings]]\nidle_timeout_seconds = 900\nthis is not a pair at all\n");

        Assert.False(AppSettings.TryLoad(SettingsFile, out var settings, out var problem));
        Assert.StartsWith("line 3: ", problem, StringComparison.Ordinal);
        Assert.Equal(AppSettings.Unread, settings);

        File.WriteAllText(SettingsFile, "[[settings]]\nidle_timeout_seconds = 900\n");

        Assert.True(AppSettings.TryLoad(SettingsFile, out var read, out var none));
        Assert.Empty(none);
        Assert.Equal(900, read.IdleTimeoutSeconds);
    }

    [Fact]
    public void TryLoad_says_why_a_file_it_cannot_open_could_not_be_read()
    {
        Directory.CreateDirectory(SettingsFile);

        Assert.False(AppSettings.TryLoad(SettingsFile, out _, out var problem));
        Assert.NotEmpty(problem);
    }

    /// <summary>
    /// What a hand edit is most likely to get wrong, and the one case where the whole file has to
    /// go: past a syntax error nothing in it can be trusted to mean what it looks like.
    /// </summary>
    [Fact]
    public void A_boolean_written_as_true_voids_the_file_rather_than_being_guessed_at()
    {
        File.WriteAllText(
            SettingsFile,
            "[[settings]]\nidle_timeout_seconds = 900\nstay_in_tray = true\n");

        Assert.Equal(AppSettings.Unread, AppSettings.Load(SettingsFile));
    }

    /// <summary>
    /// The parser only accepts pairs inside a <c>[[section]]</c>, so a file written without the
    /// header is a parse error rather than a set of top-level settings.
    /// </summary>
    [Fact]
    public void Settings_outside_a_section_are_not_read()
    {
        File.WriteAllText(SettingsFile, "idle_timeout_seconds = 900\n");

        Assert.Equal(AppSettings.Unread, AppSettings.Load(SettingsFile));
    }

    [Fact]
    public void A_file_with_no_settings_section_reads_as_the_defaults()
    {
        File.WriteAllText(SettingsFile, "[[something-else]]\nidle_timeout_seconds = 900\n");

        Assert.Equal(AppSettings.Default, AppSettings.Load(SettingsFile));
    }

    /// <summary>
    /// A person who set only the idle timeout meant to set only the idle timeout. This is not the malformed
    /// case, so the other two keys take their defaults on their own.
    /// </summary>
    [Fact]
    public void A_key_the_file_omits_takes_its_default()
    {
        File.WriteAllText(SettingsFile, "[[settings]]\nidle_timeout_seconds = 900\n");

        var settings = AppSettings.Load(SettingsFile);

        Assert.Equal(900, settings.IdleTimeoutSeconds);
    }

    /// <summary>What a newer version wrote and this one does not read survives this one's Settings and its <c>keypaste use</c>.</summary>
    [Fact]
    public void The_window_round_trips_beside_every_preference_at_a_position_left_of_the_main_screen()
    {
        var window = new WindowLayout(-1500, 40, 800, 600, WindowMode.FullScreen, true);
        var settings = AppSettings.Default with
        {
            IdleTimeoutSeconds = 900,
            StayInTray = true,
            Vault = Path.Combine(_directory, "chosen.kdbx"),
            SendCrashReports = false,
            TermsAgreed = "2026-01-01",
            Window = window,
            LockOnSleep = false,
            ClearCopiedSeconds = 30,
        };

        Assert.True(AppSettings.Save(SettingsFile, settings));

        Assert.True(AppSettings.TryLoad(SettingsFile, out var read, out var problem), problem);
        Assert.Equal(settings, read);
    }

    /// <summary>
    /// A reader built before the window was kept reads no section it does not know, and writes it back as it was; it
    /// refuses a whole file over a negative number or a ninth key in a section, so what is written holds to neither.
    /// </summary>
    [Fact]
    public void The_file_stays_inside_what_an_older_reader_takes_and_a_choice_of_vault_keeps_the_window()
    {
        var window = new WindowLayout(-1500, -40, 800, 600, WindowMode.Maximized, true);
        Assert.True(AppSettings.Save(SettingsFile, AppSettings.Default with { Window = window, StayInTray = true, SendCrashReports = true, TermsAgreed = "2026-01-01" }));
        Assert.Equal(ChooseOutcome.Chosen, ChosenVault.Choose(_directory, Path.Combine(_directory, "chosen.kdbx"), onlyIfNone: false));

        Assert.True(Toml.TryParse(File.ReadAllText(SettingsFile), TomlLimits.Paths, out var document, out var error), error);
        var section = Assert.Single(document.Tables, table => string.Equals(table.Name, AppSettings.WindowSectionName, StringComparison.Ordinal));
        Assert.True(section.Pairs.Count <= Toml.MaximumPairs);
        Assert.True(section.TryGet("bounds", out var bounds));
        Assert.Equal(TomlValueKind.Text, bounds.Value.Kind);
        Assert.Equal(window, AppSettings.Load(SettingsFile).Window);
    }

    [Fact]
    public void A_table_nobody_touched_writes_no_key_and_one_touched_reads_back()
    {
        Assert.True(AppSettings.Save(SettingsFile, AppSettings.Default with { Window = new WindowLayout(1, 2, 800, 600, WindowMode.Normal, false) }));
        var text = File.ReadAllText(SettingsFile);
        Assert.DoesNotContain("table_", text, StringComparison.Ordinal);

        var window = new WindowLayout(1, 2, 800, 600, WindowMode.Maximized, true, 150, "items:title:desc,trash:title:asc");
        Assert.True(AppSettings.Save(SettingsFile, AppSettings.Default with { Window = window }));

        Assert.Equal(window, AppSettings.Load(SettingsFile).Window);
        Assert.True(Toml.TryParse(File.ReadAllText(SettingsFile), TomlLimits.Paths, out var document, out var error), error);
        Assert.True(Assert.Single(document.Tables, table => string.Equals(table.Name, AppSettings.WindowSectionName, StringComparison.Ordinal)).Pairs.Count <= Toml.MaximumPairs);
    }

    [Theory]
    [InlineData("items:title:ASC")]
    [InlineData("Items Title")]
    [InlineData("")]
    public void A_tables_hand_edited_text_reads_as_its_own_way_and_costs_nothing_else(string text)
    {
        File.WriteAllText(SettingsFile, $"[[window]]\nbounds = \"1,2,800,600\"\ntable_sorts = \"{text}\"\n");

        var window = AppSettings.Load(SettingsFile).Window;

        Assert.NotNull(window);
        Assert.Null(window.TableSorts);
    }

    /// <summary>
    /// Items' list sorted by Last used reads as Recent, its new name, in the same direction; one sorted by Username or URL, which the
    /// list no longer offers, goes back to the list's own order; and the next save writes only what this version reads.
    /// </summary>
    [Theory]
    [InlineData("items:last-used:asc,trash:title:asc", "items:recent:asc,trash:title:asc")]
    [InlineData("items:username:desc,trash:title:asc", "trash:title:asc")]
    [InlineData("items:url:asc", null)]
    [InlineData("items:title:desc", "items:title:desc")]
    public void An_earlier_apps_list_sort_is_upgraded_once_and_saved_as_this_version_reads_it(string written, string? read)
    {
        File.WriteAllText(SettingsFile, $"[[window]]\nbounds = \"1,2,800,600\"\ntable_sorts = \"{written}\"\n");

        Assert.Equal(read, AppSettings.Load(SettingsFile).TableSorts);
        Assert.True(AppSettings.Save(SettingsFile, AppSettings.Load(SettingsFile)));
        Assert.Equal(read, AppSettings.Load(SettingsFile).TableSorts);
        Assert.Equal(read is not null, File.ReadAllText(SettingsFile).Contains("table_sorts", StringComparison.Ordinal));
    }

    [Fact]
    public void An_earlier_apps_table_widths_are_read_past_and_dropped_at_the_next_save()
    {
        File.WriteAllText(SettingsFile, "[[window]]\nbounds = \"1,2,800,600\"\ntable_sorts = \"items:title:asc\"\ntable_widths = \"log:84,120,90,300,200,100\"\n");

        Assert.True(AppSettings.Save(SettingsFile, AppSettings.Load(SettingsFile)));

        Assert.Equal("items:title:asc", AppSettings.Load(SettingsFile).TableSorts);
        Assert.DoesNotContain("table_widths", File.ReadAllText(SettingsFile), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("nonsense")]
    [InlineData("1,2,3")]
    [InlineData("1,2,0,600")]
    [InlineData("1,2,-800,600")]
    [InlineData("1,2,800,999999999")]
    public void Bounds_that_make_no_window_read_as_none_and_a_save_leaves_them_as_they_were(string bounds)
    {
        File.WriteAllText(SettingsFile, $"[[settings]]\nidle_timeout_seconds = 900\n\n[[window]]\nbounds = \"{bounds}\"\nlater = 1\n");

        Assert.True(AppSettings.TryLoad(SettingsFile, out var read));
        Assert.Equal(900, read.IdleTimeoutSeconds);
        Assert.Null(read.Window);

        Assert.True(AppSettings.Save(SettingsFile, read));
        Assert.Contains($"bounds = \"{bounds}\"", File.ReadAllText(SettingsFile), StringComparison.Ordinal);
    }

    [Fact]
    public void A_list_share_an_older_version_wrote_loads_and_is_left_out_of_the_next_save()
    {
        File.WriteAllText(SettingsFile, "[[window]]\nbounds = \"1,2,800,600\"\nlist_share = 400\n");

        var read = AppSettings.Load(SettingsFile);
        Assert.Equal(new WindowLayout(1, 2, 800, 600, WindowMode.Normal, false), read.Window);

        Assert.True(AppSettings.Save(SettingsFile, read));
        Assert.DoesNotContain("list_share", File.ReadAllText(SettingsFile), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("zoom = \"150%\"", 150)]
    [InlineData("zoom = \"150\"", 150)]
    [InlineData("zoom = 175", 175)]
    [InlineData("zoom = \"137%\"", 137)]
    [InlineData("zoom = \"9000%\"", 200)]
    [InlineData("zoom = 9000", 200)]
    [InlineData("zoom = \"50%\"", 100)]
    [InlineData("zoom = \"-50\"", 100)]
    [InlineData("zoom = \"large\"", 100)]
    [InlineData("zoom = \"\"", 100)]
    [InlineData("zoom = 0", 100)]
    [InlineData("later = 1", 100)]
    public void A_hand_edited_zoom_is_clamped_and_anything_else_is_actual_size(string line, int percent)
    {
        File.WriteAllText(SettingsFile, $"[[window]]\nbounds = \"1,2,800,600\"\n{line}\n");

        Assert.Equal(percent, AppSettings.Load(SettingsFile).Window!.ZoomPercent);
    }

    [Fact]
    public void A_zoom_round_trips_and_actual_size_writes_no_key()
    {
        var zoomed = new WindowLayout(1, 2, 800, 600, WindowMode.Normal, false, 150);

        Assert.True(AppSettings.Save(SettingsFile, AppSettings.Default with { Window = zoomed }));
        Assert.Contains("zoom = \"150%\"", File.ReadAllText(SettingsFile), StringComparison.Ordinal);
        Assert.Equal(zoomed, AppSettings.Load(SettingsFile).Window);

        Assert.True(AppSettings.Save(SettingsFile, AppSettings.Default with { Window = zoomed with { ZoomPercent = 100 } }));
        Assert.DoesNotContain("zoom", File.ReadAllText(SettingsFile), StringComparison.Ordinal);
    }

    [Fact]
    public void A_zoom_written_here_reads_as_a_later_key_to_a_reader_that_does_not_know_it()
    {
        var zoomed = new WindowLayout(1, 2, 800, 600, WindowMode.Normal, false, 200);
        Assert.True(AppSettings.Save(SettingsFile, AppSettings.Default with { Window = zoomed }));

        Assert.True(Toml.TryParse(File.ReadAllText(SettingsFile), TomlLimits.Paths, out var document, out var problem), problem);
        var window = Assert.Single(document.Tables, table => table.Name == AppSettings.WindowSectionName);
        Assert.True(window.Pairs.Count <= 8);
        Assert.Contains(window.Pairs, pair => pair.Key == "zoom" && pair.Value.Kind == TomlValueKind.Text);
    }

    [Fact]
    public void A_window_section_alone_leaves_every_preference_at_its_default_and_a_later_key_in_it_survives()
    {
        File.WriteAllText(SettingsFile, "[[window]]\nbounds = \"1,2,800,600\"\nstate = \"odd\"\nlater = 3\n");

        var read = AppSettings.Load(SettingsFile);
        Assert.Equal(AppSettings.Default.IdleTimeoutSeconds, read.IdleTimeoutSeconds);
        Assert.Equal(new WindowLayout(1, 2, 800, 600, WindowMode.Normal, false), read.Window);

        Assert.True(AppSettings.Save(SettingsFile, read with { Window = read.Window! with { X = 9 } }));
        Assert.True(Toml.TryParse(File.ReadAllText(SettingsFile), TomlLimits.Paths, out var document, out var error), error);
        var section = Assert.Single(document.Tables, table => string.Equals(table.Name, AppSettings.WindowSectionName, StringComparison.Ordinal));
        Assert.True(section.TryGet("later", out var later));
        Assert.Equal(3, later.Value.Number);
        Assert.Equal(9, AppSettings.Load(SettingsFile).Window!.X);
    }

    [Fact]
    public void A_key_and_a_section_this_version_does_not_read_survive_a_save_and_a_choice_of_vault()
    {
        File.WriteAllText(SettingsFile, "[[settings]]\nidle_timeout_seconds = 900\nlater_choice = \"kept\"\nlater_count = 3\n\n[[later]]\nnames = [\"a\", \"b\"]\n");
        var vault = Path.Combine(_directory, "chosen.kdbx");

        Assert.True(AppSettings.Save(SettingsFile, AppSettings.Load(SettingsFile) with { IdleTimeoutSeconds = 1200 }));
        Assert.Equal(ChooseOutcome.Chosen, ChosenVault.Choose(_directory, vault, onlyIfNone: false));

        var settings = AppSettings.Load(SettingsFile);
        Assert.Equal(1200, settings.IdleTimeoutSeconds);
        Assert.Equal(vault, settings.Vault);

        Assert.True(Toml.TryParse(File.ReadAllText(SettingsFile), TomlLimits.Paths, out var document, out var error), error);
        var section = Assert.Single(document.Tables, table => string.Equals(table.Name, AppSettings.SectionName, StringComparison.Ordinal));
        Assert.True(section.TryGet("later_choice", out var choice));
        Assert.Equal("kept", choice.Value.Text);
        Assert.True(section.TryGet("later_count", out var count));
        Assert.Equal(3, count.Value.Number);
        var later = Assert.Single(document.Tables, table => string.Equals(table.Name, "later", StringComparison.Ordinal));
        Assert.Equal(["a", "b"], Assert.Single(later.Pairs).Value.Items);
    }

    /// <summary>
    /// The clamp goes to the nearest end of the range and never to the far one. A file asking for
    /// no timeout at all gets the shortest one, which is the whole point of there being no "never".
    /// </summary>
    [Theory]
    [InlineData(0, AppSettings.MinimumIdleTimeoutSeconds)]
    [InlineData(1, AppSettings.MinimumIdleTimeoutSeconds)]
    [InlineData(59, AppSettings.MinimumIdleTimeoutSeconds)]
    [InlineData(60, 60)]
    [InlineData(900, 900)]
    [InlineData(28800, AppSettings.MaximumIdleTimeoutSeconds)]
    [InlineData(100000, AppSettings.MaximumIdleTimeoutSeconds)]
    public void An_idle_timeout_out_of_range_is_clamped_to_the_nearest_end(int written, int expected)
    {
        File.WriteAllText(
            SettingsFile,
            $"[[settings]]\nidle_timeout_seconds = {written}\n");

        Assert.Equal(expected, AppSettings.Load(SettingsFile).IdleTimeoutSeconds);
    }

    /// <summary>
    /// The clamp is a property of the record, not of the loader, so no settings screen and no
    /// <c>with</c> expression can produce a timeout that fails to lock.
    /// </summary>
    [Fact]
    public void A_timeout_out_of_range_cannot_be_constructed_either()
    {
        Assert.Equal(
            AppSettings.MinimumIdleTimeoutSeconds,
            (AppSettings.Default with { IdleTimeoutSeconds = 0 }).IdleTimeoutSeconds);
        Assert.Equal(
            AppSettings.MaximumIdleTimeoutSeconds,
            (AppSettings.Default with { IdleTimeoutSeconds = int.MaxValue }).IdleTimeoutSeconds);
    }

    /// <summary>
    /// A timeout that is not a number at all is not an out-of-range number: it falls back to the
    /// default rather than to either end of the range.
    /// </summary>
    [Fact]
    public void A_timeout_that_is_not_a_number_falls_back_to_the_default_and_not_to_the_maximum()
    {
        File.WriteAllText(SettingsFile, "[[settings]]\nidle_timeout_seconds = \"forever\"\n");

        var settings = AppSettings.Load(SettingsFile);

        Assert.Equal(AppSettings.Default.IdleTimeoutSeconds, settings.IdleTimeoutSeconds);
        Assert.NotEqual(AppSettings.MaximumIdleTimeoutSeconds, settings.IdleTimeoutSeconds);
    }

    [Fact]
    public void Saving_creates_the_directory_if_it_is_missing()
    {
        var nested = Path.Combine(_directory, "nested", "app.toml");

        Assert.True(AppSettings.Save(nested, AppSettings.Default));
        Assert.True(File.Exists(nested));
    }

    /// <summary>
    /// The reader takes no escapes, so a vault path holding a quote would have made the whole file unreadable and
    /// cost every preference in it.
    /// </summary>
    [Fact]
    public void A_vault_path_the_file_cannot_hold_is_left_out_and_every_preference_kept()
    {
        var unrecordable = Path.Combine(_directory, "say \"hi\".kdbx");

        Assert.True(AppSettings.Save(SettingsFile, AppSettings.Default with { IdleTimeoutSeconds = 900, Vault = unrecordable }));

        Assert.True(AppSettings.TryLoad(SettingsFile, out var read));
        Assert.Equal(900, read.IdleTimeoutSeconds);
        Assert.Null(read.Vault);
    }

    [Fact]
    public void The_file_it_writes_is_readable_only_by_its_owner()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows has no owner-only file mode. docs/security-model.md states that gap rather than implying a mode keypaste never set.");
            return;
        }

        AppSettings.Save(SettingsFile, AppSettings.Default);

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(SettingsFile));
    }
}
