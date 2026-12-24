using Keypaste.Core.Activity;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Ownership;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Which entries agents use, from this vault's granted audit lines, the session's release ledger and
/// what the owner holds now. Names and times, never a value.
/// </summary>
[Trait("Level", "Unit")]
public sealed class EntryActivityTests
{
    private const string _vault = "0123456789abcdef";
    private static readonly DateTimeOffset _now = new(2026, 9, 25, 12, 0, 0, TimeSpan.Zero);
    private static readonly EntryName _stripe = new("env/acme-api", "STRIPE_KEY");
    private static readonly EntryName _github = new("personal", "github");

    private static AuditEntry Line(string entry, int minutesAgo, string decision = "granted", string vault = _vault, string tool = "request_credential", string label = "claude-code", string reason = "a person approved") => new()
    {
        Line = 1,
        At = _now.AddMinutes(-minutesAgo),
        Tool = tool,
        Entry = tool == "request_credential" ? entry : string.Empty,
        Entries = tool == "request_credential" ? [] : [entry],
        Decision = decision,
        Method = tool == "run" && reason.StartsWith("token", StringComparison.Ordinal) ? "token" : "prompt",
        Label = label,
        Client = label,
        Reason = reason,
        Vault = vault,
    };

    private static EntryActivity Build(IReadOnlyList<AuditEntry>? audit = null, ApproverActivity? live = null, IReadOnlyList<ReleaseSeen>? session = null) =>
        EntryActivity.Build(audit ?? [], _vault, live ?? ApproverActivity.None, session ?? [], _now);

    /// <summary>
    /// A login the person's browser filled is the person's own use: it moves the item's last use, by name and by UUID,
    /// and adds nothing to the Agents card, which counts the agent alone.
    /// </summary>
    [Fact]
    public void A_browser_fill_moves_the_last_use_and_is_no_agents_access()
    {
        var fill = Line("personal/github", 5) with { Tool = AuditTools.Browser, Field = "fill", Method = "picked", Label = "Chrome on studio", Client = "Chrome on studio", Item = "00112233445566778899aabbccddeeff" };
        var github = _github with { Uuid = fill.Item };
        var filled = new EntryUse(EntryUseState.Recent, _now.AddMinutes(-5));

        var onlyFilled = Build([fill]);
        Assert.Equal((filled, filled), (onlyFilled.Use(github), onlyFilled.Use(github, byItem: true)));
        Assert.Empty(onlyFilled.Access(github).Clients);
        Assert.Empty(onlyFilled.Access(github, byItem: true).Clients);
        Assert.Equal(new EntryUse(EntryUseState.Idle, null), onlyFilled.Access(github).Use);
        Assert.False(onlyFilled.AgentsCanSee(github, []));

        var both = Build([Line("personal/github", 60 * 3, label: "cursor"), fill]);
        var client = Assert.Single(both.Access(github).Clients);
        Assert.Equal(("cursor", _now.AddHours(-3), 1), (client.Client, client.LastAt, client.Releases));
        Assert.Equal(new EntryUse(EntryUseState.Idle, _now.AddHours(-3)), both.Access(github).Use);
        Assert.Equal(filled, both.Use(github));
    }

    /// <summary>Even a lookup's line that names an item, by name and by UUID, is no use of it and no access to it.</summary>
    [Theory]
    [InlineData(AuditTools.List)]
    [InlineData(AuditTools.Find)]
    public void An_item_a_lookup_showed_is_not_used(string tool)
    {
        const string item = "00112233445566778899AABBCCDDEEFF";
        var github = _github with { Uuid = item };
        var shown = Line("personal/github", 5, tool: tool) with { Item = item, Items = [item], Shown = new AuditShown(1) { Items = [item] } };

        var activity = Build([shown]);

        Assert.Equal((null, null), (activity.Use(github).LastUsed, activity.Use(github, byItem: true).LastUsed));
        Assert.Empty(activity.Access(github).Clients);
        Assert.Empty(activity.Access(github, byItem: true).Clients);
        Assert.False(activity.AgentsCanSee(github, []));
        Assert.NotNull(Build([shown with { Tool = AuditTools.Credential }]).Use(github, byItem: true).LastUsed);
    }

    /// <summary>A value an agent received moves both the item's last use and its Agents card, whichever came last.</summary>
    [Fact]
    public void An_agents_release_after_a_browser_fill_moves_both()
    {
        var fill = Line("personal/github", 60 * 3) with { Tool = AuditTools.Browser, Field = "fill", Method = "picked", Label = "Chrome on studio", Client = "Chrome on studio" };
        var released = new EntryUse(EntryUseState.Recent, _now.AddMinutes(-5));

        var activity = Build([fill, Line("personal/github", 5, label: "cursor")]);

        Assert.Equal(released, activity.Use(_github));
        Assert.Equal(released, activity.Access(_github).Use);
        Assert.Equal("cursor", Assert.Single(activity.Access(_github).Clients).Client);
    }

    [Fact]
    public void Each_item_of_a_waiting_linked_set_and_the_item_a_waiting_save_names_are_in_use()
    {
        var set = new WaitingSet(SetPrompt.For("claude", null, [(_github, "username"), (_stripe, "password")], "why"), TimeSpan.FromSeconds(30));
        var save = new WaitingSave(SavePrompt.For("claude", null, "personal/github", "API_TOKEN", "why"), TimeSpan.FromSeconds(30));
        var variable = new WaitingSave(SavePrompt.For("claude", null, "env/acme-api/STRIPE_KEY", "STRIPE_KEY", "why") with { ForProject = true }, TimeSpan.FromSeconds(30));

        var setting = Build(live: ApproverActivity.None with { WaitingSets = [set] });
        Assert.Equal((EntryUseState.InUse, EntryUseState.InUse), (setting.Use(_github).State, setting.Use(_stripe).State));
        Assert.Equal(EntryUseState.InUse, Build(live: ApproverActivity.None with { WaitingSaves = [save] }).Use(_github).State);
        Assert.NotEqual(EntryUseState.InUse, Build(live: ApproverActivity.None with { WaitingSaves = [variable] }).Use(_stripe).State);
    }

    [Fact]
    public void AWaitingCredentialEnvOrRun_IsInUse()
    {
        var credential = new WaitingRequest(ApprovalPrompt.For("claude", _github, "password", "why"), TimeSpan.FromSeconds(30));
        var env = new WaitingEnv(EnvReleasePrompt.For(new EnvPreview("acme-api", ["STRIPE_KEY"]) { Sources = [new EnvSource("STRIPE_KEY", _stripe, "STRIPE_KEY")] }, ["npm", "test"], "/work"), TimeSpan.FromSeconds(30));

        Assert.Equal(EntryUseState.InUse, Build(live: new ApproverActivity([credential])).Use(_github).State);
        Assert.Equal(EntryUseState.InUse, Build(live: ApproverActivity.None with { WaitingEnvs = [env] }).Use(_stripe).State);
    }

    [Fact]
    public void AGrantedLineInsideTheWindow_IsRecent()
    {
        var use = Build([Line("env/acme-api/STRIPE_KEY", 30)]).Use(_stripe);

        Assert.Equal(EntryUseState.Recent, use.State);
        Assert.Equal(_now.AddMinutes(-30), use.LastUsed);
    }

    [Fact]
    public void Older_IsIdle_WithLastUsed()
    {
        var use = Build([Line("env/acme-api/STRIPE_KEY", 60 * 5)]).Use(_stripe);

        Assert.Equal(EntryUseState.Idle, use.State);
        Assert.Equal(_now.AddHours(-5), use.LastUsed);
    }

    [Fact]
    public void DeniedLines_DoNotCount()
    {
        Assert.Null(Build([Line("env/acme-api/STRIPE_KEY", 1, decision: "denied")]).Use(_stripe).LastUsed);
    }

    [Fact]
    public void AnotherVaultsLine_DoesNotCount_ButALineFromBeforeVaultsWereNamedDoes()
    {
        Assert.Null(Build([Line("env/acme-api/STRIPE_KEY", 1, vault: "ffffffffffffffff")]).Use(_stripe).LastUsed);
        Assert.NotNull(Build([Line("env/acme-api/STRIPE_KEY", 1, vault: string.Empty)]).Use(_stripe).LastUsed);
    }

    [Fact]
    public void RunAndTokenLines_CountForEachEntry()
    {
        var activity = Build(
        [
            Line("env/acme-api/STRIPE_KEY", 10, tool: "run"),
            Line("env/acme-api/STRIPE_KEY", 5, tool: "run", label: string.Empty, reason: "token abc123 'ci-staging': 2 variable(s)"),
        ]);

        var access = activity.Access(_stripe);

        Assert.Equal(["ci-staging · token", "claude-code"], access.Clients.Select(client => client.Client));
        Assert.Equal("run", access.Clients[1].How);
    }

    [Fact]
    public void TheSessionLedger_Counts()
    {
        var use = Build(session: [new ReleaseSeen("env/acme-api/STRIPE_KEY", "keypaste run", "run --session", _now.AddMinutes(-2))]).Use(_stripe);

        Assert.Equal(EntryUseState.Recent, use.State);
        Assert.Equal(_now.AddMinutes(-2), use.LastUsed);
    }

    /// <summary>One fold of the audit lines serves every refresh, so a refresh's session ledger must never add to it.</summary>
    [Fact]
    public void AFoldReusedAcrossRefreshes_CountsEachSessionReleaseOnce()
    {
        var folded = EntryActivity.Fold([Line("env/acme-api/STRIPE_KEY", 10, tool: "run")], _vault);
        var seen = new ReleaseSeen("env/acme-api/STRIPE_KEY", "claude-code", "run --session", _now.AddMinutes(-2));

        var first = EntryActivity.Build(folded, ApproverActivity.None, [seen], _now).Access(_stripe).Clients.Single();
        var again = EntryActivity.Build(folded, ApproverActivity.None, [seen], _now).Access(_stripe).Clients.Single();
        var without = EntryActivity.Build(folded, ApproverActivity.None, [], _now).Access(_stripe).Clients.Single();

        Assert.Equal((2, _now.AddMinutes(-2), "run --session"), (first.Releases, first.LastAt, first.How));
        Assert.Equal(first, again);
        Assert.Equal((1, _now.AddMinutes(-10), "run"), (without.Releases, without.LastAt, without.How));
    }

    /// <summary>The fields an agent was released lately are named, by the field each request asked for, and an older release isn't.</summary>
    [Fact]
    public void RecentFields_NameEachFieldAnAgentWasReleasedWithinTheWindow()
    {
        var lately = Line("env/acme-api/STRIPE_KEY", 10) with { Field = "STRIPE_KEY" };
        var before = Line("env/acme-api/STRIPE_KEY", (int)EntryActivity.RecentWindow.TotalMinutes + 5) with { Field = "STRIPE_WEBHOOK" };
        var refused = Line("env/acme-api/STRIPE_KEY", 5, decision: "denied") with { Field = "STRIPE_PUBLISHABLE" };

        Assert.Equal(["STRIPE_KEY"], Build([lately, before, refused]).RecentFields(_stripe));
        Assert.Empty(Build([lately]).RecentFields(_github));
    }

    /// <summary>An until-locked grant's end and Let it ask again name a field but release nothing, so neither marks a field or counts as a use.</summary>
    [Theory]
    [InlineData("until-locked-ended")]
    [InlineData("rules-changed")]
    public void A_change_to_an_agents_rules_is_no_use_of_the_item_it_names(string method)
    {
        var changed = Line("env/acme-api/STRIPE_KEY", 5) with { Tool = AuditTools.AccessChange, Field = "STRIPE_KEY", Method = method, Client = "keypaste", Label = string.Empty, Agent = "claude-code" };

        var activity = Build([changed]);

        Assert.Empty(activity.RecentFields(_stripe));
        Assert.Null(activity.Use(_stripe).LastUsed);
        Assert.Empty(activity.Access(_stripe).Clients);
    }

    /// <summary>The last change the log records names who made it: an agent by its label, a terminal, or a merge; a refused change is none.</summary>
    [Fact]
    public void LastChange_NamesAnAgentATerminalOrAMergeAndTheNewestWins()
    {
        var agent = Line("env/acme-api/STRIPE_KEY", 30, tool: AuditTools.ItemChange, label: "Claude Code");
        var terminal = Line("env/acme-api/STRIPE_KEY", 20, tool: AuditTools.Edit);
        var merge = Line("env/acme-api/STRIPE_KEY", 10, tool: AuditTools.Merge);
        var refused = Line("env/acme-api/STRIPE_KEY", 5, decision: "denied", tool: AuditTools.ItemChange);

        Assert.Equal(new EntryChange(_now.AddMinutes(-30), "Claude Code", EntryChangeWay.Agent), Build([agent]).LastChange(_stripe));
        Assert.Equal(EntryChangeWay.Terminal, Build([agent, terminal]).LastChange(_stripe)!.Way);
        Assert.Equal(new EntryChange(_now.AddMinutes(-10), null, EntryChangeWay.Merge), Build([merge, agent, terminal, refused]).LastChange(_stripe));
        Assert.Null(Build([refused]).LastChange(_stripe));
        Assert.Null(Build([agent]).LastChange(_github));
    }

    [Fact]
    public void Access_ListsClientsNewestFirst()
    {
        var activity = Build(
            [Line("personal/github", 50, label: "cursor"), Line("personal/github", 20, label: "claude-code"), Line("personal/github", 90, label: "cursor")],
            ApproverActivity.None);

        var access = activity.Access(_github);

        Assert.Equal(["claude-code", "cursor"], access.Clients.Select(client => client.Client));
        Assert.Equal(2, access.Clients[1].Releases);
        Assert.False(access.Waiting);
    }

    [Fact]
    public void AgentsCanSee_WhatAnAgentsReachCovers_OrWhatLeftTheVault()
    {
        Assert.True(EntryExposure.TryCreate(["env/**"], out var bridge, out _));

        var nothing = Build();
        var reached = EntryActivity.Build([], _vault, ApproverActivity.None, [], _now, [new AgentReach("claude-code", bridge.Reach)]);
        var released = Build(audit: [Line("personal/github", 300)]);

        Assert.False(nothing.AgentsCanSee(_stripe, []));
        Assert.False(nothing.AgentsCanSee(_github, []));
        Assert.True(reached.AgentsCanSee(_stripe, []));
        Assert.False(reached.AgentsCanSee(_github, []));
        Assert.True(released.AgentsCanSee(_github, []));
    }

    [Fact]
    public void AgentsCanSee_AnEntryTheDefaultReachesByItsProjectTag()
    {
        var reached = EntryActivity.Build([], _vault, ApproverActivity.None, [], _now, [new AgentReach("claude-code", EntryExposure.Default.Reach)]);

        Assert.True(reached.AgentsCanSee(_github, ["env:acme-api"]));
        Assert.False(reached.AgentsCanSee(_github, ["personal"]));
    }

    /// <summary>The card names the agents that can see an entry, each once, by what their reach covers.</summary>
    [Fact]
    public void Seeing_NamesEachAgentWhoseReachCoversTheEntry_Once()
    {
        Assert.True(EntryExposure.TryCreate(["env/**"], out var bridge, out _));

        var reached = EntryActivity.Build(
            [],
            _vault,
            ApproverActivity.None,
            [],
            _now,
            [new AgentReach("cursor", bridge.Reach), new AgentReach("claude-code", EntryExposure.Default.Reach), new AgentReach("cursor", EntryExposure.Default.Reach)]);

        Assert.Equal(["claude-code", "cursor"], reached.Seeing(_stripe, ["env:acme-api"]));
        Assert.Equal(["cursor"], reached.Seeing(_stripe, []));
        Assert.Empty(reached.Seeing(_github, ["personal"]));
        Assert.Empty(Build(audit: [Line("personal/github", 30)]).Seeing(_github, []));
    }

    /// <summary>
    /// A move into or out of a folder an agent's glob names changes how much of the item it sees: all of it, only its project values, or
    /// nothing, and each change is named, narrowing as well as widening.
    /// </summary>
    [Fact]
    public void SeeingAfterMove_NamesEachAgentWhoseReachOfTheItemWidensOrNarrows()
    {
        Assert.True(EntryExposure.TryCreate(["Work/**"], out var work, out _));
        Assert.True(EntryExposure.TryCreate(["Work/**", EntryExposure.DefaultGlob], out var workAndProjects, out _));

        var reached = EntryActivity.Build(
            [],
            _vault,
            ApproverActivity.None,
            [],
            _now,
            [new AgentReach("cursor", work.Reach), new AgentReach("claude-code", workAndProjects.Reach)]);
        var home = new EntryName("Personal", "github");
        var office = new EntryName("Work", "github");

        Assert.Equal(
            [new AgentSightChange("claude-code", ExposureReach.ProjectFields, ExposureReach.Entry), new AgentSightChange("cursor", ExposureReach.None, ExposureReach.Entry)],
            reached.SeeingAfterMove(home, office, ["env:acme-api"]).Agents);
        Assert.Equal(
            [new AgentSightChange("claude-code", ExposureReach.Entry, ExposureReach.ProjectFields), new AgentSightChange("cursor", ExposureReach.Entry, ExposureReach.None)],
            reached.SeeingAfterMove(office, home, ["env:acme-api"]).Agents);
        Assert.True(reached.SeeingAfterMove(home, new EntryName("Archive", "github"), ["env:acme-api"]).IsNone);
    }

    [Fact]
    public void KeyOf_IsWhatPromptsAndAuditLinesWrite()
    {
        var name = new EntryName("env/acme-api/prod", "DATABASE_URL");

        Assert.Equal("env/acme-api/prod/DATABASE_URL", EntryActivity.KeyOf(name));
        Assert.Equal(
            EntryNameSanitizer.SanitizePath(EntryName.Shown(name), maximumLength: AuditArgs.EntryLength).Text,
            EntryActivity.KeyOf(name));
    }
}
