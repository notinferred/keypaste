using System.Text;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Ownership;
using Keypaste.Core.Projects;
using Keypaste.Core.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// What a person's own terminal does with a project while the app has its vault open, over a real pipe: a run asks once per app, folder,
/// project and stage and is then remembered until any of them changes (T-30), goes without what its stage lacks, and gets a private key; the
/// project's names are read without asking and a folder is linked (T-76). Nothing a known AI tool started passes for the person's own.
/// </summary>
[Trait("Level", "Integration")]
public sealed class SessionAuthorityOwnRunTests : IDisposable
{
    private const string _url = "postgres://sentinel@db/own";
    private const string _privateKey = "-----BEGIN PRIVATE KEY-----\nMIIE\n-----END PRIVATE KEY-----";
    private const string _keypaste = "/usr/local/bin/keypaste";
    private const string _iterm = "/Applications/iTerm.app/Contents/MacOS/iTerm2";
    private const string _claude = "/Users/dev/.local/share/claude/versions/2.1.0";
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);
    private static readonly EntryName _keyItem = new("env/myapp", "SIGNING_KEY");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-authority-own-").FullName;
    private readonly ApproverFixture _fixture = new();
    private readonly Vault _vault;
    private readonly AuditLog _audit;
    private readonly FolderAllowances _allows;
    private readonly SessionLifetime _lifetime = new("session-one");
    private PeerLineage? _peer = From("/bin/zsh", _iterm);

    public SessionAuthorityOwnRunTests()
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
        _allows = FolderAllowances.For(_directory, VaultIdentity.Of(_directory, VaultPath), () => _vault, Save);
        Directory.CreateDirectory(Folder);
        Directory.CreateDirectory(Other);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    private string AuditPath => Path.Combine(_directory, "audit.jsonl");

    private string Folder => Path.Combine(_directory, "code", "myapp");

    private string Other => Path.Combine(_directory, "code", "other");

    private string FilePath => Path.Combine(Folder, EnvReferenceFile.FileName);

    public void Dispose()
    {
        _lifetime.Dispose();
        _vault.Dispose();
        _audit.Dispose();
        _fixture.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task An_always_allowed_run_is_asked_once_and_each_later_one_is_recorded_before_it_leaves()
    {
        await using var owner = StartOwner();
        _fixture.Channel.Answer = ApprovalAnswer.AlwaysAllowed;

        Assert.Equal(EnvOutcome.Resolved, (await RunAsync(owner, Run())).Set.Outcome);
        Assert.Equal("iTerm", _fixture.Channel.LastEnvPrompt!.RemembersApp);

        _fixture.Channel.Answer = ApprovalAnswer.Denied;
        var again = await RunAsync(owner, Run("node", "other.js"));

        Assert.Equal(EnvOutcome.Resolved, again.Set.Outcome);
        Assert.Equal(1, _fixture.Channel.Asked);
        Assert.Equal(["prompt", "own-run"], Lines(AuditTools.Run).Select(line => line.Method));
        Assert.Equal(new RunAllowance(PathIdentity.Canonical(Folder), ProjectId(), "dev", "iTerm") { StageId = ProjectRecords.StageId(_vault, "myapp", "dev") }, Assert.Single(_allows.Runs()));
        Assert.DoesNotContain(_url, File.ReadAllText(_allows.Path), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_run_allowed_once_is_asked_about_again()
    {
        await using var owner = StartOwner();
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;

        await RunAsync(owner, Run());
        await RunAsync(owner, Run());

        Assert.Equal(2, _fixture.Channel.Asked);
        Assert.Empty(_allows.Runs());
    }

    [Theory]
    [InlineData("another stage")]
    [InlineData("another folder")]
    [InlineData("another app")]
    [InlineData("an AI tool above it")]
    [InlineData("an AI tool's marker")]
    [InlineData("no app above it")]
    [InlineData("a program that is not keypaste")]
    [InlineData("a process that was not read")]
    [InlineData("a file the command line named")]
    [InlineData("chosen variables")]
    public async Task A_remembered_yes_covers_nothing_but_the_run_it_was_given_to(string difference)
    {
        await using var owner = StartOwner();
        _fixture.Channel.Answer = ApprovalAnswer.AlwaysAllowed;
        await RunAsync(owner, Run());
        _fixture.Channel.Answer = ApprovalAnswer.Denied;

        _peer = difference switch
        {
            "another app" => From("/bin/zsh", "/Applications/Visual Studio Code.app/Contents/MacOS/Electron"),
            "an AI tool above it" => From("/bin/zsh", _claude, "/bin/zsh", _iterm),
            "no app above it" => From("/bin/bash", "/usr/sbin/sshd"),
            "a program that is not keypaste" => PeerLineage.Read(500, "/usr/bin/python3", new FakeTree([new(500, "/usr/bin/python3", 400, 300), new(400, _iterm, 1, 50)]), path => path == _keypaste),
            "a process that was not read" => null,
            _ => _peer,
        };

        var reply = await RunAsync(owner, difference switch
        {
            "another stage" => Run() with { Profile = "prod" },
            "another folder" => RunIn(Other),
            "an AI tool's marker" => Run() with { UnderAgent = true },
            "a file the command line named" => Run() with { Keys = ["DATABASE_URL"], FileLines = ["DATABASE_URL"] },
            "chosen variables" => Run() with { Keys = ["DATABASE_URL"] },
            _ => Run(),
        });

        Assert.Equal(EnvOutcome.Declined, reply.Set.Outcome);
        Assert.Equal(2, _fixture.Channel.Asked);
        Assert.Empty(reply.Set.Variables);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("prod")]
    public async Task A_yes_ends_with_its_project_or_stage_even_when_another_computer_deleted_it_and_it_came_back(string? stage)
    {
        await using var owner = StartOwner();
        var run = Run() with { Profile = "prod" };
        _fixture.Channel.Answer = ApprovalAnswer.AlwaysAllowed;
        await RunAsync(owner, run);
        await RunAsync(owner, run);
        Assert.Equal(1, _fixture.Channel.Asked);

        // Straight in the vault, as a sync brings it, so nothing here ends the Yes.
        Assert.True(
            stage is null
                ? ProjectDeletion.Preview(_vault, "myapp").TryApply(_vault, out var problem)
                : StageRemoval.Preview(_vault, "myapp", stage).TryApply(_vault, out problem),
            problem);

        foreach (var recycled in _vault.ReadRecycled())
        {
            _vault.RestoreRecycled(recycled.Id);
        }

        _vault.Save();
        _fixture.Channel.Answer = ApprovalAnswer.Denied;

        Assert.Equal(EnvOutcome.Declined, (await RunAsync(owner, run)).Set.Outcome);
        Assert.Equal(2, _fixture.Channel.Asked);
    }

    [Fact]
    public async Task Prods_yes_and_devs_are_two_and_neither_answers_for_the_other()
    {
        await using var owner = StartOwner();
        var prod = Run() with { Profile = "prod" };
        _fixture.Channel.Answer = ApprovalAnswer.AlwaysAllowed;
        await RunAsync(owner, prod);
        _fixture.Channel.Answer = ApprovalAnswer.Denied;

        Assert.Equal(EnvOutcome.Declined, (await RunAsync(owner, Run())).Set.Outcome);
        Assert.Equal(EnvOutcome.Resolved, (await RunAsync(owner, prod)).Set.Outcome);
        Assert.Equal("prod", Assert.Single(_allows.Runs()).Stage);
        Assert.Equal(2, _fixture.Channel.Asked);
    }

    [Fact]
    public async Task Removing_the_yes_or_choosing_to_be_asked_every_time_makes_the_next_run_ask()
    {
        await using var owner = StartOwner();
        _fixture.Channel.Answer = ApprovalAnswer.AlwaysAllowed;
        await RunAsync(owner, Run());

        Assert.True(_allows.TryForgetRuns(run => run.App == "iTerm", out var problem), problem);
        await RunAsync(owner, Run());
        Assert.Equal(2, _fixture.Channel.Asked);

        Assert.True(_allows.TrySetAsksEveryRun(true, out problem), problem);
        Assert.Empty(_allows.Runs());
        await RunAsync(owner, Run());
        await RunAsync(owner, Run());

        Assert.Equal(4, _fixture.Channel.Asked);
        Assert.Null(_fixture.Channel.LastEnvPrompt!.RemembersApp);
        Assert.Empty(_allows.Runs());
    }

    [Fact]
    public async Task A_yes_whose_file_was_edited_by_another_program_covers_nothing()
    {
        await using var owner = StartOwner();
        _fixture.Channel.Answer = ApprovalAnswer.AlwaysAllowed;
        await RunAsync(owner, Run());
        File.WriteAllText(_allows.Path, File.ReadAllText(_allows.Path).Replace("\"dev\"", "\"prod\"", StringComparison.Ordinal));
        _fixture.Channel.Answer = ApprovalAnswer.Denied;

        Assert.Equal(EnvOutcome.Declined, (await RunAsync(owner, Run() with { Profile = "prod" })).Set.Outcome);
        Assert.Equal(2, _fixture.Channel.Asked);
    }

    [Fact]
    public async Task A_run_goes_without_what_its_stage_lacks_and_is_told_which()
    {
        await using var owner = StartOwner();
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;

        var reply = await RunAsync(owner, Run() with { Profile = "prod" });

        Assert.Equal(EnvOutcome.Resolved, reply.Set.Outcome);
        Assert.Equal([new EnvVariable("DATABASE_URL", _url)], reply.Set.Variables);
        Assert.Equal(["ONLY_DEV"], reply.Set.Lacks);
    }

    [Fact]
    public async Task A_private_key_reaches_the_persons_own_run_with_the_rest_of_the_project()
    {
        Assert.True(ProjectTag.TryFor("myapp", "dev", out var tag, out var invalid), invalid);
        _vault.CreateVariableItem(_keyItem, tag, new FieldWrite("SIGNING_KEY", _privateKey, Protect: true, FieldType.PrivateKey));
        _vault.Save();
        Assert.Equal(EnvOutcome.Unusable, EnvResolution.Resolve(_vault, "myapp", "dev", TimeProvider.System).Outcome);
        await using var owner = StartOwner();
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;

        var reply = await RunAsync(owner, Run());

        Assert.Equal(EnvOutcome.Resolved, reply.Set.Outcome);
        Assert.Contains(new EnvVariable("SIGNING_KEY", _privateKey), reply.Set.Variables);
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
    public async Task An_AI_tools_terminal_is_not_given_the_projects_names()
    {
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        var marked = await client.ReadProjectsAsync(Names(new ProjectQuestion(null)) with { UnderAgent = true }, Token);
        _peer = From("/bin/zsh", _claude, _iterm);
        var started = await client.ReadProjectsAsync(Names(new ProjectQuestion(null)), Token);

        Assert.All([marked, started], reply => Assert.Null(reply!.Reading));
        Assert.All([marked, started], reply => Assert.Equal(AuditMethod.OutOfScope, reply!.Method));
        Assert.All(Lines(AuditTools.List), line => Assert.False(line.Granted));
    }

    [Fact]
    public async Task Linking_a_folder_asks_then_writes_its_sealed_file_and_keeps_the_yes()
    {
        await using var owner = StartOwner();
        _fixture.Channel.FolderAnswer = ApprovalAnswer.ApprovedOnce;

        var reply = await LinkAsync(owner, new LinkFolderRequest(Folder, "myapp"));

        Assert.True(reply.Linked, reply.Reason);
        Assert.Equal(("myapp", true, 0), (reply.Project, reply.Allowed, reply.Literals));
        Assert.Equal("keypaste project use", Assert.Single(_fixture.Channel.FolderPrompts).Identity.Agent);
        Assert.Equal(SealedEnvFileRead.Read, SealedEnvFile.TryRead(File.ReadAllBytes(FilePath), out var file, out var problem));
        Assert.Equal(EnvSealCheck.Verified, file!.TryVerify(_vault, out _, out problem));
        Assert.True(_allows.Allows(Folder, ProjectId()), problem);
        Assert.True(Assert.Single(Lines(AuditTools.Edit)).Granted);
    }

    [Fact]
    public async Task Linking_a_second_folder_after_the_project_gained_a_variable_leaves_nothing_unsaved()
    {
        await using var owner = StartOwner();
        _fixture.Channel.FolderAnswer = ApprovalAnswer.ApprovedOnce;
        Assert.True((await LinkAsync(owner, new LinkFolderRequest(Folder, "myapp"))).Linked);
        ProjectVariables.Set(_vault, "myapp", "NEW_KEY", "new-value");
        _vault.Save();

        var reply = await LinkAsync(owner, new LinkFolderRequest(Other, "myapp"));

        Assert.True(reply.Linked, reply.Reason);
        Assert.False(ProjectSealKey.Ensure(_vault, "myapp").Changed);
        Assert.False(_vault.Modified);
    }

    [Fact]
    public async Task A_folder_the_person_does_not_allow_is_left_without_a_file_or_a_yes()
    {
        await using var owner = StartOwner();
        _fixture.Channel.FolderAnswer = ApprovalAnswer.Denied;

        var reply = await LinkAsync(owner, new LinkFolderRequest(Folder, "myapp"));

        Assert.False(reply.Linked);
        Assert.False(File.Exists(FilePath));
        Assert.Empty(_allows.All());
        Assert.False(Assert.Single(Lines(AuditTools.Edit)).Granted);
    }

    [Fact]
    public async Task A_file_that_names_no_project_is_shown_as_it_will_be_sealed_before_it_is()
    {
        var bytes = Encoding.UTF8.GetBytes("LOG_LEVEL=debug\n");
        File.WriteAllBytes(FilePath, bytes);
        await using var owner = StartOwner();
        _fixture.Channel.SealAnswer = ApprovalAnswer.ApprovedOnce;

        var reply = await LinkAsync(owner, new LinkFolderRequest(Folder, "myapp") { File = bytes });

        Assert.True(reply.Linked, reply.Reason);
        Assert.Equal(1, reply.Literals);
        Assert.Contains(Assert.Single(_fixture.Channel.SealPrompts).Lines, line => line is { Text: "LOG_LEVEL=", Literal: "debug" });
        Assert.Contains("LOG_LEVEL=debug", File.ReadAllText(FilePath), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_folder_is_not_linked_to_a_project_the_vault_does_not_hold_and_nobody_is_asked()
    {
        await using var owner = StartOwner();

        var reply = await LinkAsync(owner, new LinkFolderRequest(Folder, "nothere"));

        Assert.False(reply.Linked);
        Assert.Equal(AuditMethod.OutOfScope, reply.Method);
        Assert.Empty(_fixture.Channel.FolderPrompts);
    }

    /// <summary>keypaste, started by <paramref name="ancestors"/>, its parent first.</summary>
    private static PeerLineage From(params string[] ancestors)
    {
        var chain = new List<ProcessFacts> { new(500, _keypaste, 499, 300, Terminal: 1) };
        chain.AddRange(ancestors.Select((path, index) => new ProcessFacts(499 - index, path, index == ancestors.Length - 1 ? 1 : 498 - index, 200 - index, Terminal: 1)));
        return PeerLineage.Read(500, _keypaste, new FakeTree([.. chain]), path => path == _keypaste);
    }

    private EnvRequest Run(params string[] command) => RunIn(Folder, command);

    private EnvRequest RunIn(string folder, params string[] command) =>
        new("myapp", command.Length == 0 ? ["npm", "start"] : command, folder) { Vault = VaultPath, Session = _lifetime.Id };

    private ProjectNamesRequest Names(ProjectQuestion question) => new(question) { Vault = VaultPath, Session = _lifetime.Id };

    private string ProjectId() => ProjectRecords.Find(_vault, "myapp")!.Id;

    private List<AuditEntry> Lines(string tool)
    {
        Assert.True(AuditReader.TryRead(AuditPath, out var entries, out _, out var error), error);
        return [.. entries.Where(entry => entry.Tool == tool)];
    }

    private async Task<EnvReply> RunAsync(ServedOwner owner, EnvRequest request)
    {
        // A refusal holds the same request for a minute, which is not what these tests are about.
        _fixture.Clock.Advance(TimeSpan.FromMinutes(2));
        await using var client = await AttachedAsync(owner);
        var reply = await client.ReleaseEnvAsync(request, Token);
        Assert.NotNull(reply);
        return reply;
    }

    private async Task<LinkFolderReply> LinkAsync(ServedOwner owner, LinkFolderRequest request)
    {
        await using var client = await AttachedAsync(owner);
        var reply = await client.LinkFolderAsync(request with { Vault = VaultPath, Session = _lifetime.Id }, Token);
        Assert.NotNull(reply);
        return reply;
    }

    private async Task<ApproverClient> AttachedAsync(ServedOwner owner)
    {
        var client = await ApproverClient.TryConnectAsync(owner.PipeName, _wait, Token);
        Assert.NotNull(client);
        Assert.True((await client.AttachAsync(new AttachRequest(VaultPath), Token))?.Attached);
        return client;
    }

    private AgentSave Save(Func<Vault, bool> edit)
    {
        if (edit(_vault))
        {
            _vault.Save();
        }

        return AgentSave.Saved;
    }

    private ServedOwner StartOwner()
    {
        var owner = ServedOwner.Serve(new SessionAuthority(
            VaultIdentity.Of(_directory, VaultPath),
            () => _lifetime,
            _fixture.Handler,
            () => _audit,
            new SessionEnvironments(_fixture.Gate, lifetime => ReferenceEquals(lifetime, _lifetime) && lifetime.IsLive ? _vault : null, _fixture.Clock)
            {
                Folders = _allows,
                Save = Save,
                Home = _directory,
            },
            clock: _fixture.Clock));

        owner.Authority.Peer = () => _peer;
        return owner;
    }

    private sealed class FakeTree(params ProcessFacts[] processes) : IProcessTree
    {
        public ProcessFacts? Of(int pid) => processes.FirstOrDefault(process => process.Pid == pid);
    }
}
