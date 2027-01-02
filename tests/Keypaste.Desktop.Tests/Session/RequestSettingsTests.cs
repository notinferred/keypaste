using Avalonia.Controls;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.Views.Agents;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Cards;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>From a card to the settings and back: the request is put aside and not answered, and the page tells how it ends.</summary>
[Trait("Level", "UI")]
public sealed class RequestSettingsTests
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public Task The_card_steps_aside_unanswered_before_the_window_and_then_the_page_come() => HeadlessSession.On(async () =>
    {
        using Settings on = new();
        await using var app = await on.StartAsync();
        var asked = app.Ask();
        var card = await app.PromptAsync();

        await on.OpenAsync(card);

        Assert.False(card.IsVisible);
        Assert.False(asked.IsCompleted);
        Assert.Equal(["window, 1 listed", "page"], on.Done);
        Assert.Same(Question(card), Assert.Single(app.Unanswered.All).Question.Question.Ask);
        var notice = on.Screen.Page!.Request!;
        Assert.True(notice.IsWaiting);

        notice.BackToRequestCommand.Execute(null);
        var again = await app.PromptAsync(2);
        Assert.Same(Question(card), Question(again));
        Assert.True(on.Screen.Page.HasRequest);
    });

    [Theory]
    [InlineData("allow", RequestEnd.WentThrough)]
    [InlineData("allow once the call ended", RequestEnd.GoesThroughWhenAskedAgain)]
    [InlineData("never", RequestEnd.Refused)]
    [InlineData("nobody", RequestEnd.RanOut)]
    internal Task Each_end_reaches_the_page(string what, RequestEnd end) => HeadlessSession.On(async () =>
    {
        using Settings on = new();
        await using var app = await on.StartAsync();
        Assert.True(app.Authority.LetAnyProgram(DesktopApprovalTests.Label, isAny: true).Changed);
        var asked = app.Ask();
        await on.OpenAsync(await app.PromptAsync());
        var notice = on.Screen.Page!.Request!;

        if (what.EndsWith("ended", StringComparison.Ordinal))
        {
            await PromptedApp.AdvanceAsync(app.Clock, ApprovalLimits.Default.Window);
            await asked.WaitAsync(_wait, Token);
            Assert.True(notice.IsWaiting);
        }

        if (end == RequestEnd.RanOut)
        {
            // Otherwise nobody at the computer for an hour locks the vault first, which ends it with nothing to tell.
            app.Authority.Session.IdleTimeout = AppVaultSession.MaximumIdleTimeout;
            await PromptedApp.AdvanceAsync(app.Clock, ApprovalLimits.Default.KeptFor);
        }
        else
        {
            Say(app, what == "never" ? AccessRule.Block : AccessRule.Allow);
        }

        await PromptedApp.UntilAsync(() => notice.HasEnded);
        Assert.Equal(
            (end == RequestEnd.WentThrough, end == RequestEnd.Refused, end is RequestEnd.GoesThroughWhenAskedAgain or RequestEnd.RanOut),
            (notice.WentThrough, notice.IsRefused, notice.IsLeftOpen));
        Assert.Equal(end == RequestEnd.RanOut, notice.Title.EndsWith("ran out", StringComparison.Ordinal));
        Assert.Same(notice, on.Screen.Page.Request);

        // The list forgets it too, which takes nothing of how it ended away.
        await PromptedApp.AdvanceAsync(app.Clock, RequestSettings.SaysHowItEnded);
        Assert.Same(notice, on.Screen.Page.Request);
    });

    /// <summary>A request answered on its card or ended by a lock has nothing left to tell.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task An_answer_or_a_lock_takes_the_notice_away(bool isAnswered) => HeadlessSession.On(async () =>
    {
        using Settings on = new();
        await using var app = await on.StartAsync();
        var asked = app.Ask();
        await on.OpenAsync(await app.PromptAsync());
        var page = on.Screen.Page!;

        if (isAnswered)
        {
            page.Request!.BackToRequestCommand.Execute(null);
            var again = await app.PromptAsync(2);
            await app.ArmAsync();
            DesktopApprovalTests.Click(again, "Deny");
            await asked.WaitAsync(_wait, Token);
        }
        else
        {
            app.Authority.Session.Lock(VaultLockReason.Manual);
        }

        await PromptedApp.UntilAsync(() => app.Unanswered.All.Count == 0);
        await PromptedApp.AdvanceAsync(app.Clock, RequestSettings.SaysHowItEnded);
        await PromptedApp.UntilAsync(() => !page.HasRequest);
    });

    [Fact]
    public Task Connect_opens_the_tools_sheet_with_the_request_still_waiting() => HeadlessSession.On(async () =>
    {
        using Settings on = new();
        await using var app = await on.StartAsync();
        on.Sample.Drop(DesktopApprovalTests.Label);
        var asked = app.Ask();
        var card = await app.PromptAsync();

        await on.ConnectAsync(card);

        Assert.False(card.IsVisible);
        Assert.False(asked.IsCompleted);
        Assert.Single(app.Unanswered.All);
        Assert.Equal(["window, 1 listed", "page"], on.Done);
        Assert.Equal((true, DesktopApprovalTests.Label), (on.Screen.Connect!.NamesIt, on.Screen.Connect.Name));
    });

    /// <summary>Where as many wait as can, the card stays up and the page opens without its request.</summary>
    [Fact]
    public Task Where_nothing_more_can_wait_the_card_stays_up() => HeadlessSession.On(async () =>
    {
        using Settings on = new();
        await using var app = await on.StartAsync(keepsUnanswered: false);
        _ = app.Ask();
        var card = await app.PromptAsync();

        await on.OpenAsync(card);

        Assert.True(card.IsVisible);
        Assert.Equal(["window, 0 listed", "page"], on.Done);
        Assert.False(on.Screen.Page!.HasRequest);
    });

    /// <summary>Never for the name a program gives is kept for it alone, is in the log, and refuses what waits.</summary>
    [Fact]
    public Task Never_is_recorded_and_refuses_the_request_that_waits() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync(keepsUnanswered: true);
        var asked = app.Ask();
        var card = await app.PromptAsync();

        Assert.True(app.Authority.NeverLet(DesktopApprovalTests.Label).Changed);

        Assert.Null((await asked.WaitAsync(_wait, Token))!.Value);
        await PromptedApp.WithdrawnAsync(card);
        Assert.Empty(app.Unanswered.All);
        Assert.True(app.Authority.TryRules(out var rules, out _));
        Assert.Equal(DesktopApprovalTests.Label, Assert.Single(rules.Sentences.Access, said => said is { IsDefault: false, Answer: AccessRule.Block }).Who.Name);
        var log = await File.ReadAllTextAsync(KeypasteHome.AuditPath(app.Home), Token);
        Assert.Contains(log.Split('\n'), line => line.Contains("rules-changed", StringComparison.Ordinal) && line.Contains(DesktopApprovalTests.Label, StringComparison.Ordinal));
    });

    /// <summary>Never for a program that gives no name is for all of those, is in the log, and refuses what waits.</summary>
    [Fact]
    public Task Never_for_no_name_is_recorded_and_refuses_the_request_that_waits() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync(keepsUnanswered: true);
        await using var nameless = await app.ConnectAsync(label: null);
        var asked = nameless.RequestAsync(app.Credential() with { ClientLabel = null }, Token).AsTask();
        var card = await app.PromptAsync();
        Assert.Equal(Who.Unnamed, Question(card).Who);

        Assert.True(app.Authority.NeverLetUnnamed().Changed);

        Assert.Null((await asked.WaitAsync(_wait, Token))!.Value);
        await PromptedApp.WithdrawnAsync(card);
        Assert.Contains(SessionAuthority.EveryUnnamed, await File.ReadAllTextAsync(KeypasteHome.AuditPath(app.Home), Token), StringComparison.Ordinal);
    });

    /// <summary>From the card about a switch that is off: kept off it is never asked about again, and turned on in the settings the request itself is asked.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_switch_that_is_off_is_kept_off_or_turned_on_in_the_settings(bool isKeptOff) => HeadlessSession.On(async () =>
    {
        using Settings on = new();
        await using var app = await on.StartAsync(seed: vault => TempVault.Sets(vault, rules => rules with { Sentences = rules.Sentences with { Reading = [] } }));
        var asked = app.Ask();
        var card = await app.PromptAsync();
        Assert.Equal([ScopeKind.ReadValues], Question(card).SwitchesOff);

        if (isKeptOff)
        {
            DesktopApprovalTests.Click(card, "Deny");
            Assert.Null((await asked.WaitAsync(_wait, Token))!.Value);

            // A mere no would have it asked again after its minute.
            await PromptedApp.AdvanceAsync(app.Clock, ApprovalLimits.Default.DenialCooldown);
            Assert.Null((await app.Ask().WaitAsync(_wait, Token))!.Value);
            Assert.Single(app.Windows);
            return;
        }

        await on.OpenAsync(card);
        Assert.Equal(AgentTab.Scope, on.Screen.Tabs.Chosen);
        var notice = on.Screen.Page!.Request!;
        Assert.Equal((true, 1), (notice.IsWaiting, notice.MarkedRows));

        Assert.True(app.Authority.ChangeRules(DesktopApprovalTests.Label, rules => rules with { Sentences = rules.Sentences with { Reading = [new ReadingSentence(AccessStatement.NewId(), Who.AllAgents, IsOn: true)] } }).Changed);

        var read = await app.PromptAsync(2);
        Assert.Equal(AskedFor.Read, Question(read).For);
        await app.ArmAsync();
        DesktopApprovalTests.Click(read, "AllowOnce");
        Assert.Equal(DesktopApprovalTests.Sentinel, (await asked.WaitAsync(_wait, Token))!.Value);
        await PromptedApp.AdvanceAsync(app.Clock, RequestSettings.SaysHowItEnded);
        await PromptedApp.UntilAsync(() => !on.Screen.Page.HasRequest);
    });

    private static AgentAsk Question(Window card) => ((AgentCardViewModel)card.DataContext!).Ask;

    private static void Say(PromptedApp app, AccessRule answer) =>
        Assert.True(app.Authority.ChangeRules(DesktopApprovalTests.Label, rules => rules.SayingIn(app.Authority.Session.Unlocked!, AgentAccessTree.Every, answer, AccessPlace.Everywhere, DesktopApprovalTests.Label)).Changed);

    // The app's window and its Agents screen, over a sample that knows the tool that asks.
    private sealed class Settings : IDisposable
    {
        private RequestSettings? _opens;
        private Task _going = Task.CompletedTask;

        internal List<string> Done { get; } = [];

        internal AgentsSample Sample { get; } = new();

        internal AgentsViewModel Screen { get; private set; } = null!;

        internal async Task<PromptedApp> StartAsync(bool keepsUnanswered = true, Action<Core.Vault>? seed = null)
        {
            var app = await PromptedApp.StartAsync(seed: seed, keepsUnanswered: keepsUnanswered, settings: new CardSettings(question => _going = _opens!.OpenAsync(question), question => _going = _opens!.ConnectAsync(question), _ => default));
            Sample.Set(new ConnectedAgent(DesktopApprovalTests.Label, null, AgentPresence.InSession));
            Screen = new AgentsViewModel(Sample, Sample, null, app.Clock, () => { });
            _opens = new RequestSettings(app.Unanswered, app.Clock, UiThread.Post, () => Done.Add($"window, {app.Unanswered.Aside} listed"), open =>
            {
                Done.Add("page");
                open(Screen);
            });
            return app;
        }

        internal Task OpenAsync(Window card) => GoAsync(((AgentCardViewModel)card.DataContext!).OpenSettingsCommand);

        internal Task ConnectAsync(Window card) => GoAsync(((AgentCardViewModel)card.DataContext!).ConnectCommand);

        private async Task GoAsync(CommunityToolkit.Mvvm.Input.RelayCommand command)
        {
            command.Execute(null);
            await _going;
            WindowInput.Drain();
        }

        public void Dispose()
        {
            Screen?.Dispose();
            Sample.Dispose();
        }
    }
}
