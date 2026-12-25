using Avalonia.Controls;
using Avalonia.Input;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Prompts;
using Keypaste.Desktop.Tests.Platform;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.Views.Cards;
using Xunit;
using static Keypaste.Desktop.Tests.Session.DesktopApprovalTests;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// Keep typing where I am: a request's card appears without the keyboard, no key answers it from elsewhere, and one click presses an allow
/// once the card has stood still for a second. What the system does with the focus is the fake's to say; the packaged app shows the rest.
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

        DrawnFrame.Capture(card);
        on.Clock.Advance(PromptWindow.StillDelay);
        Click(card, "AllowOnce");
        Assert.Equal(ApprovalAnswer.ApprovedOnce, await asked.WaitAsync(_wait, Token));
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

        Click(card, "Deny");
        await asked.WaitAsync(_wait, Token);
    });

    [Fact]
    public Task Another_request_in_its_place_counts_its_own_second() => HeadlessSession.On(async () =>
    {
        using var on = new Rig();
        var first = on.Ask("FIRST");
        var card = await on.CardAsync();
        var second = on.Ask("SECOND");
        on.Clock.Advance(PromptWindow.StillDelay);

        Click(card, "AllowOnce");
        Assert.Equal(ApprovalAnswer.ApprovedOnce, await first.WaitAsync(_wait, Token));
        var next = await on.CardAsync(2);
        Assert.False(next.IsActive, "the next request took the keyboard with nobody asking for it");
        Click(next, "AllowOnce");
        Assert.False(IsAnswered(next), "a second click on the same place allowed the next request");

        Click(next, "Deny");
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
        Click(card, "Deny");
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

    private sealed class Rig : IDisposable
    {
        private readonly ApprovalGate _gate;
        private readonly List<Window> _shown = [];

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
        }

        internal ManualClock Clock { get; } = new(AppClock.Start);

        internal FakeWindowKeyboard Keyboard { get; } = new();

        internal SharedPromptScreen Screen { get; }

        internal Task<ApprovalAnswer> Ask(string entry = "KEY") =>
            _gate.AskAsync($"{entry}|password", ApprovalPrompt.For("claude-code", new EntryName("env/dev", entry), "password", "deploy"), Token, "agent\0claude-code").AsTask();

        internal async Task<PromptWindow> CardAsync(int count = 1)
        {
            await PromptedApp.UntilAsync(() => _shown.Count >= count && _shown[^1].IsVisible);
            DrawnFrame.Capture(_shown[^1]);
            return (PromptWindow)_shown[^1];
        }
    }
}
