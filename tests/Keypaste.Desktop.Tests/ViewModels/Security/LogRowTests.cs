using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.Online;
using Keypaste.Desktop.ViewModels.Security;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Security;

/// <summary>How one audit record reads in the Activity table: who, what, which secrets, where, and what came of it.</summary>
[Trait("Level", "Unit")]
public sealed class LogRowTests
{
    private static readonly DateTimeOffset _now = new(2026, 7, 28, 14, 40, 0, TimeSpan.Zero);

    private static LogRow Row(AuditEntry entry, bool verified = true) =>
        LogRow.From(entry, verified, new UtcClock(_now));

    private static AuditEntry Entry(string tool, string decision, string method) => new()
    {
        Line = 1,
        At = _now.AddMinutes(-8),
        Timestamp = "2026-07-28T14:32:08Z",
        Client = "claude-code",
        Name = "claude-code",
        Tool = tool,
        Decision = decision,
        Method = method,
        Reason = "approved by the person at the keyboard",
    };

    [Theory]
    [InlineData(3600, "Allowed for 1 hour")]
    [InlineData(900, "Allowed for 15 minutes")]
    [InlineData(0, "Allowed once")]
    public void A_person_s_approval_says_for_how_long(int seconds, string result)
    {
        var row = Row(Entry("request_credential", "granted", "prompt") with { Entry = "env/acme-api/dev/DATABASE_URL", Field = "password", GrantedSeconds = seconds });

        Assert.Equal(result, row.Result);
        Assert.Equal(LogTone.Ok, row.Tone);
        Assert.Equal("Requested", row.Action);
        Assert.Equal("DATABASE_URL", row.Secrets);
        Assert.Equal("env/acme-api/dev", row.WhereInFull);
        Assert.Equal("Claude Code", row.Actor);
        Assert.False(row.UnderYou);
    }

    /// <summary>A read the log then says was stopped was asked for and allowed, and never used.</summary>
    [Fact]
    public void A_read_that_was_stopped_is_not_worded_as_a_use()
    {
        var read = Entry("request_credential", "granted", "prompt") with { Entry = "env/acme-api/dev/DATABASE_URL", Field = "password", Request = "0000000000000001" };
        var stop = read with { Decision = "denied", Method = "vault-locked" };

        Assert.Equal("Used ", Row(read).Verb);
        Assert.Contains(read.Request, StoppedReads.In([read, stop]));
        Assert.Equal("Asked for ", LogRow.From(read, true, new UtcClock(_now), stopped: true).Verb);
        Assert.Equal("Asked for ", Row(stop).Verb);
    }

    /// <summary>A command the log then says was stopped never ran.</summary>
    [Fact]
    public void A_run_that_was_stopped_is_not_worded_as_one_that_ran()
    {
        var run = Entry("run", "granted", "prompt") with { Entry = "env/myapp/dev", Request = "0000000000000001" };

        Assert.Equal("Ran with", Row(run).Action);
        Assert.Contains(run.Request, StoppedReads.In([run, run with { Decision = "denied", Method = "vault-changed" }]));
        Assert.Equal("Requested", LogRow.From(run, true, new UtcClock(_now), stopped: true).Action);
    }

    /// <summary>A browser's fill or code the log then says was stopped was asked for, and nothing was filled.</summary>
    [Theory]
    [InlineData("fill", "Asked to fill a login")]
    [InlineData("code", "Asked to fill a one-time code")]
    public void A_fill_that_was_stopped_is_not_worded_as_one(string act, string words)
    {
        var fill = Entry("browser", "granted", "picked") with { Entry = "web/GitHub", Field = act, Request = "0000000000000001" };
        var stop = fill with { Decision = "denied", Method = "vault-locked" };
        var row = LogRow.From(fill, true, new UtcClock(_now), stopped: StoppedReads.In([fill, stop]).Contains(fill.Request));

        Assert.StartsWith("Filled", Row(fill).Verb, StringComparison.Ordinal);
        Assert.Equal((words, words), (row.Action, row.Verb.TrimEnd()));
        Assert.Equal(words, Row(stop).Action);
    }

    /// <summary>A value a command took from the vault it opened itself reads as the command's use, not an agent's.</summary>
    [Fact]
    public void A_commands_own_read_names_the_command_and_the_field_it_gave()
    {
        var row = Row(Entry("request_credential", "granted", "master-password") with { NamesActor = true, RecordedActor = AuditActor.Terminal, Client = "keypaste get", Entry = "work/GitHub", Field = "Token" });

        Assert.Equal(("keypaste get", "Used Token from GitHub · Allowed", false), (row.Actor, row.Sentence, row.ByAgent));
    }

    /// <summary>One the command then couldn't give, such as a clipboard that refused it, was asked for and not used.</summary>
    [Fact]
    public void A_commands_read_that_failed_is_not_worded_as_a_use()
    {
        var read = Entry("request_credential", "granted", "master-password") with { NamesActor = true, RecordedActor = AuditActor.Terminal, Client = "keypaste get", Entry = "work/GitHub", Field = "Token", Request = "0000000000000001" };
        var failed = read with { Decision = "denied", Method = "failed" };

        Assert.Equal("Asked for ", LogRow.From(read, true, new UtcClock(_now), stopped: StoppedReads.In([read, failed]).Contains(read.Request)).Verb);
        Assert.False(StoppedReads.IsStop(failed with { RecordedActor = AuditActor.Agent }));
    }

    /// <summary>One whose output failed partway may have given some of it, so it stays a use and says so.</summary>
    [Fact]
    public void A_commands_read_that_was_cut_short_stays_a_use()
    {
        var cut = Entry("request_credential", "granted", "failed") with { NamesActor = true, RecordedActor = AuditActor.Terminal, Client = "keypaste get", Entry = "work/GitHub", Field = "Token" };

        Assert.False(StoppedReads.IsStop(cut));
        Assert.Equal("Used Token from GitHub · May be only part of it", Row(cut).Sentence);
    }

    // Name both vaults so a set that used a file from another vault can be traced.
    [Fact]
    public void A_run_released_from_another_vault_than_the_one_asked_names_both()
    {
        var row = Row(Entry("run", "granted", "prompt") with { Entry = "env/myapp/dev", Vault = "0123456789abcdef", ReleasedFrom = "fedcba9876543210" });

        Assert.Contains("released from vault fedcba9876543210, not vault 0123456789abcdef, which the request named", row.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("released from", Row(Entry("run", "granted", "prompt") with { Entry = "env/myapp/dev", Vault = "0123456789abcdef" }).Detail ?? string.Empty, StringComparison.Ordinal);
    }

    /// <summary>A release nobody was asked about says, in the prompt's words, whether an Always allow row or a rule gave it.</summary>
    [Theory]
    [InlineData("automatic", "Allowed by rule")]
    [InlineData("automatic-commands", "Allowed by rule")]
    [InlineData("always-allowed", "Always allowed")]
    [InlineData("until-locked", "Allowed until lock")]
    [InlineData("policy", "Allowed by rule")]
    public void A_release_nobody_was_asked_about_says_so(string method, string result)
    {
        var row = Row(Entry("request_credential", "granted", method) with { Entry = "env/acme-api/.env", Field = "DATABASE_URL" });

        Assert.Equal(result, row.Result);
        Assert.Equal(LogTone.Ok, row.Tone);
    }

    /// <summary>A release the person allowed until the vault locks says so, not that it was allowed once (211).</summary>
    [Fact]
    public void A_release_allowed_until_the_vault_locks_says_until_lock()
    {
        var row = Row(Entry("request_credential", "granted", "prompt") with
        {
            Entry = "env/.env.newsletter",
            Field = "DATABASE_URL",
            Reason = Keypaste.Core.Approval.ApproverHandler.ApprovedUntilLocked,
        });
        var once = Row(Entry("request_credential", "granted", "prompt") with { Entry = "env/.env.newsletter", Field = "DATABASE_URL" });

        Assert.Equal(("Allowed until lock", LogTone.Ok), (row.Result, row.Tone));
        Assert.Equal("Allowed once", once.Result);
    }

    /// <summary>A value an agent had the person save reads by the field it changed and the item it is in, approved by the person (211).</summary>
    [Fact]
    public void A_value_an_agent_saved_reads_by_the_field_it_changed_and_its_item()
    {
        var saved = Row(Entry("request_save", "granted", "prompt") with { Entry = "env/.env.newsletter", Field = "DATABASE_URL", Origin = "supplied by claude-code" });
        var offered = Row(Entry("request_save", "denied", "prompt") with { Entry = "env/.env.newsletter", Field = "DATABASE_URL", Origin = "supplied by claude-code" });

        Assert.Equal(("Changed ", "DATABASE_URL", " in ", ".env.newsletter", "Approved by you"), (saved.Verb, saved.SubjectWords, saved.PlaceJoin, saved.PlaceWords, saved.Result));
        Assert.Contains("Changed DATABASE_URL in .env.newsletter · Approved by you", saved.RowName, StringComparison.Ordinal);
        Assert.Equal(("Offered a value it supplied", "Denied"), (offered.Action, offered.Result));

        var replaced = Row(saved.Source with { Reason = "a person saved it" + RequestRecords.InPlaceOfAnother });
        Assert.Contains("Replaced DATABASE_URL in .env.newsletter · Approved by you", replaced.RowName, StringComparison.Ordinal);
    }

    /// <summary>The end of an Allow until locked is its own muted row in Activity, never a release.</summary>
    [Fact]
    public void The_end_of_an_Allow_until_locked_says_it_ended()
    {
        var row = Row(Entry("access_change", "granted", "until-locked-ended") with { Entry = "work/github", Field = "password" });

        Assert.Equal(("Ended", LogTone.Muted), (row.Result, row.Tone));
    }

    /// <summary>A login filled at the person's pick in a page says so; an old line asking again before a fill still reads.</summary>
    [Fact]
    public void A_browser_fill_picked_in_the_page_says_so_and_an_old_unallow_line_still_reads()
    {
        var picked = Row(Entry("browser", "granted", "picked") with { Field = "fill", Entry = "web/GitHub" });
        var unallow = Row(Entry("browser", "granted", "removed") with { Field = "unallow" });

        Assert.Equal(("Filled a login", "You picked it in the page", LogTone.Ok), (picked.Action, picked.Result, picked.Tone));
        Assert.Equal("Asks again before filling", unallow.Action);
    }

    /// <summary>A browser's code fill, generated password and writes each say what was done, and an answer in the page says it was the person's there.</summary>
    [Theory]
    [InlineData("code", "picked", "Filled a one-time code", "You picked it in the page")]
    [InlineData("generate", "answered", "Generated a password", "You answered in the page")]
    [InlineData("save", "answered", "Saved a login", "You answered in the page")]
    [InlineData("save", "saved-unasked", "Saved a login", "Saved by itself")]
    [InlineData("save", "prompt", "Saved a login", "Allowed once")]
    [InlineData("update", "answered", "Updated a password", "You answered in the page")]
    [InlineData("draft", "answered", "Kept a draft login", "You answered in the page")]
    [InlineData("discard", "answered", "Removed a draft login", "You answered in the page")]
    [InlineData("undo", "answered", "Undid a save or update", "You answered in the page")]
    public void A_browser_s_code_generated_password_and_writes_say_what_was_done(string field, string method, string action, string result)
    {
        var row = Row(Entry("browser", "granted", method) with { Field = field, Entry = "web/GitHub" });

        Assert.Equal((action, result, LogTone.Ok), (row.Action, row.Result, row.Tone));
    }

    /// <summary>A run of a project's dev set names the project and the stage, never the <c>env/&lt;project&gt;</c> group.</summary>
    [Fact]
    public void A_dev_run_names_its_project_and_stage()
    {
        var row = Row(Entry("run", "granted", "prompt") with { Entry = "env/acme-api" });

        Assert.Equal("acme-api · dev", row.WhereInFull);
    }

    /// <summary>A Run or an Open terminal started at the person's press in the app says which, apart from an answer on a card.</summary>
    [Fact]
    public void A_run_pressed_in_the_app_says_so()
    {
        var pressed = Row(Entry("run", "granted", "pressed") with { Entry = "env/acme-api/dev", Reason = "2 variable(s), pressed in the app" });
        var terminal = Row(Entry("run", "granted", "pressed") with { Entry = "env/acme-api/dev", Reason = "2 variable(s)" + RequestRecords.OpenTerminalPressed });

        Assert.Equal(("You pressed Run", LogTone.Ok), (pressed.Result, pressed.Tone));
        Assert.Equal(("You pressed Open terminal", LogTone.Ok), (terminal.Result, terminal.Tone));
    }

    /// <summary>
    /// The browser's line is the person's, in the browser its pairing names, and its detail names the extension and the
    /// pairing, never an agent; a page's list of logins is a lookup and a fill is not.
    /// </summary>
    [Fact]
    public void A_browser_line_reads_as_you_in_your_browser_and_only_a_pages_list_is_a_lookup()
    {
        var browser = Entry("browser", "granted", "prompt") with { Client = "Chrome on studio", Label = "Chrome on studio", Name = "kabnajpeogcbndlfgibmhiichfkgpdla" };
        var fill = Row(browser with { Field = "fill", Entry = "web/GitHub" });
        var lookup = Row(browser with { Field = "list", Method = "exposure", Reason = "listed 2 login(s) by name, no password, on https://github.com" });
        var unnamed = Row(browser with { Field = "pair", Decision = "denied", Label = string.Empty, Client = string.Empty });
        var removed = Row(browser with { Field = "remove", Method = "removed" });

        Assert.Equal(("Chrome on studio", true, true, false), (fill.Actor, fill.UnderYou, fill.ByBrowser, fill.IsLookup));
        Assert.Equal(("Listed logins by name", true, true), (lookup.Action, lookup.ByBrowser, lookup.IsLookup));
        Assert.Equal("Your browser", unnamed.Actor);
        Assert.Equal((LogRow.You, true, false), (removed.Actor, removed.UnderYou, removed.ByBrowser));
        Assert.Contains("extension kabnajpeogcbndlfgibmhiichfkgpdla, pairing Chrome on studio", fill.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("agent", fill.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_continued_fill_and_a_sign_in_frame_s_trust_say_so()
    {
        var continued = Row(Entry("browser", "granted", "continued") with { Field = "fill", Entry = "web/GitHub" });
        var trusted = Row(Entry("browser", "granted", "prompt") with { Field = "trust" });
        var refused = Row(Entry("browser", "denied", "prompt") with { Field = "trust" });
        var removed = Row(Entry("browser", "granted", "removed") with { Field = "trust" });

        Assert.Equal(("Filled a login", "Continued your pick", LogTone.Ok), (continued.Action, continued.Result, continued.Tone));
        Assert.Equal("Allowed a sign-in frame", trusted.Action);
        Assert.Equal(("Asked to allow a sign-in frame", LogTone.Danger), (refused.Action, refused.Tone));
        Assert.Equal("Stopped allowing a sign-in frame", removed.Action);

        // Each is the person's, in their browser but for the trust they removed in keypaste, and none is a lookup to hide.
        Assert.All([continued, trusted, refused], row => Assert.Equal((true, true, false), (row.UnderYou, row.ByBrowser, row.IsLookup)));
        Assert.Equal((LogRow.You, true, false, false), (removed.Actor, removed.UnderYou, removed.ByBrowser, removed.IsLookup));
    }

    [Fact]
    public void A_refusal_is_denied_in_danger()
    {
        var row = Row(Entry("request_credential", "denied", "prompt") with { Entry = "Work/github", Field = "username" });

        Assert.Equal("Denied", row.Result);
        Assert.Equal(LogTone.Danger, row.Tone);
        Assert.Equal("github · username", row.Secrets);
        Assert.Equal("Work", row.WhereInFull);
        Assert.True(row.Denied);
    }

    /// <summary>A merge the app saved reads as the app merging another program's save, naming what it merged, and is no agent's request.</summary>
    [Fact]
    public void A_merge_reads_as_the_app_merging_another_programs_save()
    {
        var row = Row(Entry("vault_merge", "granted", "merged") with
        {
            Client = "keypaste app",
            Name = string.Empty,
            Entries = ["env/billing/STRIPE_KEY"],
            Reason = "merged another program's save with the changes this copy held, and saved it: 1 item changed in both copies",
        });

        Assert.Equal("Merged another program's save", row.Action);
        Assert.Equal("Merged", row.Result);
        Assert.Equal(LogTone.Muted, row.Tone);
        Assert.Equal("keypaste app", row.Actor);
        Assert.Equal("STRIPE_KEY", row.Secrets);
        Assert.Equal("env/billing", row.WhereInFull);
        Assert.False(row.Denied);
    }

    /// <summary>A terminal's lookup released nothing but whether the item exists, so it is drawn as neither an allow nor a refusal.</summary>
    [Fact]
    public void A_terminal_s_lookup_is_a_muted_answer()
    {
        var row = Row(Entry("item_exists", "granted", "looked-up") with { Entry = "Work/new", Client = "keypaste", Name = "keypaste", Reason = "a terminal asked whether the item exists: it does not" });

        Assert.Equal(("Asked from a terminal whether it exists", "Answered", LogTone.Muted), (row.Action, row.Result, row.Tone));
        Assert.False(row.Denied);
    }

    /// <summary>Nobody refused a prompt nobody answered, so it is not drawn as a person's refusal, though it was one.</summary>
    [Fact]
    public void A_prompt_nobody_answered_is_a_muted_refusal()
    {
        var row = Row(Entry("request_credential", "denied", "timed-out") with { Entry = "Work/github", Field = "password" });

        Assert.Equal("No answer", row.Result);
        Assert.Equal(LogTone.Muted, row.Tone);
        Assert.True(row.Denied);
    }

    /// <summary>A card closes when its agent gives up, so its line says that rather than that the person refused.</summary>
    [Fact]
    public void A_request_its_agent_gave_up_on_says_so()
    {
        var row = Row(Entry("request_credential", "denied", "cancelled") with { Entry = "Work/github", Field = "password", Reason = ApprovalAnswers.StoppedWaiting });

        Assert.Equal("Agent stopped waiting", row.Result);
        Assert.Equal(LogTone.Muted, row.Tone);
        Assert.True(row.Denied);
    }

    [Fact]
    public void A_token_run_1_0_0_logged_is_named_by_its_token_and_lists_what_it_injected()
    {
        var row = Row(Entry("run", "granted", "token") with
        {
            Client = "keypaste run --token",
            Entry = "env/acme-api/staging",
            Reason = "token t1 'ci-github-actions': 4 variable(s)",
            Entries = ["env/acme-api/staging/A", "env/acme-api/staging/B", "env/acme-api/staging/C", "env/acme-api/staging/D"],
        });

        Assert.Equal("ci-github-actions", row.Actor);
        Assert.Equal("Ran with", row.Action);
        Assert.Equal("4 secrets", row.Secrets);
        Assert.Equal("acme-api · staging", row.WhereInFull);
        Assert.Equal("Token", row.Result);
        Assert.Equal(LogTone.Info, row.Tone);
        Assert.False(row.UnderYou);
    }

    [Fact]
    public void An_earlier_share_names_the_command_it_holds_and_not_who_and_stays_under_You()
    {
        var row = Row(Entry("share", "granted", "share-created") with { Client = "keypaste share", Entry = "env/acme-api/dev/STRIPE_SECRET_KEY", Field = "password" });

        Assert.Equal("keypaste share", row.Actor);
        Assert.Equal("Shared", row.Action);
        Assert.Equal("STRIPE_SECRET_KEY", row.Secrets);
        Assert.Equal("Shared", row.Result);
        Assert.Equal(LogTone.Muted, row.Tone);
        Assert.True(row.UnderYou);
    }

    /// <summary>A share reads as a link for its lifetime (A40), read back through the core's own reason format; who it went to stays in the chosen row's account.</summary>
    [Fact]
    public void A_share_reads_as_a_link_for_its_lifetime_and_keeps_its_recipient()
    {
        var at = _now.AddMinutes(-8);
        var info = new ShareInfo("3a11", "env/acme-api/dev/STRIPE_SECRET_KEY", "password", "maya@acme.dev", at, at.AddHours(24), 1, Passphrase: true, "https://api.keypaste.com");
        var row = Row(Entry("share", "granted", "share-created") with { Entry = info.What, Field = "password", Reason = ShareAuditReason.Created(info) });

        Assert.Equal("Shared STRIPE_SECRET_KEY as a link · 24 hours", row.Sentence);
        Assert.Equal("24 hours", row.Result);
        Assert.Equal("maya@acme.dev", row.WhereInFull);
        Assert.EndsWith("maya@acme.dev", row.Subject, StringComparison.Ordinal);
    }

    /// <summary>A change to an agent's settings reads as made only when it was; one refused or unanswered was only asked for, as a run reads.</summary>
    [Theory]
    [InlineData("granted", "prompt", "Changed settings")]
    [InlineData("granted", "narrowing", "Changed settings")]
    [InlineData("denied", "prompt", "Asked to change settings")]
    [InlineData("denied", "timed-out", "Asked to change settings")]
    [InlineData("denied", "cooldown", "Asked to change settings")]
    public void A_settings_change_reads_as_made_only_when_it_was(string decision, string method, string action)
    {
        var row = Row(Entry("access_change", decision, method) with { Reason = "a person confirmed it (claude-code: mode automatic)" });

        Assert.Equal(action, row.Action);
    }

    [Fact]
    public void A_listing_names_no_secret()
    {
        var row = Row(Entry("list_entry_names", "granted", "exposure"));

        Assert.Equal("Listed names", row.Action);
        Assert.Equal("names only", row.Secrets);
        Assert.True(row.NamesOnly);
        Assert.Equal("Allowed by rule", row.Result);
    }

    /// <summary>The time says its day and the minute, as DESIGN 211 draws it; the second is kept in the full time.</summary>
    [Fact]
    public void The_time_says_its_day_and_the_minute()
    {
        var today = Row(Entry("request_credential", "granted", "prompt") with { At = _now.AddSeconds(-7) });
        var earlier = Row(Entry("request_credential", "granted", "prompt") with { At = _now.AddDays(-3) });

        Assert.Equal("Today 14:39", today.Time);
        Assert.EndsWith(" 14:40", earlier.Time, StringComparison.Ordinal);
        Assert.DoesNotContain("Today", earlier.Time, StringComparison.Ordinal);
        Assert.Equal(new DateTime(2026, 7, 25), earlier.Date);
        Assert.Equal("2026-07-28 14:39:53", today.When);
    }

    [Fact]
    public void A_row_the_chain_does_not_vouch_for_is_marked_and_says_so()
    {
        var row = Row(Entry("request_credential", "granted", "prompt"), verified: false);

        Assert.True(row.Unverified);
        Assert.StartsWith(LogRow.UnverifiedWords, row.Detail, StringComparison.Ordinal);
    }

    private sealed class UtcClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class ZonedClock(DateTimeOffset now, TimeZoneInfo zone) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;

        public override TimeZoneInfo LocalTimeZone => zone;
    }

    [Fact]
    public void A_days_folded_lookups_and_removed_days_read_as_counts()
    {
        var summary = Row(Entry(AuditTools.Summary, "denied", "folded") with
        {
            Summary = new AuditSummary("2026-06-01", "2026-06-01T09:00:00.000Z", "2026-06-01T17:00:00.000Z", [new AuditFoldCount(AuditTools.List, AuditDecision.Denied, 4)], new string('a', 64)),
        });
        var removal = Row(Entry(AuditTools.Removed, "denied", "expired") with
        {
            Client = string.Empty,
            Removal = new AuditRemoval("2025-01-01", "2025-07-27", 120, new string('b', 64)),
        });

        Assert.Equal(("Looked up, in one line for the day", "4 lookups on 2026-06-01: 4 listings, 4 refused", "Summary", LogTone.Muted), (summary.Action, summary.Secrets, summary.Result, summary.Tone));
        Assert.Equal(("keypaste", "Removed older days", "120 requests from 2025-01-01 to 2025-07-27 removed", "Removed"), (removal.Actor, removal.Action, removal.Secrets, removal.Result));
    }

    /// <summary>A day of the browser's lookups folded into one line reads as the person's, in that browser, in the words an agent's day reads in.</summary>
    [Fact]
    public void A_folded_browser_day_reads_as_that_browser()
    {
        var row = Row(Entry(AuditTools.Summary, "granted", "folded") with
        {
            Client = "Chrome on studio",
            Label = "Chrome on studio",
            Name = "kabnajpeogcbndlfgibmhiichfkgpdla",
            Summary = new AuditSummary("2026-06-01", "2026-06-01T09:00:00.000Z", "2026-06-01T17:00:00.000Z", [new AuditFoldCount(AuditTools.Browser, AuditDecision.Granted, 14)], new string('a', 64)),
        });

        Assert.Equal("Chrome on studio · 14 lookups on 2026-06-01", $"{row.Actor} · {row.Subject}");
        Assert.Equal(("Looked up, in one line for the day", "Summary", LogTone.Muted), (row.Action, row.Result, row.Tone));
        Assert.Equal((true, true, true), (row.UnderYou, row.ByBrowser, row.IsLookup));
        Assert.Contains("extension kabnajpeogcbndlfgibmhiichfkgpdla, pairing Chrome on studio", row.Detail, StringComparison.Ordinal);
    }

    /// <summary>
    /// A40's one sentence a row: what was done, the value in mono by its field and the item it is in, then what came of it, so a value
    /// used and one only asked for read apart; an item whose value is its password reads by its name alone.
    /// </summary>
    [Theory]
    [InlineData("granted", "prompt", "keypaste-services/.env.newsletter", "DATABASE_URL", "Used DATABASE_URL from .env.newsletter · Allowed once")]
    [InlineData("denied", "prompt", "keypaste-services/.env.newsletter", "DATABASE_URL", "Asked for DATABASE_URL from .env.newsletter · Denied")]
    [InlineData("denied", "timed-out", "keypaste-services/.env.newsletter", "RESEND_API_KEY", "Asked for RESEND_API_KEY from .env.newsletter · No answer")]
    [InlineData("granted", "prompt", "env/acme-api/dev/DATABASE_URL", "password", "Used DATABASE_URL · Allowed once")]
    public void A_row_reads_as_one_sentence_with_its_value_and_result(string decision, string method, string entry, string field, string sentence)
    {
        var row = Row(Entry("request_credential", decision, method) with { Entry = entry, Field = field });

        Assert.Equal(sentence, row.Sentence);
        Assert.True(row.ByAgent);
    }

    /// <summary>The space after the verb is the interface face's, so the value in mono starts where a word would, and the item follows it in mono.</summary>
    [Fact]
    public void A_rows_value_and_item_are_its_mono_words()
    {
        var row = Row(Entry("request_credential", "granted", "prompt") with { Entry = "keypaste-services/.env.newsletter", Field = "DATABASE_URL" });

        Assert.Equal(("Used ", "DATABASE_URL", " from ", ".env.newsletter", " · Allowed once", string.Empty), (row.Verb, row.SubjectWords, row.PlaceJoin, row.PlaceWords, row.OkWords, row.DangerWords));
    }
}
