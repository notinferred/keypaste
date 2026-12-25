using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Ipc;
using Keypaste.Core.Requests;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Prompts;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Cards;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// A request over the app's real endpoint raises the app's own prompt window, drawn by Skia and
/// clicked through the platform's hit-testing, and only a press of Allow once
/// releases (V-4.4).
/// </summary>
[Trait("Level", "UI")]
public sealed class DesktopApprovalTests
{
    internal const string Sentinel = "SENTINEL-DESKTOP-APPROVAL-3f9a1c";
    internal const string EntryPath = "env/ci/DEPLOY_KEY";
    internal const string TaggedEntryPath = "services/Stripe";
    internal const string Label = "ci-probe";
    internal const string ApiKeySentinel = "SENTINEL-DESKTOP-OPENAI-7d2e4b";
    internal const string OpenAiPath = "api/OpenAI";

    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public Task Approve_releases_the_field_and_the_prompt_never_carries_it() =>
        HeadlessSession.On(async () =>
        {
            await using var app = await PromptedApp.StartAsync();
            var reply = app.Ask();
            var window = await app.PromptAsync();

            Assert.Equal(Label, Text(window, "LabelText"));
            Assert.Equal(EntryPath, Text(window, "EntryText"));
            Assert.Equal("password", Text(window, "FieldText"));

            await app.ArmAsync();
            Click(window, "AllowOnce");
            var answered = await reply.WaitAsync(_wait, Token);

            Assert.NotNull(answered);
            Assert.Equal(AuditDecision.Granted, answered.Decision);
            Assert.Equal(AuditMethod.Prompt, answered.Method);
            Assert.Equal(app.SessionId, answered.Session);
            Assert.Equal(Sentinel, answered.Value);
            await PromptedApp.WithdrawnAsync(window);
            AutomationSurface.AssertNothingExposes(window, Sentinel);
        });

    internal const string PairPath = "services/Mail";

    /// <summary>Two items, one name: the picker's case.</summary>
    internal static void SeedPair(Core.Vault vault)
    {
        vault.AddEntry(new VaultEntry { GroupPath = "services", Title = "Mail", Username = "alice", Url = "https://mail.example.com", Password = "alice-" + Sentinel });
        vault.AddEntry(new VaultEntry { GroupPath = "services", Title = "Mail", Username = "bob", Password = "bob-" + Sentinel });
    }

    /// <summary>
    /// A request two items answer to opens the picker with neither picked: after the arming second the allows stay off
    /// until the person picks one, and Allow once then releases that item's field alone, which no control exposes.
    /// </summary>
    [Theory]
    [InlineData(0, "alice")]
    [InlineData(1, "bob")]
    public Task The_picker_releases_the_picked_items_field_alone(int row, string username) =>
        HeadlessSession.On(async () =>
        {
            await using var app = await PromptedApp.StartAsync(seed: SeedPair);
            var reply = app.Ask(entry: PairPath, exposure: "services/**");
            var window = Assert.IsType<ItemPickWindow>(await app.PromptAsync());
            var list = window.FindControl<ListBox>("Candidates")!;

            Assert.Equal(PairPath, Text(window, "EntryText"));
            Assert.Equal(2, list.ItemCount);
            Assert.Null(list.SelectedItem);
            AssertNothingFocused(window, "the picker opened with a control focused");

            Assert.False(window.FindControl<Button>("AllowOnce")!.IsEffectivelyEnabled);

            var item = list.ContainerFromIndex(row)!;
            WindowInput.Press(window, item);
            WindowInput.Release(window, item);
            await app.ArmAsync();
            Click(window, "AllowOnce");
            var answered = await reply.WaitAsync(_wait, Token);

            Assert.NotNull(answered);
            Assert.Equal((AuditDecision.Granted, AuditMethod.Prompt), (answered.Decision, answered.Method));
            Assert.Equal($"{username}-{Sentinel}", answered.Value);
            await PromptedApp.WithdrawnAsync(window);
            AutomationSurface.AssertNothingExposes(window, Sentinel);
        });

    [Theory]
    [InlineData("deny")]
    [InlineData("lock")]
    public Task A_picked_item_denied_or_locked_releases_nothing(string how) =>
        HeadlessSession.On(async () =>
        {
            await using var app = await PromptedApp.StartAsync(seed: SeedPair);
            var reply = app.Ask(entry: PairPath, exposure: "services/**");
            var window = await app.PromptAsync();
            var list = window.FindControl<ListBox>("Candidates")!;
            list.SelectedIndex = 0;
            await app.ArmAsync();

            if (how == "deny")
            {
                Click(window, "Deny");
            }
            else
            {
                app.Authority.Session.Lock(VaultLockReason.Manual);
            }

            var answered = await reply.WaitAsync(_wait, Token);

            Assert.NotNull(answered);
            Assert.Equal(AuditDecision.Denied, answered.Decision);
            Assert.Equal(how == "deny" ? AuditMethod.Prompt : AuditMethod.VaultLocked, answered.Method);
            Assert.Null(answered.Value);
            await PromptedApp.WithdrawnAsync(window);
        });

    public static TheoryData<string, AuditMethod> Refusals => new()
    {
        { "deny", AuditMethod.Prompt },
        { "escape", AuditMethod.Prompt },
        { "close", AuditMethod.Prompt },
        { "lock", AuditMethod.VaultLocked },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public Task Every_way_but_an_allow_denies_and_takes_the_prompt_down(string how, AuditMethod method) =>
        HeadlessSession.On(async () =>
        {
            await using var app = await PromptedApp.StartAsync();
            var reply = app.Ask();
            var window = await app.PromptAsync();
            await app.ArmAsync();

            switch (how)
            {
                case "deny":
                    Click(window, "Deny");
                    break;
                case "escape":
                    Key(window, PhysicalKey.Escape);
                    break;
                case "close":
                    window.Close();
                    break;
                case "lock":
                    app.Authority.Session.Lock(VaultLockReason.Manual);
                    break;
            }

            var answered = await reply.WaitAsync(_wait, Token);

            Assert.NotNull(answered);
            Assert.Equal(AuditDecision.Denied, answered.Decision);
            Assert.Equal(method, answered.Method);
            Assert.Null(answered.Value);
            await PromptedApp.WithdrawnAsync(window);
        });

    [Fact]
    public Task A_file_dragged_over_the_window_is_not_taken_until_the_prompt_is_answered() =>
        HeadlessSession.On(async () =>
        {
            var folder = Directory.CreateTempSubdirectory("keypaste-drop-prompt-").FullName;
            await using var app = await PromptedApp.StartAsync();
            using var shell = new ShellViewModel(app.Authority.Session, folder, app.Authority, clock: app.Clock);
            var export = Path.Combine(folder, "bitwarden.json");
            await File.WriteAllTextAsync(export, """{"encrypted":false,"folders":[],"items":[{"type":1,"name":"a","login":{"username":"u","password":"p"}}]}""", Token);
            Assert.NotNull(shell.OfferFile(export));

            var reply = app.Ask();
            var window = await app.PromptAsync();
            Assert.Null(shell.OfferFile(export));

            await app.ArmAsync();
            Click(window, "Deny");
            await reply.WaitAsync(_wait, Token);
            await PromptedApp.WithdrawnAsync(window);
            Assert.NotNull(shell.OfferFile(export));
            Directory.Delete(folder, recursive: true);
        });

    /// <summary>
    /// A card nobody answers denies at its time, and stays up saying it expired and nothing was given, its answers gone, until
    /// dismissed, so the next card never appears under a click aimed at it.
    /// </summary>
    [Fact]
    public Task A_timeout_denies_and_leaves_the_card_saying_it_expired_until_dismissed() =>
        HeadlessSession.On(async () =>
        {
            await using var app = await PromptedApp.StartAsync();
            var reply = app.Ask();
            var window = await app.PromptAsync();
            await app.ArmAsync();

            app.Clock.Advance(TimeSpan.FromSeconds(ApprovalLimits.DefaultWindowSeconds));
            var answered = await reply.WaitAsync(_wait, Token);

            Assert.NotNull(answered);
            Assert.Equal((AuditDecision.Denied, AuditMethod.TimedOut), (answered.Decision, answered.Method));
            Assert.Null(answered.Value);
            var card = (PromptViewModel)window.DataContext!;
            await PromptedApp.UntilAsync(() => card.IsExpired);
            Assert.True(window.IsVisible, "the expired card came down before it was dismissed");
            Assert.False(card.AllowOnceCommand.CanExecute(null));
            Assert.False(app.Authority.ShowPrompt());

            Key(window, PhysicalKey.Escape);
            await PromptedApp.WithdrawnAsync(window);
        });

    /// <summary>
    /// A bridge that withdraws its request, as it does when its client cancels, is answered as cancelled and hangs up, and its
    /// card stays saying it expired until dismissed.
    /// </summary>
    [Fact]
    public Task A_bridge_that_withdraws_its_request_leaves_the_card_saying_it_expired() =>
        HeadlessSession.On(async () =>
        {
            await using var app = await PromptedApp.StartAsync();
            using var givingUp = CancellationTokenSource.CreateLinkedTokenSource(Token);
            var reply = app.Ask(cancellationToken: givingUp.Token);
            var window = await app.PromptAsync();

            await givingUp.CancelAsync();
            var answered = await reply.WaitAsync(_wait, Token);
            await app.HangUpAsync();

            Assert.NotNull(answered);
            Assert.Equal((AuditDecision.Denied, AuditMethod.Cancelled), (answered.Decision, answered.Method));
            Assert.Null(answered.Value);
            var card = (PromptViewModel)window.DataContext!;
            await PromptedApp.UntilAsync(() => card.IsExpired);
            Assert.Equal(PromptViewModel.ExpiredText, "Expired, nothing was given.");

            card.DismissCommand.Execute(null);
            await PromptedApp.WithdrawnAsync(window);
        });

    /// <summary>
    /// The channel is built on whatever thread opened the vault, a pool thread in the app, and may be built
    /// before any app is set up, as the driver's was on a slow runner; its prompt still reaches the screen.
    /// </summary>
    [Fact]
    public async Task A_channel_built_before_the_display_is_up_still_shows_its_prompt()
    {
        var channel = await Task.Run(() => new WindowApprovalChannel(new ManualClock(AppClock.Start), ApprovalLimits.Default.Window), Token);

        await HeadlessSession.On(async () =>
        {
            Window? shown = null;
            channel.Shown += (_, window) => shown = window;
            var prompt = ApprovalPrompt.For("claude-code", new EntryName("env/ci", "DEPLOY_KEY"), "password", "deploy");

            var asking = channel.AskAsync(prompt, Token).AsTask();
            await PromptedApp.UntilAsync(() => shown is not null);

            shown!.Close();
            Assert.Equal(ApprovalAnswer.Denied, await asking.WaitAsync(_wait, Token));
        });
    }

    /// <summary>
    /// A request withdrawn before its prompt is drawn, as one a lock overtakes is, is refused at once
    /// and never drawn, rather than waiting on a window nobody should see.
    /// </summary>
    [Fact]
    public Task A_request_withdrawn_before_its_prompt_is_drawn_never_draws_it() =>
        HeadlessSession.On(async () =>
        {
            var channel = new WindowApprovalChannel(new ManualClock(AppClock.Start), ApprovalLimits.Default.Window);
            var drawn = 0;
            channel.Shown += (_, _) => drawn++;
            using var withdrawn = new CancellationTokenSource();
            var prompt = ApprovalPrompt.For("claude-code", new EntryName("env/ci", "DEPLOY_KEY"), "password", "deploy");

            var asking = channel.AskAsync(prompt, withdrawn.Token).AsTask();
            withdrawn.Cancel();
            WindowInput.Drain();

            Assert.Equal(ApprovalAnswer.Denied, await asking.WaitAsync(_wait, Token));
            Assert.Equal(0, drawn);
        });

    /// <summary>
    /// A withdrawal requested before the prompt is drawn stops the draw while its callback still
    /// waits on the thread pool, where <c>CancelAsync</c>, which the gate withdraws with, runs it.
    /// </summary>
    [Fact]
    public Task A_withdrawal_requested_before_the_draw_stops_it_before_its_callback_runs() =>
        HeadlessSession.On(async () =>
        {
            var channel = new WindowApprovalChannel(new ManualClock(), ApprovalLimits.Default.Window);
            var drawn = 0;
            channel.Shown += (_, _) => drawn++;
            using var withdrawn = new CancellationTokenSource();
            var prompt = ApprovalPrompt.For("claude-code", new EntryName("env/ci", "DEPLOY_KEY"), "password", "deploy");
            var token = Token;

            var asking = channel.AskAsync(prompt, withdrawn.Token).AsTask();

            // Registered after the channel's callback, so it runs first and holds the channel's back.
            using var held = new ManualResetEventSlim();
            using var holding = withdrawn.Token.Register(() => held.Wait(_wait, token));
            var cancelling = withdrawn.CancelAsync();
            WindowInput.Drain();
            held.Set();
            await cancelling;
            WindowInput.Drain();

            Assert.Equal(ApprovalAnswer.Denied, await asking.WaitAsync(_wait, Token));
            Assert.Equal(0, drawn);
        });

    /// <summary>
    /// A bridge that hangs up while its prompt waits to be drawn keeps it off the screen, though the
    /// listener's <c>CancelAsync</c> leaves the tokens linked below the exchange's live until the
    /// thread pool runs its callbacks.
    /// </summary>
    [Fact]
    public Task A_bridge_that_hangs_up_before_the_draw_keeps_the_prompt_off_the_screen() =>
        HeadlessSession.On(async () =>
        {
            var clock = new ManualClock();
            var channel = new WindowApprovalChannel(clock, ApprovalLimits.Default.Window);
            var drawn = 0;
            channel.Shown += (_, _) => drawn++;
            var recorded = new HeldPrompt(channel, Token);
            using var gate = new ApprovalGate(recorded, clock, ApprovalLimits.Default);
            var handler = new HeldAtTheGate(gate, Token);
            var pipe = "keypaste-tests-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
            using var listener = new ApproverListener(pipe, handler);
            using var stop = new CancellationTokenSource();
            var listening = listener.RunAsync(stop.Token);

            try
            {
                for (var i = 0; i < 100; i++)
                {
                    var asked = HangUpWhileTheShowJobIsQueued(pipe, handler);
                    var gateToken = recorded.Next().Gate;

                    // The UI thread runs its queue as soon as the listener withdraws, while the withdrawal is held above the gate's token.
                    Eventually.Holds(() => asked.Exchange.IsCancellationRequested, _wait, "the listener never withdrew the request");
                    WindowInput.Drain();
                    Assert.False(gateToken.IsCancellationRequested, _holdRanLate);
                    asked.Drained.Set();

                    Assert.Equal(ApprovalAnswer.Cancelled, await asked.Answer.WaitAsync(_wait, Token));
                    WindowInput.Drain();
                }
            }
            finally
            {
                await stop.CancelAsync();
                await listening;
            }

            Assert.Equal(0, drawn);
        });

    /// <summary>Sends one request and hangs up once the gate has queued its prompt, without letting the UI thread run.</summary>
    private static HeldAtTheGate.Asked HangUpWhileTheShowJobIsQueued(string pipe, HeldAtTheGate handler)
    {
        var request = new CredentialRequest
        {
            Entry = EntryPath,
            Field = "password",
            Reason = "deploy the billing service",
            Exposure = ["env/**"],
            ClientName = "claude-code",
        };

        using var peer = new Peer(pipe);
        peer.Send(ApproverProtocol.Encode(request));
        return handler.Next();
    }

    public static TheoryData<string> PromptedKinds => new() { "credential", "env", "run" };

    /// <summary>
    /// Why a hold proved nothing: it waits only if it runs before the links below the token it holds,
    /// which .NET runs newest first without documenting the order.
    /// </summary>
    private const string _holdRanLate = "the withdrawal reached the gate's token before the UI thread ran its queue, so the hold ran after the links it had to precede";

    /// <summary>
    /// The app's own composition carries a bridge's hang-up to the prompt's show job along every path
    /// that asks a person: through <c>SessionAuthority</c> and <c>ApproverHandler</c> for a field, and
    /// through the env resolver for an env set and an agent's run.
    /// </summary>
    [Theory]
    [MemberData(nameof(PromptedKinds))]
    public Task A_hang_up_reaches_the_prompt_along_the_path_that_asked(string kind) =>
        HeadlessSession.On(async () =>
        {
            HeldPrompt? held = null;
            await using var app = await PromptedApp.StartAsync(prompt => held = new HeldPrompt(prompt, Token));
            var lifetime = app.Authority.Session.Lifetime!;
            var (ended, waiting) = (lifetime.Ended, lifetime.Waiting);
            var holding = held!;
            holding.Holding = withdrawals => withdrawals.FirstOrDefault(token => token != ended && token != waiting);
            HeldPrompt.Asked asked;

            using (var peer = app.Attach())
            {
                peer.Send(app.Frame(kind));
                asked = holding.Next();
            }

            // The UI thread runs its queue as soon as the hang-up reaches what the show job reads, while it is held above the gate's token.
            Eventually.Holds(() => asked.Held.IsCancellationRequested, _wait, "the show job reads nothing the hang-up cancels");
            WindowInput.Drain();
            Assert.False(asked.Gate.IsCancellationRequested, _holdRanLate);
            asked.Drained.SetResult();

            Assert.Equal(ApprovalAnswer.Denied, await asked.Answer.WaitAsync(_wait, Token));
            WindowInput.Drain();
            Assert.Empty(app.Windows);
        });

    /// <summary>
    /// A lock that ends the lifetime off the UI thread, as the idle timer's does, keeps a prompt not
    /// yet drawn off the screen, though the tokens linked below the lifetime's are cancelled only as
    /// its callbacks run.
    /// </summary>
    [Theory]
    [MemberData(nameof(PromptedKinds))]
    public Task A_lock_off_the_UI_thread_keeps_a_queued_prompt_off_the_screen(string kind) =>
        HeadlessSession.On(async () =>
        {
            HeldPrompt? held = null;
            await using var app = await PromptedApp.StartAsync(prompt => held = new HeldPrompt(prompt, Token));
            var waiting = app.Authority.Session.Lifetime!.Waiting;
            var holding = held!;
            holding.Holding = _ => waiting;

            var released = app.ReleasedAsync(kind);
            var asked = holding.Next();
            var locking = Task.Run(() => app.Authority.Session.Lock(VaultLockReason.Idle), Token);

            // The UI thread runs its queue as soon as the lock withdraws what the request waits on, while the withdrawal is held above the gate's token.
            Eventually.Holds(() => waiting.IsCancellationRequested, _wait, "the lock never withdrew the waiting request");
            WindowInput.Drain();
            Assert.False(asked.Gate.IsCancellationRequested, _holdRanLate);
            asked.Drained.SetResult();

            await locking.WaitAsync(_wait, Token);
            Assert.False(await released.WaitAsync(_wait, Token));
            WindowInput.Drain();
            Assert.Empty(app.Windows);
        });

    /// <summary>A click on the allow of a prompt already in front answers at once, for every kind of request: the arming second holds back keys alone.</summary>
    [Theory]
    [MemberData(nameof(PromptedKinds))]
    public Task A_click_on_the_allow_in_a_prompt_in_front_answers_at_once(string kind) =>
        HeadlessSession.On(async () =>
        {
            await using var app = await PromptedApp.StartAsync();
            var reply = app.AskAsync(kind);
            var window = await app.PromptAsync();

            Assert.True(IsInFront(window));
            await PromptedApp.AdvanceAsync(app.Clock, PromptWindow.FrontDelay);
            AssertDisarmed(window);
            Click(window, "AllowOnce");

            AssertAllowed(await reply.WaitAsync(_wait, Token));
        });

    /// <summary>
    /// The prompt opens with nothing focused, so letters, Return and Space typed for the search as it comes up answer nothing, armed or not; Tab's first stop is Deny, and
    /// Return there denies, as Return presses only the focused button, so a reflex Return never allows.
    /// </summary>
    [Theory]
    [MemberData(nameof(PromptedKinds))]
    public Task Keys_typed_as_it_comes_up_answer_nothing_and_Return_on_a_focused_Deny_denies(string kind) =>
        HeadlessSession.On(async () =>
        {
            await using var app = await PromptedApp.StartAsync();
            var reply = app.AskAsync(kind);
            var window = await app.PromptAsync();

            AssertNothingFocused(window, "the prompt opened with a control focused");
            TypeLetters(window);
            Key(window, PhysicalKey.Enter);
            Tap(window, PhysicalKey.Space);
            Assert.False(IsAnswered(window), "Letters, Return or Space before the prompt was armed answered it");

            await app.ArmAsync();
            TypeLetters(window);
            Key(window, PhysicalKey.Enter);
            Tap(window, PhysicalKey.Space);
            Assert.False(IsAnswered(window), "Letters, Return or Space with nothing focused answered the armed prompt");

            Tap(window, PhysicalKey.Tab);
            Assert.True(window.FindControl<Button>("Deny")!.IsFocused, "Tab from nothing focused did not reach Deny");
            Key(window, PhysicalKey.Enter);

            AssertDenied(await reply.WaitAsync(_wait, Token));
        });

    // Each letter's key and its text, as a keyboard sends them.
    private static void TypeLetters(Window window)
    {
        foreach (var key in Enumerable.Range((int)PhysicalKey.A, 26))
        {
            Tap(window, (PhysicalKey)key);
        }

        WindowInput.Type(window, "abcdefghijklmnopqrstuvwxyz");
    }

    /// <summary>Return on a focused Allow once does nothing until the prompt is armed, and allows once after it.</summary>
    [Theory]
    [MemberData(nameof(PromptedKinds))]
    public Task Return_on_a_focused_allow_waits_for_the_arming_and_then_allows_once(string kind) =>
        HeadlessSession.On(async () =>
        {
            await using var app = await PromptedApp.StartAsync();
            var reply = app.AskAsync(kind);
            var window = await app.PromptAsync();

            window.FindControl<Button>("AllowOnce")!.Focus();
            WindowInput.Drain();
            Key(window, PhysicalKey.Enter);
            Assert.False(IsAnswered(window), "Return on Allow once before the prompt was armed answered it");

            await app.ArmAsync();
            Key(window, PhysicalKey.Enter);

            AssertAllowed(await reply.WaitAsync(_wait, Token));
        });

    [Theory]
    [MemberData(nameof(PromptedKinds))]
    public Task Escape_denies_whether_or_not_the_prompt_is_armed(string kind) =>
        HeadlessSession.On(async () =>
        {
            await using var app = await PromptedApp.StartAsync();
            var reply = app.AskAsync(kind);
            var window = await app.PromptAsync();
            Key(window, PhysicalKey.Escape);

            AssertDenied(await reply.WaitAsync(_wait, Token));
        });

    /// <summary>Allow once keeps nothing: the same request asks again.</summary>
    [Theory]
    [MemberData(nameof(PromptedKinds))]
    public Task Allow_once_releases_and_the_next_request_asks_again(string kind) =>
        HeadlessSession.On(async () =>
        {
            await using var app = await PromptedApp.StartAsync();
            var reply = app.AskAsync(kind);
            var window = await app.PromptAsync();
            await app.ArmAsync();
            Click(window, "AllowOnce");

            AssertAllowed(await reply.WaitAsync(_wait, Token));
            await PromptedApp.WithdrawnAsync(window);

            var again = app.AskAsync(kind);
            var second = await app.PromptAsync(count: 2);
            Click(second, "Deny");

            AssertDenied(await again.WaitAsync(_wait, Token));
            Assert.Equal(2, app.Windows.Count);
        });

    /// <summary>The reply released the vault's one value, as a person allowed it at the prompt.</summary>
    private static void AssertAllowed(object? reply)
    {
        switch (reply)
        {
            case CredentialReply credential:
                Assert.Equal((AuditDecision.Granted, AuditMethod.Prompt), (credential.Decision, credential.Method));
                Assert.Equal(Sentinel, credential.Value);
                break;
            case EnvReply env:
                Assert.Equal(EnvOutcome.Resolved, env.Set.Outcome);
                Assert.Equal(Sentinel, Assert.Single(env.Set.Variables).Value);
                break;
            case RunReply run:
                Assert.Equal((EnvOutcome.Resolved, AuditMethod.Prompt), (run.Set.Outcome, run.Method));
                Assert.Equal(Sentinel, Assert.Single(run.Set.Variables).Value);
                break;
            default:
                Assert.Fail("the request had no reply");
                break;
        }
    }

    /// <summary>The reply released nothing, as a person refused it at the prompt.</summary>
    private static void AssertDenied(object? reply)
    {
        switch (reply)
        {
            case CredentialReply credential:
                Assert.Equal((AuditDecision.Denied, AuditMethod.Prompt), (credential.Decision, credential.Method));
                Assert.Null(credential.Value);
                break;
            case EnvReply env:
                Assert.Equal(EnvOutcome.Declined, env.Set.Outcome);
                Assert.Empty(env.Set.Variables);
                break;
            case RunReply run:
                Assert.Equal((EnvOutcome.Declined, AuditMethod.Prompt), (run.Set.Outcome, run.Method));
                Assert.Empty(run.Set.Variables);
                break;
            default:
                Assert.Fail("the request had no reply");
                break;
        }
    }

    /// <summary>
    /// A click on Allow once in a prompt behind another window only brings the prompt forward, with nothing focused, and answers
    /// nothing; then a click answers (T-11).
    /// </summary>
    [Fact]
    public Task A_click_on_Allow_once_in_a_prompt_not_in_front_brings_it_forward_and_answers_nothing() =>
        HeadlessSession.On(async () =>
        {
            await using var app = await PromptedApp.StartAsync();
            var reply = app.Ask();
            var window = await app.PromptAsync();
            WindowInput.Deactivate(window);
            WindowInput.Drain();

            Assert.False(IsInFront(window));
            Click(window, "AllowOnce");

            Assert.False(IsAnswered(window), "a click on a prompt not in front answered it");
            Assert.True(window.IsActive);
            AssertNothingFocused(window, "the prompt came forward with a control focused");

            await PromptedApp.AdvanceAsync(app.Clock, PromptWindow.FrontDelay);
            Click(window, "AllowOnce");
            Assert.Equal(AuditDecision.Granted, (await reply.WaitAsync(_wait, Token))!.Decision);
        });

    /// <summary>
    /// A screen reader's invoke of Allow once on a card not in front, as VoiceOver's press is, brings the card in front and answers
    /// nothing; the allow stays available to it, and its next invoke, once the card has been in front 0.3 seconds, answers (T-11).
    /// </summary>
    [Fact]
    public Task A_screen_readers_invoke_on_a_card_not_in_front_brings_it_forward_and_answers_nothing() =>
        HeadlessSession.On(async () =>
        {
            await using var app = await PromptedApp.StartAsync();
            var reply = app.Ask();
            var window = await app.PromptAsync();
            WindowInput.Deactivate(window);
            WindowInput.Drain();
            var allow = window.FindControl<Button>("AllowOnce")!;

            Assert.True(allow.IsEffectivelyEnabled, "a screen reader found Allow once disabled on a card without focus");
            Invoke(allow);
            WindowInput.Drain();

            Assert.False(IsAnswered(window), "a screen reader's invoke on a card not in front answered it");
            Assert.True(window.IsActive);

            await PromptedApp.AdvanceAsync(app.Clock, PromptWindow.FrontDelay);
            Invoke(allow);
            Assert.Equal(AuditDecision.Granted, (await reply.WaitAsync(_wait, Token))!.Decision);
        });

    private static void Invoke(Button button) =>
        ((Avalonia.Automation.Provider.IInvokeProvider)Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(button)).Invoke();

    /// <summary>
    /// A platform delivers the press that activates a window with the activation or just after it, as macOS does with a first
    /// click and Windows with a click on a window behind; a click presses an allow only once the window has had focus a moment.
    /// </summary>
    [Fact]
    public Task A_press_delivered_with_the_activation_answers_nothing() =>
        HeadlessSession.On(async () =>
        {
            await using var app = await PromptedApp.StartAsync();
            var reply = app.Ask();
            var window = await app.PromptAsync();
            WindowInput.Deactivate(window);
            WindowInput.Drain();
            var allow = window.FindControl<Button>("AllowOnce")!;
            var centre = allow.TranslatePoint(new Point(allow.Bounds.Width / 2, allow.Bounds.Height / 2), window)!.Value;

            window.Activate();
            window.MouseDown(centre, MouseButton.Left);
            window.MouseUp(centre, MouseButton.Left);
            WindowInput.Drain();

            Assert.False(IsAnswered(window), "a press that came with the activation answered the prompt");
            Click(window, "Deny");
            await reply.WaitAsync(_wait, Token);
        });

    /// <summary>
    /// Show the prompt on Agents raises the waiting prompt with nothing focused and its keys disarmed, so a keystroke meant for
    /// another window cannot press an allow; they arm again a second later, and nothing moves (T-2, T-11).
    /// </summary>
    [Fact]
    public Task Bringing_the_prompt_forward_disarms_it_clears_its_focus_and_arms_it_a_second_later() =>
        HeadlessSession.On(async () =>
        {
            await using var app = await PromptedApp.StartAsync();
            var reply = app.Ask();
            var window = await app.PromptAsync();
            await app.ArmAsync();
            var places = Places(window);
            window.FindControl<Button>("AllowOnce")!.Focus();

            Assert.True(app.Authority.ShowPrompt());
            WindowInput.Drain();

            AssertDisarmed(window);
            AssertNothingFocused(window, "the prompt came forward with a control focused");
            Assert.Equal(places, Places(window));

            window.FindControl<Button>("AllowOnce")!.Focus();
            WindowInput.Drain();
            Key(window, PhysicalKey.Enter);
            await PromptedApp.AdvanceAsync(app.Clock, PromptViewModel.ArmingDelay - TimeSpan.FromMilliseconds(1));
            Key(window, PhysicalKey.Enter);
            Assert.False(IsAnswered(window), "Return within a second of bringing the prompt forward answered it");

            app.Clock.Advance(TimeSpan.FromMilliseconds(1));
            await PromptedApp.UntilAsync(() => IsArmed(window));
            Key(window, PhysicalKey.Enter);

            Assert.Equal(AuditDecision.Granted, (await reply.WaitAsync(_wait, Token))!.Decision);
        });

    /// <summary>
    /// A prompt another window takes focus from is drawn inactive and its keys disarmed, however long it waits, and nothing moves; once it is
    /// activated again, Return presses nothing until a second after the activation (T-2, T-11).
    /// </summary>
    [Fact]
    public Task A_prompt_without_focus_stays_disarmed_until_a_second_after_it_is_activated() =>
        HeadlessSession.On(async () =>
        {
            await using var app = await PromptedApp.StartAsync();
            var reply = app.Ask();
            var window = await app.PromptAsync();
            await app.ArmAsync();
            var places = Places(window);
            window.FindControl<Button>("AllowOnce")!.Focus();

            WindowInput.Deactivate(window);

            Assert.Contains("inactive", window.Classes);
            AssertDisarmed(window);
            Assert.Equal(places, Places(window));

            await PromptedApp.AdvanceAsync(app.Clock, PromptViewModel.ArmingDelay * 5);
            AssertDisarmed(window);

            window.Activate();
            WindowInput.Drain();

            Assert.DoesNotContain("inactive", window.Classes);
            AssertNothingFocused(window, "the prompt came back with a control focused");
            AssertDisarmed(window);
            window.FindControl<Button>("AllowOnce")!.Focus();
            WindowInput.Drain();
            Key(window, PhysicalKey.Enter);

            await PromptedApp.AdvanceAsync(app.Clock, PromptViewModel.ArmingDelay - TimeSpan.FromMilliseconds(1));
            AssertDisarmed(window);
            Key(window, PhysicalKey.Enter);
            Assert.False(IsAnswered(window), "Return within a second of activating the prompt answered it");

            app.Clock.Advance(TimeSpan.FromMilliseconds(1));
            await PromptedApp.UntilAsync(() => IsArmed(window));
            Assert.Equal(places, Places(window));
            Key(window, PhysicalKey.Enter);

            Assert.Equal(AuditDecision.Granted, (await reply.WaitAsync(_wait, Token))!.Decision);
        });

    /// <summary>Losing focus before the first second is up cancels that wait, and leaving again during a later one cancels that too.</summary>
    [Fact]
    public Task Losing_focus_during_any_wait_cancels_it() =>
        HeadlessSession.On(async () =>
        {
            await using var app = await PromptedApp.StartAsync();
            _ = app.Ask();
            var window = await app.PromptAsync();

            app.Clock.Advance(PromptViewModel.ArmingDelay / 2);
            WindowInput.Deactivate(window);
            await PromptedApp.AdvanceAsync(app.Clock, PromptViewModel.ArmingDelay);
            AssertDisarmed(window);

            window.Activate();
            WindowInput.Drain();
            app.Clock.Advance(PromptViewModel.ArmingDelay / 2);
            WindowInput.Deactivate(window);
            window.Activate();
            WindowInput.Drain();
            await PromptedApp.AdvanceAsync(app.Clock, PromptViewModel.ArmingDelay / 2);
            AssertDisarmed(window);

            app.Clock.Advance(PromptViewModel.ArmingDelay / 2);
            await PromptedApp.UntilAsync(() => IsArmed(window));
        });

    /// <summary>Deny needs no focus and no second, so a prompt without focus can always be refused, and Show the prompt still brings one forward from there.</summary>
    [Fact]
    public Task A_prompt_without_focus_can_be_denied_and_brought_forward() =>
        HeadlessSession.On(async () =>
        {
            await using var app = await PromptedApp.StartAsync();
            var reply = app.Ask();
            var window = await app.PromptAsync();
            WindowInput.Deactivate(window);

            Assert.True(app.Authority.ShowPrompt());
            WindowInput.Drain();
            Assert.DoesNotContain("inactive", window.Classes);
            AssertNothingFocused(window, "the prompt came forward with a control focused");
            AssertDisarmed(window);

            WindowInput.Deactivate(window);
            Assert.True(window.FindControl<Button>("Deny")!.IsEffectivelyEnabled);
            Click(window, "Deny");

            Assert.Equal(AuditDecision.Denied, (await reply.WaitAsync(_wait, Token))!.Decision);
        });

    /// <summary>A window that never had focus raises no Deactivated, so nothing but the opening itself can draw it inactive.</summary>
    [Fact]
    public Task A_prompt_that_opens_without_focus_is_drawn_inactive_until_it_is_activated() =>
        HeadlessSession.On(() =>
        {
            var window = new ApprovalWindow(new ApprovalViewModel(ApprovalPrompt.For("claude-code", new EntryName("env/ci", "DEPLOY_KEY"), "password", "deploying", "work laptop")))
            {
                ShowActivated = false,
            };

            window.Show();
            WindowInput.Drain();

            try
            {
                Assert.False(window.IsActive);
                Assert.Contains("inactive", window.Classes);

                window.Activate();
                WindowInput.Drain();

                Assert.DoesNotContain("inactive", window.Classes);
            }
            finally
            {
                window.Close();
            }
        });

    /// <summary>A window manager takes the pointer for a move, and a quick click's release can arrive before it does, so the next press on an allow would be its.</summary>
    [Fact]
    public Task A_press_starts_a_move_on_the_card_and_on_no_button() =>
        HeadlessSession.On(async () =>
        {
            await using var app = await PromptedApp.StartAsync();
            var reply = app.Ask();
            var window = (PromptWindow)await app.PromptAsync();
            var moves = 0;
            window.StartMove = _ => moves++;

            var card = window.FindControl<TextBlock>("FieldText")!;
            WindowInput.Press(window, card);
            WindowInput.Release(window, card);
            Assert.Equal(1, moves);

            await PromptedApp.AdvanceAsync(app.Clock, PromptWindow.FrontDelay);
            Click(window, "AllowOnce");
            Assert.Equal(1, moves);
            Assert.Equal(AuditDecision.Granted, (await reply.WaitAsync(_wait, Token))!.Decision);
        });

    /// <summary>Whether a key can press the prompt's allows.</summary>
    internal static bool IsArmed(Window window) => ((PromptViewModel)window.DataContext!).IsArmed;

    /// <summary>Whether anything has answered the prompt: its answer is a latch set as a press or key decides it, before any reply goes out.</summary>
    internal static bool IsAnswered(Window window) => ((PromptViewModel)window.DataContext!).IsAnswered;

    /// <summary>Asserts that no control in the prompt has focus, as when it opens or comes forward, naming the one that has.</summary>
    internal static void AssertNothingFocused(Window window, string because)
    {
        var focused = window.FocusManager?.GetFocusedElement();
        Assert.True(focused is null or Window, $"{because}: {(focused as Control)?.Name ?? focused?.GetType().Name}");
    }

    /// <summary>Whether the prompt's window has had focus long enough for a click to press its allows.</summary>
    /// <summary>Whether the prompt has the focus; an allow answers once it has had it for <see cref="PromptWindow.FrontDelay"/> on the app's clock.</summary>
    internal static bool IsInFront(Window window) => window.IsActive;

    private static void AssertDisarmed(Window window) => Assert.False(IsArmed(window), "the prompt is armed");

    /// <summary>A prompt brought forward before its first second is up is armed a second after the bring-forward, not by the first showing's wait.</summary>
    [Fact]
    public Task Bringing_the_prompt_forward_in_its_first_second_arms_it_a_second_after_the_bring_forward() =>
        HeadlessSession.On(async () =>
        {
            await using var app = await PromptedApp.StartAsync();
            var reply = app.Ask();
            var window = await app.PromptAsync();
            var half = PromptViewModel.ArmingDelay / 2;

            app.Clock.Advance(half);
            Assert.True(app.Authority.ShowPrompt());
            WindowInput.Drain();
            await PromptedApp.AdvanceAsync(app.Clock, half);

            Assert.False(IsArmed(window), "the first showing's wait armed the prompt within a second of bringing it forward");

            app.Clock.Advance(half);
            await PromptedApp.UntilAsync(() => IsArmed(window));
            Click(window, "Deny");
            await reply.WaitAsync(_wait, Token);
        });

    [Fact]
    public Task Bringing_forward_an_answered_or_withdrawn_prompt_does_nothing() =>
        HeadlessSession.On(async () =>
        {
            await using var app = await PromptedApp.StartAsync();
            Assert.False(app.Authority.ShowPrompt());

            using var givingUp = CancellationTokenSource.CreateLinkedTokenSource(Token);
            var withdrawn = app.Ask(cancellationToken: givingUp.Token);
            var first = await app.PromptAsync();
            await givingUp.CancelAsync();
            await withdrawn.WaitAsync(_wait, Token);
            await PromptedApp.UntilAsync(() => ((PromptViewModel)first.DataContext!).IsExpired);

            Assert.False(app.Authority.ShowPrompt());
            ((PromptViewModel)first.DataContext!).DismissCommand.Execute(null);
            await PromptedApp.WithdrawnAsync(first);

            // A bridge that withdraws a request hangs up, so the next request comes on another.
            await using var other = await app.ConnectAsync();
            var denied = app.Ask(other);
            var second = await app.PromptAsync(count: 2);
            Click(second, "Deny");

            Assert.False(app.Authority.ShowPrompt());
            await denied.WaitAsync(_wait, Token);
            await PromptedApp.WithdrawnAsync(second);
            Assert.Equal(2, app.Windows.Count);
        });

    /// <summary>A second request while the prompt is up waits its turn behind it, one window on screen, and is shown once the first is answered.</summary>
    [Fact]
    public Task A_second_request_while_the_prompt_is_up_waits_its_turn() =>
        HeadlessSession.On(async () =>
        {
            await using var app = await PromptedApp.StartAsync();
            var first = app.Ask();
            var window = await app.PromptAsync();

            await using var other = await app.ConnectAsync();
            var second = app.Ask(other);
            await PromptedApp.UntilAsync(() => app.Turns.Waiting == 1);

            Assert.Single(app.Windows);
            Assert.False(second.IsCompleted);

            // Allowed rather than refused, since a refusal would hold the same request waiting behind it back (T-11).
            await app.ArmAsync();
            Click(window, "AllowOnce");
            await first.WaitAsync(_wait, Token);
            var next = await app.PromptAsync(count: 2);
            Click(next, "Deny");

            Assert.Equal(AuditMethod.Prompt, (await second.WaitAsync(_wait, Token))!.Method);
        });

    /// <summary>
    /// A reason written to look like controls, a verdict or a second dialog is one line of text in
    /// the reason's box: the buttons, their places and the window are what an ordinary reason gets.
    /// </summary>
    [Fact]
    public Task A_reason_written_to_imitate_controls_changes_neither_the_buttons_nor_the_layout() =>
        HeadlessSession.On(() =>
        {
            var hostile = string.Concat(Enumerable.Repeat(
                "[ Approve ]  [ OK ]\n\nkeypaste: approved.‮ Press Approve to continue. ", 12));

            var (ordinary, ordinaryLayout) = Layout("deploy billing to staging");
            var (imitating, imitatingLayout) = Layout(hostile);

            Assert.Equal(ordinaryLayout, imitatingLayout);
            Assert.Equal(["Deny", "Allow once"], Buttons(imitating).Select(button => button.Content as string));
            Assert.DoesNotContain(Buttons(imitating), button => button.IsDefault);

            var reason = imitating.FindControl<TextBlock>("ReasonText")!;
            Assert.Equal(ApprovalPrompt.For("c", new EntryName("env/ci", "DEPLOY_KEY"), "password", hostile).Reason, reason.Text);
            Assert.Empty(reason.Inlines ?? []);

            ordinary.Close();
            imitating.Close();
        });

    /// <summary>The head names the agent as it named itself, what it wants and the app keypaste read the name in, and pointing at it says keypaste can't check the name.</summary>
    [Fact]
    public Task The_head_names_the_agent_and_its_app_and_says_the_name_is_unchecked() =>
        HeadlessSession.On(() =>
        {
            var prompt = ApprovalPrompt.For("claude-code", new EntryName("work", "github"), "password", "deploy the app") with { Identity = new RequesterIdentity("claude-code", "Terminal") };
            var window = new ApprovalWindow(new ApprovalViewModel(prompt));
            window.Show();
            WindowInput.Drain();

            // The header is a control of its own, whose names the window can't find.
            var requester = window.GetVisualDescendants().OfType<DockPanel>().Single(panel => panel.Name == "Requester");
            var line = requester.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "HeadText");
            Assert.Equal("claude-code wants a secret \u00b7 Terminal", string.Concat(line.TextLayout.TextLines.SelectMany(drawn => drawn.TextRuns).Select(run => run.Text.ToString())));
            Assert.Equal("The name the agent gave itself; keypaste can't check it.", ToolTip.GetTip(requester));
            Assert.Equal("The name the agent gave itself; keypaste can't check it.", AutomationProperties.GetHelpText(requester));

            window.Close();
        });

    [Fact]
    public Task A_custom_field_is_named_on_the_prompt_and_allowing_it_answers_no_other_field() =>
        HeadlessSession.On(async () =>
        {
            await using var app = await PromptedApp.StartAsync();
            var reply = app.Ask(entry: OpenAiPath, exposure: "api/**", field: "OPENAI_API_KEY");
            var window = await app.PromptAsync();

            Assert.Equal(OpenAiPath, Text(window, "EntryText"));
            Assert.Equal("OPENAI_API_KEY", Text(window, "FieldText"));
            await app.ArmAsync();
            Click(window, "AllowOnce");

            var once = await reply.WaitAsync(_wait, Token);
            Assert.Equal(ApiKeySentinel, once!.Value);
            await PromptedApp.WithdrawnAsync(window);

            var again = app.Ask(entry: OpenAiPath, exposure: "api/**", field: "OPENAI_API_KEY");
            var second = await app.PromptAsync(count: 2);
            await app.ArmAsync();
            Click(second, "AllowOnce");
            await PromptedApp.WithdrawnAsync(second);
            Assert.Equal(ApiKeySentinel, (await again.WaitAsync(_wait, Token))!.Value);

            var password = app.Ask(entry: OpenAiPath, exposure: "api/**");
            var third = await app.PromptAsync(count: 3);
            Assert.Equal("password", Text(third, "FieldText"));
            Click(third, "Deny");

            var refused = await password.WaitAsync(_wait, Token);
            Assert.Equal(AuditDecision.Denied, refused!.Decision);
            Assert.Null(refused.Value);
            AutomationSurface.AssertNothingExposes(third, ApiKeySentinel);
        });

    /// <summary>Return and Space on a focused Allow once press nothing until the prompt has been up a second; after it, Return there allows once.</summary>
    [Fact]
    public Task A_key_allows_only_after_the_arming_second() =>
        HeadlessSession.On(async () =>
        {
            await using var app = await PromptedApp.StartAsync();
            var reply = app.Ask();
            var window = await app.PromptAsync();

            Key(window, PhysicalKey.Enter);
            window.FindControl<Button>("AllowOnce")!.Focus();
            Tap(window, PhysicalKey.Space);
            await PromptedApp.AdvanceAsync(app.Clock, PromptViewModel.ArmingDelay - TimeSpan.FromMilliseconds(1));
            Key(window, PhysicalKey.Enter);
            Tap(window, PhysicalKey.Space);
            Assert.False(IsAnswered(window), "a key within the arming second answered the prompt");

            await app.ArmAsync();
            Key(window, PhysicalKey.Enter);

            Assert.Equal(AuditDecision.Granted, (await reply.WaitAsync(_wait, Token))!.Decision);
        });

    [Fact]
    public Task Countdown_TicksFromTheWindow() =>
        HeadlessSession.On(async () =>
        {
            await using var app = await PromptedApp.StartAsync();
            var reply = app.Ask();
            var window = await app.PromptAsync();

            var bar = AlwaysPromptWindowTests.Descendant<ProgressBar>(window, "TimeBar");
            var prompt = (PromptViewModel)window.DataContext!;
            Assert.Equal(("Denies in 0:45", 1d), (AutomationProperties.GetName(bar), prompt.TimeLeft));

            app.Clock.Advance(TimeSpan.FromSeconds(1));
            await PromptedApp.UntilAsync(() => AutomationProperties.GetName(bar) == "Denies in 0:44");
            Assert.Equal(44d / 45, prompt.TimeLeft, 0.02);

            app.Clock.Advance(TimeSpan.FromSeconds(10));
            await PromptedApp.UntilAsync(() => AutomationProperties.GetName(bar) == "Denies in 0:34");
            Assert.Equal(34d / 45, prompt.TimeLeft, 0.02);

            Click(window, "Deny");
            await reply.WaitAsync(_wait, Token);
        });

    /// <summary>Where the window and the buttons that never move are.</summary>
    private static string Places(Window window) =>
        string.Join(
            "; ",
            new[] { $"window {window.Bounds}" }.Concat(
                new[] { "Deny", "AllowOnce" }.Select(name => window.FindControl<Button>(name)!)
                    .Select(button => $"{button.Name} {button.TranslatePoint(default, window)} {button.Bounds.Size}")));

    private static (ApprovalWindow Window, string Layout) Layout(string reason)
    {
        var prompt = ApprovalPrompt.For("claude-code", new EntryName("env/ci", "DEPLOY_KEY"), "password", reason, Label);
        var window = new ApprovalWindow(new ApprovalViewModel(prompt));
        window.Show();
        WindowInput.Drain();
        DrawnFrame.Capture(window);

        var layout = string.Join(
            "; ",
            new[] { $"window {window.Bounds}" }.Concat(
                Buttons(window).Select(button => $"{button.Content} {button.TranslatePoint(default, window)} {button.Bounds.Size}")));

        return (window, layout);
    }

    /// <summary>The window's own answers on view; a scrolling reason box adds its scroll bar's, and Details its disclosure, which answer nothing.</summary>
    internal static List<Button> Buttons(Window window) =>
        [.. window.GetVisualDescendants().OfType<Button>().Where(button => button is not RepeatButton and not ToggleButton && button.IsEffectivelyVisible)];

    internal static string? Text(Window window, string name) => window.FindControl<TextBlock>(name)!.Text;

    /// <summary>What the frame shows of a trimmed line: the characters kept and the ellipsis.</summary>
    internal static string Drawn(Window window, string name) =>
        string.Concat(window.FindControl<TextBlock>(name)!.TextLayout.TextLines.SelectMany(line => line.TextRuns).Select(run => run.Text.ToString()));

    /// <summary>A key press alone: the release would reach a window the press may already have closed.</summary>
    internal static void Key(Window window, PhysicalKey key)
    {
        window.KeyPressQwerty(key, RawInputModifiers.None);
        WindowInput.Drain();
    }

    /// <summary>A key pressed and released, as Space presses a focused button on its release.</summary>
    internal static void Tap(Window window, PhysicalKey key)
    {
        window.KeyPressQwerty(key, RawInputModifiers.None);
        window.KeyReleaseQwerty(key, RawInputModifiers.None);
        WindowInput.Drain();
    }

    /// <summary>A click, after the work already queued, as a person's click never lands in the same moment as what came before it.</summary>
    internal static void Click(Window window, string name)
    {
        WindowInput.Drain();
        var button = window.FindControl<Button>(name)!;
        WindowInput.Press(window, button);
        WindowInput.Release(window, button);
    }

    /// <summary>Puts every credential request to the gate, and holds the withdrawal a hang-up starts until the test lets it go.</summary>
    private sealed class HeldAtTheGate(ApprovalGate gate, CancellationToken testToken) : IApproverHandler
    {
        private readonly ConcurrentQueue<Asked> _asked = new();

        internal Asked Next()
        {
            Asked? asked = null;
            Eventually.Holds(() => _asked.TryDequeue(out asked), _wait, "the request never reached the gate");
            return asked!;
        }

        public async ValueTask<CredentialReply> RequestAsync(CredentialRequest request, string connectionId, CancellationToken cancellationToken)
        {
            var prompt = ApprovalPrompt.For("claude-code", new EntryName("env/ci", "DEPLOY_KEY"), "password", "deploy");

            // The gate links its token to the listener's and queues the show job before this returns.
            var answer = gate.AskAsync(connectionId, prompt, cancellationToken).AsTask();

            // Registered after the gate's link, so it runs first and holds the withdrawal back from the gate's token.
            using var drained = new ManualResetEventSlim();
            using var holding = cancellationToken.Register(() => drained.Wait(_wait, testToken));
            _asked.Enqueue(new Asked(drained, answer, cancellationToken));

            await answer;
            return new CredentialReply { Decision = AuditDecision.Denied, Method = AuditMethod.Cancelled, Reason = "withdrawn" };
        }

        public ValueTask<AttachReply> AttachAsync(AttachRequest request, string connectionId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(AttachReply.To("held"));

        public ValueTask<NamesReply> ListAsync(NamesRequest request, string connectionId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new NamesReply(false, [], "not listed", true));

        public ValueTask<EnvReply> ReleaseEnvAsync(EnvRequest request, string connectionId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new EnvReply(EnvResolved.Refused(request.Project, EnvOutcome.NoSession), "not released"));

        public void Disconnected(string connectionId)
        {
        }

        /// <summary>A request at the gate: the hold on its withdrawal, the gate's answer, and the token the listener gave the handler.</summary>
        internal sealed record Asked(ManualResetEventSlim Drained, Task<ApprovalAnswer> Answer, CancellationToken Exchange);
    }

    /// <summary>
    /// The app's prompt, recording the token the gate gives each request, with one of the withdrawals
    /// its show job reads, if the test chooses one, held back from that token until the test lets it go.
    /// </summary>
    private sealed class HeldPrompt(IApprovalChannel prompt, CancellationToken testToken) : IApprovalChannel
    {
        private readonly ConcurrentQueue<Asked> _asked = new();

        /// <summary>Picks the token to hold from the withdrawals the show job reads.</summary>
        internal Func<IReadOnlyList<CancellationToken>, CancellationToken> Holding { get; set; } = _ => default;

        internal Asked Next()
        {
            Asked? asked = null;
            Eventually.Holds(() => _asked.TryDequeue(out asked), _wait, "the request never reached the prompt");
            return asked!;
        }

        public ValueTask<ApprovalAnswer> AskAsync(ApprovalPrompt request, CancellationToken cancellationToken) =>
            HeldAsync(prompt.AskAsync(request, cancellationToken).AsTask(), cancellationToken);

        public ValueTask<ApprovalAnswer> AskAsync(EnvReleasePrompt request, CancellationToken cancellationToken) =>
            HeldAsync(prompt.AskAsync(request, cancellationToken).AsTask(), cancellationToken);

        public ValueTask<ApprovalAnswer> AskAsync(RunPrompt request, CancellationToken cancellationToken) =>
            HeldAsync(prompt.AskAsync(request, cancellationToken).AsTask(), cancellationToken);

        private async ValueTask<ApprovalAnswer> HeldAsync(Task<ApprovalAnswer> answer, CancellationToken gate)
        {
            // The prompt has queued its show job and every link above the gate's token is registered, so this runs before them.
            var held = Holding(Withdrawals.Current);
            var drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var holding = held.Register(() => drained.Task.Wait((int)_wait.TotalMilliseconds, testToken));
            _asked.Enqueue(new Asked(drained, answer, held, gate));

            return await answer;
        }

        /// <summary>A request at the prompt: the hold, the prompt's answer, the token held and the gate's token.</summary>
        internal sealed record Asked(TaskCompletionSource Drained, Task<ApprovalAnswer> Answer, CancellationToken Held, CancellationToken Gate);
    }

    /// <summary>A bridge's end of a pipe, driven a frame at a time without awaiting, so the UI thread runs nothing meanwhile; disposing it hangs up.</summary>
    internal sealed class Peer : IDisposable
    {
        private readonly NamedPipeClientStream _pipe;

        internal Peer(string endpoint)
        {
            _pipe = new NamedPipeClientStream(".", endpoint, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
            _pipe.Connect((int)_wait.TotalMilliseconds);
        }

        internal void Send(byte[] message)
        {
            _pipe.Write([.. message, (byte)'\n']);
            _pipe.Flush();
        }

        internal byte[] Receive()
        {
            var line = new List<byte>();

            for (var next = _pipe.ReadByte(); next != -1 && next != '\n'; next = _pipe.ReadByte())
            {
                line.Add((byte)next);
            }

            return [.. line];
        }

        public void Dispose() => _pipe.Dispose();
    }
}
