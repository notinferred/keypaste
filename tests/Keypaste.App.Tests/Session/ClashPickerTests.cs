using Avalonia.Controls;
using Avalonia.Input;
using Keypaste.App.Session;
using Keypaste.App.Tests.Rendering;
using Keypaste.App.ViewModels;
using Keypaste.App.Views;
using Keypaste.Core.Approval;
using Keypaste.Core.Tests;
using Xunit;
using static Keypaste.App.Tests.Session.DesktopApprovalTests;

namespace Keypaste.App.Tests.Session;

/// <summary>
/// The clash picker in the app's own window (DESIGN screen 10A): the question names the variable, project and stage; each item a radio
/// row with what tells it apart and its value masked; the item changed most recently is chosen to start, as 10A draws it, and with
/// nothing focused Use waits for a click, Return pressing it only when it is focused.
/// </summary>
[Trait("Level", "UI")]
public sealed class ClashPickerTests
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal static ClashPrompt AgentPrompt(bool suppliedFirst = false)
    {
        ClashOption mine = new("Stripe (test)", "Personal › Dev", "item changed 3 Dec 2026", string.Empty, new RevealableValue("sk_test_mine"), new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero));
        ClashOption supplied = new("Payments", "Personal › Work", "item changed 1 Dec 2026", SuppliedValuePrompt.OriginOf("claude-code"), new RevealableValue("sk_test_planted"), new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero));

        return ClashPrompt.For(
            ValueRequester.Agent,
            new RequesterIdentity("claude-code", "Claude Code"),
            "myapp",
            "dev",
            "STRIPE_KEY",
            suppliedFirst ? [supplied, mine] : [mine, supplied],
            "Running npm run seed for the local database.",
            "npm run seed");
    }

    internal static ClashPrompt RunPrompt() =>
        AgentPrompt() with { Requester = ValueRequester.Run, Identity = new RequesterIdentity("keypaste run", "Terminal"), Client = "keypaste run", Reason = string.Empty };

    [Fact]
    public Task The_question_and_each_item_lead_and_the_item_changed_most_recently_is_chosen_with_nothing_focused() =>
        HeadlessSession.On(async () =>
        {
            var (channel, shown) = Channel();

            var asking = channel.AskAsync(AgentPrompt(), Token).AsTask();
            await PromptedApp.UntilAsync(() => shown.Count == 1 && IsInFront(shown[0]));
            var window = Assert.IsType<ClashPickerWindow>(shown[0]);
            var prompt = (ClashPickerViewModel)window.DataContext!;

            AssertNothingFocused(window, "the prompt opened with a control focused");
            Assert.Equal("Which STRIPE_KEY should myapp · dev use?", Text(window, "TitleText"));
            Assert.Equal("Two items hold it with different values", Text(window, "FactsText"));
            Assert.Equal("The one you pick answers for myapp · dev until you change it in Projects; the other keeps its value. npm run seed gets it once.", Text(window, "ConsequenceText"));
            Assert.True(prompt.Options[1].HasOrigin);
            Assert.Equal(0, prompt.Pick);
            Assert.True(prompt.Options[0].IsPicked, "the item changed most recently was not chosen to start");
            Assert.False(prompt.Options[1].IsPicked);
            Assert.Equal("Use Stripe (test)", window.FindControl<Button>("AllowOnce")!.Content);

            prompt.Arm();
            WindowInput.Drain();
            Key(window, PhysicalKey.Enter);
            Assert.False(prompt.IsAnswered, "Return with nothing focused pressed Use");
            Click(window, "AllowOnce");

            Assert.Equal(new ClashAnswer(ApprovalAnswer.ApprovedOnce, 0), await asking.WaitAsync(_wait, Token));
        });

    [Fact]
    public Task An_item_an_agent_supplied_is_picked_only_by_the_person_s_click() =>
        HeadlessSession.On(async () =>
        {
            var (channel, shown) = Channel();

            var asking = channel.AskAsync(AgentPrompt(suppliedFirst: true), Token).AsTask();
            await PromptedApp.UntilAsync(() => shown.Count == 1 && IsInFront(shown[0]));
            var prompt = (ClashPickerViewModel)shown[0].DataContext!;
            prompt.Arm();

            Assert.Equal(1, prompt.Pick);
            prompt.PickCommand.Execute(prompt.Options[0]);
            WindowInput.Drain();
            Assert.Equal("Use Payments", shown[0].FindControl<Button>("AllowOnce")!.Content);
            Click(shown[0], "AllowOnce");

            Assert.Equal(new ClashAnswer(ApprovalAnswer.ApprovedOnce, 0), await asking.WaitAsync(_wait, Token));
        });

    [Fact]
    public Task Items_that_do_not_say_when_they_changed_start_with_none_chosen_and_Use_off() =>
        HeadlessSession.On(async () =>
        {
            var (channel, shown) = Channel();
            var undated = AgentPrompt() with { Options = [.. AgentPrompt().Options.Select(option => option with { ChangedAt = null })] };

            var asking = channel.AskAsync(undated, Token).AsTask();
            await PromptedApp.UntilAsync(() => shown.Count == 1 && IsInFront(shown[0]));
            var prompt = (ClashPickerViewModel)shown[0].DataContext!;
            prompt.Arm();
            WindowInput.Drain();

            Assert.Null(prompt.Pick);
            Assert.Equal("Use", shown[0].FindControl<Button>("AllowOnce")!.Content);
            Assert.False(shown[0].FindControl<Button>("AllowOnce")!.IsEffectivelyEnabled, "Use worked with no row chosen");
            Click(shown[0], "Deny");

            Assert.Equal(new ClashAnswer(ApprovalAnswer.Denied, null), await asking.WaitAsync(_wait, Token));
        });

    [Fact]
    public Task A_run_s_picker_shows_its_command_and_Deny_picks_nothing() =>
        HeadlessSession.On(async () =>
        {
            var (channel, shown) = Channel();

            var asking = channel.AskAsync(RunPrompt(), Token).AsTask();
            await PromptedApp.UntilAsync(() => shown.Count == 1 && IsInFront(shown[0]));
            var window = shown[0];

            Assert.Equal("$ npm run seed", Text(window, "BoxText"));
            Assert.False(window.FindControl<StackPanel>("Says")!.IsVisible);
            Click(window, "Deny");

            Assert.Equal(new ClashAnswer(ApprovalAnswer.Denied, null), await asking.WaitAsync(_wait, Token));
        });

    private static (WindowApprovalChannel Channel, List<Window> Shown) Channel()
    {
        var channel = new WindowApprovalChannel(new ManualClock(AppClock.Start), ApprovalLimits.Default.Window);
        List<Window> shown = [];
        channel.Shown += (_, window) => shown.Add(window);
        return (channel, shown);
    }
}
