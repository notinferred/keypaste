using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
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
/// Always allow on the app's card answers in one step, as Allow once does: a click answers at once, and a key presses it only
/// once the prompt is armed. The answers sit in one row, Deny, then Allow once, then Always allow, the card opens with nothing
/// focused and Tab's first stop is Deny. The button is always named Always allow, and one quiet line under the answers says what
/// it keeps and how long, as the setting Always allow lasts says. A prompt that offers no always shows no button and no line,
/// and says why in Details.
/// </summary>
[Trait("Level", "UI")]
public sealed class AlwaysPromptWindowTests
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static ApprovalPrompt Offering(bool offers = true) =>
        ApprovalPrompt.For("Claude Code", new EntryName("work", "github"), "password", "deploy the app", "claude-code") with { OffersAlways = offers };

    [Fact]
    public Task A_click_on_Always_allow_answers_at_once_with_no_confirmation() =>
        HeadlessSession.On(async () =>
        {
            var screen = new Screen();
            var asking = screen.Ask(Offering());
            var window = await screen.ShownAsync();

            Assert.Equal("Don't ask again for Claude Code and this key until the vault locks. Agents › Every agent sets how long this lasts.", ToolTip.GetTip(window.FindControl<Button>("AlwaysAllow")!));
            Assert.Equal("github password", Drawn(window, "TitleText"));
            Assert.False(IsArmed(window));
            Click(window, "AlwaysAllow");

            Assert.Equal(ApprovalAnswer.AlwaysAllowed, await asking.WaitAsync(_wait, Token));
        });

    [Fact]
    public Task Space_on_a_focused_Always_allow_presses_it_only_once_the_prompt_is_armed() =>
        HeadlessSession.On(async () =>
        {
            var screen = new Screen();
            var asking = screen.Ask(Offering());
            var window = await screen.ShownAsync();

            window.FindControl<Button>("AlwaysAllow")!.Focus();
            Tap(window, Avalonia.Input.PhysicalKey.Space);
            Key(window, Avalonia.Input.PhysicalKey.Enter);
            Assert.False(IsAnswered(window), "a key before the prompt was armed answered it");

            await screen.ArmAsync(window);
            window.FindControl<Button>("AlwaysAllow")!.Focus();
            Tap(window, Avalonia.Input.PhysicalKey.Space);

            Assert.Equal(ApprovalAnswer.AlwaysAllowed, await asking.WaitAsync(_wait, Token));
        });

    [Fact]
    public Task The_answers_are_one_row_Deny_Allow_once_Always_allow_and_Tab_starts_on_Deny_from_nothing_focused() =>
        HeadlessSession.On(async () =>
        {
            var screen = new Screen();
            var asking = screen.Ask(Offering());
            var window = await screen.ShownAsync();
            var always = window.FindControl<Button>("AlwaysAllow")!;
            var deny = window.FindControl<Button>("Deny")!;
            var once = window.FindControl<Button>("AllowOnce")!;

            Assert.Equal(["Deny", "Allow once", "Always allow"], Answers(window));
            AssertNothingFocused(window, "the prompt opened with a control focused");
            Tap(window, PhysicalKey.Tab);
            Assert.True(deny.IsFocused, "Tab from nothing focused did not reach Deny");
            Tap(window, PhysicalKey.Tab);
            Assert.True(once.IsFocused, "Tab from Deny did not reach Allow once");
            Tap(window, PhysicalKey.Tab);
            Assert.True(always.IsFocused, "Tab from Allow once did not reach Always allow");

            var (denyAt, onceAt, alwaysAt) = (Within(deny, window), Within(once, window), Within(always, window));
            Assert.Equal(denyAt.Y, onceAt.Y);
            Assert.Equal(onceAt.Y, alwaysAt.Y);
            Assert.True(denyAt.Right < onceAt.Left && onceAt.Right < alwaysAt.Left, $"Deny at {denyAt}, Allow once at {onceAt}, Always allow at {alwaysAt}");
            Assert.Equal("Always allow stops asking for Claude Code and this key until the vault locks.", Descendant<TextBlock>(window, "AlwaysLine").Text);

            Key(window, PhysicalKey.Escape);
            Assert.Equal(ApprovalAnswer.Denied, await asking.WaitAsync(_wait, Token));
        });

    [Fact]
    public Task Set_to_last_until_removed_the_button_is_Always_allow_and_says_where_to_remove_it() =>
        HeadlessSession.On(async () =>
        {
            var screen = new Screen();
            var asking = screen.Ask(Offering() with { AlwaysLasts = Keypaste.Core.Agents.AlwaysAllowLasts.UntilRemoved });
            var window = await screen.ShownAsync();
            var always = window.FindControl<Button>("AlwaysAllow")!;

            Assert.Equal("Always allow", always.Content);
            Assert.Equal("Don't ask again for Claude Code and this key. Change it in Agents › Claude Code.", ToolTip.GetTip(always));
            Assert.Equal("Always allow stops asking for Claude Code and this key until you remove it in Limits.", Descendant<TextBlock>(window, "AlwaysLine").Text);
            Assert.False(window.FindControl<Control>("LastsChangedLine")!.IsEffectivelyVisible);

            Key(window, PhysicalKey.Escape);
            Assert.Equal(ApprovalAnswer.Denied, await asking.WaitAsync(_wait, Token));
        });

    [Fact]
    public Task The_first_prompt_after_an_upgrade_says_the_button_now_lasts_until_lock_and_links_to_the_setting() =>
        HeadlessSession.On(async () =>
        {
            var opened = 0;
            var screen = new Screen(() => opened++);
            var asking = screen.Ask(Offering() with { SaysLastsChanged = true });
            var window = await screen.ShownAsync();

            Assert.True(window.FindControl<Control>("LastsChangedLine")!.IsEffectivelyVisible);
            Assert.Equal(PromptViewModel.LastsChangedText, Text(window, "LastsChangedText"));
            window.FindControl<Button>("LastsSetting")!.Command!.Execute(null);

            Assert.Equal(1, opened);
            Key(window, PhysicalKey.Escape);
            Assert.Equal(ApprovalAnswer.Denied, await asking.WaitAsync(_wait, Token));
        });

    [Fact]
    public Task Escape_denies_and_a_prompt_offering_no_always_says_why_in_Details() =>
        HeadlessSession.On(async () =>
        {
            var screen = new Screen();
            var asking = screen.Ask(Offering());
            var window = await screen.ShownAsync();

            Key(window, Avalonia.Input.PhysicalKey.Escape);
            Assert.Equal(ApprovalAnswer.Denied, await asking.WaitAsync(_wait, Token));

            var plain = new ApprovalWindow(new ApprovalViewModel(Offering(offers: false) with { Label = null }));
            plain.Show();
            WindowInput.Drain();

            Assert.False(plain.FindControl<Button>("AlwaysAllow")!.IsEffectivelyVisible);
            Assert.False(Descendant<TextBlock>(plain, "AlwaysLine").IsEffectivelyVisible, "the always-allow line showed where Always allow is not offered");
            Assert.Equal(
                "Always allow: not offered, because this agent's bridge has no --client-label, so keypaste can't keep an Always allow for it.",
                Text(plain, "NoAlwaysText"));
            plain.Close();
        });

    /// <summary>The answers' labels on view, in their order in the row.</summary>
    private static string[] Answers(Window window) =>
        [.. window.GetVisualDescendants().OfType<UniformGrid>().Single(grid => grid.Classes.Contains("claim-answers")).Children.OfType<Button>().Where(button => button.IsVisible).Select(button => button.Content as string ?? string.Empty)];

    /// <summary>A named control inside the card's head or foot, which keep names of their own.</summary>
    internal static T Descendant<T>(Window window, string name)
        where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);

    private static Rect Within(Control control, Window window) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);

    /// <summary>The app's prompt channel on a clock the test moves, keeping the windows it puts up.</summary>
    private sealed class Screen
    {
        private readonly List<Window> _windows = [];
        private readonly WindowApprovalChannel _channel;

        internal Screen(Action? openLastsSetting = null)
        {
            _channel = new WindowApprovalChannel(Clock, ApprovalLimits.Default.Window, openLastsSetting: openLastsSetting);
            _channel.Shown += (_, window) => _windows.Add(window);
        }

        internal ManualClock Clock { get; } = new(AppClock.Start);

        internal Task<ApprovalAnswer> Ask(ApprovalPrompt prompt) => _channel.AskAsync(prompt, Token).AsTask();

        internal async Task<Window> ShownAsync()
        {
            await PromptedApp.InFrontAsync(Clock, () => _windows.Count > 0 && IsInFront(_windows[^1]));
            DrawnFrame.Capture(_windows[^1]);
            return _windows[^1];
        }

        internal async Task ArmAsync(Window window)
        {
            Clock.Advance(PromptViewModel.ArmingDelay);
            await PromptedApp.UntilAsync(() => IsArmed(window));
        }
    }
}
