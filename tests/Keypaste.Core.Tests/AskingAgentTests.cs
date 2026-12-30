using Keypaste.Core.Agents;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Local;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What is set for a connected tool holds for that tool, and not for whatever program uses its name.</summary>
[Trait("Level", "Integration")]
public sealed class AskingAgentTests : IDisposable
{
    private const string _password = "an owner password";
    private const string _agent = "claude-code";
    private const string _anthropic = "Q6L2SF6YDW";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-asking-agent-").FullName;
    private readonly Vault _vault;
    private readonly OwnerLog _log;
    private readonly SessionLifetime _lifetime = new("session-one");
    private readonly FakeChannel _channel = new();
    private readonly SessionServer _server;

    public AskingAgentTests()
    {
        _vault = ClaimedVault.Create(VaultPath, _password);
        _vault.AddEntry(new VaultEntry { GroupPath = "work", Title = "GitHub", Username = "octo", Password = "SENTINEL-ASKING" });
        _vault.Save();
        _log = new OwnerLog(_directory);
        TestRules.Keep(_vault, rules => TestRules.Connected(rules).Saying(AccessActions.Read, AccessRule.Allow, agent: _agent));
        var identity = VaultIdentity.Of(_directory, VaultPath);
        _server = SessionServer.Build(new SessionServerOptions
        {
            Vault = identity,
            Lifetime = _lifetime,
            CurrentLifetime = () => _lifetime,
            UnlockedFor = asked => asked.IsLive ? _vault : null,
            Channel = _channel,
            Rules = new SealedAgentRules(AgentRulesFile.For(_directory, identity), () => _vault, _lifetime.RulesWrite, Saved),
            Audit = () => _log.Log,
        });
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    public void Dispose()
    {
        PipeCaller.Current = null;
        _server.Dispose();
        _lifetime.Dispose();
        _log.Dispose();
        _vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    /// <summary>A program that another maker signed and that uses a connected tool's name gets nothing unasked by it.</summary>
    [Fact]
    public async Task A_program_using_a_tools_name_does_not_get_its_saved_Allow()
    {
        var reply = await ReadAsync(new InputPeer(4001, 17, null), signer: "ANOTHERTEAM");

        Assert.Equal((AuditDecision.Denied, AuditMethod.Prompt), (reply.Decision, reply.Method));
        Assert.Null(reply.Value);
        Assert.Single(_channel.Questions);
    }

    private async ValueTask<CredentialReply> ReadAsync(InputPeer run, string? signer = _anthropic)
    {
        PipeCaller.Current = new AuditCaller(900, "/usr/local/bin/keypaste", null, null)
        {
            Asker = new AuditCaller(run.Pid, "/opt/tool", signer is null ? null : CallerSignature.Valid, signer),
        };
        var connection = $"conn-{Guid.NewGuid():N}";
        var attached = await _server.Authority.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient("Claude Code", "2.1.0", _agent), Asker = run }, connection, Token);
        Assert.True(attached.Attached, attached.Reason);
        return await _server.Authority.RequestAsync(
            new CredentialRequest { Entry = "work/GitHub", Field = "password", Reason = "push", Exposure = ["**"], ClientName = "Claude Code", ClientLabel = _agent, Vault = VaultPath, Session = attached.Session! },
            connection,
            Token);
    }

    private AgentSave Saved(Func<Vault, bool> edit)
    {
        edit(_vault);
        _vault.Save();
        return AgentSave.Saved;
    }
}
