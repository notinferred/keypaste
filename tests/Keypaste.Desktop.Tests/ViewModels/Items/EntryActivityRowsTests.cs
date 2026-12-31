using System.Collections.Concurrent;
using Keypaste.Core;
using Keypaste.Core.Activity;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.Browser;
using Keypaste.Core.Home;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Items;

/// <summary>
/// The Secrets rows' dot and last-used time, and the detail's Agents card, read from this
/// vault's audit lines and what the authority holds now. Never a value.
/// </summary>
[Trait("Level", "Integration")]
public sealed class EntryActivityRowsTests
{
    private static readonly TimeSpan _connect = TimeSpan.FromSeconds(10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(30, "30m ago", true)]
    [InlineData(180, "3h ago", false)]
    public async Task LastUsedText_FollowsThisVaultsGrantedLines(int minutesAgo, string text, bool recent)
    {
        await using var app = await App.StartAsync();
        app.Audit("example", app.Authority.Session.Identity!.Key, ago: TimeSpan.FromMinutes(minutesAgo));

        using var screen = app.Screen();
        var row = screen.Entries.Rows.Single(entry => entry.Path == "example");

        Assert.Equal(recent, row.IsRecent);
        Assert.Equal(!recent, row.IsIdle);
        Assert.Equal(text, row.LastUsedText);
    }

    /// <summary>An agent's release marks the row and says so in its name; the person's browser filling it marks nothing.</summary>
    [Fact]
    public async Task An_agents_release_marks_the_row_with_words_and_a_browser_fill_does_not()
    {
        await using var app = await App.StartAsync();
        var key = app.Authority.Session.Identity!.Key;
        Assert.True(app.Authority.Session.Write(vault => { vault.AddEntry(new VaultEntry { Title = "filled" }); return true; }, _ => true).Problem("add it") is null);
        app.Audit("example", key, ago: TimeSpan.FromMinutes(30));
        app.Fill("filled", key, ago: TimeSpan.FromMinutes(30));

        using var screen = app.Screen();
        var released = screen.Entries.Rows.Single(entry => entry.Path == "example");
        var filled = screen.Entries.Rows.Single(entry => entry.Path == "filled");

        Assert.True(released.HasAgentMark);
        Assert.Equal("An agent used it: 30m ago", released.AgentMarkWords);
        Assert.Contains("An agent used it: 30m ago", released.ToString(), StringComparison.Ordinal);
        Assert.False(filled.HasAgentMark);
        Assert.DoesNotContain("An agent", filled.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SortingByRecent_ReadsTimesNotWords_AndWhatWasNeverUsedStaysLast()
    {
        await using var app = await App.StartAsync();
        var key = app.Authority.Session.Identity!.Key;
        Assert.True(app.Authority.Session.Write(
            vault =>
            {
                vault.AddEntry(new VaultEntry { Title = "days" });
                vault.AddEntry(new VaultEntry { Title = "minutes" });
                vault.AddEntry(new VaultEntry { Title = "never" });
                return true;
            },
            _ => true).Problem("add them") is null);
        app.Audit("days", key, ago: TimeSpan.FromDays(3));
        app.Audit("minutes", key, ago: TimeSpan.FromMinutes(30));
        app.Person.Answer = ApprovalAnswer.ApprovedOnce;
        Assert.Equal(AuditMethod.Prompt, (await app.RequestAsync())!.Method);

        using var screen = app.Screen();
        var entries = screen.Entries;

        // Recent, most recent first, is the list's own order.
        Assert.Equal(new TableOrder(TableStates.Recent, Descending: true), entries.Table.Order);
        Assert.Equal(["example", "minutes", "days"], entries.Rows.Take(3).Select(row => row.Title));
        Assert.Equal("never", entries.Rows[^1].Title);

        entries.Table.Press(TableStates.Recent);
        Assert.Equal(["days", "minutes", "example"], entries.Rows.Take(3).Select(row => row.Title));
        Assert.Equal("never", entries.Rows[^1].Title);
    }

    /// <summary>A use read while the list is sorted by Recent moves its row, under a query and once the query is cleared.</summary>
    [Fact]
    public async Task SortingByRecent_FollowsAUseReadAfterTheListIsSorted()
    {
        await using var app = await App.StartAsync();
        var key = app.Authority.Session.Identity!.Key;
        Assert.True(app.Authority.Session.Write(
            vault =>
            {
                vault.AddEntry(new VaultEntry { Title = "alpha days" });
                vault.AddEntry(new VaultEntry { Title = "alpha minutes" });
                return true;
            },
            _ => true).Problem("add them") is null);
        app.Audit("alpha days", key, ago: TimeSpan.FromDays(3));
        app.Audit("alpha minutes", key, ago: TimeSpan.FromMinutes(30));

        using var screen = app.Screen();
        var entries = screen.Entries;
        entries.Search = "alpha";
        Assert.Equal(["alpha minutes", "alpha days"], entries.Rows.Select(row => row.Title));

        app.Audit("alpha days", key, ago: TimeSpan.FromMinutes(1));
        screen.Activity.Refresh();
        Assert.Equal(["alpha days", "alpha minutes"], entries.Rows.Select(row => row.Title));

        entries.Search = string.Empty;
        Assert.Equal(["alpha days", "alpha minutes", "example"], entries.Rows.Select(row => row.Title));
    }

    /// <summary>A line that passes the horizon on a refresh that read nothing new is dropped, though the last fold is reused until lines change.</summary>
    [Fact]
    public async Task ALinePastTheHorizon_IsDropped_WhenNoNewLineWasRead()
    {
        await using var app = await App.StartAsync();
        app.Audit("example", app.Authority.Session.Identity!.Key, ago: EntryActivitySource.Horizon - TimeSpan.FromMinutes(1));

        using var screen = app.Screen();
        var row = screen.Entries.Rows.Single(entry => entry.Path == "example");
        screen.Activity.Refresh();
        Assert.NotEqual("never", row.LastUsedText);

        app.Clock.Advance(TimeSpan.FromMinutes(2));
        screen.Activity.Refresh();
        Assert.Equal("never", screen.Entries.Rows.Single(entry => entry.Path == "example").LastUsedText);
    }

    /// <summary>
    /// Of two items sharing a name, each row and card shows only what names its own UUID: a line naming the path alone,
    /// as an older line does, is neither's, and one naming an item is that item's.
    /// </summary>
    [Fact]
    public async Task TwoItemsOfOneName_ShowOnlyWhatIsRecordedForEachItem()
    {
        await using var app = await App.StartAsync();
        var key = app.Authority.Session.Identity!.Key;
        Assert.True(app.Authority.Session.Write(
            vault =>
            {
                vault.AddEntry(new VaultEntry { Title = "example", Username = "second" });
                return true;
            },
            _ => true).Problem("add the second") is null);

        string second;
        using (var first = app.Screen())
        {
            second = first.Entries.Rows.Single(entry => entry.Path == "example" && entry.Username == "second").Uuid;
        }

        app.Audit("example", key, ago: TimeSpan.FromDays(3));
        app.Audit("example", key, ago: TimeSpan.FromMinutes(30), item: second);

        using var screen = app.Screen();
        var rows = screen.Entries.Rows.Where(entry => entry.Path == "example").ToList();
        var named = rows.Single(row => row.Uuid == second);
        var other = rows.Single(row => row.Uuid != second);

        Assert.Equal(("30m ago", true), (named.LastUsedText, named.IsRecent));
        Assert.Equal(("never", true), (other.LastUsedText, other.IsIdle));

        screen.Entries.Selected = named;
        Assert.True(screen.Entries.Detail!.SharesItsName);
        Assert.Single(screen.Entries.Detail.AgentAccess!.Clients);

        screen.Entries.Selected = other;
        Assert.Empty(screen.Entries.Detail!.AgentAccess!.Clients);
    }

    /// <summary>What was recorded for an item goes with it when it is renamed, and an item that takes the name starts with none of it.</summary>
    [Fact]
    public async Task ARenamedItem_KeepsWhatIsRecordedForIt_AndTheNextOfItsNameHasNone()
    {
        await using var app = await App.StartAsync();
        string item;
        using (var before = app.Screen())
        {
            item = before.Entries.Rows.Single(entry => entry.Path == "example").Uuid;
        }

        app.Audit("example", app.Authority.Session.Identity!.Key, ago: TimeSpan.FromMinutes(30), item: item);
        Assert.True(app.Authority.Session.Write(
            vault =>
            {
                Assert.Equal(OrganizeOutcome.Renamed, vault.RenameEntry(new EntryName(string.Empty, "example"), "renamed", out _));
                vault.AddEntry(new VaultEntry { Title = "example" });
                return true;
            },
            _ => true).Problem("rename it") is null);

        using var screen = app.Screen();
        Assert.Equal("30m ago", screen.Entries.Rows.Single(entry => entry.Path == "renamed").LastUsedText);
        Assert.Equal("never", screen.Entries.Rows.Single(entry => entry.Path == "example").LastUsedText);
    }

    /// <summary>A field an agent was released lately carries the agent mark, the item's own password row too, and says so; other rows don't.</summary>
    [Fact]
    public async Task A_field_an_agent_was_released_lately_is_marked_the_password_row_too()
    {
        await using var app = await App.StartAsync();
        var key = app.Authority.Session.Identity!.Key;
        app.Audit("example", key, label: "cursor", ago: TimeSpan.FromMinutes(5));

        using var screen = app.Screen();
        screen.Entries.Selected = screen.Entries.Rows.Single(entry => entry.Path == "example");
        var detail = screen.Entries.Detail!;

        Assert.True(detail.PasswordHasAgentMark, "the password an agent was given carries no mark");
        Assert.False(detail.UsernameHasAgentMark);
        Assert.False(detail.UrlHasAgentMark);
        Assert.False(detail.NotesHasAgentMark);
        Assert.Equal("An agent used it: recently", Resources.Strings.AnAgentUsedItRecently);
    }

    /// <summary>
    /// The person's browser filling a login is a use of the item, so its row's last use moves, but no agent received it,
    /// so the Agents card stays away; an agent's release afterwards moves both.
    /// </summary>
    [Fact]
    public async Task ABrowserFill_MovesTheRowsLastUse_AndAddsNothingToAgentAccess()
    {
        await using var app = await App.StartAsync();
        var key = app.Authority.Session.Identity!.Key;
        app.Fill("example", key, ago: TimeSpan.FromMinutes(30));

        using (var screen = app.Screen())
        {
            var row = screen.Entries.Rows.Single(entry => entry.Path == "example");
            Assert.Equal(("30m ago", true), (row.LastUsedText, row.IsRecent));

            screen.Entries.Selected = row;
            Assert.False(screen.Entries.Detail!.ShowsAgentAccess);
            Assert.Empty(screen.Entries.Detail.AgentAccess!.Clients);
        }

        app.Audit("example", key, label: "cursor", ago: TimeSpan.FromMinutes(5));

        using (var screen = app.Screen())
        {
            var row = screen.Entries.Rows.Single(entry => entry.Path == "example");
            Assert.Equal("5m ago", row.LastUsedText);

            screen.Entries.Selected = row;
            Assert.Equal(["cursor · 5 minutes ago · once"], screen.Entries.Detail!.AgentLines);
        }
    }

    /// <summary>
    /// The card belongs to an item agents can see: with nothing released and no bridge attached it is
    /// absent, a bridge whose agent's settings do not reach the item leaves it absent, and one whose
    /// settings do brings it, saying which agent can see the item.
    /// </summary>
    [Fact]
    public async Task TheAgentAccessCard_ShowsOnceAnAgentThatCanSeeTheItemIsAttached()
    {
        await using var app = await App.StartAsync();

        using (var screen = app.Screen())
        {
            screen.Entries.Selected = screen.Entries.Rows.Single(entry => entry.Path == "example");
            Assert.False(screen.Entries.Detail!.ShowsAgentAccess);
        }

        await using (await app.AttachBridgeAsync(TempVault.Agent))
        {
            using var screen = app.Screen();
            screen.Entries.Selected = screen.Entries.Rows.Single(entry => entry.Path == "example");
            Assert.True(screen.Entries.Detail!.ShowsAgentAccess);
            Assert.Equal("ci-probe can see it · nothing released", screen.Entries.Detail.AgentAccessSummary);
        }
    }

    /// <summary>A pattern kept from an earlier keypaste matches the title the vault holds, so the warning a rename out of it gives names that one, whatever the page shows a variable by.</summary>
    [Fact]
    public async Task A_variables_rename_warning_names_the_title_agents_see()
    {
        await using var app = await App.StartAsync();
        var vault = app.Authority.Session.Unlocked!;
        Assert.Null(new EnvStore(vault).Set("billing", "dev", "STRIPE_KEY", "sk-test").Refusal);
        Assert.Null(new EnvStore(vault).Set("billing", "prod", "STRIPE_KEY", "sk-live").Refusal);
        vault.Save();
        Assert.True(app.Authority.ChangeRules(TempVault.Agent, rules => rules with
        {
            Sentences = rules.Sentences with
            {
                Seen =
                [
                    new SightSentence(AccessStatement.NewId(), Who.AllAgents, AccessPlace.Everywhere, Sight.Unlisted),
                    new SightSentence(AccessStatement.NewId(), Who.AllAgents, new AccessPlace { Pattern = "**/STRIPE_KEY*" }, Sight.Shown),
                ],
            },
        }).Changed);

        await using (await app.AttachBridgeAsync(TempVault.Agent))
        {
            using var screen = app.Screen();
            screen.Entries.Search = "STRIPE_KEY (2)";
            screen.Entries.Selected = Assert.Single(screen.Entries.Rows);
            var detail = screen.Entries.Detail!;
            Assert.Equal("STRIPE_KEY", detail.DisplayTitle);
            detail.EditCommand.Press();
            detail.DraftTitle = "STRIPE_KEY_LIVE";
            Assert.Null(detail.RenameAgentNote);

            detail.DraftTitle = "STRIPE_LIVE_KEY";

            Assert.StartsWith("ci-probe sees STRIPE_KEY (2) by its title", detail.RenameAgentNote, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task TheAgentAccessCard_ListsClientsNewestFirst()
    {
        await using var app = await App.StartAsync();
        app.Audit("example", app.Authority.Session.Identity!.Key, label: "cursor", ago: TimeSpan.FromMinutes(15));
        app.Audit("example", app.Authority.Session.Identity.Key, label: "claude-code", ago: TimeSpan.FromMinutes(5));
        app.Audit("example", "ffffffffffffffff", label: "elsewhere", ago: TimeSpan.FromMinutes(1));

        using var screen = app.Screen();
        screen.Entries.Selected = screen.Entries.Rows.Single(entry => entry.Path == "example");
        var access = screen.Entries.Detail!.AgentAccess!;

        Assert.Equal(["claude-code", "cursor"], access.Clients.Select(client => client.Client));

        // Each client is one line with its time and count, so the summary that would name the first again steps aside.
        Assert.Equal("claude-code", screen.Entries.Detail.AgentAccessSummary);
        Assert.False(screen.Entries.Detail.ShowsAgentAccessSummary);
        Assert.Equal(["claude-code · 5 minutes ago · once", "cursor · 15 minutes ago · once"], screen.Entries.Detail.AgentLines);
    }

    /// <summary>
    /// With a post, the first read of the whole log runs off the post's thread: nothing is built until its picture is posted,
    /// and the interval starts only once that picture is built.
    /// </summary>
    [Fact]
    public async Task TheFirstRead_RunsOffThePostsThread_AndPostsItsPicture()
    {
        await using var app = await App.StartAsync();
        var key = app.Authority.Session.Identity!.Key;
        app.Audit("example", key, ago: TimeSpan.FromMinutes(30));
        var posted = new ConcurrentQueue<Action>();
        var changed = 0;

        using var activity = new EntryActivitySource(app.Authority, KeypasteHome.AuditPath(app.Fixture.Home), key, app.Clock, posted.Enqueue);
        activity.Changed += (_, _) => changed++;
        Assert.Null(activity.Current);

        await WaitUntilAsync(() => !posted.IsEmpty);
        Assert.True(posted.TryDequeue(out var first));
        app.Clock.Advance(EntryActivitySource.Interval);
        Assert.Empty(posted);

        first();
        Assert.Equal(1, changed);
        Assert.Equal(EntryUseState.Recent, activity.Current!.Use(new EntryName(string.Empty, "example")).State);

        app.Clock.Advance(EntryActivitySource.Interval);
        Assert.Single(posted);
    }

    /// <summary>A newly kept ID can bring earlier lines back, even when the first picture is still waiting to be posted.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_changed_vault_id_posts_the_reread_instead_of_reading_the_log_on_the_screen(bool firstPending)
    {
        await using var app = await App.StartAsync();
        var session = app.Authority.Session;
        var key = session.Identity!.Key;
        var access = session.ReadAccess(session.Unlocked!)!;
        var item = new EntryName(string.Empty, "example");
        app.Audit("example", "ffffffffffffffff", vaultId: Assert.IsType<string>(access.Vault));

        var posted = new ConcurrentQueue<Action>();
        var path = KeypasteHome.AuditPath(app.Fixture.Home);
        using var activity = new EntryActivitySource(app.Authority, path, key, app.Clock, posted.Enqueue);
        await WaitUntilAsync(() => !posted.IsEmpty);
        Assert.True(posted.TryDequeue(out var first));
        if (!firstPending)
        {
            first();
            Assert.Null(activity.Current!.Use(item).LastUsed);
        }

        Assert.True(app.Authority.ChangeRules(TempVault.Agent, rules => rules with { Sentences = access.Sentences }).Changed);
        var changed = 0;
        activity.Changed += (_, _) => changed++;
        if (firstPending)
        {
            first();
        }

        activity.Refresh();
        Assert.Equal(0, changed);
        await WaitUntilAsync(() => !posted.IsEmpty);
        Assert.True(posted.TryDequeue(out var reread));
        Assert.Empty(posted);

        // The posted work must already have the earlier line when it reaches the screen.
        File.Move(path, path + ".away");
        try
        {
            reread();
        }
        finally
        {
            File.Move(path + ".away", path);
        }

        Assert.Equal(1, changed);
        Assert.Equal(AppClock.Start, activity.Current!.Use(item).LastUsed);
    }

    private static Task WaitUntilAsync(Func<bool> condition) =>
        Eventually.HoldsAsync(condition, _connect, "the condition never held");

    private sealed class Screen(EntryActivitySource activity, ClipboardCountdown countdown, EntriesViewModel entries) : IDisposable
    {
        internal EntryActivitySource Activity { get; } = activity;

        internal EntriesViewModel Entries { get; } = entries;

        public void Dispose()
        {
            Entries.Dispose();
            countdown.Dispose();
            Activity.Dispose();
        }
    }

    private sealed class App : IAsyncDisposable
    {
        private readonly ApproverClient _client;

        private App(TempVault fixture, ManualClock clock, Person person, AppAuthority authority, ApproverClient client, string session)
        {
            Fixture = fixture;
            Clock = clock;
            Person = person;
            Authority = authority;
            _client = client;
            Session = session;
        }

        internal TempVault Fixture { get; }

        internal ManualClock Clock { get; }

        internal Person Person { get; }

        internal AppAuthority Authority { get; }

        internal string Session { get; }

        internal static async Task<App> StartAsync()
        {
            var fixture = new TempVault();
            fixture.Sees();
            var clock = new ManualClock(AppClock.Start);
            var person = new Person();
#pragma warning disable CA2000
            var authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home), null, () => person);
#pragma warning restore CA2000

            using (var master = TempVault.Secret(TempVault.Password))
            {
                Assert.Equal(UnlockOutcome.Opened, authority.Session.TryUnlock(fixture.Path_, master.Value));
            }

            var serving = Assert.IsType<AuthorityStatus.Serving>(authority.Status);
            var client = await ApproverClient.TryConnectAsync(serving.Endpoint, _connect, Token);
            Assert.NotNull(client);
            Assert.True((await client.AttachAsync(new AttachRequest(fixture.Path_), Token))!.Attached);

            return new App(fixture, clock, person, authority, client, serving.Session);
        }

        internal Screen Screen()
        {
#pragma warning disable CA2000
            var activity = new EntryActivitySource(Authority, KeypasteHome.AuditPath(Fixture.Home), Authority.Session.Identity!.Key, Clock);
            var countdown = new ClipboardCountdown(new FakeClipboard(), new ManualClock(AppClock.Start));
            return new Screen(activity, countdown, new EntriesViewModel(Authority.Session, countdown, activity));
#pragma warning restore CA2000
        }

        /// <summary>A bridge attached as <paramref name="label"/>'s, its line showing it nothing, as setup writes one.</summary>
        internal async Task<ApproverClient> AttachBridgeAsync(string label)
        {
            var serving = Assert.IsType<AuthorityStatus.Serving>(Authority.Status);
            var bridge = await ApproverClient.TryConnectAsync(serving.Endpoint, _connect, Token);
            Assert.NotNull(bridge);
            var request = new AttachRequest(Fixture.Path_) { Client = new AttachClient("claude", "2.0", label) };
            Assert.True((await bridge.AttachAsync(request, Token))!.Attached);
            return bridge;
        }

        internal async Task<CredentialReply?> RequestAsync()
        {
            await using var bridge = await AttachBridgeAsync("ci-probe");
            return await bridge.RequestAsync(
                new CredentialRequest
                {
                    Entry = "example",
                    Field = "password",
                    Reason = "deploy",
                    Exposure = ["**"],
                    ClientName = "claude-code",
                    ClientLabel = "ci-probe",
                    Vault = Fixture.Path_,
                    Session = Session,
                },
                Token);
        }

        /// <summary>Appends a granted line written <paramref name="ago"/> before now, with a vault ID when one was kept.</summary>
        internal void Audit(string entry, string vaultKey, string label = "ci-probe", TimeSpan ago = default, string? item = null, string? vaultId = null) =>
            Append(
                new AuditRecord
                {
                    Tool = "request_credential",
                    Client = new AuditClient(AuditActor.Agent, "some-client", null, label),
                    Args = AuditArgs.ForCredentialRequest(entry, "password", "deploy") with { Item = item },
                    Decision = AuditDecision.Granted,
                    Method = AuditMethod.Prompt,
                    Reason = "a person approved this request",
                    Exposure = ["**"],
                    Vault = vaultKey,
                    VaultId = vaultId,
                },
                ago);

        /// <summary>Appends the line for the person's browser filling the login in No folder, written <paramref name="ago"/> before now.</summary>
        internal void Fill(string title, string vaultKey, TimeSpan ago) =>
            Append(RequestRecords.BrowserFill(BrowserIdentity.ChromeWebStore, "Chrome on studio", new EntryName(string.Empty, title), "https://example.com", AuditDecision.Granted, AuditMethod.Picked, "you picked it in the page", Session, vaultKey), ago);

        private void Append(AuditRecord record, TimeSpan ago)
        {
            var then = new ManualClock(Clock.GetUtcNow() - ago);
            Assert.True(AuditLog.TryOpen(KeypasteHome.AuditPath(Fixture.Home), then, out var log, out var error), error);

            using (log)
            {
                Assert.True(log.TryAppend(record, out var failure), failure);
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _client.DisposeAsync();
            Authority.Dispose();
            Fixture.Dispose();
        }
    }

    private sealed class Person : IApprovalChannel
    {
        internal ApprovalAnswer Answer { get; set; } = ApprovalAnswer.Denied;

        public ValueTask<CardAnswer> AskAsync(AgentQuestion question, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new CardAnswer(Answer));
    }
}
