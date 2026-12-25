using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core.Approval;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Prompts;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.Views.Cards;
using Xunit;
using static Keypaste.Desktop.Tests.Session.DesktopApprovalTests;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// The clash picker in the app's own window (DESIGN screen 10A): the question names the variable, project and stage; each item a radio
/// row with what tells it apart and its value masked; the value the person entered most recently is chosen to start, as 10A draws it,
/// never one an agent supplied, and with nothing focused Use waits for a click, Return pressing it only when it is focused.
/// </summary>
[Trait("Level", "UI")]
public sealed class ClashPickerTests
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset _now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    internal static ClashPrompt AgentPrompt(bool suppliedFirst = false)
    {
        // The planted value is the newest change, as an agent's save usually is (T-79).
        ClashOption mine = new("Stripe (test)", "Personal › Dev", "item changed 3 Dec 2026", string.Empty, new RevealableValue("sk_test_mine"), new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero));
        ClashOption supplied = new("Payments", "Personal › Work", "item changed 5 Dec 2026", SuppliedValuePrompt.OriginOf("claude-code"), new RevealableValue("sk_test_planted"), new DateTimeOffset(2026, 12, 5, 10, 0, 0, TimeSpan.Zero));
        ClashOption[] options = suppliedFirst ? [supplied, mine] : [mine, supplied];

        return ClashPrompt.For(
            ValueRequester.Agent,
            new RequesterIdentity("claude-code", "Claude Code"),
            "myapp",
            "dev",
            "STRIPE_KEY",
            options,
            "Running npm run seed for the local database.",
            "npm run seed") with
        {
            Preselected = ClashPrompt.ChosenToStart(options, _now),
        };
    }

    [Fact]
    public void The_value_chosen_to_start_is_never_one_an_agent_supplied_nor_one_dated_after_now()
    {
        ClashOption Option(string title, int day, bool supplied) =>
            new(title, "Personal", string.Empty, supplied ? SuppliedValuePrompt.OriginOf("claude-code") : string.Empty, new RevealableValue(title), new DateTimeOffset(2026, 12, day, 10, 0, 0, TimeSpan.Zero));

        Assert.Equal(1, ClashPrompt.ChosenToStart([Option("planted", 5, supplied: true), Option("mine", 3, supplied: false)], _now));
        Assert.Null(ClashPrompt.ChosenToStart([Option("planted", 5, supplied: true), Option("also planted", 4, supplied: true)], _now));
        Assert.Equal(1, ClashPrompt.ChosenToStart([Option("from the future", 9, supplied: false), Option("mine", 3, supplied: false)], _now));
        Assert.Equal(0, ClashPrompt.ChosenToStart([Option("newer", 4, supplied: false), Option("older", 2, supplied: false)], _now));
    }

    internal static ClashPrompt RunPrompt() =>
        AgentPrompt() with { Requester = ValueRequester.Run, Identity = new RequesterIdentity("keypaste run", "Terminal"), Client = "keypaste run", Reason = string.Empty };

    [Fact]
    public Task The_question_and_each_item_lead_and_the_item_changed_most_recently_is_chosen_with_nothing_focused() =>
        HeadlessSession.On(async () =>
        {
            var (channel, shown) = Channel();

            var asking = channel.AskAsync(AgentPrompt(), Token).AsTask();
            await PromptedApp.InFrontAsync(_clock, () => shown.Count == 1 && IsInFront(shown[0]));
            var window = Assert.IsType<ClashPickerWindow>(shown[0]);
            var prompt = (ClashPickerViewModel)window.DataContext!;

            AssertNothingFocused(window, "the prompt opened with a control focused");
            Assert.Equal("STRIPE_KEY", Text(window, "TitleText"));
            Assert.Equal("2 items hold different values \u00b7 myapp", Drawn(window, "FactsText"));
            Assert.All(
                window.GetVisualDescendants().OfType<Keypaste.Desktop.Controls.RevealedValue>(),
                value => Assert.Equal(Keypaste.Desktop.Presentation.Mask.Stored, value.Rendered));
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
            await PromptedApp.InFrontAsync(_clock, () => shown.Count == 1 && IsInFront(shown[0]));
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
    public Task A_picker_with_none_chosen_to_start_keeps_Use_off() =>
        HeadlessSession.On(async () =>
        {
            var (channel, shown) = Channel();
            var undated = AgentPrompt() with { Preselected = null };

            var asking = channel.AskAsync(undated, Token).AsTask();
            await PromptedApp.InFrontAsync(_clock, () => shown.Count == 1 && IsInFront(shown[0]));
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
            await PromptedApp.InFrontAsync(_clock, () => shown.Count == 1 && IsInFront(shown[0]));
            var window = shown[0];

            Assert.Equal("npm run seed", Text(window, "BoxText"));
            Assert.False(window.FindControl<Control>("Says")!.IsVisible);
            Click(window, "Deny");

            Assert.Equal(new ClashAnswer(ApprovalAnswer.Denied, null), await asking.WaitAsync(_wait, Token));
        });

    /// <summary>
    /// Two items alike in title read apart by their folder, on the row and in its name; no part of either value reaches the row's words,
    /// its tips or any name a screen reader is given, and each value shows as the fixed mask until its eye is pressed (THREATS T-13, T-25).
    /// </summary>
    [Fact]
    public Task Rows_tell_same_titled_items_apart_by_folder_and_carry_no_part_of_a_value() =>
        HeadlessSession.On(() =>
        {
            string[] values = ["postgres://maya:zq9Xr7tW2k@db.acme.dev/nlqvz", "postgres://maya:Lp4vN8cY3h@db.acme.dev/kpwjy"];
            ClashOption Option(string place, int index) =>
                new(".env", place, "item changed 3 Dec 2026", string.Empty, new RevealableValue(values[index]), new DateTimeOffset(2026, 12, 3 - index, 10, 0, 0, TimeSpan.Zero));
            var prompt = ClashPrompt.For(ValueRequester.Agent, new RequesterIdentity("claude-code", null), "myapp", "dev", "DATABASE_URL",
                [Option("Work › Newsletter", 0), Option("Work › Keypaste", 1)], "Running the migration.", string.Empty);
            var window = new ClashPickerWindow(new ClashPickerViewModel(prompt));
            window.Show();
            WindowInput.Drain();
            DrawnFrame.Capture(window);

            var rows = window.GetVisualDescendants().OfType<DockPanel>().Where(row => row.Classes.Contains("claim-option")).ToList();
            Assert.Equal(2, rows.Count);
            Assert.Equal([".env, Work › Newsletter, item changed 3 Dec 2026", ".env, Work › Keypaste, item changed 3 Dec 2026"],
                rows.Select(row => Avalonia.Automation.AutomationProperties.GetName(row)));
            Assert.Equal([".env · Work › Newsletter", ".env · Work › Keypaste"], rows.Select(row =>
                string.Concat(row.GetVisualDescendants().OfType<TextBlock>().First(text => text.Classes.Contains("claim-option-text")).TextLayout.TextLines
                    .SelectMany(line => line.TextRuns).Select(run => run.Text.ToString()))));

            var said = window.GetVisualDescendants().OfType<Control>().SelectMany(control => new[]
            {
                (control as TextBlock)?.Text,
                control is TextBlock block ? string.Concat(block.TextLayout.TextLines.SelectMany(line => line.TextRuns).Select(run => run.Text.ToString())) : null,
                Avalonia.Controls.ToolTip.GetTip(control) as string,
                Avalonia.Automation.AutomationProperties.GetName(control),
                Avalonia.Automation.AutomationProperties.GetHelpText(control),
            }).Where(text => !string.IsNullOrEmpty(text)).ToList();

            foreach (var value in values)
            {
                var secret = value[(value.IndexOf(':', 11) + 1)..value.IndexOf('@', StringComparison.Ordinal)];
                var tail = value[(value.LastIndexOf('/') + 1)..];

                foreach (var part in new[] { secret, tail, value[^4..] })
                {
                    Assert.DoesNotContain(said, text => text!.Contains(part, StringComparison.Ordinal));
                }
            }

            Assert.All(window.GetVisualDescendants().OfType<Keypaste.Desktop.Controls.RevealedValue>(), shown => Assert.False(shown.IsRevealed, "a value showed before its eye was pressed"));
            window.Close();
        });

    private readonly ManualClock _clock = new(AppClock.Start);

    private (WindowApprovalChannel Channel, List<Window> Shown) Channel()
    {
        var channel = new WindowApprovalChannel(_clock, ApprovalLimits.Default.Window);
        List<Window> shown = [];
        channel.Shown += (_, window) => shown.Add(window);
        return (channel, shown);
    }
}
