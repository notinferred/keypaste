using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Ipc;
using Keypaste.Core.Launch;
using Keypaste.Core.Ownership;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A released set's reply carries a one-time listing, and its runner lists the program it started over a real pipe (D.19): the app lists
/// it under the release's project and stage only when the system says the connected process started it, and the list holds no value.
/// </summary>
[Trait("Level", "Integration")]
public sealed class SessionAuthorityRunningTests : IDisposable
{
    private const string _token = "sk_live_running_list_sentinel";
    private const int _child = 2_000_001;
    private const long _started = 424_242;
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-authority-running-").FullName;
    private readonly ApproverFixture _fixture = new();
    private readonly Vault _vault;
    private readonly AuditLog _audit;
    private readonly ChildTree _tree = new();
    private readonly RunningPrograms _running;
    private readonly SessionLifetime _lifetime = new("session-one");

    public SessionAuthorityRunningTests()
    {
        using (var created = ClaimedVault.Create(VaultPath, EnvStoreTests.MasterPassword))
        {
            ProjectVariables.Set(created, "web", "TOKEN", _token);
            created.Save();
        }

        _vault = ClaimedVault.Open(VaultPath, EnvStoreTests.MasterPassword);
        Assert.True(AuditLog.TryOpen(Path.Combine(_directory, "audit.jsonl"), _fixture.Clock, out var audit, out var error), error);
        _audit = audit;
        _running = new RunningPrograms(RunningPath, _tree, new NoStopper(), _fixture.Clock);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    private string RunningPath => Path.Combine(_directory, "running.json");

    public void Dispose()
    {
        _lifetime.Dispose();
        _vault.Dispose();
        _audit.Dispose();
        _fixture.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task A_released_runs_program_is_listed_under_the_releases_project_and_stage_and_the_list_names_no_value()
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        var reply = await client.ReleaseEnvAsync(new EnvRequest("web", ["npm", "start"], _directory) { Vault = VaultPath, Session = "session-one" }, Token);

        Assert.Equal(EnvOutcome.Resolved, reply?.Set.Outcome);
        Assert.NotNull(reply?.Listing);

        // This test's process is the one on the pipe, so a child of it is one the connected process started.
        _tree.Child = new ProcessFacts(_child, "/usr/bin/npm", Environment.ProcessId, _started);
        var listed = await client.ListRunAsync(new RunStartedRequest(reply.Listing, _child, _started, "/usr/bin/npm") { Vault = VaultPath, Session = "session-one" }, Token);

        Assert.True(listed?.Listed, listed?.Reason);
        var program = Assert.Single(_running.List());
        Assert.Equal(("npm", "web", EnvProfileNames.Default, (string?)null), (program.Program, program.Project, program.Stage, program.Agent));
        Assert.DoesNotContain(_token, File.ReadAllText(RunningPath), StringComparison.Ordinal);
        Assert.DoesNotContain(_token, program.ToString(), StringComparison.Ordinal);

        var ended = await client.EndRunAsync(new RunEndedRequest(_child, _started) { Vault = VaultPath, Session = "session-one" }, Token);

        Assert.True(ended?.Listed);
        Assert.Empty(_running.List());
    }

    [Fact]
    public async Task A_refused_release_carries_no_listing_and_a_process_the_caller_did_not_start_is_not_listed()
    {
        _fixture.Channel.Answer = ApprovalAnswer.Denied;
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        var denied = await client.ReleaseEnvAsync(new EnvRequest("web", ["npm", "start"], _directory) { Vault = VaultPath, Session = "session-one" }, Token);

        Assert.NotEqual(EnvOutcome.Resolved, denied?.Set.Outcome);
        Assert.Null(denied?.Listing);

        // A process whose parent is some other program is refused, even with a listing the app issued.
        _tree.Child = new ProcessFacts(_child, "/usr/bin/vim", 1, _started);
        var listing = _running.Issue("web", EnvProfileNames.Default, VaultPath, agent: null);
        var refused = await client.ListRunAsync(new RunStartedRequest(listing, _child, _started, "vim") { Vault = VaultPath, Session = "session-one" }, Token);

        Assert.False(refused?.Listed);
        Assert.Empty(_running.List());
    }

    private async Task<ApproverClient> AttachedAsync(ServedOwner owner)
    {
        var client = await ApproverClient.TryConnectAsync(owner.PipeName, _wait, Token);
        Assert.NotNull(client);
        Assert.True((await client.AttachAsync(new AttachRequest(VaultPath), Token))?.Attached);
        return client;
    }

    private ServedOwner StartOwner() =>
        ServedOwner.Serve(new SessionAuthority(
            VaultIdentity.Of(_directory, VaultPath),
            () => _lifetime,
            _fixture.Handler,
            () => _audit,
            new SessionEnvironments(_fixture.Gate, lifetime => ReferenceEquals(lifetime, _lifetime) ? _vault : null, _fixture.Clock))
        {
            Running = _running,
        });

    /// <summary>The system's processes, with one child the test names.</summary>
    private sealed class ChildTree : IProcessTree
    {
        internal ProcessFacts? Child { get; set; }

        public ProcessFacts? Of(int pid) => pid == Child?.Pid ? Child : SystemProcessTree.Instance.Of(pid);
    }

    private sealed class NoStopper : IProgramStopper
    {
        public bool Stop(int pid, long started) => false;
    }
}
