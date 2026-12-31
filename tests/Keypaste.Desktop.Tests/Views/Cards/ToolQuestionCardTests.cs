using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.Views.Cards;
using Xunit;
using static Keypaste.Desktop.Tests.Session.DesktopApprovalTests;
using ToolQuestion = Keypaste.Core.Approval.ToolQuestion;

namespace Keypaste.Desktop.Tests.Views.Cards;

/// <summary>The question whether a tool is still the person's: neither answer is given by a key or a press meant for something else, and closing it answers nothing.</summary>
[Trait("Level", "UI")]
public sealed class ToolQuestionCardTests
{
    private static readonly string[] _answers = ["No", "Yes"];

    [Fact]
    public Task An_incoming_key_answers_nothing_and_the_keyboard_goes_No_Yes_Details() => Shown(ToolQuestionSample.Signed, (card, window, _) =>
    {
        AssertNothingFocused(window, "the question opened");
        Tap(window, PhysicalKey.Enter);
        Tap(window, PhysicalKey.Space);
        Assert.False(card.IsAnswered);

        List<string?> stops = [];

        for (var stop = 0; stop < 3; stop++)
        {
            Tap(window, PhysicalKey.Tab);
            stops.Add(ControlAutomationPeer.CreatePeerForElement((Control)window.FocusManager!.GetFocusedElement()!).GetName());
        }

        Assert.Equal(["No", "Yes", "Details"], stops);
    });

    [Theory]
    [InlineData("No", ToolAnswer.No)]
    [InlineData("Yes", ToolAnswer.Yes)]
    public Task A_key_answers_only_once_the_card_is_armed(string name, ToolAnswer said) => Shown(ToolQuestionSample.Signed, (card, window, clock) =>
    {
        clock.Advance(PromptWindow.FrontDelay);
        window.FindControl<Button>(name)!.Focus(NavigationMethod.Tab);
        Tap(window, PhysicalKey.Enter);
        Tap(window, PhysicalKey.Space);
        Assert.False(card.IsAnswered);

        card.Arm();
        Tap(window, PhysicalKey.Enter);
        Assert.Equal(said, Said(card));
    });

    /// <summary>A key that went down before the card could be answered, on the answer or anywhere else in it, answers nothing as it repeats or is let go, and does once it is pressed again.</summary>
    [Theory]
    [InlineData("No", PhysicalKey.Enter, true)]
    [InlineData("Yes", PhysicalKey.Enter, true)]
    [InlineData("Yes", PhysicalKey.Enter, false)]
    [InlineData("Yes", PhysicalKey.Space, true)]
    [InlineData("No", PhysicalKey.Space, false)]
    public Task A_key_held_since_before_the_card_was_armed_answers_only_once_pressed_again(string name, PhysicalKey key, bool isOnIt) => Shown(ToolQuestionSample.Signed, (card, window, clock) =>
    {
        clock.Advance(PromptWindow.FrontDelay);
        var button = window.FindControl<Button>(name)!;

        if (isOnIt)
        {
            button.Focus(NavigationMethod.Tab);
        }

        Hold(window, key);
        card.Arm();
        button.Focus(NavigationMethod.Tab);
        Hold(window, key);
        Assert.False(card.IsAnswered);
        window.KeyReleaseQwerty(key, RawInputModifiers.None);
        WindowInput.Drain();
        Assert.False(card.IsAnswered);

        Tap(window, key);
        Assert.True(card.IsAnswered);
    });

    /// <summary>macOS says that a key pressed in another app only repeats here, however long its first repeat took.</summary>
    [Fact]
    public Task A_key_the_system_says_repeats_answers_nothing() => Shown(ToolQuestionSample.Signed, (card, window, clock) =>
    {
        clock.Advance(PromptWindow.FrontDelay);
        card.Arm();
        window.FindControl<Button>("Yes")!.Focus(NavigationMethod.Tab);

        try
        {
            MacMenuKeys.IsRepeat = () => true;
            Hold(window, PhysicalKey.Enter);
            Hold(window, PhysicalKey.Escape);
        }
        finally
        {
            MacMenuKeys.IsRepeat = MacMenuKeys.ReadIsRepeat;
        }

        Assert.False(card.IsAnswered);
        window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Tap(window, PhysicalKey.Enter);
        Assert.Equal(ToolAnswer.Yes, Said(card));
    });

    /// <summary>The release of a key that was pressed in another app is no press here.</summary>
    [Fact]
    public Task A_key_let_go_that_was_never_pressed_on_the_card_answers_nothing() => Shown(ToolQuestionSample.Signed, (card, window, clock) =>
    {
        clock.Advance(PromptWindow.FrontDelay);
        card.Arm();
        window.FindControl<Button>("Yes")!.Focus(NavigationMethod.Tab);
        window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
        WindowInput.Drain();
        Assert.False(card.IsAnswered);
    });

    [Theory]
    [InlineData("No", ToolAnswer.No)]
    [InlineData("Yes", ToolAnswer.Yes)]
    public Task A_click_or_an_invoke_answers_only_once_the_card_has_been_in_front(string name, ToolAnswer said) => Shown(ToolQuestionSample.Unchecked, (card, window, clock) =>
    {
        var button = window.FindControl<Button>(name)!;
        WindowInput.Tap(window, button);
        ((IInvokeProvider)ControlAutomationPeer.CreatePeerForElement(button)).Invoke();
        Assert.False(card.IsAnswered);

        clock.Advance(PromptWindow.FrontDelay);
        WindowInput.Tap(window, button);
        Assert.Equal(said, Said(card));
    });

    [Fact]
    public Task An_invoke_behind_another_window_answers_neither() => Shown(ToolQuestionSample.Signed, (card, window, clock) =>
    {
        clock.Advance(PromptWindow.FrontDelay);
        WindowInput.Deactivate(window);

        foreach (var name in _answers)
        {
            ((IInvokeProvider)ControlAutomationPeer.CreatePeerForElement(window.FindControl<Button>(name)!)).Invoke();
            Assert.False(card.IsAnswered);
        }
    });

    /// <summary>Leaving the question is neither answer, however it is left.</summary>
    [Theory]
    [InlineData("escape")]
    [InlineData("close")]
    [InlineData("withdraw")]
    [InlineData("fail")]
    public Task Leaving_it_answers_nothing(string how) => Shown(ToolQuestionSample.Signed, (card, window, _) =>
    {
        switch (how)
        {
            case "escape": WindowInput.Escape(window); break;
            case "close": window.Close(); break;
            case "withdraw": card.Withdraw(); break;
            default: card.Fail(); break;
        }

        Assert.Equal(ToolAnswer.Unanswered, Said(card));
    });

    /// <summary>What each kind of tool is told, whole and in sight, with Yes drawn as the answer to expect only where its maker signed it, and no time counted down.</summary>
    [Fact]
    public async Task It_says_what_a_yes_does_and_expects_one_only_of_a_signed_tool()
    {
        await Says(ToolQuestionSample.Signed, true, "Signed by Anthropic", "Its settings stay if you say yes.", "Claude Code");
        await Says(ToolQuestionSample.Several, false, "Any program can use this name.", "keypaste can’t check who made it, and 2 runs of it are open. If you say yes, only the one that asks keeps its settings, until it quits. What you set to Never stays after that.", "Gemini CLI");
        await Says(ToolQuestionSample.Unchecked, false, "Any program can use this name.", "keypaste can’t check who made it. If you say yes, its settings stay until it quits. What you set to Never stays after that.", "Gemini CLI");
        await Says(ToolQuestionSample.Untied, false, "Any program can use this name.", "keypaste can’t check who made it, or tell when it quits. If you say yes, it goes on asking each time. What you set to Never stays.", "my-helper");

        Task Says(ToolQuestion question, bool isSigned, string about, string yes, string agent) => Shown(question, (card, window, _) =>
        {
            Assert.Equal(($"Is this still your {agent}?", about, yes), (Text(window, "Question"), Text(window, "About"), Text(window, "YesWords")));

            // It comes back until it is answered, so nothing says that it is the first time or the only one.
            Assert.DoesNotContain(ShownText.Runs(window), line => line.Contains("once", StringComparison.OrdinalIgnoreCase) || line.Contains("first", StringComparison.OrdinalIgnoreCase));
            Assert.Equal((false, isSigned), (Primary("No"), Primary("Yes")));
            Assert.Empty(window.GetVisualDescendants().OfType<ProgressBar>());
            Assert.DoesNotContain(ShownText.Runs(window), line => line.Contains("If you say no", StringComparison.Ordinal));

            window.FindControl<ToggleButton>("DetailsToggle")!.IsChecked = true;
            WindowInput.Drain();
            Assert.Equal("What it may do without asking ends, and it asks each time. What it can see, every Never and every limit stay.", Text(window, "NoWords"));
            Assert.True(window.FindControl<TextBlock>("NoWords")!.IsEffectivelyVisible);

            // Nobody who hears the card is told less than who sees it.
            Assert.All(new[] { about.TrimEnd('.'), yes, ToolQuestionViewModel.NoWords, card.Question }, part => Assert.Contains(part, card.Opening, StringComparison.Ordinal));
            Assert.DoesNotContain("minute", card.Opening, StringComparison.Ordinal);

            bool Primary(string name) => window.FindControl<Button>(name)!.Classes.Contains("primary");
        });
    }

    [Fact]
    public Task Details_say_who_made_it_and_its_folder_and_hold_a_name_the_title_cuts() => Shown(ToolQuestionSample.LongName, (card, window, _) =>
    {
        Assert.True(card.DetailsOpen);
        Assert.Equal(["Name", "Made by", "Program", "Folder", "Without asking"], card.Facts.Select(fact => fact.Label));
        Assert.Contains(ToolQuestionSample.LongName.Name, ShownText.Runs(window));
        var details = window.FindControl<ScrollViewer>("Details")!;
        Assert.True(details.Extent.Height <= details.Viewport.Height, "Details scroll with room to spare");
        Assert.Equal("Details", AutomationProperties.GetName(details));

        ToolQuestionViewModel signed = new(ToolQuestionSample.Signed);
        Assert.False(signed.DetailsOpen);
        Assert.Equal(
            [("Made by", "Anthropic"), ("Program", "/Users/sam/.local/bin/claude ·\u00a0pid\u00a04000"), ("Folder", "~/code/keypaste-services"), ("Without asking", "2 settings")],
            signed.Facts.Select(fact => (fact.Label, Word.Join(fact.Text))));
    });

    /// <summary>A yes has all agents' settings count for the tool too, so they are told beside its own.</summary>
    [Theory]
    [InlineData(0, 0, "Nothing")]
    [InlineData(1, 0, "1 setting")]
    [InlineData(0, 1, "1 setting for all agents")]
    [InlineData(2, 3, "2 settings, and 3 for all agents")]
    public void Details_count_what_lets_it_act_without_asking(int own, int shared, string says) =>
        Assert.Equal(says, Word.Join(new ToolQuestionViewModel(ToolQuestionSample.Signed with { Allows = own, SharedAllows = shared }).Facts[^1].Text));

    /// <summary>Each vault asks about a tool by itself, so the question names its vault, in sight and as it opens.</summary>
    [Fact]
    public Task It_names_the_vault_it_is_for() => HeadlessSession.On(() =>
    {
        ToolQuestionViewModel card = new(ToolQuestionSample.Signed) { Vault = "Personal" };
        card.Tick(TimeSpan.FromMinutes(1));
        ToolQuestionWindow window = new(card);
        window.Show();
        WindowInput.Drain();
        Assert.Equal("In your vault Personal.", Text(window, "VaultWords"));
        Assert.True(window.FindControl<TextBlock>("VaultWords")!.IsEffectivelyVisible);
        Assert.Contains("In Personal.", card.Opening, StringComparison.Ordinal);
        window.Close();
    });

    private static ToolAnswer Said(ToolQuestionViewModel card)
    {
        Assert.True(card.IsAnswered);
        return ToolQuestionViewModel.Said(card.Answer.GetAwaiter().GetResult());
    }

    private static Task Shown(ToolQuestion question, Action<ToolQuestionViewModel, Window, ManualClock> check) => HeadlessSession.On(() =>
    {
        ToolQuestionViewModel card = new(question);
        card.Tick(TimeSpan.FromMinutes(1));
        ManualClock clock = new(new DateTimeOffset(2026, 12, 24, 14, 20, 0, TimeSpan.Zero)) { Zone = TimeZoneInfo.Utc };
        ToolQuestionWindow window = new(card) { Clock = clock };

        try
        {
            window.Show();
            window.Activate();
            WindowInput.Drain();
            check(card, window, clock);
        }
        finally
        {
            window.Close();
        }
    });
}
