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
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.Views.Cards;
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

    /// <summary>Generate only fills the field: the card stays open, and the value goes nowhere before the person's own press.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Generate_fills_the_field_and_answers_nothing(bool isOver) => Shown(on => on.AddCron() with { KeyHasValue = isOver }, (_, card, window, clock) =>
    {
        clock.Advance(PromptWindow.FrontDelay);
        Assert.False(Named<Button>(window, "AllowOnce").IsEffectivelyEnabled);
        WindowInput.Tap(window, Named<Button>(window, "Generate"));
        Assert.False(card.IsAnswered);
        Assert.True(card.Value!.MaskedLength > 0);
        Assert.True(Named<Button>(window, "AllowOnce").IsEffectivelyEnabled);

        WindowInput.Tap(window, Named<Button>(window, "Deny"));
        Assert.Equal(ApprovalAnswer.Denied, Answered(card));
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
                Assert.True(Named<Control>(window, "Requester").Bounds.Width <= 380);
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
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Long_names_are_whole_before_the_chevron(bool isSuggestion) => HeadlessSession.On(() =>
    {
        using AgentCardSample on = new();
        var card = isSuggestion ? on.Suggest("You told me to stop asking.", AccessRule.Allow, YesSize.Environment, on.LongNames().In) : on.Card(on.LongNames());
        Shown(card, (window, clock) =>
        {
            if (!isSuggestion)
            {
                OpenStep(window, clock);
            }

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
        AgentAsk[] asks = [on.Migrate(), on.Deploy(), on.ReadSite(), on.Sign(), on.Rename(), on.Trash(), on.Send(), on.AddWebhook(), on.Pick(), on.Save(), on.SaveOver(), on.MoveIn(), on.Make(), on.AddStripe(), on.AddCronAlsoInDev(), on.Switch(), on.UseFile(), on.ReadFile(), on.ReadThree(), on.Digest(), on.DigestBoth(), on.Report(), on.Build(), on.Expire(), on.ExpireOn(), on.DeleteForever(), on.PickOne(), on.BuildAs(), on.Charge(), on.ReadApart(), on.TrashShared(2), on.TrashShared(4), on.PickAlike(), on.PickFields(), on.PickLong("CUSTOMER_PAYMENTS_WEBHOOK_KEY", "Work"), on.PickSame(), on.MoveInShared()];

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

    [Fact]
    public Task A_suggested_setting_says_the_change_and_only_the_persons_press_makes_it() => HeadlessSession.On(() =>
    {
        using AgentCardSample on = new();
        var before = on.Access.Current.Sentences;
        var card = on.Suggest("You told me to stop asking.", AccessRule.Allow, YesSize.Environment, on.Shop);
        Assert.Equal(("Claude Code suggests a setting", "Stop asking for shopfront dev?"), (card.Head, card.Question));
        Assert.Equal(["Use: shopfront dev keys", "Answer: Without asking, was Asks", "For: Claude Code", "Until: keypaste locks"], card.Rows.Select(row => row.Spoken));
        Shown(card, (window, clock) =>
        {
            var change = Named<Button>(window, "Keep");
            Assert.Equal("Change", change.Content);
            Assert.False(Named<Button>(window, "AllowOnce").IsEffectivelyVisible);
            Invoke(change);
            Assert.False(card.IsAnswered);
            clock.Advance(PromptWindow.FrontDelay);
            Invoke(change);
            Assert.False(card.IsAnswered);
            card.Arm();
            Invoke(change);
            Assert.Equal(ApprovalAnswer.AlwaysAllowed, Answered(card));
            Assert.Same(before, on.Access.Current.Sentences);
        });
        on.Access.Keep(card.Terms!);
        Assert.Equal(AccessRule.Allow, (on.Migrate() with { In = on.Shop, Keys = [on.Database with { Item = null }] }).Decide(on.Access.Current, on.Clock.GetLocalNow()).Answer);
    });

    [Fact]
    public Task Tab_reaches_Deny_first_on_a_suggestion_and_Escape_denies_it() => HeadlessSession.On(() =>
    {
        using AgentCardSample on = new();
        var card = on.Suggest("You told me never to touch production.", AccessRule.Block, YesSize.Environment, on.ShopProduction);
        Assert.Equal("Never use shopfront production?", card.Question);
        Assert.Equal(["Use: shopfront production keys", "Answer: Never, was Asks", "For: Claude Code", "Until: I remove it"], card.Rows.Select(row => row.Spoken));
        Shown(card, (window, _) =>
        {
            Assert.Null(window.FocusManager?.GetFocusedElement());
            window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            WindowInput.Drain();
            Assert.Equal("Deny", ((Button)Focused(window)).Content);
            WindowInput.Escape(window);
            Assert.Equal(ApprovalAnswer.Denied, Answered(card));
        });
    });

    [Fact]
    public Task What_a_suggestion_covers_can_be_changed_first_and_its_question_follows() => HeadlessSession.On(() =>
    {
        using AgentCardSample on = new();
        var card = on.Suggest("You told me to release without asking.", AccessRule.Allow, YesSize.Production, null);
        Assert.Equal("Stop asking for production?", card.Question);
        Assert.Equal("Use: Production keys, all projects", card.Rows[0].Spoken);
        card.Rows[0].Choices[0].Command.Execute(null);
        Assert.Equal("Stop asking for development?", card.Question);
        Assert.Equal(StageKind.Development, card.Terms!.Sentences[0].Place.Stages);
    });

    [Fact]
    public Task A_suggestion_from_an_agent_without_a_name_is_for_all_agents_as_it_writes() => HeadlessSession.On(() =>
    {
        using AgentCardSample on = new();
        var ask = on.Ask(AskedFor.Setting, "You told me to stop asking.", on.Shop, string.Empty) with { Who = Who.AllAgents, Agent = string.Empty };
        using AgentCardViewModel card = new(AgentSuggestion.Of(ask, AccessRule.Allow, YesSize.Environment), on.Access, on.Clock);
        var row = card.Rows.Single(one => one.Label == "For");
        Assert.Equal("All agents", Word.Join(row.Value));
        Assert.Empty(row.Choices);
        Assert.All(card.Terms!.Sentences, sentence => Assert.Equal(Who.AllAgents, sentence.Who));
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
