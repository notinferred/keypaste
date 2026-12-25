using Avalonia.Controls;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Notifications;
using Keypaste.Desktop.Prompts;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Cards;
using Xunit;
using static Keypaste.Desktop.Tests.Session.DesktopApprovalTests;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// A request arriving while keypaste is in the background also posts a notification that says nothing of the request,
/// whose only action brings the prompt forward disarmed, and which is gone, press included, once the request is.
/// </summary>
[Trait("Level", "UI")]
public sealed class SystemNotificationTests
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// Between a headless session's dispatches no thread is the UI thread, and the first to read
    /// <c>Dispatcher.UIThread</c> becomes it, so the next test's setup fails on its own thread with "a different thread owns it".
    /// </summary>
    [Fact]
    public async Task A_late_press_from_another_thread_does_not_make_that_thread_the_UI_thread()
    {
        using var system = new FakeNotifications();
        await HeadlessSession.On(async () =>
        {
            _ = RaisedNotice.Raise(system, SystemNotice.RequestWaiting, () => { });
            await PromptedApp.UntilAsync(() => system.Posts.Count > 0);
        });

        var claimed = await Task.Run(() =>
        {
            system.Posts[0].Pressed();
            return Avalonia.Threading.Dispatcher.FromThread(Thread.CurrentThread);
        });

        Assert.Null(claimed);
    }

    [Fact]
    public async Task A_notice_raised_before_the_display_is_up_still_reaches_it_when_pressed()
    {
        using var system = new FakeNotifications();
        var pressed = false;
        _ = await Task.Run(() => RaisedNotice.Raise(system, SystemNotice.RequestWaiting, () => pressed = true), Token);
        // Off the UI thread, so the wait must not drain the dispatcher, whose jobs other tests queue.
        Eventually.Holds(() => system.Posts.Count > 0, TimeSpan.FromSeconds(10), "the notice was never posted");

        await HeadlessSession.On(async () =>
        {
            system.Posts[0].Pressed();
            await PromptedApp.UntilAsync(() => pressed);
        });
    }

    [Fact]
    public Task A_background_request_posts_only_fixed_words_and_its_prompt_still_appears() =>
        HeadlessSession.On(async () =>
        {
            using var system = new FakeNotifications();
            await using var app = await PromptedApp.StartAsync(notifications: system);
            var request = app.Credential();
            var reply = app.Ask();
            var window = await app.PromptAsync();
            await PromptedApp.UntilAsync(() => system.Posts.Count > 0);

            var post = Assert.Single(system.Posts);
            Assert.Same(SystemNotice.RequestWaiting, post.Notice);
            Assert.True(post.Notice.TimeSensitive);
            Assert.Equal("A request is waiting for your answer", post.Notice.Title);
            Assert.Equal("Show the prompt to see who is asking and for what.", post.Notice.Body);
            Assert.Equal("Show the prompt", post.Notice.Action);

            var said = string.Join('\n', post.Notice.Kind, post.Notice.Title, post.Notice.Body, post.Notice.Action);

            foreach (var held in new[] { Sentinel, DesktopApprovalTests.Label, request.ClientName, request.Reason, "DEPLOY_KEY", "env/ci", "agents.kdbx", request.Field })
            {
                Assert.DoesNotContain(held!, said, StringComparison.OrdinalIgnoreCase);
            }

            Assert.True(window.IsVisible);
            Assert.False(IsAnswered(window), "posting a notification answered the request");
            Click(window, "Deny");
            Assert.Equal(AuditDecision.Denied, (await reply.WaitAsync(_wait, Token))!.Decision);
        });

    [Fact]
    public Task A_request_while_keypaste_is_in_front_posts_nothing_and_shows_its_prompt() =>
        HeadlessSession.On(async () =>
        {
            using var system = new FakeNotifications();
            await using var app = await PromptedApp.StartAsync(notifications: system, inFront: () => true);
            var reply = app.Ask();
            var window = await app.PromptAsync();

            Assert.Empty(system.Posts);
            Assert.True(window.IsVisible);
            Click(window, "Deny");
            await reply.WaitAsync(_wait, Token);
        });

    [Fact]
    public Task Its_action_brings_the_prompt_forward_disarmed_with_nothing_focused_and_answers_nothing() =>
        HeadlessSession.On(async () =>
        {
            using var system = new FakeNotifications();
            await using var app = await PromptedApp.StartAsync(notifications: system);
            var reply = app.Ask();
            var window = await app.PromptAsync();
            await app.ArmAsync();
            window.FindControl<Button>("AllowOnce")!.Focus();
            await PromptedApp.UntilAsync(() => system.Posts.Count > 0);

            system.Posts[0].Pressed();
            WindowInput.Drain();

            Assert.False(IsArmed(window), "the notification left the prompt armed");
            AssertNothingFocused(window, "the notification brought the prompt forward with a control focused");
            Assert.True(window.IsVisible);
            Key(window, Avalonia.Input.PhysicalKey.Enter);
            Assert.False(IsAnswered(window), "a press of the notification or Return within its second answered the request");

            app.Clock.Advance(PromptViewModel.ArmingDelay);
            await PromptedApp.UntilAsync(() => IsArmed(window));
            window.FindControl<Button>("AllowOnce")!.Focus();
            Key(window, Avalonia.Input.PhysicalKey.Enter);
            Assert.Equal(AuditDecision.Granted, (await reply.WaitAsync(_wait, Token))!.Decision);
        });

    [Fact]
    public Task An_answer_removes_the_notification_and_its_late_press_reaches_nothing_even_the_next_prompt() =>
        HeadlessSession.On(async () =>
        {
            using var system = new FakeNotifications();
            await using var app = await PromptedApp.StartAsync(notifications: system);
            var first = app.Ask();
            var window = await app.PromptAsync();
            await app.ArmAsync();
            Click(window, "AllowOnce");
            await first.WaitAsync(_wait, Token);
            await PromptedApp.UntilAsync(() => system.Posts is [{ Removed: true }]);

            system.Posts[0].Pressed();
            WindowInput.Drain();
            Assert.False(window.IsVisible);

            var next = app.AskEnv();
            var prompt = await app.PromptAsync(count: 2);
            await app.ArmAsync();
            Assert.Single(system.Posts);

            system.Posts[0].Pressed();
            WindowInput.Drain();
            Assert.True(IsArmed(prompt), "a press left over from an ended request disarmed the next prompt");

            Click(prompt, "Deny");
            await next.WaitAsync(_wait, Token);
        });

    [Fact]
    public Task A_lock_removes_the_notification_and_its_late_press_opens_nothing() =>
        HeadlessSession.On(async () =>
        {
            using var system = new FakeNotifications();
            await using var app = await PromptedApp.StartAsync(notifications: system);
            var reply = app.Ask();
            var window = await app.PromptAsync();

            app.Authority.Session.Lock(VaultLockReason.Manual);
            await PromptedApp.WithdrawnAsync(window);
            await reply.WaitAsync(_wait, Token);
            await PromptedApp.UntilAsync(() => system.Posts is [{ Removed: true }]);

            system.Posts[0].Pressed();
            WindowInput.Drain();

            Assert.False(window.IsVisible);
            Assert.Single(app.Windows);
        });

    [Fact]
    public Task A_press_from_before_a_lock_changes_nothing_on_the_next_sessions_prompt_while_that_prompts_own_press_works() =>
        HeadlessSession.On(async () =>
        {
            using var system = new FakeNotifications();
            await using var app = await PromptedApp.StartAsync(notifications: system);
            var reply = app.Ask();
            await app.PromptAsync();

            app.Authority.Session.Lock(VaultLockReason.Manual);
            await reply.WaitAsync(_wait, Token);
            await PromptedApp.UntilAsync(() => system.Posts is [{ Removed: true }]);

            await app.UnlockAgainAsync();
            app.Clock.Advance(RequestNotices.Spacing);
            var next = app.Ask();
            var prompt = await app.PromptAsync(count: 2);
            await PromptedApp.UntilAsync(() => system.Posts.Count == 2);
            await app.ArmAsync();

            system.Posts[0].Pressed();
            WindowInput.Drain();
            Assert.True(IsArmed(prompt), "a press left over from the last session disarmed this session's prompt");

            system.Posts[1].Pressed();
            await PromptedApp.UntilAsync(() => !IsArmed(prompt));

            Click(prompt, "Deny");
            Assert.Equal(AuditDecision.Denied, (await next.WaitAsync(_wait, Token))!.Decision);
        });

    [Theory]
    [InlineData(SystemAnswer.Refuses)]
    [InlineData(SystemAnswer.RefusesAfterAMoment)]
    [InlineData(SystemAnswer.Throws)]
    [InlineData(SystemAnswer.NeverAnswers)]
    [InlineData(SystemAnswer.Stalls)]
    public Task A_system_that_cannot_post_leaves_the_prompt_as_it_is(SystemAnswer mode) =>
        HeadlessSession.On(async () =>
        {
            using var system = new FakeNotifications { Answers = mode };
            await using var app = await PromptedApp.StartAsync(notifications: system);
            var reply = app.Ask();
            var window = await app.PromptAsync();
            await app.ArmAsync();

            Click(window, "AllowOnce");

            Assert.Equal(AuditDecision.Granted, (await reply.WaitAsync(_wait, Token))!.Decision);
        });

    [Fact]
    public void A_burst_of_requests_posts_one_until_the_spacing_has_passed()
    {
        using var system = new FakeNotifications();
        var clock = new ManualClock();
        var notices = new RequestNotices(system, clock, () => false);

        Assert.True(notices.Earned());

        for (var request = 0; request < 20; request++)
        {
            Assert.False(notices.Earned());
        }

        clock.Advance(RequestNotices.Spacing - TimeSpan.FromMilliseconds(1));
        Assert.False(notices.Earned());

        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.True(notices.Earned());
    }

    [Fact]
    public async Task A_notice_removed_before_the_system_answers_is_taken_down_when_it_does()
    {
        using var system = new FakeNotifications { Answers = SystemAnswer.Held };
        var raised = RaisedNotice.Raise(system, SystemNotice.BrowserTaken, () => { });
        Eventually.Holds(() => system.Posts.Count > 0, TimeSpan.FromSeconds(10), "the notice was never posted");

        raised.Remove();
        Assert.False(system.Posts[0].Removed);

        system.Release();
        Assert.True(await raised.AcceptedWithinAsync(_wait, TimeProvider.System));
        Assert.True(system.Posts[0].Removed);
    }

    [Fact]
    public async Task Removing_a_notice_twice_takes_it_down_once_and_a_failing_removal_stays_quiet()
    {
        using var system = new FakeNotifications { RemovalThrows = true };
        var raised = RaisedNotice.Raise(system, SystemNotice.BrowserTaken, () => { });
        Assert.True(await raised.AcceptedWithinAsync(_wait, TimeProvider.System));

        raised.Remove();
        raised.Remove();

        Assert.Equal(1, system.Posts[0].Removals);
    }

    /// <summary>The first notice keypaste has waits for the person's answer to the system, and is then posted.</summary>
    [Fact]
    public async Task A_first_notice_asks_permission_once_and_is_posted_after_a_yes()
    {
        using var system = FakeNotifications.NeverAllowed();
        var raised = RaisedNotice.Raise(system, SystemNotice.BrowserTaken, () => { }, Permission(system, () => false));
        Eventually.Holds(() => system.PermissionAsks == 1, _wait, "the person was never asked");
        Assert.Empty(system.Posts);

        system.AnswerPermission(allows: true);

        Assert.True(await raised.AcceptedWithinAsync(_wait, TimeProvider.System));
        Assert.Same(SystemNotice.BrowserTaken, Assert.Single(system.Posts).Notice);
        Assert.Equal(1, system.PermissionAsks);
    }

    [Fact]
    public async Task A_first_notice_the_person_refuses_is_not_posted_and_the_next_asks_nothing()
    {
        using var system = FakeNotifications.NeverAllowed();
        var raised = RaisedNotice.Raise(system, SystemNotice.BrowserTaken, () => { }, Permission(system, () => false));
        Eventually.Holds(() => system.PermissionAsks == 1, _wait, "the person was never asked");

        system.AnswerPermission(allows: false);

        Assert.False(await raised.AcceptedWithinAsync(_wait, TimeProvider.System));
        Assert.False(await RaisedNotice.Raise(system, SystemNotice.BrowserTaken, () => { }, Permission(system, () => false)).AcceptedWithinAsync(_wait, TimeProvider.System));
        Assert.Equal((1, 0), (system.PermissionAsks, system.Posts.Count));
    }

    [Fact]
    public async Task While_a_card_is_up_permission_waits_for_its_end()
    {
        using var system = FakeNotifications.NeverAllowed();
        var clock = new ManualClock(AppClock.Start);
        var up = true;
        var looks = 0;
        var raised = RaisedNotice.Raise(system, SystemNotice.BrowserTaken, () => { }, Permission(system, () =>
        {
            Interlocked.Increment(ref looks);
            return Volatile.Read(ref up);
        }, clock));

        for (var look = 1; look <= 3; look++)
        {
            Eventually.Holds(() => Advance(clock) && Volatile.Read(ref looks) >= look, _wait, "it never looked for the card again");
        }

        Assert.Equal(0, system.PermissionAsks);
        Volatile.Write(ref up, false);
        Eventually.Holds(() => Advance(clock) && system.PermissionAsks == 1, _wait, "the person was never asked once the card was gone");

        system.AnswerPermission(allows: true);
        Assert.True(await raised.AcceptedWithinAsync(_wait, TimeProvider.System));
    }

    [Fact]
    public async Task A_notice_removed_while_it_waits_for_a_card_asks_and_posts_nothing()
    {
        using var system = FakeNotifications.NeverAllowed();
        var clock = new ManualClock(AppClock.Start);
        var looked = false;
        var raised = RaisedNotice.Raise(system, SystemNotice.BrowserTaken, () => { }, Permission(system, () =>
        {
            Volatile.Write(ref looked, true);
            return true;
        }, clock));
        Eventually.Holds(() => Volatile.Read(ref looked), _wait, "it never looked for a card");

        raised.Remove();

        var ended = raised.AcceptedWithinAsync(_wait, TimeProvider.System);
        Eventually.Holds(() => Advance(clock) && ended.IsCompleted, _wait, "a removed notice still waited");
        Assert.False(await ended);
        Assert.Equal((0, 0), (system.PermissionAsks, system.Posts.Count));
    }

    /// <summary>A request the UI thread has not taken up yet is a card about to appear, and the system's dialog must not land beside it.</summary>
    [Fact]
    public Task A_request_on_its_way_to_the_screen_holds_the_permission_back() => HeadlessSession.On(async () =>
    {
        using var system = FakeNotifications.NeverAllowed();
        using var withdraw = new CancellationTokenSource();
        var clock = new ManualClock(AppClock.Start);
        var screen = new SharedPromptScreen(clock);
        var channel = new WindowApprovalChannel(clock, TimeSpan.FromSeconds(45), screen: screen);
        var permission = new PermissionAsk(system, () => screen.IsAsking, clock, action => action());

        var answer = channel.AskAsync(ApprovalPrompt.For("claude-code", new EntryName("env/ci", "DEPLOY_KEY"), "password", "deploying", "work laptop"), withdraw.Token);
        Assert.True(screen.IsAsking);
        var asked = permission.AnsweredAsync(() => true);
        Assert.Equal(0, system.PermissionAsks);

        WindowInput.Drain();
        Assert.True(screen.IsAsking);
        clock.Advance(PermissionAsk.LooksAgain);
        Assert.Equal(0, system.PermissionAsks);

        await withdraw.CancelAsync();
        await answer;
        WindowInput.Drain();
        Assert.False(screen.IsAsking);
        await PromptedApp.UntilAsync(() => Advance(clock) && system.PermissionAsks == 1);

        system.AnswerPermission(allows: true);
        await asked.WaitAsync(_wait, Token);
    });

    /// <summary>Its card is up beside it, so the system's question would land there.</summary>
    [Fact]
    public Task A_requests_notice_never_asks_permission() => HeadlessSession.On(async () =>
    {
        using var system = FakeNotifications.NeverAllowed();
        await using var app = await PromptedApp.StartAsync(notifications: system);
        var reply = app.Ask();
        var window = await app.PromptAsync();

        Assert.True(window.IsVisible);
        Click(window, "Deny");
        Assert.Equal(AuditDecision.Denied, (await reply.WaitAsync(_wait, Token))!.Decision);
        Assert.Equal((0, 0), (system.PermissionAsks, system.Posts.Count));
    });

    private static PermissionAsk Permission(FakeNotifications system, Func<bool> cardIsUp, TimeProvider? clock = null) =>
        new(system, cardIsUp, clock ?? TimeProvider.System, action => action());

    private static bool Advance(ManualClock clock)
    {
        clock.Advance(PermissionAsk.LooksAgain);
        return true;
    }

    /// <summary>The ordinary macOS process a development build or this test runs in must never ask for the center, which would end it.</summary>
    [Fact]
    public async Task A_process_outside_an_app_bundle_posts_nothing_and_keeps_running()
    {
        if (!OperatingSystem.IsMacOS())
        {
            Assert.Skip("Only macOS has the bundle's rule.");
            return;
        }

        Assert.False(MacNotifications.InBundle());
        using var notifications = SystemNotifications.ForThisProcess();
        Assert.Null(await notifications.PostAsync(SystemNotice.BrowserTaken, () => { }));
    }

    /// <summary>A message the system does not answer ends the process, and posting needs a bundle and a person, so everything short of the post is run here.</summary>
    [Fact]
    public void What_macOS_is_given_reads_back_as_the_fixed_words_and_the_center_answers_every_message()
    {
        if (!OperatingSystem.IsMacOS())
        {
            Assert.Skip("Only macOS has the center.");
            return;
        }

        var request = MacNotifications.Composed(SystemNotice.RequestWaiting, "an-id");
        Assert.Equal("an-id", request.Identifier);
        Assert.Equal(SystemNotice.RequestWaiting.Title, request.Title);
        Assert.Equal(SystemNotice.RequestWaiting.Body, request.Body);
        Assert.Equal(SystemNotice.RequestWaiting.Kind, request.Kind);
        Assert.Equal((nuint)2, request.Level);
        Assert.Empty(request.Unanswered);

        Assert.Equal((nuint)1, MacNotifications.Composed(SystemNotice.BrowserTaken, "an-id").Level);
    }
}
