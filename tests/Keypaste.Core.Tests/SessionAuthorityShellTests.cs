using System.Text;
using System.Text.Json;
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
/// A shell hook's load over a real pipe: bound to the interactive shell the system shows started the asking keypaste, asked
/// once per shell with Allow in this terminal, loaded again unasked under that grant until the lock, each load recorded before
/// it is released, a protected stage never loaded, and the question whether a grant stands answered with nothing released or
/// recorded (THREATS.md T-65).
/// </summary>
[Trait("Level", "Integration")]
public sealed class SessionAuthorityShellTests : IDisposable
{
    private const string _token = "sk_live_shell_owner_sentinel";
    private const string _url = "postgres://sentinel@db/shell";
    private const string _keypaste = "/usr/local/bin/keypaste";
    private const string _zsh = "/bin/zsh";
    private const string _iterm = "/Applications/iTerm.app/Contents/MacOS/iTerm2";
    private const long _tty = 0x1000003;
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-authority-shell-").FullName;
    private readonly ApproverFixture _fixture = new();
    private readonly Vault _vault;
    private readonly AuditLog _audit;
    private SessionLifetime? _lifetime = new("session-one");

    public SessionAuthorityShellTests()
    {
        using (var created = ClaimedVault.Create(VaultPath, EnvStoreTests.MasterPassword))
        {
            ProjectVariables.Set(created, "billing", "TOKEN", _token);
            ProjectVariables.Set(created, "billing", "DATABASE_URL", _url);
            ProjectVariables.Set(created, "billing", "prod", "TOKEN", _token);
            created.Save();
        }

        _vault = ClaimedVault.Open(VaultPath, EnvStoreTests.MasterPassword);
        Assert.True(AuditLog.TryOpen(AuditPath, _fixture.Clock, out var audit, out var error), error);
        _audit = audit;
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    private string AuditPath => Path.Combine(_directory, "audit.jsonl");

    private string Folder => Path.Combine(_directory, "billing");

    public void Dispose()
    {
        _lifetime?.Dispose();
        _vault.Dispose();
        _audit.Dispose();
        _fixture.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    /// <summary>keypaste, run by <c>$(…)</c> in a zsh subshell of the interactive zsh <paramref name="shell"/>, in iTerm.</summary>
    private static PeerLineage InShell(int shell = 300, long started = 100, long? terminal = _tty, params ProcessFacts[] between)
    {
        var chain = new List<ProcessFacts> { new(500, _keypaste, between.Length > 0 ? between[0].Pid : 400, 300, Terminal: terminal) };
        chain.AddRange(between.Length > 0 ? between : [new ProcessFacts(400, _zsh, shell, 250, Terminal: terminal)]);
        chain[^1] = chain[^1] with { Parent = shell };
        chain.Add(new ProcessFacts(shell, _zsh, 200, started, Terminal: terminal));
        chain.Add(new ProcessFacts(200, _iterm, 1, 50));

        return PeerLineage.Read(500, _keypaste, new FakeTree([.. chain]), path => path == _keypaste);
    }

    private ShellLoadRequest Load(int shell = 300, string stage = "dev") =>
        new("billing", stage, Folder, ShellKind.Zsh, shell) { Vault = VaultPath, Session = _lifetime!.Id };

    [Fact]
    public async Task The_first_load_asks_naming_the_stage_names_folder_shell_and_app_and_is_recorded_as_the_persons_answer()
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner(InShell());
        await using var client = await AttachedAsync(owner);

        var reply = await client.LoadShellAsync(Load(), Token);

        Assert.NotNull(reply);
        Assert.Equal(EnvOutcome.Resolved, reply.Set.Outcome);
        Assert.Equal([new EnvVariable("DATABASE_URL", _url), new EnvVariable("TOKEN", _token)], reply.Set.Variables);

        var prompt = Assert.IsType<ShellLoadPrompt>(_fixture.Channel.LastShellPrompt);
        Assert.Equal("billing", prompt.Project);
        Assert.Equal("dev", prompt.Stage);
        Assert.Equal(["DATABASE_URL", "TOKEN"], prompt.Keys);
        Assert.Equal(Folder, prompt.Directory);
        Assert.Equal("zsh (pid 300)", prompt.Shell);
        Assert.Equal("iTerm", prompt.App);
        Assert.False(prompt.DenyByDefault);
        Assert.DoesNotContain(_token, prompt.ToString(), StringComparison.Ordinal);

        var line = Assert.Single(AuditLines());
        Assert.Equal("granted", line.GetProperty("decision").GetString());
        Assert.Equal("prompt", line.GetProperty("method").GetString());
        Assert.Equal("keypaste hook zsh", line.GetProperty("client").GetProperty("name").GetString());
        Assert.Equal("hook", line.GetProperty("actor").GetString());
        Assert.Equal($"2 variable(s), into zsh 300 in {Folder}", line.GetProperty("reason").GetString());
        Assert.DoesNotContain(_token, AuditText(), StringComparison.Ordinal);
        Assert.Equal(1, owner.Authority.ShellGrantCount);
    }

    /// <summary>Re-entering the folder in the same shell loads without asking, and every load is its own line, written before it is released.</summary>
    [Fact]
    public async Task Each_reload_under_the_grant_is_unasked_and_recorded()
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner(InShell());

        foreach (var _ in Enumerable.Range(0, 3))
        {
            await using var client = await AttachedAsync(owner);
            Assert.Equal(EnvOutcome.Resolved, (await client.LoadShellAsync(Load(), Token))?.Set.Outcome);
        }

        Assert.Equal(1, _fixture.Channel.Asked);
        var lines = AuditLines();
        Assert.Equal(["prompt", "shell-grant", "shell-grant"], lines.Select(line => line.GetProperty("method").GetString()));
        Assert.All(lines, line => Assert.Equal("granted", line.GetProperty("decision").GetString()));
    }

    /// <summary>A stage renamed while a terminal holds a grant to load it ends that grant: the stage the person allowed is gone, and the new name is asked about.</summary>
    [Fact]
    public async Task Renaming_a_stage_ends_a_terminals_grant_to_load_it()
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner(InShell());

        await using (var client = await AttachedAsync(owner))
        {
            Assert.Equal(EnvOutcome.Resolved, (await client.LoadShellAsync(Load(), Token))?.Set.Outcome);
        }

        Assert.Equal(1, owner.Authority.ShellGrantCount);
        var identity = VaultIdentity.Of(_directory, VaultPath);
        Assert.Equal(0, owner.Authority.EndShellGrants(ShellGrantScope.Of(_vault, identity, "billing", "staging")));
        Assert.Equal(1, owner.Authority.ShellGrantCount);
        Assert.Equal(1, owner.Authority.EndShellGrants(ShellGrantScope.Of(_vault, identity, "billing", "dev")));
        Assert.Equal(0, owner.Authority.ShellGrantCount);

        await using (var again = await AttachedAsync(owner))
        {
            await again.LoadShellAsync(Load(), Token);
        }

        Assert.Equal(2, _fixture.Channel.Asked);
    }

    /// <summary>A set that changed since the person allowed it is asked about again, as the names it now holds.</summary>
    [Fact]
    public async Task A_set_with_a_new_name_is_asked_again_under_the_grant()
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner(InShell());
        await using (var client = await AttachedAsync(owner))
        {
            await client.LoadShellAsync(Load(), Token);
        }

        ProjectVariables.Set(_vault, "billing", "NEW_KEY", "added");
        _vault.Save();

        await using (var client = await AttachedAsync(owner))
        {
            Assert.Equal(EnvOutcome.Resolved, (await client.LoadShellAsync(Load(), Token))?.Set.Outcome);
        }

        Assert.Equal(2, _fixture.Channel.Asked);
        Assert.Contains("NEW_KEY", _fixture.Channel.LastShellPrompt!.Keys);
    }

    /// <summary>The question whether a grant stands is answered from the grants alone: no value, no prompt and no line.</summary>
    [Fact]
    public async Task The_alive_question_releases_nothing_and_records_nothing()
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner(InShell());
        await using var client = await AttachedAsync(owner);

        var before = await client.IsShellGrantAliveAsync(Load(), Token);
        Assert.Empty(AuditLines());

        await client.LoadShellAsync(Load(), Token);
        var after = await client.IsShellGrantAliveAsync(Load(), Token);
        var otherStage = await client.IsShellGrantAliveAsync(Load(stage: "staging"), Token);

        Assert.False(before?.Alive);
        Assert.True(after?.Alive);
        Assert.False(otherStage?.Alive);
        Assert.Equal(1, _fixture.Channel.Asked);
        Assert.Single(AuditLines());
        Assert.False(after!.Held);

        // A change not saved yet puts a load off, which this says without recording a refusal.
        ProjectVariables.Set(_vault, "billing", "NEW_KEY", "added");
        Assert.True((await client.IsShellGrantAliveAsync(Load(), Token))!.Held);
        Assert.Single(AuditLines());

        var frame = ApproverProtocol.Encode(after);
        Assert.DoesNotContain(_token, Encoding.UTF8.GetString(frame), StringComparison.Ordinal);
    }

    /// <summary>An id the system gave a newer process is another shell: its start time differs, so the grant does not reach it.</summary>
    [Fact]
    public async Task A_reused_pid_holds_no_grant_and_is_asked_again()
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner(InShell(started: 100));
        await using (var client = await AttachedAsync(owner))
        {
            await client.LoadShellAsync(Load(), Token);
        }

        owner.Authority.Peer = () => InShell(started: 200);

        await using (var client = await AttachedAsync(owner))
        {
            Assert.False((await client.IsShellGrantAliveAsync(Load(), Token))?.Alive);
            Assert.Equal(EnvOutcome.Resolved, (await client.LoadShellAsync(Load(), Token))?.Set.Outcome);
        }

        Assert.Equal(2, _fixture.Channel.Asked);
    }

    /// <summary>A start time the hook sends that is not the shell's is refused unasked, whatever the grant.</summary>
    [Fact]
    public async Task A_claimed_start_time_that_is_not_the_shells_is_refused_unasked()
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner(InShell(started: 100));
        await using var client = await AttachedAsync(owner);

        var reply = await client.LoadShellAsync(Load() with { ShellStart = 101 }, Token);

        Assert.Equal(EnvOutcome.Unauthorized, reply?.Set.Outcome);
        Assert.Empty(reply!.Set.Variables);
        Assert.Equal(0, _fixture.Channel.Asked);
        Assert.Equal("unbound", Assert.Single(AuditLines()).GetProperty("method").GetString());
    }

    /// <summary>What stands between keypaste and the shell in each case: an agent's Node, another program's shell, an agent's CLI between two zsh processes.</summary>
    private static ProcessFacts[] Between(string what) => what switch
    {
        "node" => [new ProcessFacts(400, "/opt/homebrew/bin/node", 300, 250, Terminal: _tty)],
        "bash" => [new ProcessFacts(400, "/bin/bash", 300, 250, Terminal: _tty)],
        _ => [new ProcessFacts(400, _zsh, 401, 250, Terminal: _tty), new ProcessFacts(401, "/Users/me/.local/bin/claude", 300, 240, Terminal: _tty)],
    };

    /// <summary>Anything but subshells of the same program between keypaste and the shell refuses the load before anybody is asked.</summary>
    [Theory]
    [InlineData("node")]
    [InlineData("bash")]
    [InlineData("claude")]
    public async Task A_non_shell_in_the_chain_is_refused_unasked(string between)
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner(InShell(between: Between(between)));
        await using var client = await AttachedAsync(owner);

        var reply = await client.LoadShellAsync(Load(), Token);

        Assert.NotNull(reply);
        Assert.Equal(EnvOutcome.Unauthorized, reply.Set.Outcome);
        Assert.Empty(reply.Set.Variables);
        Assert.Contains(between, reply.Reason, StringComparison.Ordinal);
        Assert.Equal(0, _fixture.Channel.Asked);

        var line = Assert.Single(AuditLines());
        Assert.Equal("denied", line.GetProperty("decision").GetString());
        Assert.Equal("unbound", line.GetProperty("method").GetString());
    }

    /// <summary>A program that is not keypaste, speaking the pipe from inside the shell, is no hook.</summary>
    [Fact]
    public async Task A_caller_that_is_not_keypaste_is_refused_unasked()
    {
        var tree = new FakeTree(
            new ProcessFacts(500, "/opt/homebrew/bin/node", 300, 300, Terminal: _tty),
            new ProcessFacts(300, _zsh, 200, 100, Terminal: _tty));
        await using var owner = StartOwner(PeerLineage.Read(500, "/opt/homebrew/bin/node", tree, path => path == _keypaste));
        await using var client = await AttachedAsync(owner);

        var reply = await client.LoadShellAsync(Load(), Token);

        Assert.Equal(EnvOutcome.Unauthorized, reply?.Set.Outcome);
        Assert.Equal(0, _fixture.Channel.Asked);
    }

    [Fact]
    public async Task A_shell_with_no_terminal_is_refused_where_one_is_read()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no controlling terminal to read");

        await using var owner = StartOwner(InShell(terminal: null));
        await using var client = await AttachedAsync(owner);

        var reply = await client.LoadShellAsync(Load(), Token);

        Assert.Equal(EnvOutcome.Unauthorized, reply?.Set.Outcome);
        Assert.Contains("no terminal", reply!.Reason, StringComparison.Ordinal);
        Assert.Equal(0, _fixture.Channel.Asked);
    }

    /// <summary>A grant and a refusal are each one shell's: another shell is asked, and a refusal in one holds no other back.</summary>
    [Fact]
    public async Task Another_shell_asks_again_whatever_the_first_was_told()
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner(InShell(shell: 300));
        await using (var client = await AttachedAsync(owner))
        {
            await client.LoadShellAsync(Load(shell: 300), Token);
        }

        owner.Authority.Peer = () => InShell(shell: 600);
        _fixture.Channel.Answer = ApprovalAnswer.Denied;

        await using (var client = await AttachedAsync(owner))
        {
            Assert.False((await client.IsShellGrantAliveAsync(Load(shell: 600), Token))?.Alive);
            Assert.Equal(EnvOutcome.Declined, (await client.LoadShellAsync(Load(shell: 600), Token))?.Set.Outcome);
        }

        owner.Authority.Peer = () => InShell(shell: 700);
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;

        await using (var client = await AttachedAsync(owner))
        {
            Assert.Equal(EnvOutcome.Resolved, (await client.LoadShellAsync(Load(shell: 700), Token))?.Set.Outcome);
        }

        Assert.Equal(3, _fixture.Channel.Asked);
    }

    /// <summary>A protected stage is refused before anybody is asked, granted shell or not, and so is a set holding a protected item.</summary>
    [Fact]
    public async Task A_protected_stage_never_loads_into_a_shell()
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner(InShell());
        await using var client = await AttachedAsync(owner);
        await client.LoadShellAsync(Load(), Token);

        var prod = await client.LoadShellAsync(Load(stage: "prod"), Token);

        var stripe = new EntryName("services", "Stripe");
        _vault.AddEntry(new VaultEntry { GroupPath = stripe.GroupPath, Title = stripe.Title });
        Assert.True(_vault.SetFields(stripe, [new FieldWrite("STRIPE_KEY", _token)]));
        Assert.True(_vault.AddTag(stripe, "env:billing"));
        Assert.True(_vault.AddTag(stripe, "env:billing:prod"));
        _vault.Save();
        var taggedProd = await client.LoadShellAsync(Load(), Token);

        foreach (var reply in new[] { prod, taggedProd })
        {
            Assert.NotNull(reply);
            Assert.Equal(EnvOutcome.Unauthorized, reply.Set.Outcome);
            Assert.Empty(reply.Set.Variables);
        }

        Assert.Equal(1, _fixture.Channel.Asked);
        Assert.Equal(["prompt", "protected", "protected"], AuditLines().Select(line => line.GetProperty("method").GetString()));
    }

    /// <summary>A refusal, or a question nobody answered, holds the same shell's next load back for a minute without asking; then it is asked again.</summary>
    [Theory]
    [InlineData(ApprovalAnswer.Denied)]
    [InlineData(ApprovalAnswer.TimedOut)]
    public async Task A_refused_or_unanswered_load_cools_that_shell_for_a_minute(ApprovalAnswer first)
    {
        _fixture.Channel.Answer = first;
        await using var owner = StartOwner(InShell());
        await using var client = await AttachedAsync(owner);

        Assert.Equal(EnvOutcome.Declined, (await client.LoadShellAsync(Load(), Token))?.Set.Outcome);

        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        var cooling = await client.LoadShellAsync(Load(), Token);

        Assert.Equal(EnvOutcome.Declined, cooling?.Set.Outcome);
        Assert.Equal(AuditMethod.Cooldown, cooling?.Refusal);
        Assert.Equal(1, _fixture.Channel.Asked);
        Assert.Equal("cooldown", AuditLines()[^1].GetProperty("method").GetString());

        _fixture.Clock.Advance(TimeSpan.FromSeconds(ApprovalLimits.DefaultCooldownSeconds + 1));

        Assert.Equal(EnvOutcome.Resolved, (await client.LoadShellAsync(Load(), Token))?.Set.Outcome);
        Assert.Equal(2, _fixture.Channel.Asked);
    }

    /// <summary>A project made under a name another project had is not the one the person allowed, even when nothing told the owner of the rename, as a change made by another program does not.</summary>
    [Fact]
    public async Task A_new_project_under_a_renamed_projects_name_is_asked_about()
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner(InShell());

        await using (var client = await AttachedAsync(owner))
        {
            Assert.Equal(EnvOutcome.Resolved, (await client.LoadShellAsync(Load(), Token))?.Set.Outcome);
        }

        Assert.True(ProjectRename.Preview(_vault, "billing", "payments").TryApply(_vault, out var problem), problem);
        ProjectVariables.Set(_vault, "billing", "TOKEN", "another-project");
        ProjectVariables.Set(_vault, "billing", "DATABASE_URL", "another-project");
        _vault.Save();
        _fixture.Channel.Answer = ApprovalAnswer.Denied;

        await using (var again = await AttachedAsync(owner))
        {
            Assert.Equal(EnvOutcome.Declined, (await again.LoadShellAsync(Load(), Token))?.Set.Outcome);
        }

        Assert.Equal(2, _fixture.Channel.Asked);
    }

    /// <summary>What a project's grants are held under is read before a rename, so its old name still finds them after.</summary>
    [Fact]
    public async Task A_projects_grants_read_before_its_rename_end_after_it()
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner(InShell());

        await using (var client = await AttachedAsync(owner))
        {
            Assert.Equal(EnvOutcome.Resolved, (await client.LoadShellAsync(Load(), Token))?.Set.Outcome);
        }

        var gone = ShellGrantScope.Of(_vault, VaultIdentity.Of(_directory, VaultPath), "billing", stage: null);
        Assert.True(ProjectRename.Preview(_vault, "billing", "payments").TryApply(_vault, out var problem), problem);

        Assert.Equal(1, owner.Authority.EndShellGrants(gone));
        Assert.Equal(0, owner.Authority.ShellGrantCount);
    }

    /// <summary>Each refusal carries its code beside its words, so a terminal tells a person's Deny from a busy approver.</summary>
    [Theory]
    [InlineData(ApprovalAnswer.Denied, AuditMethod.Prompt)]
    [InlineData(ApprovalAnswer.Busy, AuditMethod.Busy)]
    [InlineData(ApprovalAnswer.TimedOut, AuditMethod.TimedOut)]
    public async Task A_refused_load_carries_its_code(ApprovalAnswer answer, AuditMethod code)
    {
        _fixture.Channel.Answer = answer;
        await using var owner = StartOwner(InShell());
        await using var client = await AttachedAsync(owner);

        var reply = await client.LoadShellAsync(Load(), Token);

        Assert.Equal(EnvOutcome.Declined, reply?.Set.Outcome);
        Assert.Equal(code, reply?.Refusal);
    }

    /// <summary>The lock forgets every grant: the shell is asked again in the next unlock, and its alive question says no.</summary>
    [Fact]
    public async Task A_lock_ends_every_grant()
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner(InShell());
        await using (var client = await AttachedAsync(owner))
        {
            await client.LoadShellAsync(Load(), Token);
        }

        _lifetime!.End();
        Assert.Equal(0, owner.Authority.ShellGrantCount);
        _lifetime = new SessionLifetime("session-two");

        await using (var client = await AttachedAsync(owner))
        {
            Assert.False((await client.IsShellGrantAliveAsync(Load(), Token))?.Alive);
            Assert.Equal(EnvOutcome.Resolved, (await client.LoadShellAsync(Load(), Token))?.Set.Outcome);
        }

        Assert.Equal(2, _fixture.Channel.Asked);
    }

    [Fact]
    public async Task A_lock_withdraws_a_waiting_prompt_and_grants_nothing()
    {
        _fixture.Channel.Hold = true;
        await using var owner = StartOwner(InShell());
        await using var client = await AttachedAsync(owner);

        var pending = client.LoadShellAsync(Load(), Token).AsTask();
        await _fixture.Channel.Waiting.WaitAsync(_wait, Token);
        _lifetime!.End();
        var reply = await pending.WaitAsync(_wait, Token);

        Assert.NotNull(reply);
        Assert.Equal(EnvOutcome.Locked, reply.Set.Outcome);
        Assert.Empty(reply.Set.Variables);
        Assert.True(_fixture.Channel.Withdrawn);
        Assert.Equal(0, owner.Authority.ShellGrantCount);
        Assert.Equal("vault-locked", Assert.Single(AuditLines()).GetProperty("method").GetString());
    }

    /// <summary>No record, no release: a load whose line cannot be written is refused, and the person's allow grants nothing (T-6).</summary>
    [Fact]
    public async Task A_load_whose_line_cannot_be_written_releases_nothing_and_grants_nothing()
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner(InShell());
        await using var client = await AttachedAsync(owner);

        EnvReply? reply;
        using (new FileStream(AuditPath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            reply = await client.LoadShellAsync(Load(), Token);
        }

        Assert.NotNull(reply);
        Assert.Equal(EnvOutcome.Unreadable, reply.Set.Outcome);
        Assert.Equal("the audit log could not be written", reply.Reason);
        Assert.Empty(reply.Set.Variables);
        Assert.Equal(0, owner.Authority.ShellGrantCount);
        Assert.False((await client.IsShellGrantAliveAsync(Load(), Token))?.Alive);
    }

    /// <summary>
    /// A shell's lines use method words this version adds, and <c>keypaste log verify</c> reads a word it does not know, as an
    /// older keypaste meets these, as any other: the chain is what it checks.
    /// </summary>
    [Fact]
    public async Task Log_verify_accepts_the_new_method_words_and_any_word_it_does_not_know()
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using (var owner = StartOwner(InShell()))
        {
            await using var client = await AttachedAsync(owner);
            await client.LoadShellAsync(Load(), Token);
            await client.LoadShellAsync(Load(), Token);
            await client.LoadShellAsync(Load(stage: "prod"), Token);
            owner.Authority.Peer = () => null;
            await client.LoadShellAsync(Load(), Token);
        }

        _audit.Dispose();
        Assert.Equal(["prompt", "shell-grant", "protected", "unbound"], AuditLines().Select(line => line.GetProperty("method").GetString()));
        Assert.Equal(AuditChainVerdict.Intact, AuditChainVerifier.Verify(AuditPath).Verdict);

        // The last line rewritten as a later keypaste would write it, its hash recomputed as that version's writer would.
        var lines = File.ReadAllText(AuditPath).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var later = lines[^1].Replace("\"method\":\"unbound\"", "\"method\":\"a-word-from-a-later-version\"", StringComparison.Ordinal);
        var committed = later[..later.LastIndexOf(",\"hash\":\"", StringComparison.Ordinal)];
        lines[^1] = $"{committed},\"hash\":\"{AuditChain.HashOf(Encoding.UTF8.GetBytes(committed))}\"}}";
        File.WriteAllText(AuditPath, string.Join('\n', lines) + "\n");

        Assert.Equal(AuditChainVerdict.Intact, AuditChainVerifier.Verify(AuditPath).Verdict);
        Assert.True(AuditReader.TryRead(AuditPath, out var entries, out var unreadable, out var failure), failure);
        Assert.Equal(0, unreadable);
        Assert.Equal("a-word-from-a-later-version", entries[^1].Method);
    }

    [Fact]
    public async Task A_standing_grant_says_when_a_value_changed_and_the_next_load_gives_it_without_asking()
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner(InShell());
        await using var client = await AttachedAsync(owner);
        await client.LoadShellAsync(Load(), Token);
        Assert.False((await client.IsShellGrantAliveAsync(Load(), Token))!.Changed);

        ProjectVariables.Set(_vault, "billing", "TOKEN", "rotated");
        _vault.Save();
        _fixture.Channel.Answer = ApprovalAnswer.Denied;

        var alive = await client.IsShellGrantAliveAsync(Load(), Token);
        Assert.Equal((true, true), (alive!.Alive, alive.Changed));

        var again = await client.LoadShellAsync(Load(), Token);
        Assert.Equal(EnvOutcome.Resolved, again!.Set.Outcome);
        Assert.Contains(new EnvVariable("TOKEN", "rotated"), again.Set.Variables);
        Assert.Equal(1, _fixture.Channel.Asked);
        Assert.False((await client.IsShellGrantAliveAsync(Load(), Token))!.Changed);
        Assert.Equal(["prompt", "shell-grant"], AuditLines().Select(line => line.GetProperty("method").GetString()));
    }

    [Fact]
    public async Task A_name_added_since_the_person_answered_is_asked_about()
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner(InShell());
        await using var client = await AttachedAsync(owner);
        await client.LoadShellAsync(Load(), Token);
        ProjectVariables.Set(_vault, "billing", "NEW_KEY", "added");
        _vault.Save();

        await client.LoadShellAsync(Load(), Token);

        Assert.Equal(2, _fixture.Channel.Asked);
        Assert.Contains("NEW_KEY", _fixture.Channel.LastShellPrompt!.Keys);
    }

    private string AuditText()
    {
        using var stream = new FileStream(AuditPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);

        return reader.ReadToEnd();
    }

    private List<JsonElement> AuditLines()
    {
        return [.. AuditText().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(Parse)];

        static JsonElement Parse(string line)
        {
            using var document = JsonDocument.Parse(line);
            return document.RootElement.Clone();
        }
    }

    private async Task<ApproverClient> AttachedAsync(ServedOwner owner)
    {
        var client = await ApproverClient.TryConnectAsync(owner.PipeName, _wait, Token);
        Assert.NotNull(client);
        Assert.True((await client.AttachAsync(new AttachRequest(VaultPath), Token))?.Attached);
        return client;
    }

    /// <summary>An owner of the test's vault on its own pipe, answering as though <paramref name="peer"/> were on the other end.</summary>
    private ServedOwner StartOwner(PeerLineage? peer)
    {
        var owner = ServedOwner.Serve(new SessionAuthority(
            VaultIdentity.Of(_directory, VaultPath),
            () => _lifetime,
            _fixture.Handler,
            () => _audit,
            new SessionEnvironments(
                _fixture.Gate,
                lifetime => ReferenceEquals(lifetime, _lifetime) && lifetime.IsLive ? _vault : null,
                _fixture.Clock)));
        owner.Authority.Peer = () => peer;
        return owner;
    }

    private sealed class FakeTree(params ProcessFacts[] processes) : IProcessTree
    {
        public ProcessFacts? Of(int pid) => processes.FirstOrDefault(process => process.Pid == pid);
    }
}
