using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Prompts;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.Views.Agents;
using Keypaste.Desktop.Tests.Views.Cards;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Agents;
using Xunit;
using static Keypaste.Desktop.Tests.Session.DesktopApprovalTests;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// A request nobody answered in time, in the app that lists it: its card steps aside without saying it ended, its line opens the card again
/// with its age, and a lock ends it.
/// </summary>
[Trait("Level", "UI")]
public sealed class UnansweredRequestsTests
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>A line on the list and the notice of a save name the folder of an item whose title another item has, and of no other.</summary>
    [Fact]
    public void An_item_with_a_namesake_is_named_with_its_folder()
    {
        AskedKey key = new("password", "Stripe", "0a", "password", new RuledType(FieldType.Secret)) { Where = "first shop" };
        string Line(AskedFor asked, AskedKey about) => Word.Join(WaitingWords.Asks(new AgentAsk(Who.AllAgents, "claude-code", asked, [about])));
        string Notice(string? folder) => Word.Join(new SaveNoticeViewModel(new SaveEnd("claude-code", "password", "Stripe") { Folder = folder }, () => { }, () => { }).Detail);

        Assert.Equal("Move “Stripe” to Trash", Line(AskedFor.Trash, key));
        Assert.Equal("Move “Stripe” in first shop to Trash", Line(AskedFor.Trash, key with { HasNamesake = true }));
        Assert.Equal("Show “Stripe” password in your vault", Line(AskedFor.Read, key with { HasNamesake = true, Where = string.Empty }));
        Assert.Equal(("in “Stripe”", "in “Stripe” in first shop"), (Notice(null), Notice("first shop")));
    }

    [Theory]
    [InlineData("Read values", ScopeKind.ReadValues)]
    [InlineData("Use logins and notes", ScopeKind.Logins, ScopeKind.Notes)]
    public void A_question_about_switches_says_what_they_let_the_tool_do(string line, params ScopeKind[] off)
    {
        AgentAsk ask = new(Who.Agent("claude-code"), "claude-code", AskedFor.SwitchOn, []) { SwitchesOff = off };
        Assert.Equal((line, string.Empty), (Word.Join(WaitingWords.Asks(ask)), WaitingWords.Afterwards(ask, "Claude Code", agentAsksAgain: true)));
    }

    /// <summary>A card with no allow promises nothing for one.</summary>
    [Theory]
    [InlineData(AskedFor.Save, false)]
    [InlineData(AskedFor.Save, true)]
    [InlineData(AskedFor.Add, true)]
    public void A_hidden_key_follows_no_allow(AskedFor asked, bool agentAsksAgain)
    {
        AgentAsk ask = new(Who.Agent("claude-code"), "claude-code", asked, []) { HiddenKeyExists = true };
        Assert.Empty(WaitingWords.Afterwards(ask, "Claude Code", agentAsksAgain));
    }

    [Fact]
    public Task An_unanswered_card_steps_aside_into_the_list_and_its_line_opens_it_again() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync(keepsUnanswered: true);
        using var list = List(app);
        Assert.False(list.HasRows);

        var first = await LeftUnansweredAsync(app, app.Ask());
        await PromptedApp.UntilAsync(() => list.HasRows);
        Assert.False(((PromptViewModel)first.DataContext!).IsExpired, "the card said its request had ended");

        var row = Assert.Single(list.Rows);
        Assert.Equal("Show DEPLOY_KEY password in env/ci", row.Asks);
        Assert.StartsWith("ci-probe · ", row.Line, StringComparison.Ordinal);
        Assert.Null(row.Mark);
        Assert.Equal(["DEPLOY_KEY", "env/ci"], row.Words.Where(word => word.IsName).Select(word => word.Text));
        Assert.EndsWith("just now", row.Line, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Sentinel, row.Spoken, StringComparison.Ordinal);

        app.Clock.Advance(TimeSpan.FromMinutes(12));
        WindowInput.Drain();
        Assert.EndsWith("12 min ago", row.Line, StringComparison.Ordinal);
        Assert.EndsWith("12 minutes ago", row.Spoken, StringComparison.Ordinal);

        var answered = row.OpenCommand.ExecuteAsync(null);
        var again = await app.PromptAsync(2);
        var card = (PromptViewModel)again.DataContext!;
        Assert.Equal("Asked 12 minutes ago", card.AskedAgo);
        Assert.Equal($"Given when {card.Agent} asks again", card.Afterwards);
        Assert.EndsWith($"Asked 12 minutes ago. Given when {card.Agent} asks again.", card.Opening, StringComparison.Ordinal);
        Assert.True(Named<TextBlock>(again, "NobodyWaitsText").IsEffectivelyVisible);

        await app.ArmAsync();
        Click(again, "AllowOnce");
        await answered.WaitAsync(_wait, Token);
        await PromptedApp.UntilAsync(() => !list.HasRows);

        Assert.Equal(Sentinel, (await app.Ask())!.Value);
        Assert.Equal(2, app.Windows.Count);
    });

    [Fact]
    public Task Opened_again_and_left_again_it_stays_in_the_list() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync(keepsUnanswered: true);
        using var list = List(app);
        await LeftUnansweredAsync(app, app.Ask());
        await PromptedApp.UntilAsync(() => list.HasRows);
        var row = Assert.Single(list.Rows);

        var again = row.OpenCommand.ExecuteAsync(null);
        await LeftUnansweredAsync(app, again, 2);

        Assert.False(((PromptViewModel)app.Windows[1].DataContext!).IsExpired);
        Assert.Same(row, Assert.Single(list.Rows));
        Assert.False(row.Request.IsUp);
    });

    /// <summary>Its hour counts by the wall clock too, as after a sleep, so it is over before the timer that removes it runs.</summary>
    [Fact]
    public Task Past_its_hour_it_is_neither_listed_nor_counted_before_its_timer_runs() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync(keepsUnanswered: true);
        await LeftUnansweredAsync(app, app.Ask());
        await PromptedApp.UntilAsync(() => app.Unanswered.Aside == 1);

        // Short of the idle lock, which the wall clock runs out as well and would end the request by itself.
        app.Authority.Session.IdleTimeout = TimeSpan.FromHours(8);
        app.Clock.AdvanceWallOnly(ApprovalLimits.Default.KeptFor + TimeSpan.FromMinutes(1));

        Assert.True(app.Authority.Session.IsUnlocked);
        Assert.Equal((0, 0), (app.Unanswered.Aside, app.Unanswered.All.Count));
    });

    [Fact]
    public Task Without_a_list_the_card_closes_and_nothing_was_given() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync();
        var asked = app.Ask();
        var card = await app.PromptAsync();
        app.Clock.Advance(ApprovalLimits.Default.Window);

        Assert.Null((await asked.WaitAsync(_wait, Token))!.Value);
        await PromptedApp.WithdrawnAsync(card);
        Assert.Empty(app.Unanswered.All);
    });

    [Fact]
    public Task A_lock_empties_the_list_and_takes_an_opened_card_down() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync(keepsUnanswered: true);
        using var list = List(app);
        await LeftUnansweredAsync(app, app.Ask());
        await PromptedApp.UntilAsync(() => list.HasRows);
        var opened = list.Rows[0].OpenCommand.ExecuteAsync(null);
        var card = await app.PromptAsync(2);

        app.Authority.Session.Lock(VaultLockReason.Manual);

        await PromptedApp.WithdrawnAsync(card);
        await opened.WaitAsync(_wait, Token);
        await PromptedApp.UntilAsync(() => !list.HasRows);
        Assert.Empty(app.Unanswered.All);

        await app.UnlockAgainAsync();
        Assert.Empty(app.Unanswered.All);
    });

    /// <summary>After an unlock the person is told once how many requests the lock ended, each once however often its agent asked.</summary>
    [Fact]
    public Task A_lock_tells_once_how_many_requests_it_ended() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync(keepsUnanswered: true);
        var vault = VaultIdentity.Of(app.Home, app.Vault).Key;
        await LeftUnansweredAsync(app, app.Ask());
        await LeftUnansweredAsync(app, app.AskRun(), 2);
        await PromptedApp.UntilAsync(() => app.Unanswered.All.Count == 2);
        var again = app.Ask();
        await PromptedApp.UntilAsync(() => app.Unanswered.All.Any(waiting => waiting.Question.Attempts == 2));
        app.Clock.Advance(ApprovalLimits.Default.Window);
        await again.WaitAsync(_wait, Token);
        Assert.Equal(0, app.Unanswered.TakeEndedAtLock(vault));

        app.Authority.Session.Lock(VaultLockReason.Manual);

        Assert.Equal(0, app.Unanswered.TakeEndedAtLock("another"));
        Assert.Equal((2, 0), (app.Unanswered.TakeEndedAtLock(vault), app.Unanswered.TakeEndedAtLock(vault)));

        await app.UnlockAgainAsync();
        app.Authority.Session.Lock(VaultLockReason.Manual);
        Assert.Equal(0, app.Unanswered.TakeEndedAtLock(vault));
    });

    [Fact]
    public Task A_reload_is_not_counted_as_a_lock() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync(keepsUnanswered: true);
        await LeftUnansweredAsync(app, app.Ask());
        await PromptedApp.UntilAsync(() => app.Unanswered.All.Count == 1);

        Assert.Equal(ReloadOutcome.Reloaded, app.Authority.Session.Reload().Outcome);

        await PromptedApp.UntilAsync(() => app.Unanswered.All.Count == 0);
        Assert.Equal(0, app.Unanswered.TakeEndedAtLock(VaultIdentity.Of(app.Home, app.Vault).Key));
    });

    [Fact]
    public Task The_one_opened_comes_in_front_of_a_card_already_up() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync(keepsUnanswered: true);
        using var list = List(app);
        await LeftUnansweredAsync(app, app.Ask());
        await PromptedApp.UntilAsync(() => list.HasRows);

        var asking = app.Ask(field: "DEPLOY_KEY");
        var newer = await app.PromptAsync(2);
        var opened = list.Rows[0].OpenCommand.ExecuteAsync(null);
        await PromptedApp.UntilAsync(() => app.Windows.Count == 3 && app.Windows[2].IsVisible && !newer.IsVisible);
        Assert.Equal("2 of 2", ((PromptViewModel)app.Windows[2].DataContext!).Place);

        await app.ArmAsync();
        Click(app.Windows[2], "Deny");
        await opened.WaitAsync(_wait, Token);
        await PromptedApp.UntilAsync(() => newer.IsVisible);
        Click(newer, "Deny");
        Assert.Null((await asking.WaitAsync(_wait, Token))!.Value);
    });

    [Fact]
    public Task The_list_is_reached_and_opened_from_the_keyboard_and_each_line_says_itself_once() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync(keepsUnanswered: true);
        using var list = List(app);
        var window = new Window { Width = 400, Height = 400, Content = new WaitingForYouView { DataContext = list } };
        window.Show();
        WindowInput.Drain();
        Assert.False(Named<TextBlock>(window, "WaitingHeading").IsEffectivelyVisible, "a heading with nothing under it");

        await LeftUnansweredAsync(app, app.Ask());
        app.Clock.Advance(TimeSpan.FromMinutes(3));
        await LeftUnansweredAsync(app, app.AskRun(), 2);
        await PromptedApp.UntilAsync(() => list.Count == 2);

        var rows = window.GetVisualDescendants().OfType<Button>().Where(button => button.Name == "WaitingRequest").ToList();
        Assert.Equal("Show DEPLOY_KEY password in env/ci", list.Rows[0].Asks);
        Assert.StartsWith("Use ci ", list.Rows[1].Asks, StringComparison.Ordinal);
        Assert.DoesNotContain("staging", list.Rows[1].Spoken, StringComparison.Ordinal);
        Assert.Equal("2", Named<TextBlock>(window, "WaitingCount").Text);
        Assert.Equal(list.Rows.Select(row => row.Spoken), rows.Select(AutomationProperties.GetName));
        Assert.All(rows, row => Assert.True(row.IsEffectivelyVisible && row.Focusable && row.IsTabStop));

        window.Activate();
        rows[1].Focus();
        Tap(window, PhysicalKey.Enter);
        var card = await app.PromptAsync(3);
        Assert.StartsWith("Runs when ", ((PromptViewModel)card.DataContext!).Afterwards, StringComparison.Ordinal);
        await app.ArmAsync();
        Click(card, "Deny");
        await PromptedApp.UntilAsync(() => list.Count == 1);
        window.Close();
    });

    [Fact]
    public Task Agents_counts_it_in_the_sidebar_once_even_while_its_card_is_up() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync(keepsUnanswered: true);
        using var shell = new ShellViewModel(app.Authority.Session, app.Home, app.Authority, clock: app.Clock) { Unanswered = app.Unanswered };
        var agents = shell.FootPlaces.Single(place => place.Destination.Kind == Navigation.DestinationKind.AgentActivity);

        await LeftUnansweredAsync(app, app.Ask());
        app.Clock.Advance(TimeSpan.FromSeconds(1));
        await PromptedApp.UntilAsync(() => agents.Count == "1");
        Assert.True(agents.ShowsWaiting);
        Assert.False(agents.ShowsCount);
        Assert.Contains("1 waiting", agents.RailName, StringComparison.Ordinal);

        var opened = app.Unanswered.All[0].OpenAsync();
        await app.PromptAsync(2);
        Assert.Equal((1, 0), (app.Turns.Requests, app.Unanswered.Aside));
        Click(app.Windows[1], "Deny");
        await opened.WaitAsync(_wait, Token);
        app.Clock.Advance(TimeSpan.FromSeconds(1));
        await PromptedApp.UntilAsync(() => agents.Count.Length == 0);
    });

    [Fact]
    public Task A_save_allowed_late_is_made_at_once_and_its_end_is_told() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync(keepsUnanswered: true);
        using var list = List(app);
        await using var other = await app.ConnectAsync();
        await LeftForAnotherAsync(app, app.AskSave(), () => app.Ask(other));
        await PromptedApp.UntilAsync(() => list.Rows.Count == 2);
        Assert.Equal("Add WEBHOOK_SECRET to ci prod", list.Rows[0].Asks);

        var opened = list.Rows[0].OpenCommand.ExecuteAsync(null);
        var card = await app.PromptAsync(3);
        var save = (AgentCardViewModel)card.DataContext!;
        Assert.Empty(save.Afterwards);
        save.Value!.Type('x');
        await app.ArmAsync();
        Click(card, "AllowOnce");
        await opened.WaitAsync(_wait, Token);

        await PromptedApp.UntilAsync(() => !app.Ends.IsEmpty);
        var end = Assert.Single(app.Ends);
        Assert.Equal((true, "WEBHOOK_SECRET", "Stripe"), (end.Saved, end.Field, end.Where));
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_card_no_agent_waits_on_says_what_follows_an_allow_the_first_time_it_shows(bool waits) => HeadlessSession.On(async () =>
    {
        var clock = new ManualClock(AppClock.Start);
        var channel = new WindowApprovalChannel(clock, ApprovalLimits.Default.Window, screen: new SharedPromptScreen(clock));
        List<Window> shown = [];
        channel.Shown += (_, window) => shown.Add(window);
        using var gate = new ApprovalGate(channel, clock, ApprovalLimits.Default) { KeepsUnanswered = true };

        LateAsk.Current = new LateAsk("one", finishes: false, "KEY", "deploy") { AgentWaits = waits, Call = Deadline.Starting(clock, ApprovalLimits.Default.Window) };
        using AgentCardSample on = new();
        var asked = gate.AskAsync("KEY|password", new AgentQuestion(on.Migrate()), Token).AsTask();
        LateAsk.Current = null;
        await PromptedApp.UntilAsync(() => shown.Count == 1 && shown[0].IsVisible);

        var card = (PromptViewModel)shown[0].DataContext!;
        Assert.Equal(waits ? string.Empty : $"Runs when {card.Agent} asks again", card.Afterwards);
        Assert.Equal(!waits, card.HasNobodyWaiting);
        Click(shown[0], "Deny");
        Assert.Equal(waits ? ApprovalAnswer.Denied : ApprovalAnswer.AskedOnly, (await asked.WaitAsync(_wait, Token)).Answer);
        await PromptedApp.WithdrawnAsync(shown[0]);
    });

    [Fact]
    public Task The_agents_page_lists_it() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync(keepsUnanswered: true);
        using var sample = new AgentsSample().WithClaude();
        using var shell = new ShellViewModel(app.Authority.Session, app.Home, app.Authority, clock: app.Clock) { Unanswered = app.Unanswered, AgentsOf = _ => (sample, sample) };

        await LeftUnansweredAsync(app, app.Ask());
        shell.Current = Navigation.Destinations.Of(Navigation.DestinationKind.AgentActivity);
        var window = new Window { Width = 1000, Height = 700, Content = new AgentsView { DataContext = shell.Content } };
        window.Show();
        await PromptedApp.UntilAsync(() => window.GetVisualDescendants().OfType<Button>().Any(button => button.Name == "WaitingRequest" && button.IsEffectivelyVisible));
        window.Close();
    });

    /// <summary>The agent is answered in time while the card stays, and what was typed is saved once the person allows it.</summary>
    [Fact]
    public Task A_card_with_a_value_being_typed_stays_past_the_time_an_answer_has() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync(keepsUnanswered: true);
        var asked = app.AskSave();
        var card = await app.PromptAsync();
        var save = (AgentCardViewModel)card.DataContext!;
        Assert.False(save.HasTimer);
        save.Value!.Type('x');
        await app.ArmAsync();

        app.Clock.Advance(ApprovalLimits.Default.Window);
        Assert.Equal(AuditMethod.TimedOut, (await asked.WaitAsync(_wait, Token))!.Method);
        WindowInput.Drain();

        Assert.True(card.IsVisible, "the card closed over the value being typed");
        Click(card, "AllowOnce");
        await PromptedApp.UntilAsync(() => !app.Ends.IsEmpty);
        Assert.True(Assert.Single(app.Ends).Saved);
    });

    /// <summary>A card nobody has touched makes room for the next request; one the person has begun to answer doesn't.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_card_with_a_value_to_type_makes_room_for_another_request_only_while_it_is_untouched(bool isBegun) => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync(keepsUnanswered: true);
        await using var other = await app.ConnectAsync();
        var saving = app.AskSave();
        var card = await app.PromptAsync();

        if (isBegun)
        {
            ((AgentCardViewModel)card.DataContext!).Value!.Type('x');
        }

        var asking = app.Ask(other);
        await PromptedApp.UntilAsync(() => app.Turns.Requests == 2);
        app.Clock.Advance(ApprovalLimits.Default.Window);
        await saving.WaitAsync(_wait, Token);
        await asking.WaitAsync(_wait, Token);
        WindowInput.Drain();

        if (isBegun)
        {
            Assert.True(card.IsVisible, "the card closed over the value being typed");
            Assert.Single(app.Windows);
        }
        else
        {
            await app.PromptAsync(2);
            Assert.False(card.IsVisible);
        }
    });

    [Fact]
    public Task A_lock_takes_down_a_card_the_person_has_begun_to_answer() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync(keepsUnanswered: true);
        _ = app.AskSave();
        var card = await app.PromptAsync();
        ((AgentCardViewModel)card.DataContext!).Value!.Type('x');

        app.Authority.Session.Lock(VaultLockReason.Manual);

        await PromptedApp.WithdrawnAsync(card);
        await PromptedApp.UntilAsync(() => app.Unanswered.All.Count == 0);
        Assert.Empty(app.Ends);
    });

    private static WaitingForYouViewModel List(PromptedApp app) => new(app.Unanswered, app.Clock, Keypaste.Desktop.Platform.UiThread.Post);

    // Lets a card's time run out with nobody answering, and waits for it to step aside.
    private static async Task<Window> LeftUnansweredAsync(PromptedApp app, Task asked, int count = 1)
    {
        var card = await app.PromptAsync(count);
        app.Clock.Advance(ApprovalLimits.Default.Window);
        await asked.WaitAsync(_wait, Token);
        await PromptedApp.WithdrawnAsync(card);
        return card;
    }

    // A card with a value to type steps aside only for another request, whose own card then runs out of time too.
    private static async Task LeftForAnotherAsync(PromptedApp app, Task saving, Func<Task> ask)
    {
        var card = await app.PromptAsync();
        var asking = ask();
        await PromptedApp.UntilAsync(() => app.Turns.Requests == 2);
        app.Clock.Advance(ApprovalLimits.Default.Window);
        await Task.WhenAll(saving, asking).WaitAsync(_wait, Token);
        await PromptedApp.WithdrawnAsync(card);
        var next = await app.PromptAsync(2);
        app.Clock.Advance(ApprovalLimits.Default.Window);
        await PromptedApp.WithdrawnAsync(next);
    }

    private static T Named<T>(Window window, string name)
        where T : Control => window.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);
}
