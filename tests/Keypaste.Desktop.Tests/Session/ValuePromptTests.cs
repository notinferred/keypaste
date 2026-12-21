using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core.Approval;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Prompts;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Cards;
using Keypaste.Desktop.Views.Shell;
using Xunit;
using static Keypaste.Desktop.Tests.Session.DesktopApprovalTests;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// The value prompt and the stage offer in the app's own windows (DESIGN screens 4B, 5A and 7B): nothing focused, nothing typed for
/// the person, Return in the field only ever Use once or Use in this terminal, else only the focused button, a save and another stage's value a deliberate
/// click, a protected stage saying why nothing else is offered, and values the vault holds under other names suggested by item and
/// field, Use this an allow armed as Use once is, a login of the site named marked as that login.
/// </summary>
[Trait("Level", "UI")]
public sealed class ValuePromptTests
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal static ValuePrompt AgentPrompt(string stage = "dev") =>
        ValuePrompt.ForAgent("claude-code", "claude-code", "myapp", stage, "STRIPE_KEY", string.Empty, "I need the Stripe test key to seed the local database with sample customers and invoices.") with
        {
            Identity = new RequesterIdentity("claude-code", "Claude Code"),
            SaveTargets =
            [
                new ValueSaveTarget(string.Empty, $".env.{stage}", "env › myapp"),
                new ValueSaveTarget("Personal/Dev/Stripe (test)", "Stripe (test)", "Personal › Dev"),
            ],
            LinkTargets = [new ValueLinkTarget("Personal/Work/Payments", "Payments", "Personal › Work", ["STRIPE_WEBHOOK_SECRET"])],
        };

    internal static ValuePrompt SuggestingPrompt() =>
        AgentPrompt() with
        {
            Suggestions =
            [
                new ValueSuggestion("0A1B", "Personal/Stripe", "password", "Stripe", "Personal", "dashboard.stripe.com"),
                new ValueSuggestion("2C3D", "Personal/Work/Stripe live", "secret key", "Stripe live", "Personal › Work", string.Empty)
                {
                    Mark = SuppliedValuePrompt.OriginOf("claude-code"),
                },
            ],
        };

    internal static ValuePrompt RunPrompt() =>
        ValuePrompt.ForTerminal(ValueRequester.Run, new RequesterIdentity("keypaste run", "Terminal") { Pid = 4182 }, "myapp", "dev", "STRIPE_KEY", "npm run seed", "~/code/myapp") with
        {
            SaveTargets = [new ValueSaveTarget(string.Empty, ".env.dev", "env › myapp")],
            LinkTargets = [new ValueLinkTarget("Personal/Work/Payments", "Payments", "Personal › Work", [])],
        };

    internal static ValuePrompt HookPrompt() =>
        ValuePrompt.ForTerminal(ValueRequester.Hook, new RequesterIdentity("keypaste hook", "Terminal"), "myapp", "dev", "STRIPE_KEY", string.Empty, "~/code/myapp") with
        {
            SaveTargets = [new ValueSaveTarget(string.Empty, ".env.dev", "env › myapp")],
            LinkTargets = [new ValueLinkTarget("Personal/Work/Payments", "Payments", "Personal › Work", [])],
        };

    internal static StageReuseOffer Offer() =>
        StageReuseOffer.For(AgentPrompt("staging") with { Reason = "Running the staging smoke tests; they call Stripe's test API." }, "dev", "Stripe (test)");

    [Fact]
    public Task A_capture_failure_shows_on_the_value_card_without_answering_or_taking_focus() =>
        HeadlessSession.On(async () =>
        {
            var warning = new CaptureWarning();
            warning.Report(true);
            var screen = new SharedPromptScreen(_clock) { CaptureWarning = warning };
            var channel = new WindowApprovalChannel(_clock, ApprovalLimits.Default.Window, screen: screen);
            var asking = channel.AskForValueAsync(AgentPrompt(), Token).AsTask();
            await PromptedApp.InFrontAsync(_clock, () => screen.Showing is { } shown && IsInFront(shown.Window));
            var window = Assert.IsType<ValuePromptWindow>(screen.Showing!.Window);
            var notice = Assert.Single(window.GetVisualDescendants().OfType<CaptureWarningView>());
            window.UpdateLayout();
            Assert.True(notice.IsEffectivelyVisible);
            Assert.True(notice.Bounds is { Width: > 0, Height: > 0 });
            Assert.Equal(Resources.Strings.CaptureHideFailed, notice.FindControl<ToastBox>("CaptureNotice")!.Message);
            AssertNothingFocused(window, "the notice took focus");
            Tap(window, PhysicalKey.Tab);
            Assert.True(window.FindControl<Control>("ValueInput")!.IsKeyboardFocusWithin);

            notice.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "Dismiss").Command!.Execute(null);
            WindowInput.Drain();
            Assert.False(notice.IsVisible);
            Assert.Equal(Resources.Strings.CaptureHideFailed, warning.Error);
            Assert.False(asking.IsCompleted);
            window.Close();
            await asking.WaitAsync(_wait, Token);
        });

    [Fact]
    public Task An_agent_s_prompt_opens_with_nothing_focused_Tab_starts_on_its_field_and_Return_there_uses_the_typed_value_once() =>
        HeadlessSession.On(async () =>
        {
            var (channel, shown) = Channel();

            var asking = channel.AskForValueAsync(AgentPrompt(), Token).AsTask();
            await PromptedApp.InFrontAsync(_clock, () => shown.Count == 1 && IsInFront(shown[0]));
            var window = Assert.IsType<ValuePromptWindow>(shown[0]);
            var prompt = (ValuePromptViewModel)window.DataContext!;

            AssertNothingFocused(window, "the prompt opened with a control focused");
            Assert.Equal("claude-code wants to use STRIPE_KEY", Text(window, "QuestionText"));
            Assert.Equal(0, prompt.Value.MaskedLength);
            Assert.Equal("claude-code isn't shown what you type. With Use once, the next command it runs gets it, and that command can use it as it likes.", Text(window, "NeverText"));
            Assert.False(window.FindControl<StackPanel>("Suggestions")!.IsEffectivelyVisible);
            Assert.Equal("Use once", window.FindControl<Button>("AllowOnce")!.Content);
            Assert.True(window.FindControl<Button>("SaveStep")!.IsVisible);
            Assert.Equal("Save as a field…", window.FindControl<Button>("SaveStep")!.Content);

            Key(window, PhysicalKey.Enter);
            Assert.False(prompt.IsAnswered, "Return answered a prompt with no value typed");

            Type(prompt, "sk_test_typed");
            prompt.Arm();
            Key(window, PhysicalKey.Enter);
            Assert.False(prompt.IsAnswered, "Return with nothing focused answered the prompt");

            Tap(window, PhysicalKey.Tab);
            Assert.True(window.FindControl<Control>("ValueInput")!.IsKeyboardFocusWithin, "Tab from nothing focused did not reach the value field");
            Key(window, PhysicalKey.Enter);

            Assert.Equal(new ValueAnswer(ApprovalAnswer.ApprovedOnce, ValueAction.UseOnce, "sk_test_typed", null), await asking.WaitAsync(_wait, Token));
        });

    [Fact]
    public Task Save_as_a_field_opens_its_own_step_and_saves_in_the_item_chosen() =>
        HeadlessSession.On(async () =>
        {
            var (channel, shown) = Channel();

            var asking = channel.AskForValueAsync(AgentPrompt(), Token).AsTask();
            await PromptedApp.InFrontAsync(_clock, () => shown.Count == 1 && IsInFront(shown[0]));
            var window = shown[0];
            var prompt = (ValuePromptViewModel)window.DataContext!;
            Type(prompt, "sk_test_saved");
            Click(window, "SaveStep");
            WindowInput.Drain();

            Assert.True(prompt.OnSaveStep);
            Assert.Equal("Save", window.FindControl<Button>("AllowOnce")!.Content);
            Assert.True(window.FindControl<ListBox>("SaveTargets")!.IsVisible);
            Assert.EndsWith("claude-code isn't given it now; if it asks for it later, you're asked every time.", Text(window, "ConsequenceText"), StringComparison.Ordinal);
            var targets = window.FindControl<ListBox>("SaveTargets")!;
            var chosen = Assert.IsType<ListBoxItem>(targets.ContainerFromIndex(0));
            Assert.True(chosen.IsSelected);
            Assert.Same(prompt.SaveRows[0], prompt.ChosenSave);
            Assert.Equal(prompt.SaveRows[0].Spoken, Avalonia.Automation.AutomationProperties.GetName(chosen));
            Assert.True(Assert.Single(chosen.GetVisualDescendants().OfType<RadioButton>()).IsChecked);
            Assert.True(chosen.Focus(NavigationMethod.Tab));
            Tap(window, PhysicalKey.ArrowDown);
            WindowInput.Drain();
            Assert.Same(prompt.SaveRows[1], prompt.ChosenSave);
            Assert.False(chosen.IsSelected);
            Assert.False(Assert.Single(chosen.GetVisualDescendants().OfType<RadioButton>()).IsChecked);
            Assert.False(prompt.IsAnswered);
            Click(window, "AllowOnce");

            Assert.Equal(new ValueAnswer(ApprovalAnswer.ApprovedOnce, ValueAction.Save, "sk_test_saved", 1), await asking.WaitAsync(_wait, Token));
        });

    [Fact]
    public Task A_request_for_a_value_typed_for_that_agent_says_so_and_offers_no_always_answer() =>
        HeadlessSession.On(() =>
        {
            var prompt = ApprovalPrompt.For("claude-code", new Core.EntryName("env/myapp", ".env.dev"), "STRIPE_KEY", "seed the database", "claude-code") with
            {
                OffersAlways = false,
                TypedFor = new TypedMark("claude-code", "claude-code", new DateOnly(2026, 12, 6)),
            };
            var window = new ApprovalWindow(new ApprovalViewModel(prompt));
            window.Show();
            WindowInput.Drain();

            Assert.True(window.FindControl<StackPanel>("TypedForLine")!.IsEffectivelyVisible);
            Assert.Contains(window.FindControl<StackPanel>("TypedForLine")!.Children.OfType<TextBlock>(), line => line.Text == "You typed this for claude-code on 6 Dec 2026.");
            Assert.Equal(string.Empty, ((ApprovalViewModel)window.DataContext!).NoAlways);
            window.Close();

            var plain = new ApprovalWindow(new ApprovalViewModel(prompt with { TypedFor = null }));
            plain.Show();
            WindowInput.Drain();
            Assert.False(plain.FindControl<StackPanel>("TypedForLine")!.IsEffectivelyVisible);
            plain.Close();
        });

    [Fact]
    public Task A_link_carries_no_value_and_starts_with_no_item_chosen() =>
        HeadlessSession.On(async () =>
        {
            var (channel, shown) = Channel();

            var asking = channel.AskForValueAsync(AgentPrompt(), Token).AsTask();
            await PromptedApp.InFrontAsync(_clock, () => shown.Count == 1 && IsInFront(shown[0]));
            var window = shown[0];
            var prompt = (ValuePromptViewModel)window.DataContext!;
            Type(prompt, "ignored");
            Click(window, "LinkStep");
            WindowInput.Drain();

            Assert.True(prompt.OnLinkStep);
            Assert.Null(prompt.ChosenLink);
            Assert.False(window.FindControl<Button>("AllowOnce")!.IsEffectivelyEnabled);
            var targets = window.FindControl<ListBox>("LinkTargets")!;
            Assert.Equal(-1, targets.SelectedIndex);
            var first = Assert.IsType<ListBoxItem>(targets.ContainerFromIndex(0));
            Assert.False(Assert.Single(first.GetVisualDescendants().OfType<RadioButton>()).IsChecked);
            WindowInput.Tap(window, first);
            Assert.Same(prompt.LinkRows[0], prompt.ChosenLink);
            Assert.True(Assert.Single(first.GetVisualDescendants().OfType<RadioButton>()).IsChecked);
            Assert.False(prompt.IsAnswered);
            WindowInput.Drain();
            Assert.Contains("also brings STRIPE_WEBHOOK_SECRET", Text(window, "ConsequenceText"), StringComparison.Ordinal);
            Assert.EndsWith("claude-code never receives it.", Text(window, "ConsequenceText"), StringComparison.Ordinal);
            Click(window, "AllowOnce");

            Assert.Equal(new ValueAnswer(ApprovalAnswer.ApprovedOnce, ValueAction.Link, null, 0), await asking.WaitAsync(_wait, Token));
        });

    [Fact]
    public Task Use_once_is_not_on_the_card_when_the_agent_may_not_run_and_the_card_says_why() =>
        HeadlessSession.On(async () =>
        {
            var (channel, shown) = Channel();

            _ = channel.AskForValueAsync(AgentPrompt() with { UseOnce = UseOnceOffer.RunOff }, Token).AsTask();
            await PromptedApp.InFrontAsync(_clock, () => shown.Count == 1 && IsInFront(shown[0]));
            var window = shown[0];

            Assert.False(window.FindControl<Button>("AllowOnce")!.IsVisible);
            Assert.Contains("may not run commands", Text(window, "NoUseOnceText"), StringComparison.Ordinal);
            Assert.Equal("claude-code never receives what you type here.", Text(window, "NeverText"));
            Click(window, "Deny");
        });

    [Fact]
    public Task A_run_s_prompt_shows_its_command_in_a_box_where_an_agent_s_words_would_be() =>
        HeadlessSession.On(async () =>
        {
            var (channel, shown) = Channel();

            var asking = channel.AskForValueAsync(RunPrompt(), Token).AsTask();
            await PromptedApp.InFrontAsync(_clock, () => shown.Count == 1 && IsInFront(shown[0]));
            var window = shown[0];

            Assert.Equal("Run this command with a value for STRIPE_KEY?", Text(window, "QuestionText"));
            Assert.Equal("Use once: this command gets it this time and keypaste keeps nothing.", Text(window, "ConsequenceText"));
            Assert.StartsWith("Run npm run seed with a value for STRIPE_KEY?", Assert.IsType<ValuePromptViewModel>(window.DataContext).Opening, StringComparison.Ordinal);
            Assert.Equal("$ npm run seed", Text(window, "BoxText"));
            Assert.Equal("in ~/code/myapp", Text(window, "BoxFolderText"));
            var requester = window.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "HeadText");
            Assert.Equal("keypaste run wants a value \u00b7 Terminal \u00b7 pid 4182", string.Concat(requester.TextLayout.TextLines.SelectMany(drawn => drawn.TextRuns).Select(run => run.Text.ToString())));
            Assert.True(window.FindControl<Button>("LinkStep")!.IsVisible);
            Assert.False(window.FindControl<StackPanel>("Says")!.IsVisible);
            Assert.Equal("Only this command gets it.", Text(window, "NeverText"));
            AssertNothingFocused(window, "the prompt opened with a control focused");
            Click(window, "Deny");

            Assert.Equal(ApprovalAnswer.Denied, (await asking.WaitAsync(_wait, Token)).Answer);
        });

    [Fact]
    public Task The_hook_s_prompt_calls_its_primary_use_in_this_terminal() =>
        HeadlessSession.On(async () =>
        {
            var (channel, shown) = Channel();

            var asking = channel.AskForValueAsync(HookPrompt(), Token).AsTask();
            await PromptedApp.InFrontAsync(_clock, () => shown.Count == 1 && IsInFront(shown[0]));
            var window = shown[0];

            Assert.Equal("Load STRIPE_KEY into this terminal?", Text(window, "QuestionText"));
            Assert.Equal("Use in this terminal", window.FindControl<Button>("AllowOnce")!.Content);
            Assert.Equal("Only this terminal gets it.", Text(window, "NeverText"));
            Assert.StartsWith("Use in this terminal: it stays until the terminal leaves the folder", Text(window, "ConsequenceText"), StringComparison.Ordinal);
            Click(window, "Deny");

            Assert.Equal(ApprovalAnswer.Denied, (await asking.WaitAsync(_wait, Token)).Answer);
        });

    [Fact]
    public Task Values_held_under_other_names_are_suggested_by_item_and_field_and_Use_this_answers_with_one() =>
        HeadlessSession.On(async () =>
        {
            var (channel, shown) = Channel();

            var asking = channel.AskForValueAsync(SuggestingPrompt(), Token).AsTask();
            await PromptedApp.InFrontAsync(_clock, () => shown.Count == 1 && IsInFront(shown[0]));
            var window = shown[0];
            var prompt = (ValuePromptViewModel)window.DataContext!;

            Assert.True(window.FindControl<StackPanel>("Suggestions")!.IsEffectivelyVisible);
            Assert.Equal(["Stripe › password", "Stripe live › secret key"], prompt.SuggestionRows.Select(row => row.Title));
            Assert.Equal("Your login for dashboard.stripe.com: Use this gives claude-code its password", prompt.SuggestionRows[0].Note);
            Assert.Equal("supplied by claude-code; a model has seen it", prompt.SuggestionRows[1].Note);
            Assert.Equal("Use this gives claude-code that value once, as Allow once would; nothing is copied.", Text(window, "SuggestionsText"));
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<CheckBox>(), box => box.IsEffectivelyVisible);

            var useThis = window.GetVisualDescendants().OfType<Button>().Where(button => Equals(button.Content, "Use this")).ToList();
            Assert.Equal(2, useThis.Count);
            Assert.True(prompt.IsAllow(useThis[1].Command), "Use this is not armed as an allow");
            prompt.Arm();
            WindowInput.Drain();
            WindowInput.Press(window, useThis[1]);
            WindowInput.Release(window, useThis[1]);

            Assert.Equal(new ValueAnswer(ApprovalAnswer.ApprovedOnce, ValueAction.UseExisting, null, 1), await asking.WaitAsync(_wait, Token));
        });

    [Fact]
    public Task A_protected_stage_says_why_no_other_stage_s_value_is_offered() =>
        HeadlessSession.On(async () =>
        {
            var (channel, shown) = Channel();

            _ = channel.AskForValueAsync(AgentPrompt("prod"), Token).AsTask();
            await PromptedApp.InFrontAsync(_clock, () => shown.Count == 1 && IsInFront(shown[0]));
            var window = shown[0];

            Assert.Equal("STRIPE_KEY for prod needs its own value", Text(window, "QuestionText"));
            Assert.Equal("Protected · asked every time. A value saved for another stage is never offered for prod.", Text(window, "ProtectedText"));
            Click(window, "Deny");
        });

    [Fact]
    public Task The_stage_offer_answers_Return_on_a_focused_enter_another_value_and_reuse_with_a_click() =>
        HeadlessSession.On(async () =>
        {
            var (channel, shown) = Channel();

            var returned = channel.AskAsync(Offer(), Token).AsTask();
            await PromptedApp.InFrontAsync(_clock, () => shown.Count == 1 && IsInFront(shown[0]));
            var window = Assert.IsType<StageReuseWindow>(shown[0]);
            var offer = (StageReuseViewModel)window.DataContext!;

            AssertNothingFocused(window, "the prompt opened with a control focused");
            Assert.Equal("STRIPE_KEY is saved for dev. Use the same value for staging?", Text(window, "QuestionText"));
            Assert.Equal("Use for staging", window.FindControl<Button>("Reuse")!.Content);
            offer.Arm();
            Key(window, PhysicalKey.Enter);
            Assert.False(offer.IsAnswered, "Return with nothing focused answered the offer");
            window.FindControl<Button>("AllowOnce")!.Focus();
            Key(window, PhysicalKey.Enter);

            Assert.Equal(new StageReuseAnswer(ApprovalAnswer.ApprovedOnce, StageReuseChoice.EnterAnother), await returned.WaitAsync(_wait, Token));

            var clicked = channel.AskAsync(Offer(), Token).AsTask();
            await PromptedApp.InFrontAsync(_clock, () => shown.Count == 2 && IsInFront(shown[1]));
            Click(shown[1], "Reuse");

            Assert.Equal(new StageReuseAnswer(ApprovalAnswer.ApprovedOnce, StageReuseChoice.Reuse), await clicked.WaitAsync(_wait, Token));
        });

    private readonly ManualClock _clock = new(AppClock.Start);

    private (WindowApprovalChannel Channel, List<Window> Shown) Channel()
    {
        var channel = new WindowApprovalChannel(_clock, ApprovalLimits.Default.Window);
        List<Window> shown = [];
        channel.Shown += (_, window) => shown.Add(window);
        return (channel, shown);
    }

    private static void Type(ValuePromptViewModel prompt, string text)
    {
        foreach (var key in text)
        {
            prompt.Value.Type(key);
        }

        WindowInput.Drain();
    }
}
