using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Clients;
using Keypaste.Core.Home;
using Keypaste.Core.Recent;
using Keypaste.Core.Requests;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>A tool set up on this computer gets nothing from a vault it isn't connected in, and one press connects it there.</summary>
[Trait("Level", "Integration")]
public sealed class VaultAgentsTests
{
    private const string _codex = "codex";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public Task A_tool_set_up_here_sees_no_name_until_it_is_connected_in_the_vault_and_none_once_disconnected() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync();
        await using var bridge = await app.ConnectAsync();
        using VaultAgents agents = new(app.Authority, Path.Combine(app.Home, "audit.jsonl"), app.Clock, action => action())
        {
            Tools = [SetUp("mcp", "--all-vaults", "--client-label", _codex)],
        };

        Assert.Equal([_codex], agents.NotConnectedHere);
        Assert.Empty(await NamesAsync());

        var before = agents.Current.Sentences;
        Assert.Null(await agents.ConnectAsync(_codex, access => access.Sentences));
        Assert.Empty(agents.NotConnectedHere);
        Assert.Equal(before.Access, agents.Current.Sentences.Access);
        Assert.NotEmpty(await NamesAsync());

        Assert.Null(await agents.DisconnectAsync(_codex));
        Assert.Equal([_codex], agents.NotConnectedHere);
        Assert.Empty(await NamesAsync());

        async Task<IReadOnlyList<ListedEntry>> NamesAsync() =>
            (await bridge.ListAsync(new NamesRequest([]) { ClientLabel = _codex, Vault = app.Vault, Session = app.SessionId, Waits = false }, Token))!.Names;
    });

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
        var who = Who.Agent(_codex);
        Assert.Null(await agents.ConnectAsync(_codex, access => access.Sentences));
        Assert.Null(await agents.SaveAsync(access => access.With(Answer(access, AccessActions.Use, AccessRule.Allow))));
        Assert.Null(await agents.SaveAsync(access => access.With(Answer(access, AccessActions.Read, AccessRule.Block))));

        var connections = Path.Combine(Path.GetDirectoryName(KeypasteHome.HomeIdPath(app.Home))!, "agent-connections.json");
        var connected = await File.ReadAllTextAsync(connections, Token);

        Assert.Null(await agents.DisconnectAsync(_codex));
        Assert.NotEqual(connected, await File.ReadAllTextAsync(connections, Token));

        var left = agents.Current.Sentences.Access.Where(sentence => sentence.Who == who).ToList();
        Assert.Equal([AccessRule.Block], left.Select(sentence => sentence.Answer));

        AccessSentence Answer(LinkedAccess access, AccessActions actions, AccessRule answer) =>
            new(AccessStatement.NewId(), who, actions, new AccessPlace { Vault = access.Vault }, null, answer);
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
            Assert.Null(await first.ConnectAsync(_codex, access => access.With(new AccessSentence(AccessStatement.NewId(), Who.Agent(_codex), AccessActions.Use, new AccessPlace { Vault = access.Vault }, null, AccessRule.Allow))));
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

    private static McpToolFinding SetUp(params string[] arguments) => new(
        McpClientCatalog.Find(_codex)!,
        new McpClientDetection(McpClientMachine.CurrentPlatform, Found: true, Program: null, ConfigPath: null, Problem: null),
        new McpEntryReading(McpEntryPresence.Present, "config.toml", Reason: null) { Launch = new McpEntryLaunch("keypaste", arguments) });
}
