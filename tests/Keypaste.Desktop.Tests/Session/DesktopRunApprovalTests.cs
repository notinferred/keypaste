using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.Views.Cards;
using Xunit;
using static Keypaste.Desktop.Tests.Session.DesktopApprovalTests;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// An agent's run over the app's real endpoint raises the design's approval window: who asks, the
/// exact program and command line, where, each variable and its entry, and the agent's claim. Only a
/// press of Allow once or the timed allow releases anything.
/// </summary>
[Trait("Level", "UI")]
public sealed class DesktopRunApprovalTests
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public Task TheWindow_ShowsTheDesignsContent_AndNoValue() =>
        HeadlessSession.On(async () =>
        {
            await using var app = await PromptedApp.StartAsync();
            var reply = app.AskRun();
            var window = Assert.IsType<RunApprovalWindow>(await app.PromptAsync());

            Assert.Equal("deploy --to staging", Text(window, "TitleText"));
            Assert.Equal("dev", Text(window, "ProfileText"));
            Assert.Equal("keypaste.run", Text(window, "ToolText"));
            Assert.Equal("deploy --to staging", Text(window, "CommandText"));
            Assert.False(string.IsNullOrEmpty(Text(window, "ProgramText")));
            Assert.Equal("with dev variables of ci", Drawn(window, "MetaText"));
            Assert.Equal("DEPLOY_KEY", Text(window, "VariablesText"));
            Assert.False(window.FindControl<Control>("StartWarningLine")!.IsVisible, "a warning about how programs start showed with no such variable");
            Assert.Equal(TextWrapping.Wrap, window.FindControl<TextBlock>("CommandText")!.TextWrapping);
            Assert.Equal(TextTrimming.None, window.FindControl<TextBlock>("CommandText")!.TextTrimming);
            Assert.Equal("Run once", window.FindControl<Button>("AllowOnce")!.Content);
            Assert.Null(window.FindControl<Button>("AlwaysAllow"));

            Click(window, "Deny");
            Assert.Equal(EnvOutcome.Declined, (await reply.WaitAsync(_wait, Token))?.Set.Outcome);
            await PromptedApp.WithdrawnAsync(window);
            AutomationSurface.AssertNothingExposes(window, Sentinel);
        });

    /// <summary>What the agent calls itself, where it runs and what it runs cannot move the window or its buttons.</summary>
    [Fact]
    public Task A_long_client_directory_and_command_leave_the_window_and_buttons_where_they_were() =>
        HeadlessSession.On(() =>
        {
            var (ordinary, ordinaryLayout) = Layout(Run("claude-code", "/work", "deploy"));
            var (hostile, hostileLayout) = Layout(Run(
                string.Join(' ', Enumerable.Repeat("claude-code", 60)),
                "/" + string.Join('/', Enumerable.Repeat("deep", 200)),
                "deploy " + string.Join(' ', Enumerable.Repeat("--flag=" + new string('x', 40), 90))));

            Assert.Equal(ordinaryLayout, hostileLayout);
            Assert.Equal(["Deny", "Run once"], Buttons(hostile).Select(button => button.Content as string));
            Assert.DoesNotContain(Buttons(hostile), button => button.IsDefault);

            ordinary.Close();
            hostile.Close();
        });

    /// <summary>The longest stage is drawn whole, uncut, beside a directory that wraps, and moves nothing.</summary>
    [Fact]
    public Task The_longest_stage_is_drawn_whole_and_moves_nothing() =>
        HeadlessSession.On(() =>
        {
            var longest = new string('w', EnvProfileNames.MaximumLength - 3) + "-eu";
            var (ordinary, ordinaryLayout) = Layout(Run("claude-code", "/work", "deploy"));
            var (window, layout) = Layout(
                Run("claude-code", "/home/alice/src/" + string.Join('/', Enumerable.Repeat("billing-api", 12)), "deploy") with { Profile = longest });

            Assert.Equal(longest, Drawn(window, "ProfileText"));
            Assert.Equal(TextTrimming.None, window.FindControl<TextBlock>("ProfileText")!.TextTrimming);
            Assert.Equal(TextTrimming.None, window.FindControl<TextBlock>("DirectoryText")!.TextTrimming);
            Assert.Equal(ordinaryLayout, layout);

            ordinary.Close();
            window.Close();
        });

    /// <summary>Every variable a run gets is named on its card, wrapping in the facts' box rather than cut or counted (THREATS T-35).</summary>
    [Fact]
    public Task Every_variable_the_run_gets_is_named_on_the_card() =>
        HeadlessSession.On(() =>
        {
            string[] names = [.. Enumerable.Range(1, 12).Select(index => $"SERVICE_{index}_API_KEY")];
            var (window, _) = Layout(Run("claude-code", "/work", "deploy") with { Variables = [.. names.Select(name => new RunPromptVariable(name, EntryPath, name))] });
            var text = window.FindControl<TextBlock>("VariablesText")!;

            Assert.Equal(string.Join(", ", names), Drawn(window, "VariablesText"));
            Assert.Equal(TextTrimming.None, text.TextTrimming);
            Assert.True(text.TextLayout.TextLines.Count > 1, "the names didn't wrap");

            window.Close();
        });

    /// <summary>A variable that changes how programs start, such as NODE_OPTIONS, is named on a warning line of its own.</summary>
    [Fact]
    public Task A_variable_that_changes_how_programs_start_is_named_in_a_warning() =>
        HeadlessSession.On(() =>
        {
            var (window, _) = Layout(Run("claude-code", "/work", "deploy") with
            {
                Variables = [new("DEPLOY_KEY", EntryPath, "DEPLOY_KEY"), new("NODE_OPTIONS", EntryPath, "NODE_OPTIONS")],
            });

            Assert.True(window.FindControl<Control>("StartWarningLine")!.IsEffectivelyVisible);
            Assert.Equal("NODE_OPTIONS changes how programs start.", Text(window, "StartWarningText"));

            window.Close();
        });

    /// <summary>A variable whose value is a reference names the field it leads to, which decides it, beside its own item and field.</summary>
    [Fact]
    public void A_referenced_variable_names_its_source()
    {
        var model = new RunApprovalViewModel(Run("claude-code", "/work", "deploy") with
        {
            Variables = [new("STRIPE_KEY", "env/billing/.env", "STRIPE_KEY") { Source = "work/Stripe › Secret key" }],
        });

        Assert.Equal("env/billing/.env · STRIPE_KEY → work/Stripe › Secret key", Assert.Single(model.Variables).Source);
        Assert.Contains("STRIPE_KEY from env/billing/.env · STRIPE_KEY → work/Stripe › Secret key", model.Sources, StringComparison.Ordinal);
    }

    private static RunPrompt Run(string client, string directory, string command) => new()
    {
        Client = client,
        Reason = "Deploy the service.",
        ReasonWasTruncated = false,
        ReasonWasAltered = false,
        Program = "/usr/local/bin/deploy",
        Command = command,
        Directory = directory,
        Project = "ci",
        Profile = "dev",
        Variables = [new("DEPLOY_KEY", EntryPath, "DEPLOY_KEY")],
    };

    private static (RunApprovalWindow Window, string Layout) Layout(RunPrompt prompt)
    {
        var window = new RunApprovalWindow(new RunApprovalViewModel(prompt));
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
