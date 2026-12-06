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
/// row with what tells it apart and its value masked; nothing is picked to start, Use waits for a click on a row and Return presses it
/// only when it is focused; nothing focused.
/// </summary>
[Trait("Level", "UI")]
public sealed class ClashPickerTests
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal static ClashPrompt AgentPrompt(bool suppliedFirst = false)
    {
        ClashOption mine = new("Stripe (test)", "Personal › Dev", "item changed 3 Dec 2026", string.Empty, new RevealableValue("sk_test_mine"));
        ClashOption supplied = new("Payments", "Personal › Work", "item changed 5 Dec 2026", SuppliedValuePrompt.OriginOf("claude-code"), new RevealableValue("sk_test_planted"));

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
    public Task The_question_and_each_item_lead_and_nothing_is_picked_until_the_person_clicks_one() =>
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
            Assert.Null(prompt.Pick);
            Assert.DoesNotContain(prompt.Options, option => option.IsPicked);
            Assert.Equal("Use", window.FindControl<Button>("AllowOnce")!.Content);

            prompt.Arm();
            WindowInput.Drain();
            Assert.False(window.FindControl<Button>("AllowOnce")!.IsEffectivelyEnabled, "Use worked with no row chosen");

            prompt.PickCommand.Execute(prompt.Options[0]);
            WindowInput.Drain();
            Assert.Equal("Use Stripe (test)", window.FindControl<Button>("AllowOnce")!.Content);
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

            Assert.Null(prompt.Pick);
            prompt.PickCommand.Execute(prompt.Options[0]);
            WindowInput.Drain();
            Assert.Equal("Use Payments", shown[0].FindControl<Button>("AllowOnce")!.Content);
            Click(shown[0], "AllowOnce");

            Assert.Equal(new ClashAnswer(ApprovalAnswer.ApprovedOnce, 0), await asking.WaitAsync(_wait, Token));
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
