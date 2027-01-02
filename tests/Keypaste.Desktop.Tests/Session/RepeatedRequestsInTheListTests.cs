using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.Views.Agents;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Agents;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Messages.Requests;
using Xunit;
using static Keypaste.Desktop.Tests.Session.DesktopApprovalTests;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>What the person sees of an agent that keeps asking: one line that counts, one line for many, when they said no before, and what a lock ended.</summary>
[Trait("Level", "UI")]
public sealed class RepeatedRequestsInTheListTests
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public Task A_repeat_is_counted_on_the_one_line_and_on_its_card() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync(keepsUnanswered: true);
        using var list = List(app);
        await UnansweredRequestsTests.LeftUnansweredAsync(app, app.Ask());
        await PromptedApp.UntilAsync(() => list.HasRows);
        var row = Assert.Single(list.Rows);
        app.Clock.Advance(TimeSpan.FromMinutes(5));

        await QuietlyAsync(app, app.Ask(), () => row.Request.Question.Attempts == 2);
        app.Clock.Advance(TimeSpan.FromMinutes(2));
        WindowInput.Drain();

        Assert.Same(row, Assert.Single(list.Lines));
        Assert.Equal("1", list.CountText);
        Assert.Equal("2 times, last 2 min ago", row.When);
        Assert.EndsWith(", ci-probe, asked 2 times, last 2 minutes ago", row.Spoken, StringComparison.Ordinal);

        var opened = row.OpenCommand.ExecuteAsync(null);
        var card = await app.PromptAsync(2);
        Assert.Equal("Asked 2 times, last 2 minutes ago", ((PromptViewModel)card.DataContext!).AskedAgo);
        await app.ArmAsync();
        Click(card, "Deny");
        await opened.WaitAsync(_wait, Token);
    });

    /// <summary>A request may be kept for more than an hour, where minutes alone would say little.</summary>
    [Fact]
    public void A_line_counts_hours_from_the_first_on()
    {
        var at = AppClock.Start;
        Assert.Equal(
            ["just now", "1 min ago", "59 min ago", "1 hour ago", "3 hours ago"],
            new[] { 0, 1, 59, 60, 200 }.Select(minutes => WaitingWords.Age(at, at + TimeSpan.FromMinutes(minutes))));
    }

    /// <summary>The card of the same request again says what the person last said of it and when, until a lock, which forgets it.</summary>
    [Theory]
    [InlineData("Deny", "You denied this 1 minute ago")]
    [InlineData("AllowOnce", "You allowed this 1 minute ago")]
    public Task A_card_after_an_answer_says_when_and_a_screen_reader_hears_it(string answer, string said) => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync(keepsUnanswered: true);
        await AnsweredAsync(app, app.Ask(), 1, answer);
        Assert.False(Line(app.Windows[0]).IsVisible);
        app.Clock.Advance(TimeSpan.FromMinutes(1));

        var asked = app.Ask();
        var card = await app.PromptAsync(2);

        Assert.True(Line(card).IsEffectivelyVisible);
        Assert.Equal(said, card.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "AnsweredBeforeText").Text);
        Assert.Contains($"{said}.", ((PromptViewModel)card.DataContext!).Opening, StringComparison.Ordinal);
        Click(card, "Deny");
        await asked.WaitAsync(_wait, Token);
        await PromptedApp.WithdrawnAsync(card);
        app.Authority.Session.Lock(VaultLockReason.Manual);
        await app.UnlockAgainAsync();

        var later = app.Ask();
        card = await app.PromptAsync(3);
        Assert.False(Line(card).IsVisible);
        Click(card, "Deny");
        await later.WaitAsync(_wait, Token);

        static Control Line(Window window) => window.GetVisualDescendants().OfType<Grid>().Single(grid => grid.Name == "AnsweredBefore");
    });

    [Fact]
    public Task A_busy_agents_requests_share_one_line_that_opens_to_each_by_keyboard() => HeadlessSession.On(async () =>
    {
        await using var app = await StartBusyAsync(3);
        using var list = List(app);
        var window = new Window { Width = 400, Height = 500, Content = new WaitingForYouView { DataContext = list } };
        window.Show();
        WindowInput.Drain();

        var group = Assert.IsType<WaitingGroup>(Assert.Single(list.Lines));
        Assert.Equal(("3 different requests", "ci-probe", "last just now", "3"), (group.Asks, group.From, group.When, list.CountText));
        var line = Assert.Single(Buttons(window));
        Assert.Equal("3 different requests, ci-probe, last just now", AutomationProperties.GetName(line));
        Assert.Equal(ExpandCollapseState.Collapsed, State(line));

        window.Activate();
        line.Focus();
        Tap(window, PhysicalKey.Enter);
        WindowInput.Drain();
        Assert.Equal(ExpandCollapseState.Expanded, State(line));
        Assert.Equal(4, Buttons(window).Count);
        Assert.Equal(list.Rows.Select(row => row.Spoken), Buttons(window).Skip(1).Select(AutomationProperties.GetName));

        // Each is answered by itself, and the keyboard goes on to the one after it.
        Buttons(window)[2].Focus(NavigationMethod.Tab);
        Tap(window, PhysicalKey.Enter);
        var card = await app.PromptAsync(4);
        Assert.Contains("K5", ((AgentCardViewModel)card.DataContext!).Ask.Keys[0].Title, StringComparison.Ordinal);
        await app.ArmAsync();
        Click(card, "Deny");
        await PromptedApp.UntilAsync(() => list.Count == 2);
        await PromptedApp.WithdrawnAsync(card);
        window.Activate();
        WindowInput.Drain();
        Assert.Same(group, Assert.Single(list.Lines));
        Assert.Equal("2 different requests", group.Asks);
        Assert.Same(Buttons(window)[2], window.FocusManager!.GetFocusedElement());

        // One alone is a line like any other.
        var opened = list.Rows[0].OpenCommand.ExecuteAsync(null);
        var next = await app.PromptAsync(5);
        await app.ArmAsync();
        Click(next, "Deny");
        await opened.WaitAsync(_wait, Token);
        await PromptedApp.UntilAsync(() => list.Count == 1);
        Assert.Same(list.Rows[0], Assert.Single(list.Lines));
        window.Close();
    });

    /// <summary>The last line goes while it holds the keyboard, which the agents under it then have.</summary>
    [Fact]
    public Task The_keyboard_goes_to_the_agents_when_the_last_line_goes() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync(keepsUnanswered: true);
        await UnansweredRequestsTests.LeftUnansweredAsync(app, app.Ask());
        await PromptedApp.UntilAsync(() => app.Unanswered.All.Count == 1);
        using var sample = new AgentsSample().WithClaude();
        using var shell = Shell(app, sample);
        var window = InWindow(shell);
        shell.Current = Destinations.Of(DestinationKind.AgentActivity);
        WindowInput.Drain();

        window.Activate();
        Assert.Single(Buttons(window)).Focus(NavigationMethod.Tab);
        Tap(window, PhysicalKey.Enter);
        var card = await app.PromptAsync(2);
        await app.ArmAsync();
        Click(card, "Deny");
        await PromptedApp.WithdrawnAsync(card);
        await PromptedApp.UntilAsync(() => Buttons(window).Count == 0);
        window.Activate();
        WindowInput.Drain();

        var agents = window.GetVisualDescendants().OfType<ListBox>().Single(box => box.Name == "AgentRows");
        Assert.Same(agents.ContainerFromItem(agents.SelectedItem!), window.FocusManager!.GetFocusedElement());
        window.Close();
    });

    /// <summary>Tools keypaste can't recognize share a line whatever each calls itself, and it takes no one's name for the others'.</summary>
    [Fact]
    public async Task Tools_that_are_not_connected_share_a_line_that_names_none_of_them()
    {
        UnansweredRequests requests = new();
        using Opened work = new(requests, "work");
        await work.DenyThreeAsync();
        await work.AskAsync("K2", "first-tool");
        await work.AskAsync("K3", "first-tool");
        using WaitingForYouViewModel list = new(requests, work.Clock, null);
        Assert.Equal("first-tool", Assert.IsType<WaitingGroup>(Assert.Single(list.Lines)).From);

        await work.AskAsync("K4", "second-tool");

        var group = Assert.IsType<WaitingGroup>(Assert.Single(list.Lines));
        Assert.Equal(("3 different requests", "Tools that aren’t connected", null), (group.Asks, group.From, group.Mark));
        Assert.Equal("3 different requests, Tools that aren’t connected, last just now", group.Spoken);

        using Opened home = new(requests, "home");
        Assert.Equal("Tools that aren’t connected · work", Assert.IsType<WaitingGroup>(Assert.Single(list.Lines)).From);
    }

    /// <summary>A lock ends what waits in every open vault, and the person is told of each vault's once it is open again, by request and not by attempt.</summary>
    [Fact]
    public async Task What_a_lock_ended_is_counted_over_the_vaults_open_again()
    {
        UnansweredRequests requests = new();
        using WaitingForYouViewModel list = new(requests, new ManualClock(AppClock.Start), null);

        foreach (var (vault, asked) in new[] { ("work", 2), ("home", 1), ("old", 1) })
        {
            using Opened open = new(requests, vault);
            await open.DenyThreeAsync();

            for (var at = 1; at <= asked; at++)
            {
                await open.AskAsync($"K{at}", "first-tool");
                await open.AskAsync($"K{at}", "first-tool");
            }

            open.Lock();
        }

        Assert.False(list.HasEnded);
        using Opened work = new(requests, "work");
        using Opened home = new(requests, "home");
        Assert.Equal("3 requests ended when keypaste locked", list.EndedText);
        list.EndedIsToldCommand.Execute(null);
        Assert.False(list.HasEnded);

        using Opened old = new(requests, "old");
        Assert.Equal("1 request ended when keypaste locked", list.EndedText);
    }

    /// <summary>A vault open in the app, whose agents' requests wait without a card once the person denied three.</summary>
    private sealed class Opened : IApprovalChannel, IDisposable
    {
        private readonly UnansweredRequests _requests;
        private readonly SessionLifetime _lifetime = new("session");
        private readonly ApprovalGate _gate;

        internal Opened(UnansweredRequests requests, string vault)
        {
            _requests = requests;
            _gate = new ApprovalGate(this, Clock, ApprovalLimits.Default);
            requests.Follow(_gate, _lifetime, vault, () => vault);
        }

        internal ManualClock Clock { get; } = new(AppClock.Start);

        internal async Task DenyThreeAsync()
        {
            foreach (var item in new[] { "D1", "D2", "D3" })
            {
                await AskAsync(item, "first-tool", isDenied: true);
            }
        }

        internal async Task AskAsync(string item, string tool, bool isDenied = false)
        {
            Withdrawals.AddOwner(_lifetime.Waiting);
            LateAsk.Current = new LateAsk("one", finishes: false, item, "deploy") { AgentWaits = isDenied, Call = Deadline.Starting(Clock, ApprovalLimits.Default.Window) };
            var said = (await _gate.AskAsync(item, new AgentQuestion(new AgentAsk(Who.AllAgents, tool, AskedFor.Read, [new AskedKey("password", item, null, "password", new RuledType(FieldType.Secret))])) { IsRecognized = false }, Token)).Answer;
            Assert.Equal(isDenied ? ApprovalAnswer.Denied : ApprovalAnswer.AskedOnly, said);
        }

        public ValueTask<CardAnswer> AskAsync(AgentQuestion question, CancellationToken cancellationToken) => new(new CardAnswer(ApprovalAnswer.Denied));

        internal void Lock() => _lifetime.End();

        public void Dispose()
        {
            _requests.Leave(_gate);
            _gate.Dispose();
            _lifetime.Dispose();
        }
    }

    /// <summary>One whose card the person left is a line of its own beside them.</summary>
    [Fact]
    public Task A_request_that_had_a_card_keeps_its_own_line() => HeadlessSession.On(async () =>
    {
        await using var app = await StartBusyAsync(2, leaves: true);
        using var list = List(app);

        Assert.Equal([typeof(UnansweredRow), typeof(UnansweredRow), typeof(UnansweredRow), typeof(WaitingGroup)], list.Lines.Select(line => line.GetType()));
        Assert.Equal(5, list.Count);
    });

    [Fact]
    public Task After_an_unlock_the_person_is_told_once_how_many_the_lock_ended() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync(keepsUnanswered: true);
        await UnansweredRequestsTests.LeftUnansweredAsync(app, app.Ask());
        await UnansweredRequestsTests.LeftUnansweredAsync(app, app.AskRun(), 2);
        await PromptedApp.UntilAsync(() => app.Unanswered.All.Count == 2);
        await QuietlyAsync(app, app.Ask(), () => app.Unanswered.All[0].Question.Attempts == 2);
        app.Authority.Session.Lock(VaultLockReason.Manual);
        await app.UnlockAgainAsync();

        using var sample = new AgentsSample().WithClaude();
        using var shell = Shell(app, sample);
        var window = InWindow(shell);
        var notice = window.GetVisualDescendants().OfType<ToastBox>().Single(box => box.Name == "EndedAtLock");
        Assert.True(notice.IsEffectivelyVisible);
        Assert.Equal("2 requests ended when keypaste locked", notice.Message);
        Assert.Equal(notice.Message, Announcer.GetSays(notice));
        var show = notice.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "ToastOffer");

        show.Focus(NavigationMethod.Tab);
        Tap(window, PhysicalKey.Enter);
        WindowInput.Drain();
        Assert.Equal(DestinationKind.AgentActivity, shell.Current.Kind);
        Assert.True(notice.IsEffectivelyVisible, "Agents said nothing of them");
        Assert.False(show.IsEffectivelyVisible, "the notice offered the page it is on");

        shell.Current = Destinations.Of(DestinationKind.Settings);
        WindowInput.Drain();
        Assert.False(notice.IsEffectivelyVisible);
        window.Close();

        using var later = Shell(app, sample);
        Assert.False(later.WaitingForYou!.HasEnded);
    });

    [Fact]
    public Task Closing_the_notice_is_having_been_told() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync(keepsUnanswered: true);
        await UnansweredRequestsTests.LeftUnansweredAsync(app, app.Ask());
        await PromptedApp.UntilAsync(() => app.Unanswered.All.Count == 1);
        app.Authority.Session.Lock(VaultLockReason.Manual);
        using var list = List(app);
        Assert.False(list.HasEnded, "a locked vault said what it held");

        await app.UnlockAgainAsync();
        await PromptedApp.UntilAsync(() => list.HasEnded);
        Assert.Equal("1 request ended when keypaste locked", list.EndedText);
        list.EndedIsToldCommand.Execute(null);
        await PromptedApp.UntilAsync(() => !list.HasEnded);
        Assert.Equal(0, app.Unanswered.EndedAtLock);
    });

    /// <summary>With as many waiting as can, in the smallest window and at 200%, every one is reached, and so are the agents under them.</summary>
    [Theory]
    [InlineData(100, 720, 520)]
    [InlineData(200, 1440, 900)]
    public Task A_full_list_scrolls_and_leaves_the_agents_in_reach(int percent, double width, double height) => HeadlessSession.On(async () =>
    {
        await using var app = await StartBusyAsync(9, leaves: true);
        using var sample = new AgentsSample().WithClaude();
        using var shell = Shell(app, sample);

        try
        {
            Keypaste.Desktop.Platform.InterfaceZoom.Set(percent);
            var window = InWindow(shell, width, height);
            shell.Current = Destinations.Of(DestinationKind.AgentActivity);
            WindowInput.Drain();
            Buttons(window).Single(button => button.Name == "WaitingGroup").Command!.Execute(null);
            WindowInput.Drain();

            var column = window.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "ListColumn");
            var agents = window.GetVisualDescendants().OfType<ListBox>().Single(box => box.Name == "AgentRows");
            Assert.True(agents.ContainerFromIndex(0)!.IsEffectivelyVisible);
            Assert.True(agents.TranslatePoint(new Point(0, 30), column)!.Value.Y <= column.Bounds.Height, "the agents are pushed out of the window");

            var last = Buttons(window).Last(button => button.Name == "WaitingRequest");
            last.Focus(NavigationMethod.Tab);
            WindowInput.Drain();
            var scroller = last.FindAncestorOfType<ScrollViewer>()!;
            var top = last.TranslatePoint(default, scroller)!.Value.Y;
            Assert.True(top >= -0.5 && top + last.Bounds.Height <= scroller.Bounds.Height + 0.5, $"the last request is at {top} of {scroller.Bounds.Height}");
            var when = last.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "WaitingWhen");
            Assert.True(when.TranslatePoint(new Point(when.Bounds.Width, 0), last)!.Value.X <= last.Bounds.Width, "when it was asked is cut");
            window.Close();
        }
        finally
        {
            Keypaste.Desktop.Platform.InterfaceZoom.Set(100);
        }
    });

    /// <summary>An app whose agent had three cards refused or left, and then asked <paramref name="more"/> other things, which wait without a card.</summary>
    internal static async Task<PromptedApp> StartBusyAsync(int more, bool leaves = false)
    {
        var app = await PromptedApp.StartAsync(keepsUnanswered: true, seed: vault =>
        {
            for (var at = 1; at <= 3 + more; at++)
            {
                vault.AddEntry(new VaultEntry { GroupPath = "env/ci", Title = $"K{at}", Password = "made-up" });
            }
        });

        for (var at = 1; at <= 3; at++)
        {
            var asked = app.Ask(entry: $"env/ci/K{at}");

            if (leaves)
            {
                await UnansweredRequestsTests.LeftUnansweredAsync(app, asked, at);
            }
            else
            {
                await DeniedAsync(app, asked, at);
            }
        }

        var before = app.Unanswered.All.Count;

        for (var at = 1; at <= more; at++)
        {
            var count = before + at;
            await QuietlyAsync(app, app.Ask(entry: $"env/ci/K{3 + at}"), () => app.Unanswered.All.Count == count);
        }

        Assert.Equal(3, app.Windows.Count);
        return app;
    }

    internal static Task DeniedAsync(PromptedApp app, Task asked, int count) => AnsweredAsync(app, asked, count, "Deny");

    internal static async Task AnsweredAsync(PromptedApp app, Task asked, int count, string answer)
    {
        var card = await app.PromptAsync(count);
        await app.ArmAsync();
        Click(card, answer);
        await asked.WaitAsync(_wait, Token);
        await PromptedApp.WithdrawnAsync(card);
    }

    // A call that raises no card is told that nobody answered once its time is up, which is moved on only once it has been counted.
    internal static async Task QuietlyAsync(PromptedApp app, Task asked, Func<bool> counted)
    {
        await PromptedApp.UntilAsync(counted);
        app.Clock.Advance(ApprovalLimits.Default.Window);
        await asked.WaitAsync(_wait, Token);
    }

    private static WaitingForYouViewModel List(PromptedApp app) => new(app.Unanswered, app.Clock, Keypaste.Desktop.Platform.UiThread.Post);

    private static ShellViewModel Shell(PromptedApp app, AgentsSample sample) =>
        new(app.Authority.Session, app.Home, app.Authority, clock: app.Clock, post: Keypaste.Desktop.Platform.UiThread.Post) { Unanswered = app.Unanswered, AgentsOf = _ => (sample, sample) };

    private static MainWindow InWindow(ShellViewModel shell, double width = 1280, double height = 800)
    {
        var window = new MainWindow { Width = width, Height = height };
        window.FindControl<ContentControl>("Root")!.Content = new ShellView { DataContext = shell };
        window.Show();
        WindowInput.Drain();
        return window;
    }

    private static List<Button> Buttons(Window window) =>
        [.. window.GetVisualDescendants().OfType<Button>().Where(button => button.Name is "WaitingRequest" or "WaitingGroup" && button.IsEffectivelyVisible)];

    private static ExpandCollapseState State(Button button) => ((IExpandCollapseProvider)ControlAutomationPeer.CreatePeerForElement(button)).ExpandCollapseState;
}
