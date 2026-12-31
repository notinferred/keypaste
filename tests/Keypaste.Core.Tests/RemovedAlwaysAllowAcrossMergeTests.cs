using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>An Always allow removed here stays removed when another copy of the vault, carrying the agent's old record, comes back in.</summary>
[Trait("Level", "Integration")]
public sealed class RemovedAlwaysAllowAcrossMergeTests : IDisposable
{
    private const string _agent = "claude-code";
    private const string _password = "SENTINEL-REMOVED-ALWAYS-ALLOW";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-removed-always-").FullName;
    private readonly ManualClock _clock = new();
    private readonly FakeChannel _channel = new();
    private readonly ApprovalGate _gate;
    private readonly Vault _vault;
    private readonly OwnerLog _log;
    private readonly SessionLifetime _lifetime = new("session-one");
    private readonly AgentRulesFile _file;

    public RemovedAlwaysAllowAcrossMergeTests()
    {
        _vault = ClaimedVault.Create(VaultPath, EnvStoreTests.MasterPassword);
        _vault.AddEntry(new VaultEntry { GroupPath = "work", Title = "github", Password = _password });
        Assert.True(_vault.AddTag(new EntryName("work", "github"), "env:shop"));
        _vault.Save();
        _log = new OwnerLog(_directory);
        _gate = new ApprovalGate(_channel, _clock, ApprovalLimits.Default);
        _file = AgentRulesFile.For(_directory, VaultIdentity.Of(_directory, VaultPath));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    private string SnapshotPath => Path.Combine(_directory, "other-device.kdbx");

    public void Dispose()
    {
        _gate.Dispose();
        _lifetime.Dispose();
        _vault.Dispose();
        _log.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task A_removed_always_allow_is_asked_after_a_merge_of_a_copy_that_still_holds_the_row()
    {
        var item = await RemoveAnAlwaysAllowAfterSnapshotAsync();
        DeliverTheSnapshotHoldingTheRow(item);

        var save = _vault.MergeAnotherSave();
        Assert.Equal(VaultMergeSaveOutcome.Saved, save.Outcome);
        using var merged = save.Copy!;
        Assert.Contains(merged.ReadRecords(ReservedGroups.Agents, "acaf"), record => record.Value?.Contains(item, StringComparison.Ordinal) == true);

        var rules = Rules(merged);
        Assert.True(rules.TryRead(out var held, out var problem), problem);
        Assert.Null(rules.Ignored);
        Assert.DoesNotContain(held.Sentences.Access, said => said.Answer == AccessRule.Allow);

        var reply = await RequestAsync(merged, rules);

        Assert.Equal((AuditDecision.Denied, AuditMethod.Prompt, null), (reply.Decision, reply.Method, reply.Value));
        Assert.Equal(2, _channel.Asked);
    }

    [Fact]
    public async Task A_removed_always_allow_gives_nothing_after_the_older_file_replaces_the_vault()
    {
        var item = await RemoveAnAlwaysAllowAfterSnapshotAsync();
        DeliverTheSnapshotHoldingTheRow(item);

        using var reopened = ClaimedVault.Open(VaultPath, EnvStoreTests.MasterPassword);
        var rules = Rules(reopened);
        var reply = await RequestAsync(reopened, rules);

        // The rules it holds are another file's, so what is on again only once the person says so is off.
        Assert.Equal((AuditDecision.Denied, AuditMethod.OutOfScope, null), (reply.Decision, reply.Method, reply.Value));
        Assert.Equal(1, _channel.Asked);
    }

    private async Task<string> RemoveAnAlwaysAllowAfterSnapshotAsync()
    {
        var rules = Rules(_vault);
        var item = _vault.EntryUuid(new EntryName("work", "github"))!;
        AccessPlace password = new() { Item = item, Field = RequestSubject.OfField("password") };
        Assert.True(rules.TryChange(held => TestRules.Connected(held).SayingIn(_vault, AccessActions.Read, AccessRule.Allow, password, agent: _agent), out var problem), problem);

        var released = await RequestAsync(_vault, rules);
        Assert.Equal(_password, released.Value);
        Assert.Equal(0, _channel.Asked);

        File.Copy(VaultPath, SnapshotPath);
        Assert.True(rules.TryChange(held => held with { Sentences = held.Sentences with { Access = [.. held.Sentences.Access.Where(said => said.Answer != AccessRule.Allow)] } }, out problem), problem);

        var removed = await RequestAsync(_vault, rules);
        Assert.Null(removed.Value);
        Assert.Equal(1, _channel.Asked);
        return item;
    }

    private void DeliverTheSnapshotHoldingTheRow(string item)
    {
        using (var theirs = ClaimedVault.Open(SnapshotPath, EnvStoreTests.MasterPassword))
        {
            var record = "{\"acaf\":1,\"see\":[\"**\"],\"values\":true,\"mode\":\"automatic\",\"always\":{\"items\":[\"" + item + "\"]}}";
            Assert.True(theirs.WriteRecord(new EntryName(ReservedGroups.Agents, _agent), AcafIds.Agent, "acaf", record));
            theirs.Save();
        }

        File.Copy(SnapshotPath, VaultPath, overwrite: true);
        _clock.Advance(TimeSpan.FromHours(1));
    }

    private SealedAgentRules Rules(Vault vault) => new(_file, () => vault, new RulesWrite(), edit =>
    {
        edit(vault);
        vault.Save();
        return AgentSave.Saved;
    });

    private async ValueTask<CredentialReply> RequestAsync(Vault vault, SealedAgentRules rules)
    {
        var handler = new ApproverHandler(new VaultCredentialSource(() => vault, _clock), new VaultEntryNameLister(() => vault), _gate, rules);
        var authority = new SessionAuthority(VaultIdentity.Of(_directory, VaultPath), () => _lifetime, handler, () => _log.Log, clock: _clock);
        var connection = $"conn-{Guid.NewGuid():N}";
        var attached = await authority.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient("Claude Code", "2.1.0", _agent) }, connection, Token);
        Assert.True(attached.Attached, attached.Reason);

        return await authority.RequestAsync(
            new CredentialRequest
            {
                Entry = "work/github",
                Field = "password",
                Reason = "push the release",
                Exposure = ["**"],
                ClientName = "Claude Code",
                ClientLabel = _agent,
                Vault = VaultPath,
                Session = "session-one",
            },
            connection,
            Token);
    }
}
