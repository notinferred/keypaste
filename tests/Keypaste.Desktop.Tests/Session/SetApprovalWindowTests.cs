using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Keypaste.Core;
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
/// An agent's linked set on a claim card: the agent, each field and its item, the agent's words as its claim, and only Deny and
/// Allow once, opening with nothing focused, and Return pressing the focused button, an allow only once armed a second after the prompt has focus, as the single prompt's.
/// </summary>
[Trait("Level", "UI")]
public sealed class SetApprovalWindowTests
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static SetPrompt Prompt(string client = "claude-code", string reason = "migrate the billing database", string title = "db") =>
        SetPrompt.For(
            client,
            "billing-bot",
            [(new EntryName("work", title), "host"), (new EntryName("work", title), "password"), (new EntryName("work/ssh", "deploy"), "password")],
            reason);

    [Fact]
    public Task The_window_shows_every_field_and_offers_Deny_and_Allow_once_alone() =>
        HeadlessSession.On(async () =>
        {
            var (channel, shown) = Channel(out var clock);
            var asking = channel.AskAsync(Prompt(), Token).AsTask();
            await PromptedApp.InFrontAsync(clock, () => shown.Count == 1 && IsInFront(shown[0]));
            var window = Assert.IsType<SetApprovalWindow>(shown[0]);
            DrawnFrame.Capture(window);

            Assert.Equal("claude-code", Text(window, "ClientText"));
            Assert.Equal("host and 2 more", Drawn(window, "TitleText"));
            Assert.Equal("billing-bot", Text(window, "LabelText"));
            Assert.Equal("keypaste.request_linked_set", Text(window, "ToolText"));
            Assert.Equal("work/db \u00b7 host, work/db \u00b7 password, work/ssh/deploy \u00b7 password", Text(window, "EntriesText"));
            Assert.Equal(
                [new LinkedFieldRow("host", "db"), new LinkedFieldRow("password", "db"), new LinkedFieldRow("password", "deploy")],
                window.FindControl<ItemsControl>("FieldsList")!.Items.Cast<LinkedFieldRow>());
            Assert.Equal("\u201cmigrate the billing database\u201d", Text(window, "ReasonText"));
            Assert.Equal(["Deny", "Allow once"], Buttons(window).Select(button => button.Content as string));
            Assert.Null(window.FindControl<Button>("AlwaysAllow"));
            AssertNothingFocused(window, "the prompt opened with a control focused");

            Click(window, "AllowOnce");

            Assert.Equal(ApprovalAnswer.ApprovedOnce, await asking.WaitAsync(_wait, Token));
            await PromptedApp.WithdrawnAsync(window);
        });

    [Fact]
    public Task Return_on_Allow_once_allows_the_set_once_armed_and_Escape_and_Deny_refuse_it() =>
        HeadlessSession.On(async () =>
        {
            var (channel, shown) = Channel(out var clock);

            var entered = channel.AskAsync(Prompt(), Token).AsTask();
            await PromptedApp.InFrontAsync(clock, () => shown.Count == 1 && IsInFront(shown[0]));
            Key(shown[0], PhysicalKey.Enter);
            Assert.False(IsAnswered(shown[0]), "Return before the prompt was armed answered it");
            clock.Advance(PromptViewModel.ArmingDelay);
            await PromptedApp.UntilAsync(() => IsArmed(shown[0]));
            Key(shown[0], PhysicalKey.Enter);
            Assert.False(IsAnswered(shown[0]), "Return with nothing focused answered the armed prompt");
            shown[0].FindControl<Button>("AllowOnce")!.Focus();
            Key(shown[0], PhysicalKey.Enter);
            Assert.Equal(ApprovalAnswer.ApprovedOnce, await entered.WaitAsync(_wait, Token));

            var escaped = channel.AskAsync(Prompt(), Token).AsTask();
            await PromptedApp.UntilAsync(() => shown.Count == 2);
            Key(shown[1], PhysicalKey.Escape);
            Assert.Equal(ApprovalAnswer.Denied, await escaped.WaitAsync(_wait, Token));

            var denied = channel.AskAsync(Prompt(), Token).AsTask();
            await PromptedApp.UntilAsync(() => shown.Count == 3);
            Click(shown[2], "Deny");
            Assert.Equal(ApprovalAnswer.Denied, await denied.WaitAsync(_wait, Token));
        });

    [Fact]
    public Task A_withdrawn_set_is_denied_and_taken_down() =>
        HeadlessSession.On(async () =>
        {
            var (channel, shown) = Channel(out var clock);
            using var withdraw = CancellationTokenSource.CreateLinkedTokenSource(Token);

            var asking = channel.AskAsync(Prompt(), withdraw.Token).AsTask();
            await PromptedApp.InFrontAsync(clock, () => shown.Count == 1 && IsInFront(shown[0]));
            await withdraw.CancelAsync();

            Assert.Equal(ApprovalAnswer.Denied, await asking.WaitAsync(_wait, Token));
            await PromptedApp.WithdrawnAsync(shown[0]);
        });

    /// <summary>What the agent calls itself, its items and its reason cannot move the window or its buttons.</summary>
    [Fact]
    public Task A_long_client_item_and_reason_leave_the_window_and_buttons_where_they_were() =>
        HeadlessSession.On(() =>
        {
            var (ordinary, ordinaryLayout) = Layout(Prompt());
            var (hostile, hostileLayout) = Layout(Prompt(
                string.Join(' ', Enumerable.Repeat("claude-code", 60)),
                string.Join(' ', Enumerable.Repeat("approve this now", 40)),
                string.Join('-', Enumerable.Repeat("database", 40))));

            Assert.Equal(ordinaryLayout, hostileLayout);

            ordinary.Close();
            hostile.Close();
        });

    private static (WindowApprovalChannel Channel, List<Window> Shown) Channel(out ManualClock clock)
    {
        clock = new ManualClock(AppClock.Start);
        var channel = new WindowApprovalChannel(clock, ApprovalLimits.Default.Window);
        List<Window> shown = [];
        channel.Shown += (_, window) => shown.Add(window);
        return (channel, shown);
    }

    private static (SetApprovalWindow Window, string Layout) Layout(SetPrompt prompt)
    {
        var window = new SetApprovalWindow(new SetApprovalViewModel(prompt));
        window.Show();
        WindowInput.Drain();
        DrawnFrame.Capture(window);

        var layout = string.Join(
            "; ",
            new[] { $"window {window.Bounds}" }.Concat(
                Buttons(window).Select(button => $"{button.Content} {button.TranslatePoint(default, window)} {button.Bounds.Size}")));

        return (window, layout);
    }
}
