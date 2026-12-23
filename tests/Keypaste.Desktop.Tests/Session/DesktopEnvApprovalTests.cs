using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.Views.Cards;
using Xunit;
using static Keypaste.Desktop.Tests.Session.DesktopApprovalTests;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// A <c>keypaste run --session</c> request over the app's real endpoint raises the app's own prompt
/// window, drawn by Skia and clicked through hit-testing, naming the project, its variable names,
/// the command and the directory; only a press of Allow once or the timed allow releases the set.
/// </summary>
[Trait("Level", "UI")]
public sealed class DesktopEnvApprovalTests
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public Task Approve_releases_the_set_and_the_prompt_shows_names_never_values() =>
        HeadlessSession.On(async () =>
        {
            await using var app = await PromptedApp.StartAsync();
            var reply = app.AskEnv();
            var window = Assert.IsType<EnvApprovalWindow>(await app.PromptAsync());

            Assert.Equal("ci", Text(window, "ProjectText"));
            Assert.Equal("dev", Text(window, "ProfileText"));
            Assert.Equal(["DEPLOY_KEY"], KeyNameBlocks(window).Select(block => block.Text));
            Assert.Equal("deploy --to \"staging area\"", Text(window, "CommandText"));
            Assert.Equal("keypaste can't check the command.", Text(window, "WarningText"));
            Assert.EndsWith("work", Text(window, "DirectoryText"), StringComparison.Ordinal);

            await app.ArmAsync();
            Click(window, "AllowOnce");
            var answered = await reply.WaitAsync(_wait, Token);

            Assert.NotNull(answered);
            Assert.Equal(EnvOutcome.Resolved, answered.Set.Outcome);
            Assert.Equal(Sentinel, Assert.Single(answered.Set.Variables).Value);
            await PromptedApp.WithdrawnAsync(window);
            AutomationSurface.AssertNothingExposes(window, Sentinel);
        });

    [Fact]
    public Task A_long_variable_name_stays_on_one_line_cut_in_the_middle_and_says_all_of_it_elsewhere() =>
        HeadlessSession.On(() =>
        {
            var longKey = "STRIPE_RESTRICTED_KEY_FOR_WEBHOOK_SIGNING_IN_PRODUCTION_" + new string('A', 30);
            var preview = new EnvPreview("acme-api", ["DATABASE_URL", longKey]);
            var window = new EnvApprovalWindow(new EnvApprovalViewModel(EnvReleasePrompt.For(preview, ["npm", "test"], "work")));
            window.Show();

            try
            {
                window.CaptureRenderedFrame();
                var drawn = Assert.Single(KeyNameBlocks(window), block => block.Text == longKey);

                var chip = Assert.IsType<TagChip>(drawn.FindAncestorOfType<TagChip>());

                Assert.True(longKey.Length >= 80);
                Assert.Equal(TextTrimming.PrefixCharacterEllipsis, drawn.TextTrimming);
                Assert.Single(drawn.TextLayout.TextLines);
                Assert.True(drawn.Bounds.Width < longKey.Length * 6, "the chip drew the whole name on one line, past the block");
                Assert.Equal(longKey, Avalonia.Automation.AutomationProperties.GetName(chip));
                Assert.StartsWith(longKey, ToolTip.GetTip(chip) as string, StringComparison.Ordinal);
            }
            finally
            {
                window.Close();
            }
        });

    internal static IReadOnlyList<TextBlock> KeyNameBlocks(Window window) =>
        [.. window.FindControl<ItemsControl>("KeysList")!.GetVisualDescendants().OfType<TextBlock>().Where(block => block.Classes.Contains("key"))];

    public static TheoryData<string, EnvOutcome> Refusals => new()
    {
        { "deny", EnvOutcome.Declined },
        { "escape", EnvOutcome.Declined },
        { "close", EnvOutcome.Declined },
        { "enter before arming, then deny", EnvOutcome.Declined },
        { "timeout", EnvOutcome.Declined },
        { "lock", EnvOutcome.Locked },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public Task Every_way_but_an_allow_releases_nothing_and_takes_the_prompt_down(string how, EnvOutcome outcome) =>
        HeadlessSession.On(async () =>
        {
            await using var app = await PromptedApp.StartAsync();
            var reply = app.AskEnv();
            var window = await app.PromptAsync();

            if (how.StartsWith("enter", StringComparison.Ordinal))
            {
                Key(window, PhysicalKey.Enter);
                Assert.False(IsAnswered(window), "Return before the prompt was armed answered it");
            }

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
                case "enter before arming, then deny":
                    Click(window, "Deny");
                    break;
                case "timeout":
                    app.Clock.Advance(TimeSpan.FromSeconds(ApprovalLimits.DefaultWindowSeconds));
                    break;
                case "lock":
                    app.Authority.Session.Lock(VaultLockReason.Manual);
                    break;
            }

            var answered = await reply.WaitAsync(_wait, Token);

            Assert.NotNull(answered);
            Assert.Equal(outcome, answered.Set.Outcome);
            Assert.Empty(answered.Set.Variables);
            // A card that ran out of time stays saying so until dismissed; every other way takes it down.
            await (how == "timeout" ? PromptedApp.ExpiredAsync(window) : PromptedApp.WithdrawnAsync(window));
        });

    /// <summary>A command, directory and names the runner sent cannot move the window or its buttons, however long they are.</summary>
    [Fact]
    public Task A_long_command_leaves_the_window_and_buttons_where_they_were() =>
        HeadlessSession.On(() =>
        {
            var (ordinary, ordinaryLayout) = Layout(new EnvPreview("ci", ["DEPLOY_KEY"]), ["deploy"], "/work");
            var (hostile, hostileLayout) = Layout(
                new EnvPreview("ci", [.. Enumerable.Range(0, 200).Select(i => $"KEY_{i}")]),
                ["deploy", .. Enumerable.Repeat("--flag=" + new string('x', 40), 90)],
                "/" + string.Join('/', Enumerable.Repeat("deep", 200)));

            Assert.Equal(ordinaryLayout, hostileLayout);
            Assert.Equal(["Deny", "Allow once"], Buttons(hostile).Select(button => button.Content as string));
            Assert.DoesNotContain(Buttons(hostile), button => button.IsDefault);

            ordinary.Close();
            hostile.Close();
        });

    /// <summary>A requester the runner names is one trimmed line, however long it says it is.</summary>
    [Fact]
    public Task A_long_requester_leaves_the_window_and_buttons_where_they_were() =>
        HeadlessSession.On(() =>
        {
            var preview = new EnvPreview("ci", ["DEPLOY_KEY"]);
            var (ordinary, ordinaryLayout) = Layout(preview, ["deploy"], "/work", "claude-code");
            var (hostile, hostileLayout) = Layout(preview, ["deploy"], "/work", string.Join(' ', Enumerable.Repeat("claude-code", 60)));

            Assert.Equal(ordinaryLayout, hostileLayout);

            ordinary.Close();
            hostile.Close();
        });

    /// <summary>
    /// The stage is drawn whole on one line beside the folder and moves nothing, and a long project keeps to its own line.
    /// </summary>
    [Fact]
    public Task The_longest_stage_is_drawn_whole_and_a_long_project_keeps_to_one_line() =>
        HeadlessSession.On(() =>
        {
            var longest = new string('w', EnvProfileNames.MaximumLength - 3) + "-eu";
            var (ordinary, ordinaryLayout) = Layout(new EnvPreview("ci", ["DEPLOY_KEY"]), ["deploy"], "/work");
            var (window, layout) = Layout(
                new EnvPreview("acme-payments-platform-api-for-the-eu-west-region-billing", ["DEPLOY_KEY"]) { Profile = longest },
                ["deploy"],
                "/work");
            Assert.Equal(longest, Drawn(window, "ProfileText"));
            Assert.Single(window.FindControl<TextBlock>("ProfileText")!.TextLayout.TextLines);
            Assert.Single(window.FindControl<TextBlock>("ProjectText")!.TextLayout.TextLines);
            Assert.Equal(ordinaryLayout, layout);

            ordinary.Close();
            window.Close();
        });

    private static (EnvApprovalWindow Window, string Layout) Layout(
        EnvPreview preview, IReadOnlyList<string> command, string directory, string? requester = null)
    {
        var prompt = EnvReleasePrompt.For(preview, command, directory) with { Requester = requester };
        var window = new EnvApprovalWindow(new EnvApprovalViewModel(prompt));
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
