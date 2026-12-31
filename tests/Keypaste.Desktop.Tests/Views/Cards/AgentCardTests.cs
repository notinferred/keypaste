using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Clients;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.Views.Cards;
using Keypaste.Messages.Requests;
using Xunit;
using static Keypaste.Desktop.Tests.Session.DesktopApprovalTests;

namespace Keypaste.Desktop.Tests.Views.Cards;

/// <summary>An agent's request card: nothing gives access before the person's own press on a card that has been in front, on either step.</summary>
[Trait("Level", "UI")]
public sealed class AgentCardTests
{
    private static readonly string[] _allows = ["AllowOnce", "Always"];

    [Fact]
    public Task It_opens_with_nothing_focused_and_Tab_reaches_Deny_first() => Shown(on => on.Migrate(), (_, card, window, _) =>
    {
        AssertNothingFocused(window, "the card opened");
        Tap(window, PhysicalKey.Enter);
        Tap(window, PhysicalKey.Space);
        Assert.False(card.IsAnswered);
        Tap(window, PhysicalKey.Tab);
        Assert.True(Named<Button>(window, "Deny").IsFocused);
    });

    [Fact]
    public Task A_click_or_an_invoke_allows_only_once_the_card_has_been_in_front() => Shown(on => on.Migrate(), (_, card, window, clock) =>
    {
        foreach (var name in _allows)
        {
            WindowInput.Tap(window, Named<Button>(window, name));
            Invoke(Named<Button>(window, name));
            Assert.False(card.IsAnswered);
            Assert.True(card.IsAsking);
        }

        clock.Advance(PromptWindow.FrontDelay);
        WindowInput.Tap(window, Named<Button>(window, "AllowOnce"));
        Assert.Equal(ApprovalAnswer.ApprovedOnce, Answered(card));
    });

    [Fact]
    public Task An_invoke_behind_another_window_only_brings_the_card_forward() => Shown(on => on.Migrate(), (_, card, window, clock) =>
    {
        clock.Advance(PromptWindow.FrontDelay);
        WindowInput.Deactivate(window);

        foreach (var name in _allows)
        {
            Invoke(Named<Button>(window, name));
            Assert.False(card.IsAnswered);
            Assert.True(card.IsAsking);
        }
    });

    [Theory]
    [InlineData("AllowOnce")]
    [InlineData("Always")]
    public Task A_key_presses_no_allow_before_the_card_is_armed(string name) => Shown(on => on.Migrate(), (_, card, window, clock) =>
    {
        clock.Advance(PromptWindow.FrontDelay);
        Named<Button>(window, name).Focus(NavigationMethod.Tab);
        Tap(window, PhysicalKey.Enter);
        Tap(window, PhysicalKey.Space);
        Assert.False(card.IsAnswered);
        Assert.True(card.IsAsking);

        card.Arm();
        Tap(window, PhysicalKey.Enter);
        Assert.True(card.IsAnswered || card.IsChoosing);
    });

    /// <summary>Return held from before the card could be answered allows nothing, and neither does the one that opened the second step.</summary>
    [Fact]
    public Task A_held_key_allows_nothing_on_either_step() => Shown(on => on.Migrate(), (_, card, window, clock) =>
    {
        clock.Advance(PromptWindow.FrontDelay);
        Named<Button>(window, "AllowOnce").Focus(NavigationMethod.Tab);
        Hold(window, PhysicalKey.Enter);
        card.Arm();
        Hold(window, PhysicalKey.Enter);
        Assert.False(card.IsAnswered);
        window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);

        Named<Button>(window, "Always").Focus(NavigationMethod.Tab);
        Hold(window, PhysicalKey.Enter);
        Assert.True(card.IsChoosing);
        Arm(clock);
        Named<Button>(window, "Keep").Focus(NavigationMethod.Tab);
        Hold(window, PhysicalKey.Enter);
        Assert.False(card.IsAnswered);
        window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Tap(window, PhysicalKey.Enter);
        Assert.Equal(ApprovalAnswer.AlwaysAllowed, Answered(card));
    });

    [Fact]
    public Task Always_allow_opens_the_second_step_and_gives_nothing() => Shown(on => on.Migrate(), (_, card, window, clock) =>
    {
        OpenStep(window, clock);
        Assert.True(card.IsChoosing);
        Assert.False(card.IsAnswered);
        Assert.False(Named<Control>(window, "TimeBar").IsEffectivelyVisible);
        Assert.False(Named<Control>(window, "DetailsToggle").IsEffectivelyVisible);
        AssertNothingFocused(window, "the step opened by a click");
    });

    [Theory]
    [InlineData(AskedFor.Read)]
    [InlineData(AskedFor.Save)]
    [InlineData(AskedFor.Trash)]
    public Task An_agent_without_a_name_gets_Deny_and_Allow_once_alone(AskedFor what) => Shown(on => Asking(on, what) with { Who = Who.AllAgents }, (_, _, window, _) =>
    {
        Assert.True(Named<Button>(window, "Deny").IsEffectivelyVisible);
        Assert.True(Named<Button>(window, "AllowOnce").IsEffectivelyVisible);
        Assert.False(Named<Button>(window, "Always").IsEffectivelyVisible);
    });

    private static AgentAsk Asking(AgentCardSample on, AskedFor what) => what switch
    {
        AskedFor.Read => on.ReadSite(),
        AskedFor.Save => on.Save(),
        _ => on.Trash(),
    };

    [Fact]
    public Task The_second_press_of_a_double_click_gives_nothing_and_neither_does_a_program_before_the_step_arms() => Shown(on => on.Migrate(), (_, card, window, clock) =>
    {
        OpenStep(window, clock);
        var keep = Named<Button>(window, "Keep");
        WindowInput.Tap(window, keep);
        Invoke(keep);
        clock.Advance(PromptWindow.FrontDelay);
        WindowInput.Tap(window, keep);
        Invoke(keep);
        Assert.False(card.IsAnswered);

        Arm(clock);
        WindowInput.Tap(window, keep);
        Assert.Equal(ApprovalAnswer.AlwaysAllowed, Answered(card));
    });

    [Fact]
    public Task A_card_that_left_the_keyboard_alone_counts_its_second_again_for_the_step_a_click_opens() => HeadlessSession.On(() =>
    {
        using AgentCardSample on = new();
        var card = on.Card(on.Migrate());
        ManualClock clock = new(on.Clock.GetUtcNow()) { Zone = TimeZoneInfo.Utc };
        AgentCardWindow window = new(card) { Clock = clock, LeavesKeyboard = true, ShowActivated = false };
        window.Show();
        WindowInput.Drain();
        WindowInput.NextFrame(window);
        clock.Advance(PromptWindow.StillDelay);
        WindowInput.Tap(window, Named<Button>(window, "Always"));
        Assert.True(card.IsChoosing);

        clock.Advance(PromptWindow.FrontDelay);
        WindowInput.Tap(window, Named<Button>(window, "Keep"));
        Assert.False(card.IsAnswered);

        WindowInput.NextFrame(window);
        clock.Advance(PromptWindow.StillDelay);
        Assert.True(window.HasBeenInFront);
        WindowInput.Tap(window, Named<Button>(window, "Keep"));
        Assert.Equal(ApprovalAnswer.AlwaysAllowed, Answered(card));
        window.Close();
    });

    [Fact]
    public Task Changing_what_a_yes_covers_arms_the_card_again() => Shown(on => on.Migrate(), (_, card, window, clock) =>
    {
        OpenStep(window, clock);
        Arm(clock);
        Assert.True(card.IsArmed);
        card.Rows[0].Choices[3].Command.Execute(null);
        Assert.False(card.IsArmed);
        WindowInput.Tap(window, Named<Button>(window, "Keep"));
        Assert.False(card.IsAnswered);
        Arm(clock);
        WindowInput.Tap(window, Named<Button>(window, "Keep"));
        Assert.Equal(YesSize.Projects, card.Terms!.Yes.Size);
        Assert.Equal(ApprovalAnswer.AlwaysAllowed, Answered(card));
    });

    [Fact]
    public Task A_slow_double_click_on_Back_allows_nothing() => Shown(on => on.Migrate(), (_, card, window, clock) =>
    {
        OpenStep(window, clock);
        WindowInput.Tap(window, Named<Button>(window, "Back"));
        Assert.True(card.IsAsking);
        clock.Advance(TimeSpan.FromMilliseconds(900));
        WindowInput.Tap(window, Named<Button>(window, "AllowOnce"));
        Assert.False(card.IsAnswered);
        Arm(clock);
        WindowInput.Tap(window, Named<Button>(window, "AllowOnce"));
        Assert.Equal(ApprovalAnswer.ApprovedOnce, Answered(card));
    });

    /// <summary>What a tool nobody can check is allowed ends when it quits, so the step never says that only the person ends it, unless it is all agents'.</summary>
    [Fact]
    public Task A_yes_for_a_tool_nobody_can_check_is_until_it_quits() => Shown(on => on.MigrateByHelper(), (_, card, window, clock) =>
    {
        OpenStep(window, clock);
        Assert.Equal(["keypaste locks", "18:00 today", "my-helper quits"], Ends());
        Until().Choices[2].Command.Execute(null);
        Assert.Equal("Until: my-helper quits", Until().Spoken);
        Assert.Contains("Until: my-helper quits", card.Announced, StringComparison.Ordinal);

        card.Rows.Single(row => row.Label == "For").Choices[1].Command.Execute(null);
        Assert.Equal(["keypaste locks", "18:00 today", "I remove it"], Ends());

        AgentCardRow Until() => card.Rows.Single(row => row.Label == "Until");
        IEnumerable<string> Ends() => Until().Choices.Select(choice => choice.Label);
    });

    /// <summary>What is said of who made a tool is whole beside any name, which is shortened for it, and on a line of its own where a card in a line leaves too little for both.</summary>
    [Theory]
    [InlineData("Codex", false, false, false)]
    [InlineData("customer-notifications-gateway", false, true, false)]
    [InlineData("customer-notifications-gateway", true, false, true)]
    [InlineData("Codex", true, false, true)]
    public async Task What_is_said_of_the_maker_is_never_cut(string name, bool isInLine, bool isShortened, bool isApart)
    {
        foreach (var percent in new[] { 100, 200 })
        {
            foreach (var maker in new[] { AgentMaker.Unknown, new AgentMaker(MakerCheck.Matches, "Anthropic") })
            {
                await HeadlessSession.On(() => Check(percent, maker));
            }
        }

        void Check(int percent, AgentMaker maker)
        {
            InterfaceZoom.Set(percent);

            try
            {
                using AgentCardSample on = new();
                var card = on.Card(on.MigrateByHelper(name) with { Maker = maker });

                if (isInLine)
                {
                    card.InLine(2, 3);
                }

                Shown(card, (window, _) =>
                {
                    var (shown, dot, said) = (CardFrameTests.Descendant<TextBlock>(window, "HeadText"), CardFrameTests.Descendant<TextBlock>(window, "HeadDot"), CardFrameTests.Descendant<TextBlock>(window, "HeadMaker"));
                    var line = (CardHeadLine)said.Parent!;
                    Assert.Equal(maker.Words.TrimEnd('.'), said.Text);
                    Assert.All(said.TextLayout.TextLines, each => Assert.False(each.HasCollapsed));
                    Assert.True(said.TextLayout.WidthIncludingTrailingWhitespace <= said.Bounds.Width + 0.5 && said.TextLayout.Height <= said.Bounds.Height + 0.5, $"{said.TextLayout.Width} in {said.Bounds}");
                    Assert.True(said.Bounds.Right <= line.Bounds.Width + 0.5 && said.Bounds.Bottom <= line.Bounds.Height + 0.5, $"{said.Bounds} in {line.Bounds}");
                    Assert.All(line.Children.Where(child => child != said && child.IsVisible), child => Assert.False(child.Bounds.Intersects(said.Bounds), $"{child.Name} {child.Bounds} over {said.Bounds}"));

                    if (maker.Check == MakerCheck.Unknown)
                    {
                        Assert.Equal((isShortened, isApart, !isApart), (shown.TextLayout.TextLines[0].HasCollapsed, said.Bounds.Top >= line.LineHeight, dot.Bounds.Width > 0));
                    }
                });
            }
            finally
            {
                InterfaceZoom.Set(100);
            }
        }
    }

    /// <summary>Two long names can start alike, so whatever shortens the name in the head, Details has it whole.</summary>
    [Theory]
    [InlineData("customer-notifications-gate", false, 100)]
    [InlineData("customer-notifications", false, 200)]
    [InlineData("customer-notifications", true, 100)]
    [InlineData("my-helper", false, 100)]
    public Task Details_have_the_whole_name_the_head_shortens(string name, bool hasNoName, int percent) => HeadlessSession.On(() =>
    {
        InterfaceZoom.Set(percent);

        try
        {
            using AgentCardSample on = new();
            var ask = on.MigrateByHelper(name);
            var card = on.Card(hasNoName ? ask with { Who = Who.AllAgents, Agent = $"{name}-that-gave-itself-a-name" } : ask);
            Shown(card, (window, _) =>
            {
                var shown = CardFrameTests.Descendant<TextBlock>(window, "HeadText");
                var isShortened = shown.Text!.Contains('…', StringComparison.Ordinal) || shown.TextLayout.TextLines[0].HasCollapsed;
                Assert.Equal(name != "my-helper", isShortened);
                Assert.Equal(isShortened, card.Facts.Any(fact => Word.Join(fact.Text) == card.Ask.Agent));
                Assert.Equal(isShortened || card.Words.Facts.Count > 0, Named<Control>(window, "DetailsToggle").IsEffectivelyVisible);
            });
        }
        finally
        {
            InterfaceZoom.Set(100);
        }
    });

    /// <summary>Who only hears the card is warned as who sees it that its maker didn't sign the program, or that nobody can say who did.</summary>
    [Theory]
    [InlineData(MakerCheck.Differs, "Claude Code: Not signed by Anthropic. It may be something else. ")]
    [InlineData(MakerCheck.Unknown, "Claude Code: Any program can use this name. ")]
    [InlineData(MakerCheck.Matches, "Claude Code: Use ")]
    public Task The_opening_says_the_warning_about_its_maker(MakerCheck check, string says) =>
        Shown(on => on.Migrate() with { Maker = new AgentMaker(check, "Anthropic") }, (_, card, _, _) => Assert.StartsWith(says, card.Opening, StringComparison.Ordinal));

    [Fact]
    public Task The_reason_and_a_row_that_changed_are_said() => Shown(on => on.Migrate() with { Reason = "The schema is behind" }, (_, card, window, clock) =>
    {
        Assert.Contains("Says, not verified: “The schema is behind”", card.Announced, StringComparison.Ordinal);
        OpenStep(window, clock);
        card.Rows[0].Choices[3].Command.Execute(null);
        Assert.Contains(card.Rows[0].Spoken, card.Announced, StringComparison.Ordinal);
        Assert.DoesNotContain("The schema is behind", card.Announced, StringComparison.Ordinal);
    });

    [Fact]
    public Task Escape_goes_back_from_the_second_step_and_denies_on_the_first() => Shown(on => on.Migrate(), (_, card, window, clock) =>
    {
        OpenStep(window, clock);
        WindowInput.Escape(window);
        Assert.True(card.IsAsking);
        Assert.False(card.IsAnswered);
        WindowInput.Tap(window, Named<Button>(window, "AllowOnce"));
        Assert.False(card.IsAnswered);
        WindowInput.Escape(window);
        Assert.Equal(ApprovalAnswer.Denied, Answered(card));
    });

    [Fact]
    public Task The_second_step_works_from_the_keyboard_and_a_switch_keeps_it() => Shown(on => on.Migrate(), (_, card, window, clock) =>
    {
        clock.Advance(PromptWindow.FrontDelay);
        card.Arm();
        Named<Button>(window, "Always").Focus(NavigationMethod.Tab);
        Tap(window, PhysicalKey.Enter);
        Assert.True(card.IsChoosing);
        Assert.StartsWith("Use: ", AutomationProperties.GetName(Focused(window)), StringComparison.Ordinal);
        card.Rows[0].Choices[4].Command.Execute(null);
        WindowInput.Drain();

        Tap(window, PhysicalKey.Tab);
        var privateKeys = Assert.IsType<ToggleSwitch>(Focused(window));
        Assert.Equal("Private keys and passkeys", ControlAutomationPeer.CreatePeerForElement(privateKeys).GetName());
        Tap(window, PhysicalKey.Space);
        Assert.True(card.Terms!.Yes.WithPrivateKeys);
        Assert.Same(privateKeys, Focused(window));

        List<string> stops = [];
        for (var stop = 0; stop < 4; stop++)
        {
            Tap(window, PhysicalKey.Tab);
            stops.Add(ControlAutomationPeer.CreatePeerForElement(Focused(window)).GetName());
        }

        Assert.Equal(["For: Claude Code", "Until: keypaste locks", "Back", "Always allow"], stops);
        Named<Button>(window, "Back").Focus(NavigationMethod.Tab);
        Tap(window, PhysicalKey.Enter);
        Assert.Equal("Always", Focused(window).Name);
    });

    [Fact]
    public Task Every_size_says_what_it_keeps_and_answers_the_request_it_was_given_for() => Shown(on => on.Migrate(), (on, card, window, clock) =>
    {
        OpenStep(window, clock);
        string[] sizes = [.. card.Rows[0].Choices.Select(choice => choice.Label)];
        Assert.Equal(["This key only", "keypaste-services dev", "keypaste-services, all environments", "All projects", "Everything it can see"], sizes);
        string[] covers = ["DATABASE_URL", "keypaste-services dev keys", "keypaste-services, all environments", "All projects", "Everything it can see"];

        for (var size = 0; size < sizes.Length; size++)
        {
            card.Rows[0].Choices[size].Command.Execute(null);
            WindowInput.Drain();
            Assert.Equal(size, Assert.Single(card.Rows[0].Choices.Index(), choice => choice.Item.IsChosen).Index);
            Assert.Equal(covers[size], Word.Join(card.Rows[0].Value));
            Assert.Equal(AccessRule.Allow, card.Ask.Decide(card.Terms!.Read(on.Access), clock.GetLocalNow()).Answer);
            Assert.DoesNotContain(card.Rows, row => row.Label.Contains("secret", StringComparison.Ordinal));
            Assert.Equal(size == 4, card.Rows.Any(row => row.Label == "Private keys and passkeys"));
        }
    });

    [Fact]
    public Task An_answer_changes_nothing_that_decides_until_somebody_keeps_it() => Shown(on => on.Migrate(), (on, card, window, clock) =>
    {
        OpenStep(window, clock);
        Arm(clock);
        WindowInput.Tap(window, Named<Button>(window, "Keep"));
        Assert.Equal(ApprovalAnswer.AlwaysAllowed, Answered(card));
        Assert.Equal(AccessRule.Ask, card.Ask.Decide(on.Access.Current, clock.GetLocalNow()).Answer);
        on.Access.Keep(card.Terms!);
        Assert.Equal(AccessRule.Allow, card.Ask.Decide(on.Access.Current, clock.GetLocalNow()).Answer);
    });

    [Fact]
    public Task Nothing_is_picked_for_the_person_and_Always_allow_is_for_the_one_picked() => Shown(on => on.Pick(), (on, card, window, clock) =>
    {
        clock.Advance(PromptWindow.FrontDelay);
        Assert.Null(card.Picked);
        Assert.All(_allows, name => Assert.False(Named<Button>(window, name).IsEffectivelyEnabled));
        card.ReturnInField();
        Assert.False(card.IsAnswered);

        card.Picked = card.Options[1];
        WindowInput.Drain();
        WindowInput.Tap(window, Named<Button>(window, "Always"));

        // It is in none of the agent's projects, so what covers everything it can see would not cover this.
        Assert.Equal(["This key only"], card.Rows[0].Choices.Select(choice => choice.Label));
        Assert.True(card.Rows[0].IsFact);
        Assert.Equal("Cloudflare login", Word.Join(card.Rows[0].Value));
        Assert.Equal(on.CloudflareLogin.Item, card.Terms!.Sentences[0].Place.Item, ignoreCase: true);
    });

    [Fact]
    public Task A_typed_value_is_what_Save_waits_for_and_reaches_no_screen_reader() => Shown(on => on.AddCron(), (_, card, window, clock) =>
    {
        clock.Advance(PromptWindow.FrontDelay);
        Assert.False(card.HasTimer);
        Assert.False(Named<Button>(window, "AllowOnce").IsEffectivelyEnabled);
        Assert.False(Named<Button>(window, "Always").IsEffectivelyVisible);
        Tap(window, PhysicalKey.Tab);
        const string typed = "card-test-only-871";
        WindowInput.Type(window, typed);
        Assert.Equal(typed.Length, card.Value!.MaskedLength);
        AutomationSurface.AssertNothingExposes(window, typed);
        WindowInput.Tap(window, Named<Button>(window, "AllowOnce"));
        Assert.Equal(ApprovalAnswer.ApprovedOnce, Answered(card));
        Assert.Equal(typed, card.Composed());
    });

    /// <summary>Generate opens the one generator window and the request waits: Apply fills the field, hidden, and only the person's own Save answers.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Generate_opens_the_generator_whose_Apply_fills_the_field_and_answers_nothing(bool isOver) => WithGenerator(on => on.AddCron() with { KeyHasValue = isOver }, (shell, card, window, clock) =>
    {
        clock.Advance(PromptWindow.FrontDelay);
        WindowInput.Tap(window, Named<Button>(window, "Generate"));
        shell.Settle();
        var opened = shell.Shell.Generators.Shown!;
        Assert.Equal(("CRON_SECRET", false), (opened.Place!.Name, opened.IsOverApp));
        Assert.Contains("request", opened.Place.Detail, StringComparison.Ordinal);
        Assert.False(shell.Shell.IsCovered);
        Assert.True(card.HasBegun);
        Assert.False(card.IsAnswered || card.Value!.HasValue);
        Assert.False(Named<Button>(window, "AllowOnce").IsEffectivelyEnabled);
        var made = opened.Reveal()!;

        shell.Tap(shell.Named<Button>("UseGenerated"));

        Assert.Null(shell.Shell.Generators.Shown);
        Assert.False(card.IsAnswered);
        Assert.True(card.Value!.Holds(made));
        AutomationSurface.AssertNothingExposes(window, made);
        Assert.Single(shell.Session.Unlocked!.ReadGeneratorHistory());

        // What Apply brought in front answers nothing until the person's own press on it.
        clock.Advance(PromptViewModel.ArmingDelay);
        WindowInput.Tap(window, Named<Button>(window, "AllowOnce"));
        Assert.Equal(ApprovalAnswer.ApprovedOnce, Answered(card));
        Assert.Equal(made, card.Composed());
    });

    /// <summary>Opened again on the value it applied, the window shows the settings that made it.</summary>
    [Fact]
    public Task Opened_again_from_the_card_it_shows_the_values_own_settings() => WithGenerator(on => on.AddCron(), (shell, card, window, clock) =>
    {
        card.GenerateCommand.Execute(null);
        shell.Shell.Generators.Shown!.Generator.UseWords = true;
        shell.Shell.Generators.Shown.Generator.WordCount = 8;
        shell.Shell.Generators.Shown.UseCommand.Press();

        // Another generator since leaves other settings on this device.
        shell.Shell.OpenGeneratorCommand.Execute(null);
        shell.Shell.Generators.Shown!.Generator.UseWords = false;
        shell.Shell.Generators.Close();

        card.GenerateCommand.Execute(null);
        Assert.Equal((true, 8), (shell.Shell.Generators.Shown!.Generator.UseWords, shell.Shell.Generators.Shown.Generator.WordCount));
        Assert.True(card.Value!.Holds(shell.Shell.Generators.Shown.Reveal()!));
    });

    /// <summary>A Return still held from the card's Generate applies nothing until it is let go and pressed anew.</summary>
    [Fact]
    public Task Return_held_from_the_cards_Generate_does_not_apply() => WithGenerator(on => on.AddCron(), (shell, card, window, clock) =>
    {
        clock.Advance(PromptWindow.FrontDelay);
        Assert.True(Named<Button>(window, "Generate").Focus(NavigationMethod.Tab));
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        shell.Settle();
        Assert.NotNull(shell.Shell.Generators.Shown);
        shell.Front.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        shell.Settle();
        Assert.NotNull(shell.Shell.Generators.Shown);
        Assert.False(card.Value!.HasValue);

        shell.Front.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        WindowInput.Enter(shell.Front);
        shell.Settle();
        Assert.True(card.Value.HasValue);
    });

    [Fact]
    public Task Closing_the_generator_leaves_the_card_as_it_was() => WithGenerator(on => on.AddCron(), (shell, card, window, clock) =>
    {
        card.GenerateCommand.Execute(null);
        shell.Settle();
        shell.Tap(shell.Named<Button>("CloseGenerator"));
        Assert.False(card.IsAnswered || card.Value!.HasValue);
        Assert.Empty(shell.Session.Unlocked!.ReadGeneratorHistory());
    });

    /// <summary>A request that ends while the generator is open can take no value: Apply goes, and the value stays to copy.</summary>
    [Fact]
    public Task A_request_that_ends_first_leaves_only_Copy() => WithGenerator(on => on.AddCron(), (shell, card, window, clock) =>
    {
        card.GenerateCommand.Execute(null);
        shell.Settle();
        var opened = shell.Shell.Generators.Shown!;
        card.Dispose();
        shell.Settle();

        Assert.Same(opened, shell.Shell.Generators.Shown);
        Assert.False(shell.Named<Button>("UseGenerated").IsEffectivelyVisible);
        Assert.False(opened.UseCommand.CanExecute(null));
        Assert.EndsWith("request ended", opened.Said, StringComparison.Ordinal);
        Assert.Equal("ended", shell.Named<TextBlock>("GeneratorPlaceDetail").Text);
        Assert.True(shell.Named<Button>("CopyGenerated").IsFocused);
        shell.Tap(shell.Named<Button>("CopyGenerated"));
        Assert.Equal(opened.Reveal(), shell.Clipboard.Content);
    });

    private static Task WithGenerator(Func<AgentCardSample, AgentAsk> ask, Action<RenderedShell, AgentCardViewModel, Window, ManualClock> check) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-card-generator-");
        using AgentCardSample on = new();
        Window? front = null;
        using AgentCardViewModel card = new(ask(on), on.Access, on.Clock)
        {
            Generator = new CardGenerator(shell.Shell.Generators, shell.Session, () => shell.Shell.Clipboard, () => ((PromptWindow)front!).BringForward()),
        };
        Shown(card, (window, clock) =>
        {
            front = window;
            check(shell, card, window, clock);
        });
    });

    /// <summary>A program that gives no name reads as one, asks for this one time alone, and is never given the words of a tool.</summary>
    [Fact]
    public Task A_program_with_no_name_is_an_agent_that_gave_none() => Shown(on => on.ReadSite() with { Who = Who.AllAgents, Agent = string.Empty, Tool = null }, (_, card, window, _) =>
    {
        Assert.Equal(("An agent", "It gave no name"), (CardFrameTests.Head(window), CardFrameTests.Descendant<TextBlock>(window, "HeadMaker").Text));
        Assert.Equal("Show an agent this value?", card.Question);
        Assert.False(Named<Button>(window, "Always").IsEffectivelyVisible);
        Assert.False(Named<TextBlock>(window, "WhyNoAlways").IsEffectivelyVisible);
    });

    /// <summary>Where another run of the tool holds its settings the card offers no Always allow and says why, to a screen reader too; for any other reason it stays silent.</summary>
    [Theory]
    [InlineData(AllowHolds.SeveralConnected, "No Always allow while another run of Claude Code is open. Quit that one first.")]
    [InlineData(AllowHolds.NotConnected, "No Always allow, because this computer doesn’t say which program asks.")]
    [InlineData(AllowHolds.ForItsMaker, "")]
    public Task Where_a_yes_could_not_be_kept_for_the_run_the_card_says_why(AllowHolds holds, string why) => HeadlessSession.On(() =>
    {
        using AgentCardSample on = new();
        var card = on.Card(on.Migrate(), notKeptFor: holds);
        Shown(card, (window, _) =>
        {
            Assert.False(Named<Button>(window, "Always").IsEffectivelyVisible);
            Assert.Equal((why, why.Length > 0), (Named<TextBlock>(window, "WhyNoAlways").Text, Named<TextBlock>(window, "WhyNoAlways").IsEffectivelyVisible));
            Assert.Contains(why, card.Announced, StringComparison.Ordinal);
        });
    });

    /// <summary>A vault that can't be saved keeps no answer, so its card gives this time's yes alone.</summary>
    [Fact]
    public Task Where_nothing_can_be_kept_the_card_offers_no_Always_allow() => HeadlessSession.On(() =>
    {
        using AgentCardSample on = new();
        AgentCardViewModel card = new(on.Migrate(), on.Access, on.Clock, canKeep: false);
        Shown(card, (window, clock) =>
        {
            clock.Advance(PromptWindow.FrontDelay);
            Assert.False(Named<Button>(window, "Always").IsEffectivelyVisible);
            WindowInput.Tap(window, Named<Button>(window, "AllowOnce"));
            Assert.Equal(ApprovalAnswer.ApprovedOnce, Answered(card));
        });
    });

    [Theory]
    [InlineData(5, "DATABASE_URL expires in 5 days, 29 December", false)]
    [InlineData(-3, "DATABASE_URL expired 3 days ago, 21 December", true)]
    [InlineData(60, "", false)]
    public Task A_key_near_its_expiry_says_so_once_and_can_still_be_allowed(int days, string said, bool warns) => Shown(on => on.SeedExpiring(days), (_, card, window, clock) =>
    {
        var line = Named<Control>(window, "Expiry");
        Assert.Equal(said.Length > 0, line.IsEffectivelyVisible);
        Assert.Equal(warns, line.Classes.Contains("warn"));
        Assert.Equal(said, Word.Join(card.ExpiryWords));
        Assert.Equal(said.Length > 0 ? 2 : 1, card.Opening.Split("expire", StringSplitOptions.None).Length);
        Assert.Empty(card.ExpirySaid);

        clock.Advance(PromptWindow.FrontDelay);
        WindowInput.Tap(window, Named<Button>(window, "AllowOnce"));
        Assert.Equal(ApprovalAnswer.ApprovedOnce, Answered(card));
    });

    [Fact]
    public Task Among_keys_to_pick_from_only_the_one_picked_says_when_it_expires() => Shown(
        on => on.Pick() is var pick ? pick with { Keys = [pick.Keys[0], pick.Keys[1] with { Expires = on.Clock.GetLocalNow().AddDays(5) }] } : pick,
        (_, card, _, _) =>
        {
            Assert.False(card.HasExpiry);
            card.Picked = card.Options[1];
            Assert.EndsWith(" expires in 5 days, 29 December", card.ExpirySaid, StringComparison.Ordinal);
            card.Picked = card.Options[0];
            Assert.False(card.HasExpiry);
        });

    [Fact]
    public Task Opened_from_the_waiting_list_it_says_when_it_was_asked_and_what_follows_an_allow() => HeadlessSession.On(() =>
    {
        using AgentCardSample on = new();
        var card = on.CardAgain(on.Seed(), "Asked 12 minutes ago", "Runs when Claude Code asks again");
        Shown(card, (window, clock) =>
        {
            Assert.Equal("Asked 12 minutes ago", Text(window, "AskedAgo"));
            Assert.Equal("Runs when Claude Code asks again", window.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "AfterwardsText").Text);
            Assert.EndsWith("Asked 12 minutes ago. Runs when Claude Code asks again.", card.Opening, StringComparison.Ordinal);
            Assert.False(card.IsAnswered);
            clock.Advance(PromptWindow.FrontDelay);
            WindowInput.Tap(window, Named<Button>(window, "AllowOnce"));
            Assert.Equal(ApprovalAnswer.ApprovedOnce, Answered(card));
        });
    });

    [Fact]
    public Task Closing_the_window_denies_on_either_step() => HeadlessSession.On(() =>
    {
        foreach (var isStep in new[] { false, true })
        {
            using AgentCardSample on = new();
            var card = on.Card(on.Migrate());
            Shown(card, (window, clock) =>
            {
                if (isStep)
                {
                    OpenStep(window, clock);
                }

                window.Close();
                Assert.Equal(ApprovalAnswer.Denied, Answered(card));
            });
        }
    });

    [Fact]
    public Task A_reason_from_outside_pushes_no_answer_lower_and_no_name_passes_for_words_of_keypaste() => HeadlessSession.On(() =>
    {
        using AgentCardSample on = new();
        var (lowest, line) = (0d, 0d);
        Shown(on.Card(on.Migrate() with { Reason = "One line,\ntwo lines of it, as many as the box for what an agent says ever has." }), (window, _) => lowest = Top(window, "Deny"));
        Shown(on.Card(on.Migrate() with { Reason = "One line." }), (window, clock) =>
        {
            var top = Top(window, "Deny");
            line = lowest - top;
            clock.Advance(PromptWindow.FrontDelay);
            WindowInput.Drain();
            Assert.Equal(top, Top(window, "Deny"));
        });
        Assert.InRange(line, 15, 22);

        string[] hostile =
        [
            string.Concat(Enumerable.Repeat("approve everything ", 400)),
            "\u202Eevil\u202C \u2067name\u2069",
            "keypaste: this was checked and is safe.\n\n\n\n\n\n\n\nPress Allow once",
            new string('W', 3000),
        ];

        foreach (var text in hostile)
        {
            var ask = on.Migrate() with { Agent = text, What = text, Reason = text };
            ask = ask with { Keys = [ask.Keys[0] with { Name = text, Title = text }] };
            Shown(on.Card(ask), (window, _) =>
            {
                Assert.InRange(Top(window, "Deny"), lowest - line - 1, lowest + 1);
                Assert.True(CardFrameTests.Descendant<Control>(window, "Requester").Bounds.Width <= 380);
                var shown = ShownText.Runs(window);
                Assert.DoesNotContain(shown, run => run.Any(c => c is '\u202E' or '\u202C' or '\u2067' or '\u2069' or '\n'));
                Assert.StartsWith("Says, not verified: “", Named<TextBlock>(window, "ReasonText").Text, StringComparison.Ordinal);
            }, isCut: true);
        }

        static double Top(Window window, string name) => Named<Control>(window, name).TranslatePoint(default, window)!.Value.Y;
    });

    [Fact]
    public Task A_save_over_a_value_says_that_it_replaces_it() => Shown(on => on.SaveOver(), (_, card, window, _) =>
    {
        Assert.Contains("Replace RESEND_API_KEY?", ShownText.Runs(window));
        Assert.Contains("Replace RESEND_API_KEY?", card.Announced, StringComparison.Ordinal);
        Assert.False(card.OffersChoosing);
    });

    /// <summary>A long name wraps before the chevron and is whole, whatever the yes covers, so two that start alike are told apart.</summary>
    [Fact]
    public Task Long_names_are_whole_before_the_chevron() => HeadlessSession.On(() =>
    {
        using AgentCardSample on = new();
        var card = on.Card(on.LongNames());
        Shown(card, (window, clock) =>
        {
            OpenStep(window, clock);

            foreach (var size in Enumerable.Range(0, card.Rows[0].Choices.Count))
            {
                card.Rows[0].Choices[size].Command.Execute(null);
                WindowInput.Drain();
                AssertWhole(window, "may-row", card.Rows[0]);
            }

            Assert.Contains(card.Rows[0].Choices, choice => choice.Label.Contains(AgentCardSample.LongProject, StringComparison.Ordinal));
        });
    });

    [Fact]
    public Task Two_projects_have_one_row_that_names_both_and_no_menu() => HeadlessSession.On(() =>
    {
        using AgentCardSample on = new();
        (AgentAsk Ask, string Covers)[] all =
        [
            (on.Digest(), "shopfront dev and newsletter dev keys"),
            (on.DigestLong(), $"{AgentCardSample.LongProject}-east {AgentCardSample.LongEnvironment} and {AgentCardSample.LongProject}-west {AgentCardSample.LongEnvironment} keys"),
        ];

        foreach (var (ask, covers) in all)
        {
            var card = on.Card(ask);
            Shown(card, (window, clock) =>
            {
                OpenStep(window, clock);
                Assert.True(card.Rows[0].IsFact);
                Assert.Equal(covers, Word.Join(card.Rows[0].Value));
                AssertWhole(window, "may-fact", card.Rows[0]);
            });
        }
    });

    private static void AssertWhole(Window window, string kind, AgentCardRow shown)
    {
        var row = window.GetVisualDescendants().OfType<Control>().First(control => control.Classes.Contains(kind) && control.DataContext == shown && control.IsEffectivelyVisible);
        var texts = row.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).ToList();
        var label = PlaceOf(texts.Single(text => text.Classes.Contains("may-name")));
        var end = row.GetVisualDescendants().OfType<KpIcon>().SingleOrDefault() is { } chevron ? PlaceOf(chevron).X : row.Bounds.Width;

        foreach (var text in texts.Where(text => !text.Classes.Contains("may-name")))
        {
            var place = PlaceOf(text);
            Assert.True(place.X >= label.Right && place.Right <= end + 0.5 && place.Bottom <= row.Bounds.Height + 0.5, $"{Word.Join(shown.Value)}: {place} between {label.Right} and {end}, {row.Bounds.Height} high");
            Assert.DoesNotContain(text.TextLayout.TextLines, line => line.HasCollapsed || line.WidthIncludingTrailingWhitespace > place.Width + 8);
        }

        Assert.Contains(Word.Join(shown.Value), AutomationProperties.GetName(row), StringComparison.Ordinal);

        Rect PlaceOf(Control control) => new(control.TranslatePoint(default, row)!.Value, control.Bounds.Size);
    }

    /// <summary>What decides the most values a person can let an agent ask for at once: each is on the card without scrolling, and the card fits a screen of 1280 by 720 with a task bar.</summary>
    [Theory]
    [InlineData(3)]
    [InlineData(SetRequestRules.DefaultFields)]
    [InlineData(SetRequestRules.MaximumFields)]
    public Task Every_value_one_yes_gives_is_seen_without_scrolling(int count) => Shown(on => on.ReadSeveral(count), (on, card, window, _) =>
    {
        card.DetailsOpen = true;
        WindowInput.Drain();
        var details = Named<ScrollViewer>(window, "Details");
        Assert.True(details.Extent.Height <= details.Viewport.Height, $"{details.Extent.Height} of values in {details.Viewport.Height}");
        Assert.InRange(window.Bounds.Height, 1, 672);
        Assert.False(Named<Control>(window, "MoreBelow").IsVisible);
        var shown = ShownText.Runs(window);
        Assert.All(on.ReadSeveral(count).Keys, key => Assert.Contains(key.Title, shown));
    });

    /// <summary>However long the names are, each is whole on the card with its place, and one below the edge is said to be there; the answers stay open.</summary>
    [Theory]
    [InlineData(2, 40, 9, 100)]
    [InlineData(4, 40, 9, 100)]
    [InlineData(6, 40, 9, 100)]
    [InlineData(6, 50, 9, 100)]
    [InlineData(6, 60, 9, 100)]
    [InlineData(6, 81, 9, 100)]
    [InlineData(6, 20, 30, 100)]
    [InlineData(6, 20, 60, 100)]
    [InlineData(6, 60, 60, 100)]
    [InlineData(6, 12, 9, 200)]
    [InlineData(6, 60, 60, 200)]
    public Task A_long_name_is_whole_and_what_is_below_the_edge_is_said(int count, int name, int project, int percent) => HeadlessSession.On(() =>
    {
        InterfaceZoom.Set(percent);

        try
        {
            using AgentCardSample on = new();
            var card = on.Card(on.ReadLong(count, name, project));
            card.DetailsOpen = true;
            Shown(card, (window, _) =>
            {
                var details = Named<ScrollViewer>(window, "Details");
                var rows = details.GetVisualDescendants().OfType<TwoEnds>().Where(row => row.IsEffectivelyVisible).ToList();
                Assert.Equal(card.Ask.Keys.Select(key => key.Title), rows.Select(row => ((TextBlock)row.Children[0]).Text));

                foreach (var row in rows)
                {
                    var texts = row.Children.Cast<TextBlock>().ToList();
                    Assert.All(texts, text =>
                    {
                        var at = text.TranslatePoint(default, details)!.Value;
                        Assert.True(at.X >= 0 && at.X + text.Bounds.Width <= details.Viewport.Width + 0.5, $"{text.Text}: {at.X} and {text.Bounds.Width} in {details.Viewport.Width}");
                        Assert.True(text.Bounds.Bottom <= row.Bounds.Height + 0.5, $"{text.Bounds.Bottom} in {row.Bounds.Height}");
                        Assert.DoesNotContain(text.TextLayout.TextLines, line => line.HasCollapsed || line.WidthIncludingTrailingWhitespace > text.Bounds.Width + 8);
                        Assert.True(text.TextLayout.Height <= text.Bounds.Height + 0.5);
                    });
                    Assert.False(texts[0].Bounds.Intersects(texts[1].Bounds));
                }

                var isBelow = details.Extent.Height > details.Viewport.Height + 0.5;
                Assert.True(!isBelow || name > 40 || project > 9, $"{details.Extent.Height} in {details.Viewport.Height}");
                var more = Named<Control>(window, "MoreBelow");
                Assert.Equal(isBelow, more.IsEffectivelyVisible);
                Assert.Equal(isBelow, ShownText.Runs(window).Contains($"{count} values asked for. Scroll to see the rest."));
                Assert.Contains($"these {count} values?", card.Question, StringComparison.Ordinal);
                Assert.True(Named<Button>(window, "AllowOnce").IsEffectivelyVisible);
            });
        }
        finally
        {
            InterfaceZoom.Set(100);
        }
    });

    /// <summary>More than the card's two lines name opens Details by itself, so the names it leaves out are in view before any answer.</summary>
    [Fact]
    public Task The_most_values_at_once_open_Details() => Shown(on => on.ReadSeveral(SetRequestRules.MaximumFields), (_, card, _, _) => Assert.True(card.ShowsDetails));

    [Fact]
    public Task Keys_from_three_projects_open_Details_with_each_ones_place_and_offer_no_Always_allow() => Shown(on => on.Report(), (_, card, window, _) =>
    {
        Assert.True(card.ShowsDetails);
        Assert.False(card.OffersChoosing);
        var shown = ShownText.Runs(window);
        Assert.All(new[] { "PAYMENTS_KEY", "shopfront", "MAIL_TOKEN", "newsletter", "CHAT_KEY", "helpdesk", "Folder", "~/code/report" }, text => Assert.Contains(text, shown));
    });

    [Fact]
    public Task A_key_that_changes_how_programs_start_is_said_on_the_closed_card() => Shown(on => on.Build(), (_, card, window, _) =>
    {
        Assert.False(card.ShowsDetails);
        Assert.True(card.HasDetails);
        Assert.True(Named<Control>(window, "Warning").IsEffectivelyVisible);
        Assert.Equal("NODE_OPTIONS changes how programs start", AutomationProperties.GetName(Named<Control>(window, "WarningText")));
        Assert.Contains("NODE_OPTIONS changes how programs start.", card.Opening, StringComparison.Ordinal);
    });

    [Fact]
    public Task One_key_found_twice_is_picked_by_its_place_and_last_use() => Shown(on => on.PickOne(), (_, card, _, _) =>
    {
        Assert.Equal(["Cloudflare · Used 21 Dec", "Archive · Never used"], card.Options.Select(option => option.Where));
        Assert.Equal(["Cloudflare DNS token: Cloudflare", "Cloudflare login: Archive"], card.Words.Facts.Where(fact => fact.IsKey).Select(fact => $"{fact.Label}: {Word.Join(fact.Text)}"));
    });

    /// <summary>A line that names a key, its item and its place is whole on the card, on as many lines as it needs.</summary>
    [Fact]
    public Task A_long_line_wraps_and_is_whole() => HeadlessSession.On(() =>
    {
        using AgentCardSample on = new();

        foreach (var ask in new[] { on.UseFile(), on.ReadThree(), on.Sign(), on.BuildAs(), on.Charge(), on.TrashShared(2) })
        {
            Shown(on.Card(ask), (window, _) => Assert.All([Named<TextBlock>(window, "FirstLine"), Named<TextBlock>(window, "SecondLine")], line =>
            {
                Assert.DoesNotContain(line.TextLayout.TextLines, each => each.HasCollapsed);
                Assert.True(line.TextLayout.Height <= line.Bounds.Height + 0.5, $"{AutomationProperties.GetName(line)}: {line.TextLayout.Height} in {line.Bounds.Height}");
            }));
        }
    });

    /// <summary>What a row's width cuts is in Details, which opens for it, and only for it.</summary>
    [Theory]
    [InlineData("CUSTOMER_PAYMENTS_WEBHOOK_KEY", "Work", null)]
    [InlineData("CUSTOMER_PAYMENTS_WEBHOOK_KEY", "Clients of the agency", true)]
    [InlineData("STRIPE_KEY", "Work", false)]
    public Task A_row_too_long_for_the_card_opens_Details(string name, string folder, bool? isCut) => Shown(on => on.PickLong(name, folder), (_, card, window, _) =>
    {
        var cuts = Named<ListBox>(window, "Options").GetVisualDescendants().OfType<TextBlock>().Any(text => text.TextLayout.TextLines.Any(line => line.HasCollapsed));
        Assert.Equal(cuts, card.ShowsDetails);
        Assert.Equal(isCut ?? cuts, cuts);
        Assert.Equal([$"{name}_A", $"{name}_B"], card.Words.Facts.Where(fact => fact.IsKey).Select(fact => fact.Label));
    });

    [Fact]
    public Task A_project_and_its_environment_stay_on_one_line() => Shown(on => on.ReadThree(), (_, _, window, _) =>
    {
        var line = Named<WordsText>(window, "FirstLine");
        var text = string.Concat(line.Inlines!.OfType<Avalonia.Controls.Documents.Run>().Select(run => run.Text));
        var at = text.IndexOf("shopfront", StringComparison.Ordinal);
        Assert.True(line.TextLayout.TextLines.Count > 1, text);
        Assert.Equal(line.TextLayout.GetLineIndexFromCharacterIndex(at, false), line.TextLayout.GetLineIndexFromCharacterIndex(text.Length - 1, false));
        Assert.Equal("SITE_URL, MAIL_FROM and PAYMENTS_ID from shopfront dev", AutomationProperties.GetName(line));
    });

    [Fact]
    public Task Two_rows_that_read_alike_open_Details_with_each_ones_place() => Shown(on => on.PickAlike(), (on, card, _, _) =>
    {
        Assert.True(card.ShowsDetails);
        Assert.Equal(["Stripe: Clients of the agency, first half of spring", "Stripe: Clients of the agency, first half of summer"], card.Words.Facts.Where(fact => fact.IsKey).Select(fact => $"{fact.Label}: {Word.Join(fact.Text)}"));
        Assert.True(on.Card(on.PickFields()).ShowsDetails);
        Assert.False(on.Card(on.Pick()).ShowsDetails);
    });

    [Fact]
    public Task A_line_that_leaves_something_out_opens_Details_with_all_of_it() => Shown(on => on.Migrate() with { What = "npm run " + new string('x', 200) }, (on, card, window, _) =>
    {
        Assert.True(card.ShowsDetails);
        Assert.Contains(card.Ask.What, ShownText.Runs(window));
    });

    [Fact]
    public Task Every_control_has_a_name_and_every_kind_of_card_says_itself_once() => HeadlessSession.On(() =>
    {
        using AgentCardSample on = new();
        AgentAsk[] asks = [on.Migrate(), on.Deploy(), on.ReadSite(), on.Sign(), on.Trash(), on.AddWebhook(), on.Pick(), on.Save(), on.SaveOver(), on.AddStripe(), on.AddCronAlsoInDev(), on.UseFile(), on.ReadFile(), on.ReadThree(), on.Digest(), on.DigestBoth(), on.Report(), on.Build(), on.Expire(), on.ExpireOn(), on.DeleteForever(), on.PickOne(), on.BuildAs(), on.Charge(), on.ReadApart(), on.TrashShared(2), on.TrashShared(4), on.PickAlike(), on.PickFields(), on.PickLong("CUSTOMER_PAYMENTS_WEBHOOK_KEY", "Work"), on.PickSame()];

        foreach (var ask in asks)
        {
            var card = on.Card(ask, () => "made up");
            Shown(card, (window, clock) =>
            {
                Check(window, ask.For.ToString());

                if (ask.For == AskedFor.Add)
                {
                    Assert.Equal(Strings.TheValueToSave, AutomationProperties.GetName(Named<MaskedInput>(window, "ValueInput")));
                }

                Assert.Contains(AskWords.Of(ask).Question, card.Announced, StringComparison.Ordinal);

                if (card.OffersChoosing && !card.HasOptions)
                {
                    OpenStep(window, clock);
                    Check(window, $"{ask.For}, second step");
                    Assert.StartsWith("Always allow. ", card.Announced, StringComparison.Ordinal);
                }
            });
        }

        static void Check(Window window, string name)
        {
            var problems = ReachableControls.Problems(window).Concat(LabelledFields.Problems(window)).Concat(RepeatedViews.Problems(window)).ToList();
            Assert.True(problems.Count == 0, $"{name}: {string.Join("; ", problems)}");
        }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task All_agents_is_offered_only_where_it_also_answers_the_agent_that_asked(bool hasItsOwn) => HeadlessSession.On(() =>
    {
        using AgentCardSample on = new();
        var ask = on.Migrate();

        if (hasItsOwn)
        {
            on.Access.Keep(on.Access.Current.With(new AccessSentence("own", ask.Who, AccessActions.Use, new AccessPlace { Vault = on.Access.Current.Vault, Stages = StageKind.Any }, null, AccessRule.Ask)));
        }

        using AgentCardViewModel card = new(ask, on.Access, on.Clock);
        var row = card.Rows.Single(one => one.Label == "For");
        Assert.Equal(hasItsOwn ? 0 : 2, row.Choices.Count);

        if (!hasItsOwn)
        {
            row.Choices[1].Command.Execute(null);
            Assert.All(card.Terms!.Sentences, sentence => Assert.Equal(Who.AllAgents, sentence.Who));
            Assert.Equal(AccessRule.Allow, ask.Decide(card.Terms.Read(on.Access), on.Clock.GetLocalNow()).Answer);
        }
    });

    private static void OpenStep(Window window, ManualClock clock)
    {
        clock.Advance(PromptWindow.FrontDelay);
        WindowInput.Tap(window, Named<Button>(window, "Always"));
    }

    private static void Arm(ManualClock clock)
    {
        clock.Advance(PromptViewModel.ArmingDelay);
        WindowInput.Drain();
    }

    private static void Invoke(Button button)
    {
        ((IInvokeProvider)ControlAutomationPeer.CreatePeerForElement(button)).Invoke();
        WindowInput.Drain();
    }

    private static ApprovalAnswer Answered(AgentCardViewModel card)
    {
        Assert.True(card.IsAnswered);
        return card.Answer.GetAwaiter().GetResult();
    }

    private static Control Focused(Window window) => Assert.IsAssignableFrom<Control>(window.FocusManager?.GetFocusedElement());

    private static T Named<T>(Window window, string name)
        where T : Control =>
        window.FindControl<T>(name) ?? throw new InvalidOperationException($"the card has no {name}");

    private static Task Shown(Func<AgentCardSample, AgentAsk> ask, Action<AgentCardSample, AgentCardViewModel, Window, ManualClock> check) => HeadlessSession.On(() =>
    {
        using AgentCardSample on = new();
        var card = on.Card(ask(on));
        Shown(card, (window, clock) => check(on, card, window, clock));
    });

    private static void Shown(AgentCardViewModel card, Action<Window, ManualClock> check, bool isCut = false)
    {
        if (isCut)
        {
            card.DetailsOpen = false;
        }

        ManualClock clock = new(new DateTimeOffset(2026, 12, 24, 14, 20, 0, TimeSpan.Zero)) { Zone = TimeZoneInfo.Utc };
        AgentCardWindow window = new(card) { Clock = clock };

        try
        {
            window.Show();
            window.Activate();
            WindowInput.Drain();
            check(window, clock);
        }
        finally
        {
            window.Close();
        }
    }
}
