using System.Text.Json;
using System.Text.RegularExpressions;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Clients;
using Keypaste.Core.Home;
using Keypaste.Core.Recent;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Local;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;
using static Keypaste.Desktop.Tests.Session.DesktopApprovalTests;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>A tool set up on this computer gets nothing from a vault it isn't connected in, and one press connects it there.</summary>
[Trait("Level", "Integration")]
public sealed class VaultAgentsTests
{
    private const string _codex = "codex";

    // Nobody can check who made this one on any system, so the test's own program is taken for it.
    private const string _unchecked = "gemini-cli";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public Task A_tool_set_up_here_sees_no_name_until_it_is_connected_in_the_vault_and_none_once_disconnected() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync();
        await using var bridge = await app.ConnectAsync(_unchecked);
        using VaultAgents agents = new(app.Authority, Path.Combine(app.Home, "audit.jsonl"), app.Clock, action => action())
        {
            Tools = [SetUpFor(_unchecked, "mcp", "--all-vaults", "--client-label", _unchecked)],
        };

        Assert.Equal([_unchecked], agents.NotConnectedHere);
        Assert.Empty(await NamesAsync());

        var before = agents.Current.Sentences;
        Assert.Null(await agents.ConnectAsync(_unchecked, access => access.Sentences));
        Assert.Empty(agents.NotConnectedHere);
        Assert.Equal(before.Access, agents.Current.Sentences.Access);
        Assert.NotEmpty(await NamesAsync());

        Assert.Null(await agents.DisconnectAsync(_unchecked));
        Assert.Equal([_unchecked], agents.NotConnectedHere);
        Assert.Empty(await NamesAsync());

        async Task<IReadOnlyList<ListedEntry>> NamesAsync() =>
            (await bridge.ListAsync(new NamesRequest([]) { ClientLabel = _unchecked, Vault = app.Vault, Session = app.SessionId, Waits = false }, Token))!.Names;
    });

    /// <summary>What all agents may read without asking reaches a second tool only once the person picks it, and one that asks each time reads nothing, as a new one, also after a lock and whatever all agents get later.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_second_tool_reads_without_asking_only_where_the_person_picks_the_same(bool isTheSame) => HeadlessSession.On(async () =>
    {
        const string tool = _unchecked;
        await using var app = await PromptedApp.StartAsync();
        using VaultAgents agents = new(app.Authority, Path.Combine(app.Home, "audit.jsonl"), app.Clock, action => action())
        {
            Tools = [SetUpFor(tool, "mcp", "--all-vaults", "--client-label", tool)],
        };
        using AgentTools tools = new(app.Authority.Session, new FakeTools(Path.Combine(app.Home, "computer")).Connector(), () => { });
        using AgentsViewModel screen = new(agents, tools, null, app.Clock, () => { });
        AgentAccessTree all = new(agents, Who.AllAgents, agents.Contents, app.Clock.GetUtcNow());
        Assert.Null(await screen.SaveAsync(all.Change(all.Top().Single(row => row.Kind == AccessNodeKind.ReadValues), AccessRule.Allow).Write));
        Assert.NotNull((await app.Ask())!.Value);

        screen.OpenConnect(tool);
        var sheet = screen.Connect!;
        Assert.True(sheet.ConnectsHere);
        Assert.Equal(["Read values without asking: Everything it can see, until Gemini CLI quits", "Find by a search: Everything outside projects", "Read values into the conversation"], sheet.More);
        Assert.True(sheet.MoreTiles[0].IsTaken);
        Assert.Contains("asks each time until you allow it something while it is open", sheet.UncheckedWarning, StringComparison.Ordinal);
        await using var bridge = await app.ConnectAsync(tool);
        Assert.Equal((AuditMethod.NotConnected, null), Said(await AskAsync(bridge)));

        if (isTheSame)
        {
            sheet.MoreTiles[1].IsTaken = true;
        }

        await sheet.ConnectHereCommand.ExecuteAsync(null);
        Assert.Null(screen.Sheet);
        Assert.Contains(agents.Agents, agent => agent.Name == tool);

        // Nobody can check it, so it asks whatever was picked, as the sheet said, until the person says which program they mean.
        await (isTheSame ? AsksAsync(bridge) : ReadsAsync(bridge));
        Assert.Null(await agents.LetAnyProgramAsync(tool, isAny: true));
        await ReadsAsync(bridge);

        // The first tool keeps what it had, and an unlock changes neither.
        Assert.NotNull((await app.Ask())!.Value);
        await app.Authority.Session.LockAsync(VaultLockReason.Manual);
        await app.UnlockAgainAsync();
        agents.Refresh();
        Assert.Null(await agents.SaveAsync(access => access.With(new AccessSentence(AccessStatement.NewId(), Who.AllAgents, AccessActions.Read, new AccessPlace { Vault = access.Vault }, null, AccessRule.Allow))));
        await using var again = await app.ConnectAsync(tool);
        await ReadsAsync(again);
        Assert.NotNull((await app.Ask())!.Value);

        async Task ReadsAsync(ApproverClient from)
        {
            var cards = app.Windows.Count;
            Assert.Equal(isTheSame, (await AskAsync(from))!.Value is not null);
            Assert.Equal(cards, app.Windows.Count);
        }

        async Task AsksAsync(ApproverClient from)
        {
            var cards = app.Windows.Count;
            var asked = AskAsync(from);
            Click(await app.PromptAsync(cards + 1), "Deny");
            Assert.Null((await asked)!.Value);

            // A refusal holds the same value back from everyone for a minute.
            await PromptedApp.AdvanceAsync(app.Clock, ApprovalLimits.Default.DenialCooldown);
        }

        Task<CredentialReply?> AskAsync(ApproverClient from) => from.RequestAsync(app.Credential() with { ClientLabel = tool }, Token).AsTask();

        static (AuditMethod, string?) Said(CredentialReply? reply) => (reply!.Method, reply.Value?.ToString());
    });

    /// <summary>Without asking chosen for the run a page showed is kept for no other, though the page hasn't heard of the other yet; what refuses is for any.</summary>
    [Fact]
    public Task What_was_chosen_for_one_run_is_kept_for_no_other() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync();
        using VaultAgents agents = new(app.Authority, Path.Combine(app.Home, "audit.jsonl"), app.Clock, action => action());
        Assert.Null(await agents.ConnectAsync(_unchecked, access => access.Sentences));

        // An Allow could be kept now, only not for the run the page showed.
        Assert.Null(await agents.LetAnyProgramAsync(_unchecked, isAny: true));
        var now = agents.Agents.Single(agent => agent.Name == _unchecked).Standing!;
        var earlier = now with { Allows = AllowHolds.ForThisRun, IsAnyProgram = false, NextRun = new InputPeer(4001, 1, null) };

        Assert.Equal(Strings.NotChangedToolStartedAgain, await agents.SaveAsync(Saying(AccessRule.Allow), earlier));
        Assert.DoesNotContain(agents.Current.Sentences.Access, sentence => sentence is { IsDefault: false, Answer: AccessRule.Allow } && sentence.Who == Who.Agent(_unchecked));
        Assert.Null(await agents.SaveAsync(Saying(AccessRule.Block), earlier));
        Assert.Null(await agents.SaveAsync(Saying(AccessRule.Allow), now));
        Assert.Contains(agents.Current.Sentences.Access, sentence => sentence.Answer == AccessRule.Allow && sentence.Who == Who.Agent(_unchecked));

        static Func<LinkedAccess, AccessSentences> Saying(AccessRule answer) =>
            access => access.With(new AccessSentence(AccessStatement.NewId(), Who.Agent(_unchecked), AccessActions.Use, new AccessPlace { Vault = access.Vault }, null, answer));
    });

    /// <summary>A tool set up without a name needs no connecting, and is asked about where all agents aren't.</summary>
    [Fact]
    public Task A_tool_without_a_name_is_asked_about_whatever_all_agents_read() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync();
        await using var bridge = await app.ConnectAsync(label: null);
        using VaultAgents agents = new(app.Authority, Path.Combine(app.Home, "audit.jsonl"), app.Clock, action => action());
        Assert.Null(await agents.SaveAsync(access => access.With(new AccessSentence(AccessStatement.NewId(), Who.AllAgents, AccessActions.Read, new AccessPlace { Vault = access.Vault }, null, AccessRule.Allow))));
        var asked = bridge.RequestAsync(app.Credential() with { ClientLabel = null }, Token).AsTask();
        Click(await app.PromptAsync(), "Deny");
        Assert.Null((await asked)!.Value);
    });

    /// <summary>A change that finds more than was shown connects nothing.</summary>
    [Fact]
    public Task A_tool_that_would_get_more_than_was_shown_is_not_connected() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync();
        await using var bridge = await app.ConnectAsync(_codex);
        using VaultAgents agents = new(app.Authority, Path.Combine(app.Home, "audit.jsonl"), app.Clock, action => action());
        Assert.Equal(Strings.WhatItWouldGetHasChanged, await agents.ConnectAsync(_codex, _ => null));
        Assert.DoesNotContain(agents.Agents, agent => agent.Name == _codex);
        Assert.Equal(AuditMethod.NotConnected, (await bridge.RequestAsync(app.Credential() with { ClientLabel = _codex }, Token))!.Method);
    });

    /// <summary>While the vault's settings can't be used a tool is connected to nothing, so there is nothing to choose.</summary>
    [Fact]
    public Task A_vault_whose_rules_are_gone_connects_no_second_tool() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync();
        using VaultAgents agents = new(app.Authority, Path.Combine(app.Home, "audit.jsonl"), app.Clock, action => action())
        {
            Tools = [SetUp("mcp", "--all-vaults", "--client-label", _codex)],
        };
        Assert.Null(await agents.SaveAsync(access => access.With(new AccessSentence(AccessStatement.NewId(), Who.AllAgents, AccessActions.Read, new AccessPlace { Vault = access.Vault }, null, AccessRule.Allow))));
        File.Delete(AgentRulesFile.For(app.Home, VaultIdentity.Of(app.Home, app.Vault)).Path);
        agents.Refresh();
        using AgentTools tools = new(app.Authority.Session, new FakeTools(Path.Combine(app.Home, "computer")).Connector(), () => { });
        using AgentsViewModel screen = new(agents, tools, null, app.Clock, () => { });
        screen.OpenConnect(_codex);
        Assert.False(screen.Connect!.OffersMore);
        await screen.Connect.ConnectHereCommand.ExecuteAsync(null);
        Assert.NotEmpty(screen.Connect!.Problem);
        Assert.DoesNotContain(agents.Agents, agent => agent.Name == _codex);
    });

    /// <summary>A lock can land at any step of reading a vault's agents, and what was read by then is told.</summary>
    [Fact]
    public Task A_lock_while_agents_are_read_leaves_the_reading_whole() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync();
        var log = Path.Combine(app.Home, "audit.jsonl");
        var asked = 0;

        // The time is asked for once the vault's access has been read.
        using VaultAgents agents = new(app.Authority, log, new ClockThatTells(() =>
        {
            asked++;
            app.Authority.Session.Lock(VaultLockReason.Idle);
        }), action => action());

        Assert.NotEqual(0, asked);
        Assert.False(app.Authority.Session.IsUnlocked);
        Assert.Single(agents.Agents);
    });

    /// <summary>An agent's page asks again for what other sentences reach, which a lock can come before.</summary>
    [Fact]
    public Task Agents_read_before_a_lock_still_answer_what_other_sentences_reach() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync();
        using VaultAgents agents = new(app.Authority, Path.Combine(app.Home, "audit.jsonl"), app.Clock, action => action());
        var reach = agents.Read(agents.Current.Sentences);
        app.Authority.Session.Lock(VaultLockReason.Idle);

        Assert.Equal(reach.Sentences, agents.Read(agents.Current.Sentences).Sentences);
    });

    private sealed class ClockThatTells(Action asked) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow()
        {
            asked();
            return base.GetUtcNow();
        }
    }

    /// <summary>With the rules' file gone, a connected agent asks and the note says which Nevers went with it; with no agent known, it says to connect them again.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_vault_whose_rules_are_gone_says_what_its_agents_get_and_that_its_nevers_are_gone(bool isKnown) => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync();
        using VaultAgents agents = new(app.Authority, Path.Combine(app.Home, "audit.jsonl"), app.Clock, action => action());
        Assert.Null(await agents.ConnectAsync(_codex, access => access.With(new AccessSentence(AccessStatement.NewId(), Who.Agent(_codex), AccessActions.Use, new AccessPlace { Vault = access.Vault }, null, AccessRule.Block))));
        Assert.Empty(agents.RulesProblem);

        File.Delete(AgentRulesFile.For(app.Home, VaultIdentity.Of(app.Home, app.Vault)).Path);

        if (!isKnown)
        {
            File.Delete(Path.Combine(Path.GetDirectoryName(KeypasteHome.HomeIdPath(app.Home))!, "agent-connections.json"));
        }

        agents.Refresh();

        Assert.Equal(isKnown, agents.Agents.Any(agent => agent.Name == _codex));
        Assert.Equal(isKnown, agents.Agents.Count > 0);
        Assert.StartsWith(isKnown ? Strings.KeypasteIgnoresAndAsksAboutEverything : Strings.KeypasteIgnoresAndConnectsNone, agents.RulesProblem, StringComparison.Ordinal);
        Assert.Contains(Strings.NeversInItAreGone, agents.RulesProblem, StringComparison.Ordinal);
        Assert.Equal(!isKnown, agents.RulesProblem.EndsWith(Strings.ThenConnectYourToolsAgain, StringComparison.Ordinal));
    });

    /// <summary>Under an older copy of the vault the Nevers of its newer rules hold, so none is said to be gone.</summary>
    [Fact]
    public async Task An_older_copy_of_the_vault_says_it_asks_and_keeps_its_nevers()
    {
        using var fixture = new TempVault();
        var older = fixture.Path_ + ".older";
#pragma warning disable CA2000
        using var authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, TimeProvider.System, home: fixture.Home), approverOverride: null, () => new NobodyToAsk());
#pragma warning restore CA2000
        Unlock();

        using (var first = Agents())
        {
            Assert.Null(await first.ConnectAsync(_codex, access => access.Sentences));
            File.Copy(fixture.Path_, older);
            Assert.Null(await first.SaveAsync(access => access.With(new AccessSentence(AccessStatement.NewId(), Who.Agent(_codex), AccessActions.Use, new AccessPlace { Vault = access.Vault }, null, AccessRule.Block))));
        }

        await authority.Session.LockAsync(VaultLockReason.Manual);
        File.Copy(older, fixture.Path_, overwrite: true);
        Unlock();

        using var agents = Agents();
        Assert.StartsWith(Strings.KeypasteIgnoresItsAgentSettings, agents.RulesProblem, StringComparison.Ordinal);
        Assert.DoesNotContain(Strings.NeversInItAreGone, agents.RulesProblem, StringComparison.Ordinal);
        Assert.Contains(agents.Current.Sentences.Access, sentence => sentence is { Answer: AccessRule.Block, Actions: AccessActions.Use });

        VaultAgents Agents() => new(authority, Path.Combine(fixture.Home, "audit.jsonl"), TimeProvider.System, action => action());

        void Unlock()
        {
            using var master = TempVault.Secret(TempVault.Password);
            Assert.Equal(UnlockOutcome.Opened, authority.Session.TryUnlock(fixture.Path_, master.Value));
        }
    }

    [Fact]
    public Task A_tool_that_reaches_another_vault_or_asks_under_another_name_still_has_to_be_set_up() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync();
        using VaultAgents agents = new(app.Authority, Path.Combine(app.Home, "audit.jsonl"), app.Clock, action => action());
        agents.Tools = [SetUp("mcp", "--vault", Path.Combine(app.Home, "other.kdbx"), "--client-label", _codex)];
        Assert.Empty(agents.NotConnectedHere);
        agents.Tools = [SetUp("mcp", "--all-vaults", "--client-label", "mine")];
        Assert.Empty(agents.NotConnectedHere);
        agents.Tools = [SetUp("mcp", "--vault", app.Vault, "--client-label", _codex)];
        Assert.Equal([_codex], agents.NotConnectedHere);
    });

    [Fact]
    public Task Disconnecting_ends_what_it_may_do_without_asking_and_keeps_what_it_never_may() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync();
        using VaultAgents agents = new(app.Authority, Path.Combine(app.Home, "audit.jsonl"), app.Clock, action => action());
        var who = Who.Agent(_unchecked);
        Assert.Null(await agents.ConnectAsync(_unchecked, access => access.Sentences));

        // No run of it is connected, which no system lets a tool nobody can check be allowed something for.
        Assert.Null(await agents.LetAnyProgramAsync(_unchecked, isAny: true));
        Assert.Null(await agents.SaveAsync(access => access.With(Answer(access, AccessActions.Use, AccessRule.Allow))));
        Assert.Null(await agents.SaveAsync(access => access.With(Answer(access, AccessActions.Read, AccessRule.Block))));

        var connections = Path.Combine(Path.GetDirectoryName(KeypasteHome.HomeIdPath(app.Home))!, "agent-connections.json");
        var connected = await File.ReadAllTextAsync(connections, Token);

        Assert.Null(await agents.DisconnectAsync(_unchecked));
        Assert.NotEqual(connected, await File.ReadAllTextAsync(connections, Token));

        var left = agents.Current.Sentences.Access.Where(sentence => sentence.Who == who).ToList();
        Assert.Equal([AccessRule.Block], left.Select(sentence => sentence.Answer));

        Assert.Null(await agents.ConnectAsync(_unchecked, access => access.Sentences));
        Assert.DoesNotContain(agents.Current.Sentences.Access, sentence => sentence.Answer == AccessRule.Allow && !sentence.IsDefault);

        AccessSentence Answer(LinkedAccess access, AccessActions actions, AccessRule answer) =>
            new(AccessStatement.NewId(), who, actions, new AccessPlace { Vault = access.Vault }, null, answer);
    });

    /// <summary>In a read-only vault every choice is refused once, with the reason; what was set holds, a yes on the card is for this time, and disconnecting still ends what a tool gets.</summary>
    [Fact]
    public Task A_read_only_vault_says_why_nothing_changes_and_still_lets_a_tool_go() => HeadlessSession.On(async () =>
    {
        const string Why = "Not changed: the vault file is read-only";
        await using var app = await PromptedApp.StartAsync();
        await using var bridge = await app.ConnectAsync(_unchecked);
        using VaultAgents agents = new(app.Authority, Path.Combine(app.Home, "audit.jsonl"), app.Clock, action => action());
        Assert.Null(await agents.ConnectAsync(_unchecked, access => access.With(Never(access, AccessActions.Use))));
        Assert.Null(agents.WhyNotKept);

        using var mark = ReadOnlyMark.Put(ReadOnlyMark.File, app.Vault);

        Assert.Equal(Why, agents.WhyNotKept);
        Assert.Equal(Why, await agents.SaveAsync(access => access.With(Never(access, AccessActions.Read))));
        Assert.Equal(Why, await agents.ConnectAsync("cursor", access => access.Sentences));
        Assert.Empty(agents.RulesProblem);
        Assert.DoesNotContain(agents.Agents, agent => agent.Name == "cursor");
        Assert.Equal(AuditMethod.OutOfScope, (await RunAsync()).Method);

        Assert.Null(await agents.DisconnectAsync(_unchecked));
        Assert.DoesNotContain(agents.Agents, agent => agent.Name == _unchecked);
        Assert.Equal(AuditMethod.NotConnected, (await RunAsync()).Method);
        Assert.Empty(app.Windows);

        async Task<RunReply> RunAsync() => (await bridge.ReleaseRunAsync(app.Run() with { ClientLabel = _unchecked }, Token))!;

        AccessSentence Never(LinkedAccess access, AccessActions actions) => new(AccessStatement.NewId(), Who.Agent(_unchecked), actions, new AccessPlace { Vault = access.Vault }, null, AccessRule.Block);
    });

    public static TheoryData<string> Tools => [.. McpClientCatalog.All.Select(client => client.Id), "My-Agent"];

    /// <summary>A Never set on a tool's page refuses the request that tool then sends, under the name keypaste sets it up with; one set up by hand has the name the person gave it. Where the maker can be checked, the test's program isn't the tool and is told only that nothing here is for it, so the log says why.</summary>
    [Theory]
    [MemberData(nameof(Tools))]
    public Task A_Never_set_on_the_page_refuses_that_tools_request(string name) => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync();
        using VaultAgents agents = new(app.Authority, Path.Combine(app.Home, "audit.jsonl"), app.Clock, action => action());
        using AgentTools tools = new(app.Authority.Session, new FakeTools(Path.Combine(app.Home, "computer")).Connector(), () => { });
        var label = Regex.Match(tools.PlanByHand(name).Plan!.Lines, "--client-label[\"',\\s]+([\\w-]+)").Groups[1].Value;
        Assert.Null(await agents.ConnectAsync(name, access => access.Sentences));

        using AgentsViewModel screen = new(agents, tools, null, app.Clock, () => { });
        screen.OpenAgent(name);
        screen.Tabs.Chosen = AgentTab.Access;
        screen.Page!.Access.OverrideChoices[0].Command!.Execute(null);
        var sheet = screen.AddPlaces!;

        var places = sheet.Rows.Where(row => row.Name.StartsWith("ci", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(places);

        foreach (var row in places)
        {
            row.Toggle();
        }

        sheet.Answer.Choices.Single(choice => choice.Label == "Never").Command!.Execute(null);
        sheet.AddCommand.Execute(null);
        Assert.Null(screen.Sheet);
        Assert.Empty(screen.Problem);
        Assert.Equal(places.Count, screen.Page.Access.Own.Count(row => row.Spoken.EndsWith(": Never", StringComparison.Ordinal)));

        await using var bridge = await app.ConnectAsync(label);
        var reply = await bridge.ReleaseRunAsync(app.Run() with { ClientLabel = label }, Token);

        Assert.Equal(ToolMaker.CheckedHere(label) is null ? AuditMethod.OutOfScope : UnnamedRefusal.Method, reply!.Method);
        Assert.True(AuditReader.TryRead(KeypasteHome.AuditPath(app.Home), out var entries, out _, out var error), error);
        Assert.Equal((AuditTools.Run, "out-of-scope"), (entries[^1].Tool, entries[^1].Method));
        Assert.Empty(reply.Set.Variables);
        Assert.Empty(app.Windows);
    });

    /// <summary>A read follows a moved vault as soon as the move is confirmed, even on a page already open.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public Task Confirming_a_move_brings_back_the_agents_earlier_read(bool isMoved, bool restoreBackup) => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync();
        var path = KeypasteHome.AuditPath(app.Home);
        var item = new EntryName("env/ci", "DEPLOY_KEY");
        string original;
        using (var first = Agents())
        {
            Assert.Null(await first.SaveAsync(access => access.With(new AccessSentence(AccessStatement.NewId(), Who.AllAgents, AccessActions.Read, new AccessPlace { Vault = access.Vault }, null, AccessRule.Allow))));
            original = Assert.IsType<string>(first.Current.Vault);
            Assert.NotNull((await app.Ask())!.Value);
            first.Refresh();
            Assert.Equal(["Read DEPLOY_KEY"], Says(first));
            Assert.Equal(original, Last(AuditTools.Credential).VaultId);
        }

        await app.Authority.Session.LockAsync(VaultLockReason.Manual);
        var moved = Path.Combine(app.Home, "moved.kdbx");
        var backup = restoreBackup ? File.ReadAllBytes(app.Vault) : null;
        if (isMoved)
        {
            File.Move(app.Vault, moved);
        }
        else
        {
            File.Copy(app.Vault, moved);
        }

        Unlock(moved);
        using (var agents = Agents())
        using (var activity = new EntryActivitySource(app.Authority, path, app.Authority.Session.Identity!.Key, app.Clock))
        {
            Assert.NotNull(agents.Moved);
            Assert.Empty(Says(agents));
            Assert.Null(activity.Current!.Use(item).LastUsed);
            RecordChange();
            Assert.Null(Last(AuditTools.KindChange).VaultId);

            Assert.Null(await agents.SettleMoveAsync(isMoved));
            activity.Refresh();
            var kept = Assert.IsType<string>(agents.Current.Vault);
            Assert.Equal(isMoved, string.Equals(original, kept, StringComparison.Ordinal));
            Assert.Equal(isMoved ? ["Read DEPLOY_KEY"] : Array.Empty<string>(), Says(agents));
            Assert.Equal(isMoved ? AppClock.Start : (DateTimeOffset?)null, activity.Current!.Use(item).LastUsed);
            RecordChange();
            Assert.Equal(kept, Last(AuditTools.KindChange).VaultId);
        }

        if (isMoved)
        {
            await app.Authority.Session.LockAsync(VaultLockReason.Manual);
            if (backup is not null)
            {
                File.WriteAllBytes(app.Vault, backup);
            }
            else
            {
                using var replacement = ClaimedVault.Create(app.Vault, TempVault.Password);
                replacement.AddEntry(new Core.VaultEntry { GroupPath = item.GroupPath, Title = item.Title, Password = "another" });
                replacement.Save();
            }

            Unlock(app.Vault);
            using var fresh = Agents();
            Assert.Empty(Says(fresh));
            using var activity = new EntryActivitySource(app.Authority, path, app.Authority.Session.Identity!.Key, app.Clock);
            Assert.Null(activity.Current!.Use(item).LastUsed);
            if (restoreBackup)
            {
                Assert.NotNull(fresh.Moved);
                RecordChange();
                Assert.Null(Last(AuditTools.KindChange).VaultId);
                Assert.Null(await fresh.SettleMoveAsync(false));
                var copy = Assert.IsType<string>(fresh.Current.Vault);
                Assert.NotEqual(original, copy);
                RecordChange();
                Assert.Equal(copy, Last(AuditTools.KindChange).VaultId);
                activity.Refresh();
                Assert.Null(activity.Current!.Use(item).LastUsed);
                Assert.Empty(Says(fresh));
            }
        }

        VaultAgents Agents() => new(app.Authority, path, app.Clock, action => action());

        void Unlock(string file)
        {
            using var master = TempVault.Secret(TempVault.Password);
            Assert.Equal(UnlockOutcome.Opened, app.Authority.Session.TryUnlock(file, master.Value));
        }

        void RecordChange() => Assert.True(app.Authority.Session.RecordKindChange(item, ItemKind.Login, [], confirmed: true));

        AuditEntry Last(string tool)
        {
            Assert.True(AuditReader.TryRead(path, out var lines, out var unreadable, out var problem), problem);
            Assert.Equal(0, unreadable);
            var last = lines.Last(line => line.Tool == tool);
            Assert.Equal(app.Authority.Session.Identity!.Key, last.Vault);
            return last;
        }
    });

    /// <summary>The agents page can settle the earlier vault even if only the settings remain at the new path.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Both_answers_are_available_when_only_the_original_vault_is_left(bool movedBack) => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync();
        var session = app.Authority.Session;
        var second = Path.Combine(app.Home, "second.kdbx");
        string id;
        using (var first = Agents())
        {
            Assert.Null(await first.SaveAsync(access => access.Sentences));
            id = Assert.IsType<string>(first.Current.Vault);
        }

        await session.LockAsync(VaultLockReason.Manual);
        File.Copy(app.Vault, second);
        Unlock(second);
        using (var there = Agents())
        {
            Assert.Null(await there.SettleMoveAsync(true));
            Assert.Equal(id, there.Current.Vault);
        }

        await session.LockAsync(VaultLockReason.Manual);
        File.Delete(second);
        Unlock(app.Vault);
        using var original = Agents();
        Assert.NotNull(original.Moved);
        Assert.Null(original.Current.Vault);
        Assert.Null(await original.SettleMoveAsync(movedBack));
        Assert.Null(original.Moved);
        Assert.Equal(movedBack, id == Assert.IsType<string>(original.Current.Vault));
        Assert.Null(await original.SaveAsync(access => access.Sentences));

        VaultAgents Agents() => new(app.Authority, KeypasteHome.AuditPath(app.Home), app.Clock, action => action());

        void Unlock(string path)
        {
            using var master = TempVault.Secret(TempVault.Password);
            Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(path, master.Value));
        }
    });

    /// <summary>A screen can finish reading the previous unlock after a new one has kept its ID.</summary>
    [Fact]
    public Task A_read_borrowed_before_lock_cannot_change_the_next_unlocks_id() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync();
        var session = app.Authority.Session;
        using var borrowed = session.Read();
        await session.LockAsync(VaultLockReason.Manual);
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(app.Vault, master.Value));
        using var agents = new VaultAgents(app.Authority, KeypasteHome.AuditPath(app.Home), app.Clock, action => action());
        Assert.Null(await agents.SaveAsync(access => access.Sentences));
        var writing = session.Lifetime!.RulesWrite;
        var key = session.Identity!.Key;
        var id = Assert.IsType<string>(writing.KeptAccessId(key));

        _ = session.ReadAgentRules(borrowed.Vault!);

        Assert.Equal(id, writing.KeptAccessId(key));
    });

    [Fact]
    public Task Changing_the_master_password_keeps_the_vaults_activity() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync(seed: vault => Assert.True(AuditCheckpoint.WriteNewKey(vault)));
        var session = app.Authority.Session;
        var path = KeypasteHome.AuditPath(app.Home);
        var key = session.Identity!.Key;
        using (var agents = new VaultAgents(app.Authority, path, app.Clock, action => action()))
        {
            Assert.Null(await agents.SaveAsync(access => access.Sentences));
        }

        var writing = session.Lifetime!.RulesWrite;
        var kept = Assert.IsType<string>(writing.KeptAccessId(key));
        using var current = TempVault.Secret(TempVault.Password);
        using var next = TempVault.Secret("a-later-master-password");
        Assert.Equal(AccessChangeOutcome.Changed, session.ChangeAccess(current.Value, new Core.VaultAccessChange(true, Core.AccessKeyfileChange.Keep), next.Value, next.Value).Outcome);
        Assert.Same(writing, session.Lifetime!.RulesWrite);
        Assert.Equal(kept, writing.KeptAccessId(key));
        Assert.True(session.RecordKindChange(new EntryName("env/ci", "DEPLOY_KEY"), ItemKind.Login, [], confirmed: true));
        Assert.True(AuditReader.TryRead(path, out var lines, out _, out var problem), problem);
        Assert.Equal(kept, Assert.Single(lines, line => line.Tool == AuditTools.KindChange).VaultId);

        await session.LockAsync(VaultLockReason.Manual);
        using var last = JsonDocument.Parse(File.ReadLines(path).Last());
        Assert.Equal(AuditLineSignature.LockedTool, last.RootElement.GetProperty("tool").GetString());
        Assert.Equal(kept, last.RootElement.GetProperty("vault_id").GetString());
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Reloading_another_file_at_the_same_path_cannot_lend_it_the_open_vaults_id(bool lockImmediately) => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync(seed: vault => Assert.True(AuditCheckpoint.WriteNewKey(vault)));
        var session = app.Authority.Session;
        var path = KeypasteHome.AuditPath(app.Home);
        var key = session.Identity!.Key;
        using (var agents = new VaultAgents(app.Authority, path, app.Clock, action => action()))
        {
            Assert.Null(await agents.SaveAsync(access => access.Sentences));
        }

        var writing = session.Lifetime!.RulesWrite;
        var id = Assert.IsType<string>(writing.KeptAccessId(key));
        Assert.Equal(ReloadOutcome.Reloaded, session.Reload().Outcome);
        Assert.Same(writing, session.Lifetime!.RulesWrite);
        Assert.Equal(id, writing.KeptAccessId(key));
        var item = new EntryName("env/ci", "DEPLOY_KEY");
        Assert.True(session.RecordKindChange(item, ItemKind.Login, [], confirmed: true));

        var replacement = Path.Combine(app.Home, "another.kdbx");
        using (var fresh = ClaimedVault.Create(replacement, TempVault.Password))
        {
            fresh.AddEntry(new Core.VaultEntry { GroupPath = "env/ci", Title = "DEPLOY_KEY", Password = "another" });
            fresh.Save();
        }

        File.Move(replacement, app.Vault, overwrite: true);
        Assert.Equal(ReloadOutcome.Reloaded, session.Reload().Outcome);
        Assert.Same(writing, session.Lifetime!.RulesWrite);
        Assert.Null(writing.KeptAccessId(key));
        if (lockImmediately)
        {
            await session.LockAsync(VaultLockReason.Manual);
        }
        else
        {
            Assert.True(session.RecordKindChange(item, ItemKind.Login, [], confirmed: true));
        }

        Assert.True(AuditReader.TryRead(path, out var lines, out _, out var problem), problem);
        Assert.Equal(id, lines.First(line => line.Tool == AuditTools.KindChange).VaultId);
        using var last = JsonDocument.Parse(File.ReadLines(path).Last());
        Assert.Equal(lockImmediately ? AuditLineSignature.LockedTool : AuditTools.KindChange, last.RootElement.GetProperty("tool").GetString());
        Assert.Equal(key, last.RootElement.GetProperty("vault").GetString());
        Assert.False(last.RootElement.TryGetProperty("vault_id", out _));
    });

    /// <summary>A vault at another path asks which it is, naming where it was while keypaste still lists that, and the answer settles what its agents may do.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task A_vault_at_another_path_asks_whether_it_moved_and_keeps_what_the_answer_says(bool isMoved, bool isListed)
    {
        using var fixture = new TempVault();
        var now = Path.Combine(Directory.CreateDirectory(Path.Combine(fixture.Home, "elsewhere")).FullName, Path.GetFileName(fixture.Path_));
#pragma warning disable CA2000
        using var authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, TimeProvider.System, home: fixture.Home), approverOverride: null, () => new NobodyToAsk());
#pragma warning restore CA2000
        Unlock(fixture.Path_);

        using (var first = Agents())
        {
            Assert.Null(first.Moved);
            Assert.Null(await first.ConnectAsync(_unchecked, access => access.Sentences));
            Assert.Null(await first.LetAnyProgramAsync(_unchecked, isAny: true));
            Assert.Null(await first.SaveAsync(access => access.With(new AccessSentence(AccessStatement.NewId(), Who.Agent(_unchecked), AccessActions.Use, new AccessPlace { Vault = access.Vault }, null, AccessRule.Allow))));
        }

        await authority.Session.LockAsync(VaultLockReason.Manual);
        File.Copy(fixture.Path_, now);
        RecentVaults.Save(KeypasteHome.RecentPath(fixture.Home), isListed ? RecentVaults.Remember([], fixture.Path_, DateTimeOffset.UtcNow, null) : []);
        Unlock(now);

        using var agents = Agents();
        Assert.Equal(new MovedVault(Path.GetFileNameWithoutExtension(now), isListed ? fixture.Path_ : null, now), agents.Moved);
        Assert.Empty(Allowed());

        Assert.Null(await agents.SettleMoveAsync(isMoved));
        Assert.Null(agents.Moved);
        Assert.Empty(agents.RulesProblem);
        Assert.Equal(isMoved ? 1 : 0, Allowed().Count);
        Assert.Null(await agents.SaveAsync(access => access.Sentences));

        VaultAgents Agents() => new(authority, Path.Combine(fixture.Home, "audit.jsonl"), TimeProvider.System, action => action());

        List<AccessSentence> Allowed() => [.. agents.Current.Sentences.Access.Where(sentence => sentence is { Answer: AccessRule.Allow, Actions: AccessActions.Use })];

        void Unlock(string path)
        {
            using var master = TempVault.Secret(TempVault.Password);
            Assert.Equal(UnlockOutcome.Opened, authority.Session.TryUnlock(path, master.Value));
        }
    }

    /// <summary>What an agent did today says "Not answered" once a request nobody answered has ended, and nothing of it while it waits.</summary>
    [Fact]
    public Task A_request_nobody_answered_is_told_once_it_has_ended() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync(keepsUnanswered: true);
        using VaultAgents agents = new(app.Authority, Path.Combine(app.Home, "audit.jsonl"), app.Clock, action => action());
        await UnansweredAsync(app);
        agents.Refresh();
        Assert.Empty(Says(agents));

        app.Clock.Advance(OpenQuestion.KeptFor);
        agents.Refresh();
        Assert.Equal(["Not answered DEPLOY_KEY"], Says(agents));
    });

    [Fact]
    public Task A_request_the_person_allowed_late_is_told_only_as_what_it_gave() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync(keepsUnanswered: true);
        using VaultAgents agents = new(app.Authority, Path.Combine(app.Home, "audit.jsonl"), app.Clock, action => action());
        await UnansweredAsync(app);
        var opened = app.Unanswered.All[0].OpenAsync();
        var again = await app.PromptAsync(2);
        await app.ArmAsync();
        Click(again, "AllowOnce");
        await opened.WaitAsync(Token);
        Assert.NotNull((await app.Ask())!.Value);
        agents.Refresh();
        Assert.Equal(["Read DEPLOY_KEY"], Says(agents));

        app.Clock.Advance(OpenQuestion.KeptFor);
        agents.Refresh();
        Assert.Equal(["Read DEPLOY_KEY"], Says(agents));
    });

    [Theory]
    [InlineData(false, "Denied DEPLOY_KEY")]
    [InlineData(true, "Refused DEPLOY_KEY")]
    public Task Only_a_no_or_a_rule_is_told_as_one(bool isRule, string says) => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync(keepsUnanswered: true);
        using VaultAgents agents = new(app.Authority, Path.Combine(app.Home, "audit.jsonl"), app.Clock, action => action());

        if (isRule)
        {
            Assert.Null(await agents.SaveAsync(access => access.With(new AccessSentence(AccessStatement.NewId(), Who.AllAgents, AccessActions.Read, new AccessPlace { Vault = access.Vault }, null, AccessRule.Block))));
            await app.Ask();
        }
        else
        {
            var asked = app.Ask();
            Click(await app.PromptAsync(), "Deny");
            await asked;
        }

        agents.Refresh();
        Assert.Equal([says], Says(agents));
    });

    private static List<string> Says(VaultAgents agents) => [.. agents.Today(null).Select(deed => Word.Join(deed.Words))];

    private static async Task UnansweredAsync(PromptedApp app)
    {
        var asked = app.Ask();
        var card = await app.PromptAsync();
        app.Clock.Advance(ApprovalLimits.Default.Window);
        await asked;
        await PromptedApp.WithdrawnAsync(card);
    }

    private static McpToolFinding SetUp(params string[] arguments) => SetUpFor(_codex, arguments);

    private static McpToolFinding SetUpFor(string tool, params string[] arguments) => new(
        McpClientCatalog.Find(tool)!,
        new McpClientDetection(McpClientMachine.CurrentPlatform, Found: true, Program: null, ConfigPath: null, Problem: null),
        new McpEntryReading(McpEntryPresence.Present, "config.toml", Reason: null) { Launch = new McpEntryLaunch("keypaste", arguments) });
}
