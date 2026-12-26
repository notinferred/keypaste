using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Requests;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Prompts;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Cards;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// The one waiting line on the desktop: one card shows at a time, saying which it is, "1 of 3", with arrows that step
/// through the line; each card's time starts on its turn, it arms again at every switch, and one that expires stays up
/// saying so until dismissed (DESIGN, Approval card family; THREATS.md T-11).
/// </summary>
[Trait("Level", "UI")]
public sealed class PromptQueueTests
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public Task One_card_shows_at_a_time_saying_n_of_N_and_the_arrows_step_through_the_line() =>
        HeadlessSession.On(async () =>
        {
            await using var line = Line.Start();
            var first = line.Ask("FIRST");
            await Until(() => line.Shown.Count == 1);
            var head = Card(line.Shown[0]);
            Assert.False(head.HasPlace, "a card alone said which it was");

            var second = line.Ask("SECOND", "agent\0cursor");
            var third = line.Ask("THIRD", "agent\0codex");
            await Until(() => head.Place == "1 of 3");
            Assert.Equal("1 of 3", Text(line.Shown[0]));
            Assert.Single(line.Shown);

            head.NextCommand.Execute(null);
            await Until(() => line.Shown.Count == 2 && line.Shown[1].IsVisible && !line.Shown[0].IsVisible);
            Assert.Equal("2 of 3", Card(line.Shown[1]).Place);

            Card(line.Shown[1]).PreviousCommand.Execute(null);
            await Until(() => line.Shown[0].IsVisible && !line.Shown[1].IsVisible);

            head.Escape();
            Assert.Equal(ApprovalAnswer.Denied, await first.WaitAsync(_wait, Token));
            await Until(() => line.Shown[1].IsVisible && Card(line.Shown[1]).Place == "1 of 2");

            Card(line.Shown[1]).Escape();
            Assert.Equal(ApprovalAnswer.Denied, await second.WaitAsync(_wait, Token));
            await Until(() => line.Shown.Count == 3 && line.Shown[2].IsVisible);
            Assert.False(Card(line.Shown[2]).HasPlace, "the last card said others waited");
            Card(line.Shown[2]).Escape();
            Assert.Equal(ApprovalAnswer.Denied, await third.WaitAsync(_wait, Token));
        });

    /// <summary>A card stepped to arms again: no key presses an allow until it has been shown a second, as when it first opened.</summary>
    [Fact]
    public Task A_switch_in_the_line_arms_the_card_again() =>
        HeadlessSession.On(async () =>
        {
            await using var line = Line.Start();
            var first = line.Ask("FIRST");
            await Until(() => line.Shown.Count == 1);
            var second = line.Ask("SECOND", "agent\0cursor");
            await Until(() => Card(line.Shown[0]).HasPlace);

            Card(line.Shown[0]).Arm();
            Card(line.Shown[0]).NextCommand.Execute(null);
            await Until(() => line.Shown.Count == 2 && line.Shown[1].IsVisible);
            Assert.False(Card(line.Shown[1]).IsArmed, "the card stepped to was armed at once");

            Card(line.Shown[1]).PreviousCommand.Execute(null);
            await Until(() => line.Shown[0].IsVisible);
            Assert.False(Card(line.Shown[0]).IsArmed, "the card stepped back to kept its arming");

            Card(line.Shown[0]).Escape();
            await first.WaitAsync(_wait, Token);
            await Until(() => line.Shown[1].IsVisible);
            Card(line.Shown[1]).Escape();
            await second.WaitAsync(_wait, Token);
        });

    /// <summary>The second card's time starts when it shows: the time it waited behind the first never counts against it.</summary>
    [Fact]
    public Task A_card_s_time_starts_on_its_turn() =>
        HeadlessSession.On(async () =>
        {
            await using var line = Line.Start();
            var first = line.Ask("FIRST");
            await Until(() => line.Shown.Count == 1);
            var second = line.Ask("SECOND", "agent\0cursor");
            await Until(() => Card(line.Shown[0]).HasPlace);

            line.Clock.Advance(TimeSpan.FromSeconds(30));
            Card(line.Shown[0]).Escape();
            await first.WaitAsync(_wait, Token);
            await Until(() => line.Shown.Count == 2 && line.Shown[1].IsVisible);

            Assert.Equal("Denies in 0:45", Card(line.Shown[1]).DeniesIn);
            Card(line.Shown[1]).Escape();
            await second.WaitAsync(_wait, Token);
        });

    /// <summary>A card nobody answers stays up saying it expired and nothing was given, holding the line, until it is dismissed.</summary>
    [Fact]
    public Task An_expired_card_stays_saying_so_until_dismissed_and_then_the_next_shows() =>
        HeadlessSession.On(async () =>
        {
            await using var line = Line.Start();
            var first = line.Ask("FIRST");
            await Until(() => line.Shown.Count == 1);
            var second = line.Ask("SECOND", "agent\0cursor");
            await Until(() => Card(line.Shown[0]).HasPlace);

            line.Clock.Advance(ApprovalLimits.Default.Window);
            Assert.Equal(ApprovalAnswer.TimedOut, await first.WaitAsync(_wait, Token));
            var expired = Card(line.Shown[0]);
            await Until(() => expired.IsExpired);

            Assert.True(line.Shown[0].IsVisible, "the expired card came down");
            Assert.Equal(PromptViewModel.ExpiredText, "Expired, nothing was given.");
            Assert.StartsWith("Asked ", expired.ExpiredDetail, StringComparison.Ordinal);
            Assert.Equal("1 of 2", expired.Place);
            Assert.Single(line.Shown);
            Assert.False(expired.AllowOnceCommand.CanExecute(null));

            expired.DismissCommand.Execute(null);
            await Until(() => line.Shown.Count == 2 && line.Shown[1].IsVisible && !line.Shown[0].IsVisible);
            Card(line.Shown[1]).Escape();
            await second.WaitAsync(_wait, Token);
        });

    /// <summary>A lock takes an expired card down with the requests still asking.</summary>
    [Fact]
    public Task A_lock_takes_an_expired_card_down() =>
        HeadlessSession.On(async () =>
        {
            await using var line = Line.Start();
            var first = line.Ask("FIRST");
            await Until(() => line.Shown.Count == 1);

            line.Clock.Advance(ApprovalLimits.Default.Window);
            await first.WaitAsync(_wait, Token);
            await Until(() => Card(line.Shown[0]).IsExpired);

            line.Turns.DismissHeld();
            await Until(() => !line.Shown[0].IsVisible && line.Turns.Current is null);
        });

    /// <summary>A lock closes every kind of card a value can be typed or shown on, still asking or expired, so none is left holding one.</summary>
    [Theory]
    [InlineData("save", false)]
    [InlineData("save", true)]
    [InlineData("value", false)]
    [InlineData("value", true)]
    [InlineData("supplied", false)]
    [InlineData("supplied", true)]
    [InlineData("clash", false)]
    [InlineData("clash", true)]
    public Task A_lock_closes_every_card_that_can_hold_a_value(string kind, bool expired) =>
        HeadlessSession.On(async () =>
        {
            await using var line = Line.Start();
            using var vault = new CancellationTokenSource();
            var asked = line.AskHolding(kind, vault.Token);
            await Until(() => line.Shown.Count == 1 && line.Shown[0].IsVisible);
            var window = line.Shown[0];
            Assert.NotNull(MacWindowCover.Shape(window));
            var closed = false;
            window.Closed += (_, _) => closed = true;

            if (expired)
            {
                line.Clock.Advance(ApprovalLimits.Default.Window);
                await asked.WaitAsync(_wait, Token);
                await Until(() => Card(window).IsExpired);
                Assert.True(window.IsVisible);
            }

            // What a lock does: it withdraws what still asks, then takes the expired cards down.
            await vault.CancelAsync();
            line.Turns.DismissHeld();

            await Until(() => closed);
            await asked.WaitAsync(_wait, Token);
        });

    private static ApprovalPrompt Prompt(string entry) => ApprovalPrompt.For("claude-code", new EntryName("env/dev", entry), "password", "deploy");

    private static PromptViewModel Card(Window window) => (PromptViewModel)window.DataContext!;

    // What the head's place says, as drawn.
    private static string? Text(Window window) =>
        window.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(text => text.Name == "Place")?.Text;

    private static Task Until(Func<bool> condition) =>
        Eventually.HoldsAsync(() => { WindowInput.Drain(); return condition(); }, _wait, "the cards never reached that state");

    /// <summary>One gate over a window channel sharing one line, as the app's open vaults do.</summary>
    private sealed class Line : IAsyncDisposable
    {
        private readonly ApprovalGate _gate;
        private readonly List<Task> _asked = [];

        private Line()
        {
            Clock = new ManualClock(AppClock.Start);
            Turns = new PromptTurns();
            var channel = new WindowApprovalChannel(Clock, ApprovalLimits.Default.Window, screen: new SharedPromptScreen(Clock, Turns));
            channel.Shown += (_, window) => Shown.Add(window);
            _gate = new ApprovalGate(channel, Clock, ApprovalLimits.Default, Turns);
        }

        internal ManualClock Clock { get; }

        internal PromptTurns Turns { get; }

        internal List<Window> Shown { get; } = [];

        internal static Line Start() => new();

        /// <summary>Asks with one of the cards a value can be typed or shown on, for a vault whose lock cancels <paramref name="vault"/>.</summary>
        internal Task AskHolding(string kind, CancellationToken vault)
        {
            Withdrawals.AddOwner(vault);
            Task asking = kind switch
            {
                "save" => _gate.AskSavingAsync(kind, SavePrompt.For("Claude Code", "claude-code", "work/stripe", "STRIPE_KEY", "the new key"), vault).AsTask(),
                "value" => _gate.AskForValueAsync(kind, ValuePromptTests.AgentPrompt(), vault).AsTask(),
                "supplied" => _gate.AskAsync(kind, SuppliedValuePromptTests.Prompt(), vault).AsTask(),
                _ => _gate.AskAsync(kind, ClashPickerTests.AgentPrompt(), vault).AsTask(),
            };
            _asked.Add(asking);
            return asking;
        }

        internal Task<ApprovalAnswer> Ask(string entry, string asker = "agent\0claude-code")
        {
            var asking = _gate.AskAsync($"{entry}|password", Prompt(entry), Token, asker).AsTask();
            _asked.Add(asking);
            return asking;
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var window in Shown)
            {
                window.Close();
            }

            await Task.WhenAll(_asked).WaitAsync(_wait, Token);
            _gate.Dispose();
        }
    }
}
