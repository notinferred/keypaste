using Avalonia.Controls;
using Avalonia.Input;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Ipc;
using Keypaste.Core.Requests;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.Views.Cards;
using Xunit;
using static Keypaste.Desktop.Tests.Session.DesktopApprovalTests;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// A shell hook's load over the app's real endpoint raises the app's own prompt window, naming the project, stage, variable
/// names, folder, shell and terminal app; only a press of Allow in this terminal loads it, the same shell then loads again
/// unasked until the lock, and in an editor's terminal Return does not allow (THREATS.md T-65).
/// </summary>
[Trait("Level", "UI")]
public sealed class DesktopShellApprovalTests
{
    private const string _keypaste = "/usr/local/bin/keypaste";
    private const string _zsh = "/bin/zsh";
    private const string _terminal = "/System/Applications/Utilities/Terminal.app/Contents/MacOS/Terminal";
    private const string _cursor = "/Applications/Cursor.app/Contents/Frameworks/Cursor Helper (Plugin).app/Contents/MacOS/Cursor Helper (Plugin)";
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>keypaste started by the interactive zsh 300, which runs in <paramref name="app"/>.</summary>
    internal static PeerLineage InShell(string app) =>
        PeerLineage.Read(
            500,
            _keypaste,
            new FakeTree(
                new ProcessFacts(500, _keypaste, 300, 300, Terminal: 7),
                new ProcessFacts(300, _zsh, 200, 100, Terminal: 7),
                new ProcessFacts(200, app, 1, 50)),
            path => path == _keypaste);

    /// <summary>A load of <c>ci</c>'s dev stage from zsh 300 in <paramref name="app"/>, on a connection of its own as each hook makes.</summary>
    private static async Task<EnvReply?> LoadAsync(PromptedApp app, string inApp = _terminal)
    {
        app.ShellPeer = () => InShell(inApp);
        await using var client = await app.ConnectAsync();

        return await client.LoadShellAsync(
            new ShellLoadRequest("ci", "dev", Path.Combine(app.Home, "work"), ShellKind.Zsh, 300) { Vault = app.Vault, Session = app.SessionId },
            Token);
    }

    [Fact]
    public Task Allow_in_this_terminal_loads_the_stage_and_the_same_shell_loads_again_unasked() =>
        HeadlessSession.On(async () =>
        {
            await using var app = await PromptedApp.StartAsync();
            var reply = LoadAsync(app);
            var window = Assert.IsType<ShellApprovalWindow>(await app.PromptAsync());

            Assert.Equal("ci \u00b7 dev", Text(window, "TitleText"));
            Assert.Equal("1 variable \u00b7 loads them into this shell only", Text(window, "MetaText"));
            Assert.Equal("DEPLOY_KEY", Text(window, "KeysText"));
            Assert.False(window.FindControl<Control>("WarningLine")!.IsVisible, "the editor's warning showed in an ordinary terminal");
            Assert.EndsWith("work", Text(window, "DirectoryText"), StringComparison.Ordinal);
            Assert.Equal("zsh (pid 300) in Terminal", Text(window, "ShellText"));
            Assert.Equal(["Deny", "Allow in this terminal"], Buttons(window).Select(button => button.Content as string));

            await app.ArmAsync();
            Click(window, "AllowOnce");
            var answered = await reply.WaitAsync(_wait, Token);

            Assert.NotNull(answered);
            Assert.Equal(EnvOutcome.Resolved, answered.Set.Outcome);
            Assert.Equal(Sentinel, Assert.Single(answered.Set.Variables).Value);
            await PromptedApp.WithdrawnAsync(window);
            AutomationSurface.AssertNothingExposes(window, Sentinel);

            var again = await LoadAsync(app).WaitAsync(_wait, Token);

            Assert.Equal(EnvOutcome.Resolved, again?.Set.Outcome);
            Assert.Single(app.Windows);
        });

    public static TheoryData<string, EnvOutcome> Refusals => new()
    {
        { "deny", EnvOutcome.Declined },
        { "escape", EnvOutcome.Declined },
        { "close", EnvOutcome.Declined },
        { "timeout", EnvOutcome.Declined },
        { "lock", EnvOutcome.Locked },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public Task Every_way_but_the_allow_loads_nothing_and_takes_the_prompt_down(string how, EnvOutcome outcome) =>
        HeadlessSession.On(async () =>
        {
            await using var app = await PromptedApp.StartAsync();
            var reply = LoadAsync(app);
            var window = await app.PromptAsync();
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

    /// <summary>In an editor's terminal, where an agent can type, Return on the armed prompt's Deny, Tab's first stop, refuses rather than allows, and the allow is not the primary.</summary>
    [Fact]
    public Task In_an_editors_terminal_Deny_is_the_default() =>
        HeadlessSession.On(async () =>
        {
            await using var app = await PromptedApp.StartAsync();
            var reply = LoadAsync(app, _cursor);
            var window = Assert.IsType<ShellApprovalWindow>(await app.PromptAsync());

            Assert.Equal("zsh (pid 300) in Cursor", Text(window, "ShellText"));
            Assert.True(window.FindControl<Control>("WarningLine")!.IsEffectivelyVisible, "nothing said the editor can run agents in its terminal");
            Assert.Equal("Cursor can run agents in its terminal. Allow only if you opened this terminal yourself.", Text(window, "WarningText"));
            var allow = window.FindControl<Button>("AllowOnce")!;
            Assert.DoesNotContain("primary", allow.Classes);

            await app.ArmAsync();
            Tap(window, PhysicalKey.Tab);
            Key(window, PhysicalKey.Enter);
            var answered = await reply.WaitAsync(_wait, Token);

            Assert.Equal(EnvOutcome.Declined, answered?.Set.Outcome);
            Assert.Empty(answered!.Set.Variables);
        });

    /// <summary>Every variable a load brings is named on its card, wrapping in the facts' box rather than cut or counted (THREATS T-65).</summary>
    [Fact]
    public Task Every_variable_the_load_brings_is_named_on_the_card() =>
        HeadlessSession.On(() =>
        {
            string[] names = [.. Enumerable.Range(1, 12).Select(index => $"SERVICE_{index}_API_KEY")];
            var window = new ShellApprovalWindow(new ShellApprovalViewModel(ShellLoadPrompt.For(new EnvPreview("ci", names), "/work", "zsh (pid 300)", "Terminal")));
            window.Show();
            WindowInput.Drain();
            DrawnFrame.Capture(window);
            var text = window.FindControl<TextBlock>("KeysText")!;

            Assert.Equal(string.Join(", ", names), Drawn(window, "KeysText"));
            Assert.Equal(Avalonia.Media.TextTrimming.None, text.TextTrimming);
            Assert.True(text.TextLayout.TextLines.Count > 1, "the names didn't wrap");

            window.Close();
        });

    /// <summary>The lock ends the terminal's grant: after the next unlock the same shell is asked again.</summary>
    [Fact]
    public Task A_lock_ends_the_terminals_grant() =>
        HeadlessSession.On(async () =>
        {
            await using var app = await PromptedApp.StartAsync();
            var reply = LoadAsync(app);
            var window = await app.PromptAsync();
            await app.ArmAsync();
            Click(window, "AllowOnce");
            Assert.Equal(EnvOutcome.Resolved, (await reply.WaitAsync(_wait, Token))?.Set.Outcome);

            app.Authority.Session.Lock(VaultLockReason.Manual);
            await app.UnlockAgainAsync();

            var asked = LoadAsync(app);
            var second = await app.PromptAsync(count: 2);
            Assert.IsType<ShellApprovalWindow>(second);
            Click(second, "Deny");

            Assert.Equal(EnvOutcome.Declined, (await asked.WaitAsync(_wait, Token))?.Set.Outcome);
        });

    private sealed class FakeTree(params ProcessFacts[] processes) : IProcessTree
    {
        public ProcessFacts? Of(int pid) => processes.FirstOrDefault(process => process.Pid == pid);
    }
}
