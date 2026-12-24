using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Keypaste.Mcp.Tools;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Keypaste.Mcp.Tests;

/// <summary>
/// One search of two real vaults, each with its own owner and log: each log says which of its items the agent's answer names, before
/// the agent has it, by the UUIDs only the owner knows.
/// </summary>
[Trait("Level", "Integration")]
public sealed class AnswerAcrossVaultsRecordTests
{
    private const string _master = "correct horse battery staple";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Each_vaults_log_names_exactly_its_items_in_the_answer_when_more_match_than_fit()
    {
        await using var harness = McpHarness.OfVaults("Personal", "Acme");
        await using var personal = new Owner(harness, "Personal", 4);
        await using var acme = new Owner(harness, "Acme", 4);
        var client = await harness.StartAsync("--expose", "**");

        var result = await client.CallToolAsync(ToolText.FindToolName, new Dictionary<string, object?> { ["text"] = "TOKEN" }, cancellationToken: Token);

        Assert.NotEqual(true, result.IsError);
        var rows = result.StructuredContent!.Value.GetProperty("items").EnumerateArray().Select(row => (Vault: row.GetProperty("vault").GetString(), Handle: row.GetProperty("handle").GetString()!)).ToList();
        Assert.Equal(AccessIndex.MaximumShown, rows.Count);

        foreach (var owner in new[] { personal, acme })
        {
            var lines = owner.Log.Lines();
            var named = rows.Where(row => row.Vault == owner.Name).Select(row => owner.Ids[row.Handle]).ToList();
            Assert.Equal(["shown", "answered"], lines.Select(line => line.TryGetProperty("shown", out _) ? "shown" : "answered"));
            Assert.Equal(lines[0].GetProperty("request").GetString(), lines[1].GetProperty("request").GetString());
            Assert.Equal(4, lines[0].GetProperty("shown").GetProperty("count").GetInt32());
            Assert.Equal(named.Count, lines[1].GetProperty("answered").GetProperty("count").GetInt32());
            Assert.Equal(named, lines[1].GetProperty("answered").GetProperty("items").EnumerateArray().Select(item => item.GetString()!));
            Assert.All(owner.Ids.Values, id => Assert.DoesNotContain(id, harness.Transcript, StringComparison.OrdinalIgnoreCase));
        }

        Assert.Empty(harness.AuditLines());
    }

    [Fact]
    public async Task The_answer_is_refused_when_one_vaults_log_cannot_record_what_it_names()
    {
        await using var harness = McpHarness.OfVaults("Personal", "Acme");
        await using var personal = new Owner(harness, "Personal", 2);
        await using var acme = new Owner(harness, "Acme", 2) { WritesOnce = true };
        var client = await harness.StartAsync("--expose", "**");

        var result = await client.CallToolAsync(ToolText.FindToolName, new Dictionary<string, object?> { ["text"] = "TOKEN" }, cancellationToken: Token);

        Assert.True(result.IsError);
        Assert.Equal(ToolText.AuditUnavailable, string.Concat(result.Content.OfType<TextContentBlock>().Select(block => block.Text)));
        Assert.All(personal.Ids.Keys.Concat(acme.Ids.Keys), handle => Assert.DoesNotContain(handle, harness.Transcript, StringComparison.Ordinal));
        Assert.Equal((2, 1), (personal.Log.Lines().Count, acme.Log.Lines().Count));
        Assert.Contains("\"decision\":\"denied\"", Assert.Single(harness.AuditLines()), StringComparison.Ordinal);
    }

    /// <summary>A vault of items named for a token, open in an owner that listens where the harness's bridge looks for it.</summary>
    private sealed class Owner : IAsyncDisposable
    {
        private readonly string _home = Directory.CreateTempSubdirectory("keypaste-answer-").FullName;
        private readonly SessionLifetime _lifetime = new();
        private readonly ApprovalGate _gate = new(new Nobody(), TimeProvider.System, ApprovalLimits.Default);
        private readonly Vault _vault;
        private readonly ServedOwner _served;

        internal Owner(McpHarness harness, string name, int items)
        {
            Name = name;
            var path = Path.Combine(Path.GetDirectoryName(harness.VaultPath)!, name + ".kdbx");
            _vault = ClaimedVault.Create(path, _master);

            for (var each = 0; each < items; each++)
            {
                _vault.AddEntry(new VaultEntry { GroupPath = "env", Title = $"{name} TOKEN {each}", Password = "SENTINEL-ANSWER" });
            }

            _vault.Save();
            Ids = _vault.ReadEntries().ToDictionary(entry => EntryHandle.For(EntryName.Of(entry) with { Uuid = entry.Uuid }), entry => entry.Uuid!);
            Log = new OwnerLog(_home);
            _served = ServedOwner.Serve(
                new SessionAuthority(
                    VaultIdentity.Of(_home, path),
                    () => _lifetime,
                    ServedOwner.VaultHandler(() => _vault, _gate, TestSession.Settings()),
                    () => WritesOnce && Log.Lines().Count > 0 ? null : Log.Log),
                harness.OwnerOf(name).PipeName);
        }

        internal string Name { get; }

        internal OwnerLog Log { get; }

        /// <summary>Each item's UUID by its handle.</summary>
        internal Dictionary<string, string> Ids { get; }

        /// <summary>Whether the log takes one line and no more.</summary>
        internal bool WritesOnce { get; init; }

        public async ValueTask DisposeAsync()
        {
            _lifetime.End();
            await _served.DisposeAsync();
            _gate.Dispose();
            _lifetime.Dispose();
            Log.Dispose();
            _vault.Dispose();
            Directory.Delete(_home, recursive: true);
        }
    }

    /// <summary>Nobody is there to ask, and a search asks nobody.</summary>
    private sealed class Nobody : IApprovalChannel
    {
        public ValueTask<ApprovalAnswer> AskAsync(ApprovalPrompt prompt, CancellationToken cancellationToken) => ValueTask.FromResult(ApprovalAnswer.Denied);

        public ValueTask<ApprovalAnswer> AskAsync(ItemChangePrompt prompt, CancellationToken cancellationToken) => ValueTask.FromResult(ApprovalAnswer.Denied);

        public ValueTask<SaveAnswer> AskToSaveAsync(SavePrompt prompt, CancellationToken cancellationToken) => ValueTask.FromResult(new SaveAnswer(ApprovalAnswer.Denied, Value: null));
    }
}
