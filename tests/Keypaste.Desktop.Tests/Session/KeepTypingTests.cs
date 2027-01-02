using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Input;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Prompts;
using Keypaste.Desktop.Tests.Platform;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.Views.Cards;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.Views.Cards;
using Xunit;
using static Keypaste.Desktop.Tests.Session.DesktopApprovalTests;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// Keep typing where I am: a request's card appears without the keyboard, no key answers it from elsewhere, and one click presses an allow
/// once the card has stood still for a second. Its keys answer only once the person gave it the keyboard. What the system does with the focus is the fake's to say; the packaged app shows the rest.
/// </summary>
[Trait("Level", "UI")]
public sealed class KeepTypingTests
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public Task The_card_leaves_the_keyboard_and_keys_typed_elsewhere_never_answer_it() => HeadlessSession.On(async () =>
    {
        using var on = new Rig();
        var field = new TextBox();
        var inUse = new Window { Content = field };
        inUse.Show();
        inUse.Activate();
        field.Focus();

        var asked = on.Ask();
        var card = await on.CardAsync();
        Assert.Equal((1, 0), (on.Keyboard.Aside, on.Keyboard.Taken));
        Assert.False(card.IsActive);
        Assert.True(field.IsFocused, "the card took the focus from the box in use");

        on.Clock.Advance(PromptWindow.StillDelay);
        Tap(inUse, PhysicalKey.Escape);
        Tap(inUse, PhysicalKey.Enter);
        Assert.False(IsAnswered(card));

        Click(card, "Deny");
        Assert.Equal(ApprovalAnswer.Denied, await asked.WaitAsync(_wait, Token));
        inUse.Close();
    });

    [Fact]
    public Task One_click_allows_once_the_card_has_stood_still_and_none_before() => HeadlessSession.On(async () =>
    {
        using var on = new Rig();
        var asked = on.Ask();
        var card = await on.CardAsync();

        Click(card, "AllowOnce");
        on.Clock.Advance(PromptWindow.StillDelay - TimeSpan.FromMilliseconds(1));
        Click(card, "AllowOnce");
        Assert.False(IsAnswered(card), "a click answered a card that had just appeared, or one clicked on without a pause");

        WindowInput.NextFrame(card);
        on.Clock.Advance(PromptWindow.StillDelay);
        Click(card, "AllowOnce");
        Assert.Equal(ApprovalAnswer.ApprovedOnce, await asked.WaitAsync(_wait, Token));
    });

    [Fact]
    public Task A_screen_readers_press_allows_once_the_card_has_stood_still_and_leaves_the_keyboard() => HeadlessSession.On(async () =>
    {
        using var on = new Rig();
        var asked = on.Ask();
        var card = await on.CardAsync();

        Invoke(card, "AllowOnce");
        Assert.False(IsAnswered(card), "a press answered a card that had just appeared");

        on.Clock.Advance(PromptWindow.StillDelay);
        Invoke(card, "AllowOnce");
        Assert.Equal(ApprovalAnswer.ApprovedOnce, await asked.WaitAsync(_wait, Token));
        Assert.Equal(0, on.Keyboard.Taken);
        Assert.False(card.IsActive);
    });

    [Fact]
    public Task A_screen_readers_press_on_Deny_answers_at_once() => HeadlessSession.On(async () =>
    {
        using var on = new Rig();
        var asked = on.Ask();
        var card = await on.CardAsync();

        Invoke(card, "Deny");
        Assert.Equal(ApprovalAnswer.Denied, await asked.WaitAsync(_wait, Token));
    });

    [Fact]
    public Task The_click_that_gives_the_card_the_keyboard_is_the_one_that_allows() => HeadlessSession.On(async () =>
    {
        using var on = new Rig();
        var asked = on.Ask();
        var card = await on.CardAsync();
        on.Clock.Advance(PromptWindow.StillDelay);

        var allow = card.FindControl<Button>("AllowOnce")!;
        WindowInput.Press(card, allow);
        WindowInput.ActivateFromAnotherApp(card);
        WindowInput.Drain();
        WindowInput.Release(card, allow);

        Assert.Equal(ApprovalAnswer.ApprovedOnce, await asked.WaitAsync(_wait, Token));
    });

    [Fact]
    public Task A_card_that_moves_counts_its_second_again() => HeadlessSession.On(async () =>
    {
        using var on = new Rig();
        var asked = on.Ask();
        var card = await on.CardAsync();
        on.Clock.Advance(PromptWindow.StillDelay);
        Assert.True(card.HasBeenInFront);

        card.Position = new Avalonia.PixelPoint(card.Position.X + 40, card.Position.Y);
        WindowInput.Drain();
        Assert.False(card.HasBeenInFront);

        on.Deny(card);
        await asked.WaitAsync(_wait, Token);
    });

    [Fact]
    public Task Another_request_in_its_place_counts_its_own_second() => HeadlessSession.On(async () =>
    {
        using var on = new Rig();
        var first = on.Ask("FIRST");
        var card = await on.CardAsync();
        var second = on.Ask("SECOND");

        // Its place in the line makes the card taller, which counts its second again.
        await PromptedApp.UntilAsync(() => ((PromptViewModel)card.DataContext!).HasPlace);
        WindowInput.NextFrame(card);
        on.Clock.Advance(PromptWindow.StillDelay);

        Click(card, "AllowOnce");
        Assert.Equal(ApprovalAnswer.ApprovedOnce, await first.WaitAsync(_wait, Token));
        var next = await on.CardAsync(2);
        Assert.False(next.IsActive, "the next request took the keyboard with nobody asking for it");
        Click(next, "AllowOnce");
        Assert.False(IsAnswered(next), "a second click on the same place allowed the next request");

        on.Deny(next);
        await second.WaitAsync(_wait, Token);
    });

    [Fact]
    public Task Asked_for_from_the_keyboard_it_gets_it_and_gives_it_back_after_the_answer() => HeadlessSession.On(async () =>
    {
        using var on = new Rig();
        on.Keyboard.App = 42;
        var asked = on.Ask();
        var card = await on.CardAsync();
        Assert.EndsWith("Press Alt+Shift+K to answer from the keyboard.", ((PromptViewModel)card.DataContext!).Opening, StringComparison.Ordinal);

        Assert.True(on.Screen.BringForward());
        WindowInput.Drain();
        Assert.True(card.IsActive);
        Key(card, PhysicalKey.Escape);

        Assert.Equal(ApprovalAnswer.Denied, await asked.WaitAsync(_wait, Token));
        await PromptedApp.WithdrawnAsync(card);
        Assert.Equal(42, on.Keyboard.GivenTo);
    });

    [Fact]
    public Task It_does_not_take_the_focus_back_from_keypastes_window() => HeadlessSession.On(async () =>
    {
        using var on = new Rig();
        var asked = on.Ask();
        var card = await on.CardAsync();

        Assert.False(on.Screen.ReclaimFocus());
        Assert.False(card.IsActive);
        on.Deny(card);
        await asked.WaitAsync(_wait, Token);
    });

    [Fact]
    public Task Turned_off_the_card_takes_the_keyboard_as_it_appears() => HeadlessSession.On(async () =>
    {
        using var on = new Rig(leaves: false);
        var asked = on.Ask();
        var card = await on.CardAsync();

        Assert.True(card.IsActive);
        Assert.Equal(0, on.Keyboard.Aside);
        Assert.DoesNotContain("from the keyboard", ((PromptViewModel)card.DataContext!).Opening, StringComparison.Ordinal);
        Click(card, "Deny");
        await asked.WaitAsync(_wait, Token);
    });

    [Fact]
    public Task Given_the_keyboard_by_the_system_no_key_answers_until_the_person_clicks_the_card() => HeadlessSession.On(async () =>
    {
        using var on = new Rig();
        var asked = on.AskForValue();
        var card = await on.CardAsync();
        var prompt = (AgentCardViewModel)card.DataContext!;

        card.Activate();
        on.Clock.Advance(PromptWindow.StillDelay);
        WindowInput.Drain();
        TypeAnswer(card);
        Assert.False(prompt.Value!.HasValue, "what was typed for another app went into the card");
        Assert.False(prompt.IsAnswered);

        card.StartMove = _ => { };
        WindowInput.Tap(card, card.FindControl<TextBlock>("Question")!);
        on.Clock.Advance(PromptWindow.StillDelay);
        await PromptedApp.UntilAsync(() => prompt.IsArmed);
        TypeAnswer(card);
        var answer = await asked.WaitAsync(_wait, Token);
        Assert.Equal((ApprovalAnswer.ApprovedOnce, "typed"), (answer.Answer, answer.TakeValue()));
    });

    [Fact]
    public Task A_card_that_lost_the_keyboard_waits_for_the_person_again() => HeadlessSession.On(async () =>
    {
        using var on = new Rig();
        var asked = on.Ask();
        var card = await on.CardAsync();
        Assert.True(on.Screen.BringForward());
        WindowInput.Drain();
        Assert.True(card.TakesKeys);

        WindowInput.Deactivate(card);
        card.Activate();
        WindowInput.Drain();
        Assert.True(card.IsActive);
        Assert.False(card.TakesKeys, "the system gave back the keyboard and the card's keys answered it");

        Key(card, PhysicalKey.Escape);
        Assert.Equal(ApprovalAnswer.Denied, await asked.WaitAsync(_wait, Token));
    });

    [Fact]
    public Task A_click_in_the_first_second_does_nothing_and_leaves_the_keyboard() => HeadlessSession.On(async () =>
    {
        using var on = new Rig();
        var asked = on.Ask();
        var card = await on.CardAsync();

        Click(card, "Deny");
        Click(card, "AllowOnce");
        Assert.False(IsAnswered(card));
        Assert.Equal(0, on.Keyboard.Taken);
        Assert.False(card.IsActive);

        on.Deny(card);
        Assert.Equal(ApprovalAnswer.Denied, await asked.WaitAsync(_wait, Token));
    });

    [Fact]
    public Task Deny_answers_a_second_after_the_card_came_however_often_it_was_clicked_before() => HeadlessSession.On(async () =>
    {
        using var on = new Rig();
        var asked = on.Ask();
        var card = await on.CardAsync();
        var soon = PromptWindow.StillDelay - TimeSpan.FromMilliseconds(1);

        Click(card, "Deny");
        on.Clock.Advance(soon);
        Click(card, "Deny");
        Assert.False(IsAnswered(card));

        on.Clock.Advance(PromptWindow.StillDelay - soon);
        Click(card, "Deny");
        Assert.Equal(ApprovalAnswer.Denied, await asked.WaitAsync(_wait, Token));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_keyboard_handed_over_long_after_the_person_asked_answers_nothing(bool neverSays) => HeadlessSession.On(async () =>
    {
        using var on = new Rig();
        on.Keyboard.Gives = false;
        on.Keyboard.KeysProveIt = neverSays;
        var asked = on.Ask();
        var card = await on.CardAsync();
        Assert.True(on.Screen.BringForward());
        WindowInput.Drain();
        Assert.True(card.TakesKeys);

        on.Clock.Advance(KeyboardHold.Settled);
        WindowInput.Drain();
        Assert.Equal(neverSays, card.TakesKeys);

        on.Keyboard.Gives = true;
        WindowInput.ActivateFromAnotherApp(card);
        Assert.True(card.IsActive);
        Assert.False(card.TakesKeys, "the system handed over the keyboard and the card's keys answered it");

        on.Deny(card);
        Assert.Equal(ApprovalAnswer.Denied, await asked.WaitAsync(_wait, Token));
    });

    [Fact]
    public Task Stepping_hands_over_the_keyboard_once_and_only_when_the_line_moved() => HeadlessSession.On(async () =>
    {
        using var on = new Rig();
        var first = on.Ask("FIRST");
        var card = await on.CardAsync();
        var second = on.Ask("SECOND");
        Assert.True(on.Screen.BringForward());
        WindowInput.Drain();

        Step(card, 1);
        var next = await on.CardAsync(2);
        Assert.True(next.IsActive, "the request the person stepped to didn't get the keyboard");
        Assert.Equal(2, on.Keyboard.Taken);

        Step(next, 1);
        Key(next, PhysicalKey.Escape);
        Assert.Equal(ApprovalAnswer.Denied, await second.WaitAsync(_wait, Token));
        await PromptedApp.UntilAsync(() => card.IsVisible);
        on.Deny(card);
        await first.WaitAsync(_wait, Token);

        var third = on.Ask("THIRD");
        var last = await on.CardAsync(3);
        Assert.False(last.TakesKeys);
        on.Deny(last);
        await third.WaitAsync(_wait, Token);
    });

    [Fact]
    public Task An_arrow_at_the_end_leaves_the_keyboard_to_the_next_request() => HeadlessSession.On(async () =>
    {
        using var on = new Rig();
        var first = on.Ask("FIRST");
        var card = await on.CardAsync();
        var second = on.Ask("SECOND");
        Assert.True(on.Screen.BringForward());
        WindowInput.Drain();

        Step(card, -1);
        Assert.Equal(1, on.Keyboard.Taken);
        Key(card, PhysicalKey.Escape);
        await first.WaitAsync(_wait, Token);

        var next = await on.CardAsync(2);
        Assert.Equal(1, on.Keyboard.Taken);
        Assert.False(next.IsActive, "a request took the keyboard although the line hadn't moved");
        on.Deny(next);
        await second.WaitAsync(_wait, Token);
    });

    [Fact]
    public Task Opened_from_the_list_it_gets_the_keyboard_once() => HeadlessSession.On(async () =>
    {
        using var on = new Rig();
        var first = on.Ask("FIRST");
        var card = await on.CardAsync();
        var second = on.Ask("SECOND");
        Step(card, 1);
        var opened = await on.CardAsync(2);
        var showing = on.Screen.Showing!;
        Assert.Equal(0, on.Keyboard.Taken);

        Step(opened, -1);
        await PromptedApp.UntilAsync(() => card.IsVisible);
        showing.IsAskedFor = true;
        Step(card, 1);
        await PromptedApp.UntilAsync(() => opened.IsVisible);
        Assert.Equal(1, on.Keyboard.Taken);

        WindowInput.Deactivate(opened);
        Step(opened, -1);
        await PromptedApp.UntilAsync(() => card.IsVisible);
        Step(card, 1);
        await PromptedApp.UntilAsync(() => opened.IsVisible);
        Assert.Equal(1, on.Keyboard.Taken);

        on.Deny(opened);
        await second.WaitAsync(_wait, Token);
        await PromptedApp.UntilAsync(() => card.IsVisible);
        on.Deny(card);
        await first.WaitAsync(_wait, Token);
    });

    [Theory]
    [InlineData(true, "AllowOnce")]
    [InlineData(true, "Deny")]
    [InlineData(false, "AllowOnce")]
    [InlineData(false, "Deny")]
    public Task A_card_hidden_behind_another_takes_no_answer(bool leaves, string button) => HeadlessSession.On(async () =>
    {
        using var on = new Rig(leaves);
        var first = on.Ask("FIRST");
        var hidden = await on.CardAsync();
        on.Clock.Advance(PromptWindow.StillDelay);
        var second = on.Ask("SECOND");
        Step(hidden, 1);
        var inFront = await on.CardAsync(2);
        Assert.False(hidden.IsVisible);
        on.Clock.Advance(PromptWindow.StillDelay);

        Invoke(hidden, button);
        Assert.False(IsAnswered(hidden), "a request nobody saw was answered");
        Assert.False(hidden.IsVisible);
        Assert.True(inFront.IsVisible);

        on.Deny(inFront);
        await second.WaitAsync(_wait, Token);
        await PromptedApp.UntilAsync(() => hidden.IsVisible);
        WindowInput.NextFrame(hidden);
        on.Clock.Advance(PromptWindow.StillDelay);
        Invoke(hidden, button);
        Assert.Equal(button == "Deny" ? ApprovalAnswer.Denied : ApprovalAnswer.ApprovedOnce, await first.WaitAsync(_wait, Token));
    });

    private static void Invoke(PromptWindow card, string button)
    {
        ((IInvokeProvider)ControlAutomationPeer.CreatePeerForElement(card.FindControl<Button>(button)!)).Invoke();
        WindowInput.Drain();
    }

    private static void Step(PromptWindow card, int by)
    {
        var prompt = (PromptViewModel)card.DataContext!;
        (by < 0 ? prompt.PreviousCommand : prompt.NextCommand).Execute(null);
        WindowInput.Drain();
    }

    private static void TypeAnswer(PromptWindow card)
    {
        Tap(card, PhysicalKey.Tab);
        WindowInput.Type(card, "typed");
        Key(card, PhysicalKey.Enter);
    }

    private sealed class Rig : IDisposable
    {
        private readonly ApprovalGate _gate;
        private readonly List<Window> _shown = [];
        private readonly AgentCardSample _on = new();

        internal Rig(bool leaves = true)
        {
            var turns = new PromptTurns();
            Screen = new SharedPromptScreen(Clock, turns) { Keyboard = Keyboard, LeavesKeyboard = () => leaves, AnswerKeys = () => "Alt+Shift+K" };
            var channel = new WindowApprovalChannel(Clock, ApprovalLimits.Default.Window, screen: Screen);
            channel.Shown += (_, window) => _shown.Add(window);
            _gate = new ApprovalGate(channel, Clock, ApprovalLimits.Default, turns);
        }

        public void Dispose()
        {
            foreach (var window in _shown)
            {
                window.Close();
            }

            _gate.Dispose();
            _on.Dispose();
        }

        internal ManualClock Clock { get; } = new(AppClock.Start);

        internal FakeWindowKeyboard Keyboard { get; } = new();

        internal SharedPromptScreen Screen { get; }

        internal Task<ApprovalAnswer> Ask(string entry = "KEY") => Ask(entry, _on.Migrate());

        internal Task<CardAnswer> AskForValue() => AskAsync("value", _on.AddCron());

        private async Task<ApprovalAnswer> Ask(string entry, AgentAsk ask) => (await AskAsync(entry, ask)).Answer;

        private Task<CardAnswer> AskAsync(string entry, AgentAsk ask) =>
            _gate.AskAsync([$"{entry}|password"], new AgentQuestion(ask), Token, "agent\0claude-code").AsTask();

        /// <summary>Denies with a click, once the card has stood still.</summary>
        internal void Deny(PromptWindow card)
        {
            WindowInput.NextFrame(card);
            Clock.Advance(PromptWindow.StillDelay);
            Click(card, "Deny");
        }

        internal async Task<PromptWindow> CardAsync(int count = 1)
        {
            await PromptedApp.UntilAsync(() => _shown.Count >= count && _shown[^1].IsVisible);
            WindowInput.NextFrame(_shown[^1]);
            return (PromptWindow)_shown[^1];
        }
    }
}
