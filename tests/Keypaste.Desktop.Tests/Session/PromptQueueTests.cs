using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core.Approval;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Prompts;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.Views.Cards;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Messages.Requests;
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

            Assert.Equal("Joins the waiting list in 0:45", Card(line.Shown[1]).DeniesIn);
            Card(line.Shown[1]).Escape();
            await second.WaitAsync(_wait, Token);
        });

    /// <summary>A card nobody answers stays up saying it expired and nothing was given, holding the line, until it is dismissed.</summary>
    [Fact]
    public Task An_expired_card_stays_saying_so_until_dismissed_and_then_the_next_shows() =>
        HeadlessSession.On(async () =>
        {
            await using var line = Line.Start();
            var first = line.AskEdit();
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

    /// <summary>An agent's card closes once its request ended, and a press meant for it answers nothing on the card that takes its place.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task An_agents_card_closes_when_its_request_ends(bool agentGaveUp) =>
        HeadlessSession.On(async () =>
        {
            await using var line = Line.Start();
            using var agent = new CancellationTokenSource();
            var first = line.Ask("FIRST", calls: agent.Token);
            await Until(() => line.Shown.Count == 1);
            var second = line.Ask("SECOND", "agent\0cursor");
            await Until(() => Card(line.Shown[0]).HasPlace);

            if (agentGaveUp)
            {
                await agent.CancelAsync();
            }
            else
            {
                line.Clock.Advance(ApprovalLimits.Default.Window);
            }

            Assert.Equal(agentGaveUp ? ApprovalAnswer.Cancelled : ApprovalAnswer.TimedOut, await first.WaitAsync(_wait, Token));
            await Until(() => line.Shown.Count == 2 && line.Shown[1].IsVisible && !line.Shown[0].IsVisible);
            var next = Card(line.Shown[1]);
            line.Clock.Advance(PromptViewModel.ArmingDelay - TimeSpan.FromMilliseconds(1));
            next.AllowOnceCommand.Execute(null);
            next.DenyCommand.Execute(null);
            next.Escape();
            Assert.False(next.IsArmed);
            Assert.False(next.IsAnswered);

            line.Clock.Advance(TimeSpan.FromMilliseconds(1));
            next.Escape();
            Assert.Equal(ApprovalAnswer.Denied, await second.WaitAsync(_wait, Token));
        });

    /// <summary>A lock takes an expired card down with the requests still asking.</summary>
    [Fact]
    public Task A_lock_takes_an_expired_card_down() =>
        HeadlessSession.On(async () =>
        {
            await using var line = Line.Start();
            var first = line.AskEdit();
            await Until(() => line.Shown.Count == 1);

            line.Clock.Advance(ApprovalLimits.Default.Window);
            await first.WaitAsync(_wait, Token);
            await Until(() => Card(line.Shown[0]).IsExpired);

            line.Turns.DismissHeld();
            await Until(() => !line.Shown[0].IsVisible && line.Turns.Current is null);
        });

    /// <summary>A lock leaves no card, whether a request's time ran out just before it or just after, and nothing can answer the request any more.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_lock_leaves_no_card_in_either_order(bool lockFirst) =>
        HeadlessSession.On(async () =>
        {
            await using var line = Line.Start();
            using var owner = new CancellationTokenSource();
            Withdrawals.AddOwner(owner.Token);
            var asked = line.Ask("FIRST");
            await Until(() => line.Shown.Count == 1);
            var card = Card(line.Shown[0]);

            if (lockFirst)
            {
                Lock();
            }
            else
            {
                // The moment the card is held, before its request has ended.
                line.Turns.Changed += (_, _) =>
                {
                    if (!owner.IsCancellationRequested && line.Turns.Requests == 0)
                    {
                        Lock();
                    }
                };
            }

            line.Clock.Advance(ApprovalLimits.Default.Window);
            Assert.NotEqual(ApprovalAnswer.ApprovedOnce, await asked.WaitAsync(_wait, Token));
            await Until(() => !line.Shown[0].IsVisible);
            WindowInput.Drain();

            Assert.True(owner.IsCancellationRequested);
            Assert.Null(line.Turns.Current);
            Assert.False(card.IsExpired);
            Assert.False(card.AllowOnceCommand.CanExecute(null));

            void Lock()
            {
                owner.Cancel();
                line.Turns.DismissHeld();
            }
        });

    /// <summary>A lock closes every kind of card a value can be typed on, or that stays up once its time ran out, so none is left holding one.</summary>
    [Theory]
    [InlineData("typed", false)]
    [InlineData("typed", true)]
    [InlineData("terminal", false)]
    [InlineData("terminal", true)]
    public Task A_lock_closes_every_card_that_can_hold_a_value(string kind, bool isLate) =>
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

            if (Card(window) is AgentCardViewModel { Value: { } value })
            {
                value.Replace("made-up-value");
            }

            if (isLate)
            {
                line.Clock.Advance(ApprovalLimits.Default.Window);

                // The begun card still asks past its time; the terminal's has ended and stays up to say so.
                if (kind == "terminal")
                {
                    await asked.WaitAsync(_wait, Token);
                }

                WindowInput.Drain();
                Assert.True(window.IsVisible);
            }

            // What a lock does: it withdraws what still asks, then takes down the cards that stayed up.
            await vault.CancelAsync();
            line.Turns.DismissHeld();

            await Until(() => closed);
            await asked.WaitAsync(_wait, Token);
        });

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
        private readonly AgentCardSample _on = new();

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

        internal async Task<ApprovalAnswer> Ask(string entry, string asker = "agent\0claude-code", CancellationToken? calls = null) =>
            (await Kept(_gate.AskAsync([$"{entry}|password"], new AgentQuestion(_on.Migrate()), calls ?? Token, asker).AsTask())).Answer;

        /// <summary>Asks for a terminal's change, whose card stays up once its time ran out.</summary>
        internal Task<ApprovalAnswer> AskEdit(CancellationToken? vault = null) =>
            Kept(_gate.AskAsync(["edit"], () => new TerminalEditPrompt { Command = "keypaste set", Item = "work/github", Changes = ["Replaces its password."] }, vault ?? Token).AsTask());

        /// <summary>Asks with a card that can hold a value past its time, for a vault whose lock cancels <paramref name="vault"/>.</summary>
        internal Task AskHolding(string kind, CancellationToken vault)
        {
            Withdrawals.AddOwner(vault);

            if (kind != "typed")
            {
                return AskEdit(vault);
            }

            // As the app asks for an agent, which is what lets a begun card outlast its time.
            _gate.KeepsUnanswered = true;
            LateAsk.Current = new LateAsk("one", finishes: false, kind, "deploy") { Call = Deadline.Starting(Clock, ApprovalLimits.Default.Window) };
            var asked = _gate.AskAsync([kind], new AgentQuestion(_on.AddWebhook()), vault, "agent\0claude-code").AsTask();
            LateAsk.Current = null;
            return Kept(asked);
        }

        private Task<T> Kept<T>(Task<T> asking)
        {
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
            _on.Dispose();
        }
    }
}
