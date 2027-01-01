using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Keypaste.Core.Agents;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.Views.Cards;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;
using static Keypaste.Desktop.Tests.Session.DesktopApprovalTests;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>A tool that was connected by its name alone, in the app: its first request puts up the question, and the answer decides that request and what its page says.</summary>
[Trait("Level", "Integration")]
public sealed class ToolQuestionTests
{
    private const string _helper = "my-helper";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("Yes", AuditMethod.Prompt, AgentConfirmation.Yes, 2)]
    [InlineData("No", AuditMethod.Prompt, AgentConfirmation.No, 1)]
    [InlineData(null, AuditMethod.Cancelled, AgentConfirmation.NotAsked, 1)]
    public Task The_first_request_asks_once_and_goes_on_as_the_person_answers(string? press, AuditMethod method, AgentConfirmation confirmed, int windows) => HeadlessSession.On(async () =>
    {
        await using var app = await StartAsync();
        await using var bridge = await app.ConnectAsync(_helper);
        var asked = AskAsync(app, bridge);
        var question = Assert.IsType<ToolQuestionWindow>(await app.PromptAsync());

        if (press is null)
        {
            question.Close();
        }
        else
        {
            app.Clock.Advance(PromptWindow.FrontDelay);
            Click(question, press);
        }

        // A yes gives nothing by itself: the request goes on to the card its settings ask for.
        if (windows > 1)
        {
            Click(Assert.IsType<AgentCardWindow>(await app.PromptAsync(windows)), "Deny");
        }

        var reply = (await asked)!;
        Assert.Equal((AuditDecision.Denied, method == AuditMethod.Prompt ? NothingGiven.Method : method, null), (reply.Decision, reply.Method, reply.Value));
        Assert.Equal(windows, app.Windows.Count);
        Assert.Equal(confirmed, app.Authority.StandingOf(_helper)!.Confirmed);
    });

    [Fact]
    public Task A_lock_takes_the_question_away_and_it_is_asked_again_after_the_unlock() => HeadlessSession.On(async () =>
    {
        await using var app = await StartAsync();

        await using (var bridge = await app.ConnectAsync(_helper))
        {
            var asked = AskAsync(app, bridge);
            var question = await app.PromptAsync();
            await app.Authority.Session.LockAsync(VaultLockReason.Manual);
            await PromptedApp.WithdrawnAsync(question);
            Assert.Null((await asked)?.Value);
        }

        await app.UnlockAgainAsync();
        await using var again = await app.ConnectAsync(_helper);
        var second = AskAsync(app, again);
        var card = await app.PromptAsync(2);
        Assert.IsType<ToolQuestionWindow>(card);
        card.Close();
        await second;
    });

    /// <summary>The question is no call's own: it takes its turn after another tool's card and shows though the tool that raised it has hung up.</summary>
    [Fact]
    public Task It_waits_its_turn_and_outlasts_the_call_that_raised_it() => HeadlessSession.On(async () =>
    {
        await using var app = await StartAsync();
        var first = app.Ask();
        var card = await app.PromptAsync();

        using CancellationTokenSource hangUp = new();
        var bridge = await app.ConnectAsync(_helper);
        var asked = AskAsync(app, bridge, hangUp.Token);
        await PromptedApp.UntilAsync(() => ((PromptViewModel)card.DataContext!).HasPlace);
        Assert.Single(app.Windows);
        await hangUp.CancelAsync();
        await bridge.DisposeAsync();

        // The call that hung up ends with an exception or with nothing, whichever its closed pipe comes to first.
        Assert.True(await Record.ExceptionAsync(() => asked) is not null || (await asked)?.Value is null);

        Click(card, "Deny");
        await first;
        var question = Assert.IsType<ToolQuestionWindow>(await app.PromptAsync(2));
        app.Clock.Advance(PromptWindow.FrontDelay);
        Click(question, "Yes");
        await PromptedApp.UntilAsync(() => app.Authority.StandingOf(_helper)!.Confirmed == AgentConfirmation.Yes);
    });

    /// <summary>The key that answered one card is still down as the next one comes, and answers it only once it was let go and pressed again.</summary>
    [Theory]
    [InlineData(PhysicalKey.Enter)]
    [InlineData(PhysicalKey.Escape)]
    public Task A_key_held_from_another_card_does_not_answer_the_next(PhysicalKey key) => HeadlessSession.On(async () =>
    {
        await using var app = await StartAsync();
        var first = app.Ask();
        var card = await app.PromptAsync();
        await using var bridge = await app.ConnectAsync(_helper);
        var asked = AskAsync(app, bridge);
        await PromptedApp.UntilAsync(() => ((PromptViewModel)card.DataContext!).HasPlace);
        await app.ArmAsync();
        card.FindControl<Button>("Deny")!.Focus(NavigationMethod.Tab);
        Hold(card, key);
        await first;

        var question = Assert.IsType<ToolQuestionWindow>(await app.PromptAsync(2));
        Hold(question, key);
        Assert.False(IsAnswered(question));
        await app.ArmAsync();
        question.FindControl<Button>("No")!.Focus(NavigationMethod.Tab);
        Hold(question, key);
        Assert.False(IsAnswered(question));
        question.KeyReleaseQwerty(key, RawInputModifiers.None);
        Hold(question, key);
        Assert.True(IsAnswered(question));
        await asked;
    });

    /// <summary>A card that closes under a key takes that key's release with it, so the person's next Return, after Tab, answers the next card at once.</summary>
    [Fact]
    public Task A_key_let_go_as_its_card_closed_answers_the_next_card() => HeadlessSession.On(async () =>
    {
        await using var app = await StartAsync();
        var first = app.Ask();
        var card = await app.PromptAsync();
        await using var bridge = await app.ConnectAsync(_helper);
        var asked = AskAsync(app, bridge);
        await PromptedApp.UntilAsync(() => ((PromptViewModel)card.DataContext!).HasPlace);
        await app.ArmAsync();
        Hold(card, PhysicalKey.Escape);
        await first;

        var question = await app.PromptAsync(2);
        Tap(question, PhysicalKey.Tab);
        Hold(question, PhysicalKey.Escape);
        Assert.True(IsAnswered(question));
        await asked;
    });

    /// <summary>A No is on the tool's page and is undone there by connecting the tool again, which gives back nothing it was allowed.</summary>
    [Fact]
    public Task A_No_shows_on_the_page_and_connecting_again_undoes_it() => HeadlessSession.On(async () =>
    {
        await using var app = await StartAsync();
        using VaultAgents agents = new(app.Authority, Path.Combine(app.Home, "audit.jsonl"), app.Clock, action => action());
        using AgentTools tools = new(app.Authority.Session, new FakeTools(Path.Combine(app.Home, "computer")).Connector(), () => { });
        using AgentsViewModel screen = new(agents, tools, null, app.Clock, () => { });
        await using var bridge = await app.ConnectAsync(_helper);
        var asked = AskAsync(app, bridge);
        var question = await app.PromptAsync();
        app.Clock.Advance(PromptWindow.FrontDelay);
        Click(question, "No");
        await asked;
        agents.Refresh();
        screen.OpenAgent(_helper);
        screen.Tabs.Chosen = AgentTab.Access;

        var note = Assert.Single(screen.Page!.Notes);
        Assert.Equal("You said this isn’t your my-helper", note.Title);
        Assert.DoesNotContain(screen.Page.Access.Own, row => row.Words.Key == "any-program");
        note.Answers[0].Command!.Execute(null);
        Assert.Equal(("Connect my-helper again", true, true), (screen.Connect!.Title, screen.Connect.ConnectsHere, screen.Connect.WarnsUnchecked));

        await screen.Connect.ConnectHereCommand.ExecuteAsync(null);
        Assert.Null(screen.Sheet);
        Assert.Empty(screen.Page!.Notes);
        Assert.Equal(AgentConfirmation.Yes, app.Authority.StandingOf(_helper)!.Confirmed);

        // Any program is one press on its row, and off again at the next.
        Assert.False(app.Authority.StandingOf(_helper)!.IsAnyProgram);
        foreach (var isAny in new[] { true, false })
        {
            var choice = Row().Choices.Single(each => each.IsChoice && !each.IsChosen);
            await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)choice.Command!).ExecuteAsync(null);
            Assert.Equal((isAny, isAny ? "Gets what you set" : "Asks"), (app.Authority.StandingOf(_helper)!.IsAnyProgram, Row().Value));
        }

        AgentSettingRow Row() => screen.Page!.Access.Own.Single(row => row.Words.Key == "any-program");
    });

    private static async Task<PromptedApp> StartAsync()
    {
        var app = await PromptedApp.StartAsync(keepsUnanswered: true);
        Assert.True(app.Authority.ChangeRules(_helper, rules => rules with { Agents = [.. rules.Agents, new KnownAgent(_helper)] }).Changed);
        return app;
    }

    private static Task<CredentialReply?> AskAsync(PromptedApp app, ApproverClient from, CancellationToken? cancellationToken = null) =>
        from.RequestAsync(app.Credential() with { ClientLabel = _helper }, cancellationToken ?? Token).AsTask();
}
