using System.Text;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Ownership;
using Keypaste.Core.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// What a person's own terminal does with a project while the app has its vault open, over a real pipe: the project's names
/// are read without asking. Nothing a known AI tool started passes for the person's own.
/// </summary>
[Trait("Level", "Integration")]
public sealed class SessionAuthorityOwnTerminalTests : IDisposable
{
    private const string _url = "postgres://sentinel@db/own";
    private const string _keypaste = "/usr/local/bin/keypaste";
    private const string _iterm = "/Applications/iTerm.app/Contents/MacOS/iTerm2";
    private const string _claude = "/Users/dev/.local/share/claude/versions/2.1.0";
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-authority-own-").FullName;
    private readonly ApproverFixture _fixture = new();
    private readonly Vault _vault;
    private readonly AuditLog _audit;
    private readonly SessionLifetime _lifetime = new("session-one");
    private PeerLineage? _peer = From("/bin/zsh", _iterm);

    public SessionAuthorityOwnTerminalTests()
    {
        using (var created = ClaimedVault.Create(VaultPath, EnvStoreTests.MasterPassword))
        {
            ProjectVariables.Set(created, "myapp", "DATABASE_URL", _url);
            ProjectVariables.Set(created, "myapp", "ONLY_DEV", "only-dev-value");
            ProjectVariables.Set(created, "myapp", "prod", "DATABASE_URL", _url);
            created.Save();
        }

        _vault = ClaimedVault.Open(VaultPath, EnvStoreTests.MasterPassword);
        Assert.True(AuditLog.TryOpen(AuditPath, _fixture.Clock, out var audit, out var error), error);
        _audit = audit;
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    private string AuditPath => Path.Combine(_directory, "audit.jsonl");

    public void Dispose()
    {
        _lifetime.Dispose();
        _vault.Dispose();
        _audit.Dispose();
        _fixture.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task The_projects_names_are_read_without_asking_recorded_and_hold_no_value()
    {
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        var all = await client.ReadProjectsAsync(Names(new ProjectQuestion(null)), Token);
        var one = await client.ReadProjectsAsync(Names(new ProjectQuestion("myapp")), Token);
        var compared = await client.ReadProjectsAsync(Names(new ProjectQuestion("myapp", Compares: true)), Token);

        Assert.Equal(0, _fixture.Channel.Asked);
        Assert.Equal(["dev", "prod"], Assert.Single(all!.Reading!.Projects).Environments.Select(stage => stage.Name));
        Assert.Equal(["dev DATABASE_URL", "dev ONLY_DEV", "prod DATABASE_URL"], one!.Reading!.Keys.Select(key => $"{key.Stage} {key.Key}"));
        var pair = Assert.Single(compared!.Reading!.Comparisons);
        Assert.Equal(("dev", "prod"), (pair.A, pair.B));
        Assert.Contains(pair.Lines, line => line is { Key: "DATABASE_URL", Kind: EnvDiffKind.SameValue });
        Assert.Contains(pair.Lines, line => line is { Key: "ONLY_DEV", Kind: EnvDiffKind.Missing, Profile: "prod" });
        Assert.DoesNotContain(_url, Encoding.UTF8.GetString(ApproverProtocol.Encode(compared)), StringComparison.Ordinal);
        Assert.Equal(["looked-up", "looked-up", "looked-up"], Lines(AuditTools.List).Select(line => line.Method));
    }

    [Fact]
    public async Task A_terminal_that_is_not_known_to_be_the_persons_is_not_given_the_projects_names()
    {
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        var marked = await client.ReadProjectsAsync(Names(new ProjectQuestion(null)) with { UnderAgent = true }, Token);
        _peer = From("/bin/zsh", _claude, _iterm);
        var started = await client.ReadProjectsAsync(Names(new ProjectQuestion(null)), Token);
        _peer = From("/bin/bash", "/usr/sbin/sshd");
        var remote = await client.ReadProjectsAsync(Names(new ProjectQuestion(null)), Token);
        _peer = null;
        var unread = await client.ReadProjectsAsync(Names(new ProjectQuestion(null)), Token);

        Assert.All([marked, started, remote, unread], reply => Assert.Null(reply!.Reading));
        Assert.All([marked, started, remote, unread], reply => Assert.Equal(AuditMethod.OutOfScope, reply!.Method));
        Assert.All(Lines(AuditTools.List), line => Assert.False(line.Granted));
    }

    /// <summary>keypaste, started by <paramref name="ancestors"/>, its parent first.</summary>
    private static PeerLineage From(params string[] ancestors)
    {
        var chain = new List<ProcessFacts> { new(500, _keypaste, 499, 300, Terminal: 1) };
        chain.AddRange(ancestors.Select((path, index) => new ProcessFacts(499 - index, path, index == ancestors.Length - 1 ? 1 : 498 - index, 200 - index, Terminal: 1)));
        return PeerLineage.Read(500, _keypaste, new FakeTree([.. chain]), path => path == _keypaste);
    }

    private ProjectNamesRequest Names(ProjectQuestion question) => new(question) { Vault = VaultPath, Session = _lifetime.Id };

    private List<AuditEntry> Lines(string tool)
    {
        Assert.True(AuditReader.TryRead(AuditPath, out var entries, out _, out var error), error);
        return [.. entries.Where(entry => entry.Tool == tool)];
    }

    private async Task<ApproverClient> AttachedAsync(ServedOwner owner)
    {
        var client = await ApproverClient.TryConnectAsync(owner.PipeName, _wait, Token);
        Assert.NotNull(client);
        Assert.True((await client.AttachAsync(new AttachRequest(VaultPath), Token))?.Attached);
        return client;
    }

    private ServedOwner StartOwner()
    {
        var owner = ServedOwner.Serve(new SessionAuthority(
            VaultIdentity.Of(_directory, VaultPath),
            () => _lifetime,
            _fixture.Handler,
            () => _audit,
            new SessionEnvironments(_fixture.Gate, lifetime => ReferenceEquals(lifetime, _lifetime) && lifetime.IsLive ? _vault : null, _fixture.Clock),
            clock: _fixture.Clock));

        owner.Authority.Peer = () => _peer;
        return owner;
    }

    private sealed class FakeTree(params ProcessFacts[] processes) : IProcessTree
    {
        public ProcessFacts? Of(int pid) => processes.FirstOrDefault(process => process.Pid == pid);
    }
}
