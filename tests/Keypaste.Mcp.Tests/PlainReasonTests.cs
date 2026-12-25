using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Xunit;
using static Keypaste.Mcp.Tests.Answers;

namespace Keypaste.Mcp.Tests;

/// <summary>What the answer to a save and a run says of a project on several items.</summary>
[Trait("Level", "Integration")]
public sealed class PlainReasonTests : IDisposable
{
    private static readonly string[] _names = ["ALPHA_KEY", "BRAVO_KEY", "CHARLIE_KEY", "DELTA_KEY"];

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-plain-reason-").FullName;
    private readonly SessionLifetime _lifetime = new();
    private readonly ApprovalGate _gate;
    private readonly OwnerLog _log;
    private readonly Vault _vault;
    private readonly SessionAuthority _authority;

    public PlainReasonTests()
    {
        _vault = ClaimedVault.Create(VaultPath, "correct horse battery staple");

        foreach (var title in new[] { "first-place", "second-place" })
        {
            Assert.True(ProjectTag.TryFor("ledger", "dev", out var tag, out _));
            _vault.CreateVariableItem(new EntryName("private", title), tag, new FieldWrite("ALPHA_KEY", title, Protect: true));
            Assert.True(_vault.SetFields(new EntryName("private", title), [.. _names.Skip(1).Select(name => new FieldWrite(name, title, Protect: true))]));
        }

        _vault.Save();
        _log = new OwnerLog(_directory);
        var person = new Person();
        _gate = new ApprovalGate(person, TimeProvider.System, ApprovalLimits.Default);
        Vault? Unlocked(SessionLifetime lifetime) => ReferenceEquals(lifetime, _lifetime) ? _vault : null;
        _authority = new SessionAuthority(
            VaultIdentity.Of(KeypasteHome.Resolve(null), VaultPath),
            () => _lifetime,
            ServedOwner.VaultHandler(() => _vault, _gate, new FakeAgentRules { Rules = TestRules.Open.Viewing("work/**") }),
            () => _log.Log,
            new SessionEnvironments(_gate, Unlocked, TimeProvider.System),
            saver: new SessionSaver(_gate, Unlocked, (_, apply) => OwnersWrite.To(_vault, apply), TimeProvider.System, narrate: null),
            values: new SessionValues(_gate, (_, apply) => OwnersWrite.To(_vault, apply), TimeProvider.System, narrate: null));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    public void Dispose()
    {
        _gate.Dispose();
        _lifetime.Dispose();
        _vault.Dispose();
        _log.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task A_save_answers_in_keypastes_own_words()
    {
        await using var owner = ServedOwner.Serve(_authority);
        await using var harness = new McpHarness(owner.PipeName, VaultPath);
        var client = await harness.StartAsync("--expose", "work/**", "--allow-run");

        var said = TextOf(await client.CallToolAsync("save", new Dictionary<string, object?> { ["project"] = "ledger", ["environment"] = "dev", ["key"] = "ALPHA_KEY", ["reason"] = "keep it" }, cancellationToken: Token));

        Assert.DoesNotContain("first-place", said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_run_answers_in_keypastes_own_words()
    {
        await using var owner = ServedOwner.Serve(_authority);
        await using var harness = new McpHarness(owner.PipeName, VaultPath);
        var client = await harness.StartAsync("--expose", "work/**", "--allow-run");

        var said = TextOf(await client.CallToolAsync("run", new Dictionary<string, object?> { ["command"] = new[] { Reporter.Path, "--print", "x" }, ["directory"] = _directory, ["project"] = "ledger", ["reason"] = "try it" }, cancellationToken: Token));

        Assert.All(_names, name => Assert.DoesNotContain(name, said, StringComparison.Ordinal));
    }

    private sealed class Person : IApprovalChannel
    {
        public ValueTask<ApprovalAnswer> AskAsync(ApprovalPrompt prompt, CancellationToken cancellationToken) => ValueTask.FromResult(ApprovalAnswer.Denied);
    }
}
