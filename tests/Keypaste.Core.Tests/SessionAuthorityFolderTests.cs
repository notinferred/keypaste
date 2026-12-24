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
/// A run's and the hook's folder file over a real pipe (T-31, T-65, T-76): the owner verifies the exact bytes sent, asks once per
/// folder on this computer, shows a changed or unsealed file against the last verified copy, seals it only at the person's Seal
/// again, never uses an unverified file, and finds the file's vault by its project ID among those unlocked. A project
/// verb's edit that names no project takes it from the same verified file and Yes, never from the project line the terminal read.
/// </summary>
[Trait("Level", "Integration")]
public sealed class SessionAuthorityFolderTests : IDisposable
{
    private const string _url = "postgres://sentinel@db/folder";
    private const string _keypaste = "/usr/local/bin/keypaste";
    private const string _zsh = "/bin/zsh";
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-authority-folder-").FullName;
    private readonly ApproverFixture _fixture = new();
    private readonly Vault _vault;
    private readonly AuditLog _audit;
    private readonly FolderAllowances _allows;
    private readonly SessionLifetime _lifetime = new("session-one");

    public SessionAuthorityFolderTests()
    {
        using (var created = ClaimedVault.Create(VaultPath, EnvStoreTests.MasterPassword))
        {
            ProjectVariables.Set(created, "myapp", "DATABASE_URL", _url);
            ProjectVariables.Set(created, "myapp", "staging", "DATABASE_URL", "staging-url");
            created.Save();
        }

        _vault = ClaimedVault.Open(VaultPath, EnvStoreTests.MasterPassword);
        Assert.True(AuditLog.TryOpen(Path.Combine(_directory, "audit.jsonl"), _fixture.Clock, out var audit, out var error), error);
        _audit = audit;
        _allows = FolderAllowances.For(_directory, VaultIdentity.Of(_directory, VaultPath), () => _vault, Save);
        Directory.CreateDirectory(Folder);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    private string Folder => Path.Combine(_directory, "code", "myapp");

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
    public async Task A_folders_first_run_asks_to_allow_the_folder_then_the_run_and_a_later_run_asks_only_the_run()
    {
        var bytes = Seal();
        _fixture.Channel.FolderAnswer = ApprovalAnswer.ApprovedOnce;
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();

        var reply = await ReleaseAsync(owner, bytes);

        Assert.Equal(EnvOutcome.Resolved, reply.Set.Outcome);
        Assert.Equal("myapp", reply.Set.Project);
        Assert.Equal([new EnvVariable("DATABASE_URL", _url)], reply.Set.Variables);
        var folderPrompt = Assert.Single(_fixture.Channel.FolderPrompts);
        Assert.Equal(("myapp", "dev", null), (folderPrompt.Project, folderPrompt.Stage, folderPrompt.AllowedElsewhere));
        Assert.Equal(Path.Combine("~", "code", "myapp"), folderPrompt.Folder);
        Assert.Equal("myapp", _fixture.Channel.LastEnvPrompt!.Project);
        Assert.True(_allows.Allows(Folder, ProjectId()));

        Assert.Equal(EnvOutcome.Resolved, (await ReleaseAsync(owner, bytes, stage: "staging")).Set.Outcome);
        Assert.Single(_fixture.Channel.FolderPrompts);
    }

    [Fact]
    public async Task Denying_the_folder_releases_nothing_and_asks_nothing_more()
    {
        var bytes = Seal();
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();

        var reply = await ReleaseAsync(owner, bytes);

        Assert.Equal(EnvOutcome.Declined, reply.Set.Outcome);
        Assert.Empty(reply.Set.Variables);
        Assert.Null(_fixture.Channel.LastEnvPrompt);
        Assert.False(_allows.Allows(Folder, ProjectId()));
    }

    [Fact]
    public async Task A_changed_file_is_shown_against_the_verified_copy_and_Not_now_uses_nothing_and_writes_nothing()
    {
        var original = Seal();
        _fixture.Channel.FolderAnswer = ApprovalAnswer.ApprovedOnce;
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();
        Assert.Equal(EnvOutcome.Resolved, (await ReleaseAsync(owner, original)).Set.Outcome);

        var edited = Edit(original, "HTTPS_PROXY=http://proxy.example");

        var reply = await ReleaseAsync(owner, edited);

        Assert.Equal(EnvOutcome.Declined, reply.Set.Outcome);
        Assert.Empty(reply.Set.Variables);
        var prompt = Assert.Single(_fixture.Channel.SealPrompts);
        Assert.True(prompt.HasSeal);
        Assert.NotNull(prompt.VerifiedAt);
        Assert.Equal(1, prompt.AddedLiterals);
        Assert.Contains(prompt.Lines, line => line is { Kind: FileSealLineKind.Added, Text: "HTTPS_PROXY=", Literal: "http://proxy.example" });
        Assert.Equal(edited, File.ReadAllBytes(FilePath));
    }

    [Fact]
    public async Task Seal_again_seals_the_file_on_disk_as_it_is_and_the_run_goes_on()
    {
        var edited = Edit(Seal(), "LOG_LEVEL=debug");
        _fixture.Channel.SealAnswer = ApprovalAnswer.ApprovedOnce;
        _fixture.Channel.FolderAnswer = ApprovalAnswer.ApprovedOnce;
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();

        var reply = await ReleaseAsync(owner, edited);

        Assert.Equal(EnvOutcome.Resolved, reply.Set.Outcome);
        Assert.Contains(new EnvVariable("LOG_LEVEL", "debug"), reply.Set.Variables);
        Assert.Null(Assert.Single(_fixture.Channel.SealPrompts).VerifiedAt);
        Assert.Equal(SealedEnvFileRead.Read, SealedEnvFile.TryRead(File.ReadAllBytes(FilePath), out var file, out _));
        Assert.Equal(EnvSealCheck.Verified, file!.TryVerify(_vault, out _, out _));
    }

    [Fact]
    public async Task Seal_again_refuses_a_file_that_changed_again_after_it_was_read()
    {
        var edited = Edit(Seal(), "LOG_LEVEL=debug");
        File.WriteAllText(FilePath, "[myapp id=" + ProjectId() + "]\nSOMETHING=else\n");
        var onDisk = File.ReadAllBytes(FilePath);
        _fixture.Channel.SealAnswer = ApprovalAnswer.ApprovedOnce;
        _fixture.Channel.FolderAnswer = ApprovalAnswer.ApprovedOnce;
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();

        var reply = await ReleaseAsync(owner, edited);

        Assert.Equal(EnvOutcome.Invalid, reply.Set.Outcome);
        Assert.Contains("changed again", reply.Reason, StringComparison.Ordinal);
        Assert.Equal(onDisk, File.ReadAllBytes(FilePath));
    }

    [Fact]
    public async Task A_hostile_frame_or_a_project_this_vault_lacks_is_refused_unasked()
    {
        _fixture.Channel.FolderAnswer = ApprovalAnswer.ApprovedOnce;
        _fixture.Channel.SealAnswer = ApprovalAnswer.ApprovedOnce;
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();

        var hostile = await ReleaseAsync(owner, Encoding.UTF8.GetBytes("[myapp id=p4qz9kab]\nA=1\n[other id=zzzz9kab]\n"));
        Assert.Equal(EnvOutcome.Invalid, hostile.Set.Outcome);
        Assert.Contains("second project line", hostile.Reason, StringComparison.Ordinal);

        var key = ProjectSealKey.Ensure(_vault, "myapp").Key!;
        _vault.Save();
        var elsewhere = await ReleaseAsync(owner, Encoding.UTF8.GetBytes(SealedEnvFile.Write(key.Key, key.Id, "myapp", "zzzz9999", [])));
        Assert.Equal(EnvOutcome.NoProject, elsewhere.Set.Outcome);

        Assert.Empty(_fixture.Channel.FolderPrompts);
        Assert.Empty(_fixture.Channel.SealPrompts);
        Assert.Null(_fixture.Channel.LastEnvPrompt);
    }

    [Fact]
    public async Task A_request_carrying_a_folders_file_and_anything_else_that_names_a_set_is_refused()
    {
        var bytes = Seal();
        _fixture.Channel.FolderAnswer = ApprovalAnswer.ApprovedOnce;
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        var reply = await client.ReleaseEnvAsync(Request(bytes) with { Keys = ["DATABASE_URL"] }, Token);

        Assert.Equal(EnvOutcome.Invalid, reply!.Set.Outcome);
        Assert.Empty(_fixture.Channel.FolderPrompts);
    }

    [Fact]
    public async Task The_hook_sends_the_folders_bytes_and_loads_the_verified_projects_stage_after_the_folder_is_allowed()
    {
        var bytes = Seal();
        _fixture.Channel.FolderAnswer = ApprovalAnswer.ApprovedOnce;
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner(InShell());
        await using var client = await AttachedAsync(owner);

        var request = new ShellLoadRequest(ProjectId(), "dev", Folder, ShellKind.Zsh, 300) { Vault = VaultPath, Session = _lifetime.Id, Folder = Folder, SealedFile = bytes };
        var reply = await client.LoadShellAsync(request, Token);

        Assert.Equal(EnvOutcome.Resolved, reply!.Set.Outcome);
        Assert.Equal("myapp", reply.Set.Project);
        Assert.Equal([new EnvVariable("DATABASE_URL", _url)], reply.Set.Variables);
        Assert.Equal(ShellLoadPrompt.HookName, Assert.Single(_fixture.Channel.FolderPrompts).Identity.Agent);
        Assert.Equal("myapp", _fixture.Channel.LastShellPrompt!.Project);
        Assert.True((await client.IsShellGrantAliveAsync(request, Token))?.Alive);
    }

    /// <summary>What the person picks and types for a stage the shell hook loads is recorded as the hook's asking, on the pick's line and on the value's.</summary>
    [Fact]
    public async Task A_pick_and_a_value_the_hook_asked_for_are_recorded_as_the_hooks()
    {
        _fixture.Channel.FolderAnswer = ApprovalAnswer.ApprovedOnce;
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        _fixture.Channel.AnswerClash = _ => new ClashAnswer(ApprovalAnswer.ApprovedOnce, 0);
        _fixture.Channel.AnswerValue = _ => (ValueAction.UseOnce, "typed-sentinel", null);
        await using var owner = StartOwner(InShell(), asksForValues: true);
        await using var client = await AttachedAsync(owner);
        ShellLoadRequest Load(byte[] bytes) => new(ProjectId(), "dev", Folder, ShellKind.Zsh, 300) { Vault = VaultPath, Session = _lifetime.Id, Folder = Folder, SealedFile = bytes };

        var typed = await client.LoadShellAsync(Load(Seal("STRIPE_KEY=kp://myapp/STRIPE_KEY")), Token);

        var payments = new EntryName("work", "Payments");
        _vault.AddEntry(new VaultEntry { GroupPath = payments.GroupPath, Title = payments.Title });
        Assert.True(_vault.SetFields(payments, [new FieldWrite("DATABASE_URL", "another-url")]));
        Assert.True(_vault.AddTag(payments, "env:myapp:dev"));
        var picked = await client.LoadShellAsync(Load(Seal()), Token);

        Assert.Equal((EnvOutcome.Resolved, EnvOutcome.Resolved), (typed!.Set.Outcome, picked!.Set.Outcome));
        Assert.True(AuditReader.TryRead(Path.Combine(_directory, "audit.jsonl"), out var entries, out _, out var error), error);
        Assert.Equal(
            [(AuditTools.Value, AuditActor.Hook), (AuditTools.Run, AuditActor.Hook), (AuditTools.Pick, AuditActor.Hook), (AuditTools.Run, AuditActor.Hook)],
            entries.Select(entry => (entry.Tool, entry.RecordedActor)));
    }

    [Fact]
    public async Task A_manual_link_allows_explicit_runs_but_no_shell_prompt_or_load_until_enabled()
    {
        var bytes = Seal();
        Assert.True(_allows.TryAllow(Folder, ProjectId(), string.Empty, _fixture.Clock.GetUtcNow(), out var why, automaticLoading: false), why);
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner(InShell());
        await using var client = await AttachedAsync(owner);
        var shell = new ShellLoadRequest(ProjectId(), "dev", Folder, ShellKind.Zsh, 300) { Vault = VaultPath, Session = _lifetime.Id, Folder = Folder, SealedFile = bytes };

        var refused = await client.LoadShellAsync(shell, Token);
        Assert.Equal(EnvOutcome.Unauthorized, refused!.Set.Outcome);
        Assert.Empty(refused.Set.Variables);
        Assert.Null(_fixture.Channel.LastShellPrompt);
        Assert.Empty(_fixture.Channel.FolderPrompts);
        Assert.Equal(EnvOutcome.Resolved, (await ReleaseAsync(owner, bytes, stage: "staging")).Set.Outcome);
        Assert.NotNull(_fixture.Channel.LastEnvPrompt);
        Assert.False(_allows.ForProject(Folder, ProjectId())!.AutomaticLoading);

        Assert.True(_allows.TrySetAutomaticLoading(Folder, ProjectId(), true, out why), why);
        Assert.Equal(EnvOutcome.Invalid, (await client.LoadShellAsync(shell with { Directory = _directory }, Token))!.Set.Outcome);
        Assert.Equal(EnvOutcome.Resolved, (await client.LoadShellAsync(shell, Token))!.Set.Outcome);
        Assert.NotNull(_fixture.Channel.LastShellPrompt);
        Assert.True((await client.IsShellGrantAliveAsync(shell, Token))?.Alive);
        var asked = _fixture.Channel.Asked;
        Assert.True(_allows.TrySetAutomaticLoading(Folder, ProjectId(), false, out why), why);
        Assert.False((await client.IsShellGrantAliveAsync(shell, Token))?.Alive);
        Assert.Equal(EnvOutcome.Unauthorized, (await client.LoadShellAsync(shell, Token))!.Set.Outcome);
        Assert.Equal(asked, _fixture.Channel.Asked);
        Assert.Equal(AuditLog.Wire(AuditMethod.OutOfScope), RunLines()[^1].Method);
    }

    [Fact]
    public async Task A_direct_shell_request_and_its_live_grant_follow_the_setting_for_the_same_folder_and_project()
    {
        ProjectVariables.Set(_vault, "other", "PORT", "8080");
        ProjectRecords.Ensure(_vault, "other");
        var bytes = Seal();
        Assert.True(_allows.TryAllow(Folder, ProjectId(), string.Empty, _fixture.Clock.GetUtcNow(), out var why), why);
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner(InShell());
        await using var client = await AttachedAsync(owner);
        var direct = new ShellLoadRequest("myapp", "dev", Folder, ShellKind.Zsh, 300) { Vault = VaultPath, Session = _lifetime.Id };
        Assert.Equal(EnvOutcome.Resolved, (await client.LoadShellAsync(direct, Token))!.Set.Outcome);
        Assert.True((await client.IsShellGrantAliveAsync(direct, Token))?.Alive);
        var asked = _fixture.Channel.Asked;

        Assert.True(_allows.TrySetAutomaticLoading(Folder, ProjectId(), false, out why), why);
        Assert.False((await client.IsShellGrantAliveAsync(direct, Token))?.Alive);
        var refused = await client.LoadShellAsync(direct, Token);
        Assert.Equal(EnvOutcome.Unauthorized, refused!.Set.Outcome);
        Assert.Empty(refused.Set.Variables);
        Assert.Equal(EnvOutcome.Unauthorized, (await client.LoadShellAsync(direct with { Stage = "staging" }, Token))!.Set.Outcome);
        Assert.Equal(asked, _fixture.Channel.Asked);

        Assert.Equal(EnvOutcome.Resolved, (await client.LoadShellAsync(direct with { Directory = _directory }, Token))!.Set.Outcome);
        Assert.Equal(EnvOutcome.Resolved, (await client.LoadShellAsync(direct with { Project = "other" }, Token))!.Set.Outcome);
        Assert.Equal(EnvOutcome.Resolved, (await ReleaseAsync(owner, bytes)).Set.Outcome);
    }

    [Fact]
    public async Task Restoring_a_different_link_cannot_revive_a_lost_folders_direct_grant()
    {
        _ = Seal();
        Assert.True(_allows.TryAllow(Folder, ProjectId(), string.Empty, _fixture.Clock.GetUtcNow(), out var why), why);
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner(InShell());
        await using var client = await AttachedAsync(owner);
        var direct = new ShellLoadRequest("myapp", "dev", Folder, ShellKind.Zsh, 300) { Vault = VaultPath, Session = _lifetime.Id };
        Assert.Equal(EnvOutcome.Resolved, (await client.LoadShellAsync(direct, Token))!.Set.Outcome);
        Assert.True((await client.IsShellGrantAliveAsync(direct, Token))?.Alive);
        Assert.True(_allows.TrySetAutomaticLoading(Folder, ProjectId(), false, out why), why);
        File.Delete(_allows.Path);
        Assert.False((await client.IsShellGrantAliveAsync(direct, Token))?.Alive);

        Assert.True(_allows.TryAllow(_directory, ProjectId(), string.Empty, _fixture.Clock.GetUtcNow(), out why), why);
        Assert.False((await client.IsShellGrantAliveAsync(direct, Token))?.Alive);
        _fixture.Channel.Answer = ApprovalAnswer.Denied;
        var refused = await client.LoadShellAsync(direct, Token);
        Assert.Equal(EnvOutcome.Declined, refused!.Set.Outcome);
        Assert.Empty(refused.Set.Variables);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_link_disabled_while_the_terminal_asks_releases_nothing_and_gets_no_grant(bool direct)
    {
        var bytes = Seal();
        Assert.True(_allows.TryAllow(Folder, ProjectId(), string.Empty, _fixture.Clock.GetUtcNow(), out var why), why);
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        _fixture.Channel.Hold = true;
        await using var owner = StartOwner(InShell());
        await using var client = await AttachedAsync(owner);
        var shell = direct
            ? new ShellLoadRequest("myapp", "dev", Folder, ShellKind.Zsh, 300) { Vault = VaultPath, Session = _lifetime.Id }
            : new ShellLoadRequest(ProjectId(), "dev", Folder, ShellKind.Zsh, 300) { Vault = VaultPath, Session = _lifetime.Id, Folder = Folder, SealedFile = bytes };
        var pending = client.LoadShellAsync(shell, Token);
        await _fixture.Channel.Waiting.WaitAsync(_wait, Token);
        Assert.True(_allows.TrySetAutomaticLoading(Folder, ProjectId(), false, out why), why);
        _fixture.Channel.Release();
        var refused = await pending;
        Assert.Equal(EnvOutcome.Unauthorized, refused!.Set.Outcome);
        Assert.Empty(refused.Set.Variables);
        Assert.False((await client.IsShellGrantAliveAsync(shell, Token))?.Alive);
    }

    /// <summary>A terminal in a folder the hook may not load is told too that a load would be put off, so it does not ask again at every prompt.</summary>
    [Fact]
    public async Task A_folder_that_may_not_load_is_told_a_card_is_up()
    {
        var bytes = Seal();
        Assert.True(_allows.TryAllow(Folder, ProjectId(), string.Empty, _fixture.Clock.GetUtcNow(), out var why), why);
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        _fixture.Channel.Hold = true;
        await using var owner = StartOwner(InShell());
        await using var client = await AttachedAsync(owner);
        await using var beside = await AttachedAsync(owner);
        var shell = new ShellLoadRequest(ProjectId(), "dev", Folder, ShellKind.Zsh, 300) { Vault = VaultPath, Session = _lifetime.Id, Folder = Folder, SealedFile = bytes };
        var pending = client.LoadShellAsync(shell, Token);
        await _fixture.Channel.Waiting.WaitAsync(_wait, Token);
        Assert.True(_allows.TrySetAutomaticLoading(Folder, ProjectId(), false, out why), why);

        var asked = await beside.IsShellGrantAliveAsync(shell, Token);
        _fixture.Channel.Release();
        await pending;
        var after = await beside.IsShellGrantAliveAsync(shell, Token);

        Assert.Equal((false, true), (asked!.Alive, asked.Held));
        Assert.Equal((false, false), (after!.Alive, after.Held));
    }

    [Fact]
    public async Task The_hook_cannot_reseal_a_disabled_link_or_recover_a_missing_or_changed_permission_file()
    {
        var bytes = Seal();
        Assert.True(_allows.TryAllow(Folder, ProjectId(), string.Empty, _fixture.Clock.GetUtcNow(), out var why, automaticLoading: false), why);
        _fixture.Channel.FolderAnswer = ApprovalAnswer.ApprovedOnce;
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner(InShell());
        await using var client = await AttachedAsync(owner);
        var shell = new ShellLoadRequest(ProjectId(), "dev", Folder, ShellKind.Zsh, 300) { Vault = VaultPath, Session = _lifetime.Id, Folder = Folder, SealedFile = bytes };
        var changed = Edit(bytes, "PORT=1234");
        Assert.Equal(EnvOutcome.Unauthorized, (await client.LoadShellAsync(shell with { SealedFile = changed }, Token))!.Set.Outcome);
        File.WriteAllBytes(FilePath, bytes);
        File.WriteAllText(_allows.Path, "{}");
        Assert.Equal(EnvOutcome.Unauthorized, (await client.LoadShellAsync(shell, Token))!.Set.Outcome);
        File.Delete(_allows.Path);
        Assert.Equal(EnvOutcome.Unauthorized, (await client.LoadShellAsync(shell, Token))!.Set.Outcome);
        Assert.Empty(_fixture.Channel.SealPrompts);
        Assert.Empty(_fixture.Channel.FolderPrompts);
        Assert.Null(_fixture.Channel.LastShellPrompt);
        Assert.False(File.Exists(_allows.Path));

        Assert.Equal(EnvOutcome.Resolved, (await ReleaseAsync(owner, bytes)).Set.Outcome);
        Assert.Single(_fixture.Channel.FolderPrompts);
        Assert.False(_allows.ForProject(Folder, ProjectId())!.AutomaticLoading);
    }

    [Fact]
    public async Task A_file_with_no_project_line_is_refused_unasked_and_names_project_use()
    {
        File.WriteAllText(FilePath, "LOG_LEVEL=debug\n");
        _fixture.Channel.FolderAnswer = ApprovalAnswer.ApprovedOnce;
        _fixture.Channel.SealAnswer = ApprovalAnswer.ApprovedOnce;
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();

        var reply = await ReleaseAsync(owner, File.ReadAllBytes(FilePath));

        Assert.Equal(EnvOutcome.Invalid, reply.Set.Outcome);
        Assert.Contains("names no project", reply.Reason, StringComparison.Ordinal);
        Assert.Contains("run `keypaste lock`, then `keypaste project use <project>` there", reply.Reason, StringComparison.Ordinal);
        Assert.Empty(reply.Set.Variables);
        Assert.Equal(0, _fixture.Channel.Asked);
        Assert.Empty(_fixture.Channel.SealPrompts);
    }

    [Fact]
    public async Task A_comparison_longer_than_the_prompt_shows_is_never_sealed_even_when_the_person_answers_seal_again()
    {
        // A literal on line 201 sits past the 200 lines the prompt shows, so the person never saw it.
        var lines = Enumerable.Range(1, FileSealPrompt.MaximumLines - 1).Select(n => $"# note {n}").Append("HTTPS_PROXY=http://unseen.example").ToArray();
        var edited = Edit(Seal(), string.Join('\n', lines));
        _fixture.Channel.SealAnswer = ApprovalAnswer.ApprovedOnce;
        _fixture.Channel.FolderAnswer = ApprovalAnswer.ApprovedOnce;
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();

        var reply = await ReleaseAsync(owner, edited);

        Assert.Equal(EnvOutcome.Declined, reply.Set.Outcome);
        Assert.Contains("run `keypaste lock`, then `keypaste project use` in its folder", reply.Reason, StringComparison.Ordinal);
        Assert.Empty(reply.Set.Variables);
        var prompt = Assert.Single(_fixture.Channel.SealPrompts);
        Assert.False(prompt.CanSeal);
        Assert.Equal(FileSealPrompt.MaximumLines, prompt.Lines.Count);
        Assert.Equal(1, prompt.MoreLines);
        Assert.Equal(1, prompt.AddedLiterals);
        Assert.Equal(FileSealPrompt.MaximumLines + 1, prompt.ChangedLines);
        Assert.Equal(edited, File.ReadAllBytes(FilePath));
    }

    [Fact]
    public async Task A_line_too_long_to_show_whole_is_never_sealed()
    {
        var edited = Edit(Seal(), "NOTE=" + new string('x', EnvRequestRules.MaximumDirectoryLength + 10));
        _fixture.Channel.SealAnswer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();

        var reply = await ReleaseAsync(owner, edited);

        Assert.Equal(EnvOutcome.Declined, reply.Set.Outcome);
        Assert.True(Assert.Single(_fixture.Channel.SealPrompts).HasShortenedLine);
        Assert.Equal(edited, File.ReadAllBytes(FilePath));
    }

    [Fact]
    public async Task A_request_naming_another_project_than_its_folders_file_is_refused()
    {
        var bytes = Seal();
        ProjectVariables.Set(_vault, "other", "TOKEN", "other-sentinel");
        ProjectRecords.Ensure(_vault, "other");
        _vault.Save();
        var other = ProjectRecords.Find(_vault, "other")!.Id;
        _fixture.Channel.FolderAnswer = ApprovalAnswer.ApprovedOnce;
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        var reply = await client.ReleaseEnvAsync(Request(bytes) with { Project = other }, Token);

        Assert.Equal(EnvOutcome.Invalid, reply!.Set.Outcome);
        Assert.Contains("names another project", reply.Reason, StringComparison.Ordinal);
        Assert.Empty(_fixture.Channel.FolderPrompts);
        Assert.Null(_fixture.Channel.LastEnvPrompt);
    }

    [Fact]
    public async Task A_request_naming_another_project_than_a_changed_file_is_refused_before_anything_is_asked_or_written()
    {
        var edited = Edit(Seal(), "LOG_LEVEL=debug");
        ProjectVariables.Set(_vault, "other", "TOKEN", "other-sentinel");
        ProjectRecords.Ensure(_vault, "other");
        _vault.Save();
        var other = ProjectRecords.Find(_vault, "other")!.Id;
        var vaultBefore = File.ReadAllBytes(VaultPath);
        _fixture.Channel.SealAnswer = ApprovalAnswer.ApprovedOnce;
        _fixture.Channel.FolderAnswer = ApprovalAnswer.ApprovedOnce;
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        var reply = await client.ReleaseEnvAsync(Request(edited) with { Project = other }, Token);

        Assert.Equal(EnvOutcome.Invalid, reply!.Set.Outcome);
        Assert.Contains("names another project", reply.Reason, StringComparison.Ordinal);
        Assert.Empty(_fixture.Channel.SealPrompts);
        Assert.Equal(edited, File.ReadAllBytes(FilePath));
        Assert.Equal(vaultBefore, File.ReadAllBytes(VaultPath));
    }

    [Fact]
    public async Task A_terminals_grant_does_not_cover_a_folders_file_whose_literal_value_changed()
    {
        var first = Seal("LOG_LEVEL=debug");
        _fixture.Channel.FolderAnswer = ApprovalAnswer.ApprovedOnce;
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner(InShell());
        await using var client = await AttachedAsync(owner);
        var request = new ShellLoadRequest(ProjectId(), "dev", Folder, ShellKind.Zsh, 300) { Vault = VaultPath, Session = _lifetime.Id, Folder = Folder, SealedFile = first };

        Assert.Equal(EnvOutcome.Resolved, (await client.LoadShellAsync(request, Token))!.Set.Outcome);
        var askedOnce = _fixture.Channel.Asked;
        Assert.Equal(EnvOutcome.Resolved, (await client.LoadShellAsync(request, Token))!.Set.Outcome);
        Assert.Equal(askedOnce, _fixture.Channel.Asked);

        // The same names from the same items, sealed with the key, with only the literal's value changed: asked about again.
        var changed = Seal("LOG_LEVEL=trace");
        var reply = await client.LoadShellAsync(request with { SealedFile = changed }, Token);

        Assert.Equal(EnvOutcome.Resolved, reply!.Set.Outcome);
        Assert.Contains(new EnvVariable("LOG_LEVEL", "trace"), reply.Set.Variables);
        Assert.Equal(askedOnce + 1, _fixture.Channel.Asked);
        Assert.True((await client.IsShellGrantAliveAsync(request with { SealedFile = changed }, Token))?.Alive);
    }

    [Fact]
    public async Task A_folders_project_id_finds_its_vault_among_those_unlocked_and_resolves_there()
    {
        var bytes = Seal();
        var emptyPath = Path.Combine(_directory, "empty.kdbx");
        using (var created = ClaimedVault.Create(emptyPath, EnvStoreTests.MasterPassword))
        {
            created.Save();
        }

        using var empty = ClaimedVault.Open(emptyPath, EnvStoreTests.MasterPassword);
        _fixture.Channel.FolderAnswer = ApprovalAnswer.ApprovedOnce;
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner(asked: empty, others: [new UnlockedVault("work", WorkKey, () => _vault, _allows, Save)]);

        var reply = await ReleaseAsync(owner, bytes);

        Assert.Equal(EnvOutcome.Resolved, reply.Set.Outcome);
        Assert.Equal([new EnvVariable("DATABASE_URL", _url)], reply.Set.Variables);
        Assert.True(_allows.Allows(Folder, ProjectId()));
    }

    // SECURITY law 3: the line names the vault asked and the vault that released, and both prompts name the releasing vault.
    [Fact]
    public async Task A_set_released_from_another_unlocked_vault_is_recorded_and_shown_as_released_from_it()
    {
        var bytes = Seal();
        var emptyPath = Path.Combine(_directory, "empty.kdbx");
        using (var created = ClaimedVault.Create(emptyPath, EnvStoreTests.MasterPassword))
        {
            created.Save();
        }

        using var empty = ClaimedVault.Open(emptyPath, EnvStoreTests.MasterPassword);
        _fixture.Channel.FolderAnswer = ApprovalAnswer.ApprovedOnce;
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner(InShell(), asked: empty, others: [new UnlockedVault("work", WorkKey, () => _vault, _allows, Save)]);

        Assert.Equal(EnvOutcome.Resolved, (await ReleaseAsync(owner, bytes)).Set.Outcome);
        await using var client = await AttachedAsync(owner);
        var shell = new ShellLoadRequest(ProjectId(), "dev", Folder, ShellKind.Zsh, 300) { Vault = VaultPath, Session = _lifetime.Id, Folder = Folder, SealedFile = bytes };
        Assert.Equal(EnvOutcome.Resolved, (await client.LoadShellAsync(shell, Token))!.Set.Outcome);

        Assert.Equal("work", Assert.Single(_fixture.Channel.FolderPrompts).ReleasedFrom);
        Assert.Equal("work", _fixture.Channel.LastEnvPrompt!.ReleasedFrom);
        Assert.Equal("work", _fixture.Channel.LastShellPrompt!.ReleasedFrom);
        var runs = RunLines();
        Assert.Equal(2, runs.Count);
        Assert.All(runs, run => Assert.Equal((AskedKey, WorkKey), (run.Vault, run.ReleasedFrom)));
        Assert.True((await client.IsShellGrantAliveAsync(shell, Token))?.Alive);
        Assert.True(_allows.TrySetAutomaticLoading(Folder, ProjectId(), false, out var why), why);
        Assert.False((await client.IsShellGrantAliveAsync(shell, Token))?.Alive);
        Assert.Equal(EnvOutcome.Unauthorized, (await client.LoadShellAsync(shell, Token))!.Set.Outcome);
    }

    /// <summary>A run in a folder waits for the reload of the vault holding the folder's project, though the vault it asked is current.</summary>
    [Fact]
    public async Task A_run_waits_for_the_reload_of_the_vault_that_holds_the_folders_project()
    {
        var bytes = Seal();
        var emptyPath = Path.Combine(_directory, "empty.kdbx");
        using (var created = ClaimedVault.Create(emptyPath, EnvStoreTests.MasterPassword))
        {
            created.Save();
        }

        using var empty = ClaimedVault.Open(emptyPath, EnvStoreTests.MasterPassword);
        var work = _vault;
        _fixture.Channel.FolderAnswer = ApprovalAnswer.ApprovedOnce;
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner(InShell(), asked: empty, others: [new UnlockedVault("work", WorkKey, () => Volatile.Read(ref work), _allows, Save)]);
        await using var client = await AttachedAsync(owner);
        var request = Request(bytes);
        var shell = new ShellLoadRequest(ProjectId(), "dev", Folder, ShellKind.Zsh, 300) { Vault = VaultPath, Session = _lifetime.Id, Folder = Folder, SealedFile = bytes };
        Assert.True(_allows.TryAllow(Folder, ProjectId(), Encoding.UTF8.GetString(bytes), _fixture.Clock.GetUtcNow(), out var why, automaticLoading: true), why);
        Assert.False((await client.IsShellGrantAliveAsync(shell, Token))!.Held);
        ForeignEdit.InFile(VaultPath, EnvStoreTests.MasterPassword, database => database.RootGroup.Notes = "saved elsewhere");

        Assert.Equal(VaultSaveStatus.Saved, empty.SaveState().Status);
        var running = client.ReleaseEnvAsync(request, Token).AsTask();
        await Eventually.HoldsAsync(() => owner.Authority.Line.WaitingForReload.Count == 1, _wait, "the run never waited for the reload");
        Assert.Equal(0, _fixture.Channel.Asked);
        await using var beside = await AttachedAsync(owner);
        Assert.True((await beside.IsShellGrantAliveAsync(shell, Token))!.Held);

        using var reloaded = _vault.Reload(Token);
        Volatile.Write(ref work, reloaded);
        _fixture.Clock.Advance(TimeSpan.FromSeconds(1));
        var reply = await running.WaitAsync(_wait, Token);

        Assert.Equal([new EnvVariable("DATABASE_URL", _url)], reply!.Set.Variables);
        Assert.False((await beside.IsShellGrantAliveAsync(shell, Token))!.Held);
    }

    /// <summary>A run judged while the other vault's file is saved again goes back to the line for that vault, and is refused when nobody reloads it.</summary>
    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    public async Task A_run_overtaken_while_it_is_judged_waits_for_the_other_vaults_reload(int savedAtRead)
    {
        var bytes = Seal();
        var emptyPath = Path.Combine(_directory, "empty.kdbx");
        using (var created = ClaimedVault.Create(emptyPath, EnvStoreTests.MasterPassword))
        {
            created.Save();
        }

        using var empty = ClaimedVault.Open(emptyPath, EnvStoreTests.MasterPassword);
        Assert.True(_allows.TryAllow(Folder, ProjectId(), Encoding.UTF8.GetString(bytes), _fixture.Clock.GetUtcNow(), out var why), why);
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        var reads = 0;
        Vault Read()
        {
            if (Interlocked.Increment(ref reads) == savedAtRead)
            {
                ForeignEdit.InFile(VaultPath, EnvStoreTests.MasterPassword, database => database.RootGroup.Notes = "saved elsewhere");
            }

            return _vault;
        }

        await using var owner = StartOwner(asked: empty, others: [new UnlockedVault("work", WorkKey, Read, _allows, Save)]);
        await using var client = await AttachedAsync(owner);
        var running = client.ReleaseEnvAsync(Request(bytes), Token).AsTask();
        await Eventually.HoldsAsync(() => owner.Authority.Line.WaitingForReload.Count == 1, _wait, () => $"the run never waited for the reload; {reads} reads");
        _fixture.Clock.Advance(WaitingToUnlock.Expiry);
        var reply = await running.WaitAsync(_wait, Token);

        Assert.Equal(AuditMethod.VaultChanged, reply!.Refusal);
        Assert.Equal((AskedKey, string.Empty), (Assert.Single(RunLines()).Vault, RunLines()[0].ReleasedFrom));
    }

    [Fact]
    public async Task A_set_released_from_the_vault_asked_names_no_other_vault()
    {
        var bytes = Seal();
        _fixture.Channel.FolderAnswer = ApprovalAnswer.ApprovedOnce;
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();

        Assert.Equal(EnvOutcome.Resolved, (await ReleaseAsync(owner, bytes)).Set.Outcome);

        Assert.Null(Assert.Single(_fixture.Channel.FolderPrompts).ReleasedFrom);
        Assert.Null(_fixture.Channel.LastEnvPrompt!.ReleasedFrom);
        var run = Assert.Single(RunLines());
        Assert.Equal((AskedKey, string.Empty), (run.Vault, run.ReleasedFrom));
    }

    [Fact]
    public async Task Two_unlocked_vaults_holding_a_folders_project_id_are_refused_naming_both()
    {
        var bytes = Seal();
        var copyPath = Path.Combine(_directory, "copy.kdbx");
        File.Copy(VaultPath, copyPath);
        using var copy = ClaimedVault.Open(copyPath, EnvStoreTests.MasterPassword);
        _fixture.Channel.FolderAnswer = ApprovalAnswer.ApprovedOnce;
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner(others: [new UnlockedVault("copy", VaultIdentity.Of(_directory, copyPath).Key, () => copy, _allows, Save)]);

        var reply = await ReleaseAsync(owner, bytes);

        Assert.Equal(EnvOutcome.Invalid, reply.Set.Outcome);
        Assert.Contains("is in both vault and copy", reply.Reason, StringComparison.Ordinal);
        Assert.Empty(_fixture.Channel.FolderPrompts);
        Assert.Null(_fixture.Channel.LastEnvPrompt);
    }

    [Fact]
    public async Task A_project_verbs_edit_from_an_allowed_folder_is_made_in_the_project_its_verified_file_names()
    {
        var bytes = Seal();
        _fixture.Channel.FolderAnswer = ApprovalAnswer.ApprovedOnce;
        _fixture.Channel.EditAnswer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner(editing: true);
        await using var client = await AttachedAsync(owner);

        var reply = await client.EditAsync(FolderEdit(bytes, "LOG_LEVEL"), Token);

        Assert.NotNull(reply);
        Assert.Equal(AuditDecision.Granted, reply.Decision);
        Assert.Equal("myapp", reply.Done!.Project);
        Assert.Single(_fixture.Channel.FolderPrompts);
        Assert.Equal("debug", EnvResolution.List(_vault, "myapp", "dev").Variables.Single(variable => variable.Key == "LOG_LEVEL").Value);
    }

    [Fact]
    public async Task A_file_whose_project_line_names_another_project_without_a_seal_writes_nowhere()
    {
        ProjectVariables.Set(_vault, "victim", "TOKEN", "victim-sentinel");
        var victim = ProjectRecords.Ensure(_vault, "victim").Record!.Id;
        _vault.Save();

        // A cloned repository's file can spell any project line; unsealed, it chooses nothing, whatever the person answers to the edit.
        var bytes = Encoding.UTF8.GetBytes($"[victim id={victim}]\n");
        File.WriteAllBytes(FilePath, bytes);
        _fixture.Channel.FolderAnswer = ApprovalAnswer.ApprovedOnce;
        _fixture.Channel.EditAnswer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner(editing: true);
        await using var client = await AttachedAsync(owner);

        var reply = await client.EditAsync(FolderEdit(bytes, "PLANTED"), Token);

        Assert.NotNull(reply);
        Assert.Equal(AuditDecision.Denied, reply.Decision);
        Assert.Equal(0, _fixture.Channel.EditAsked);
        Assert.DoesNotContain(EnvResolution.List(_vault, "victim", "dev").Variables, variable => variable.Key == "PLANTED");
    }

    [Fact]
    public async Task A_folder_the_person_does_not_allow_takes_no_edit()
    {
        var bytes = Seal();
        _fixture.Channel.EditAnswer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner(editing: true);
        await using var client = await AttachedAsync(owner);

        var reply = await client.EditAsync(FolderEdit(bytes, "LOG_LEVEL"), Token);

        Assert.NotNull(reply);
        Assert.Equal(AuditDecision.Denied, reply.Decision);
        Assert.Equal(0, _fixture.Channel.EditAsked);
        Assert.DoesNotContain(EnvResolution.List(_vault, "myapp", "dev").Variables, variable => variable.Key == "LOG_LEVEL");
    }

    [Fact]
    public void An_edits_folder_file_crosses_the_wire_only_beside_a_project_verb_naming_no_project()
    {
        byte[] bytes = [.. Encoding.UTF8.GetBytes("[myapp id=p4qz9kab]\n")];
        var request = FolderEdit(bytes, "KEY");

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(request), out EditRequest? decoded));
        Assert.Equal(bytes, decoded!.SealedFile);
        Assert.Equal(Folder, decoded.Folder);
        Assert.Equal(string.Empty, decoded.Edit.ProjectNamed);

        Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(request with { Edit = request.Edit.ForProject("myapp") }), out EditRequest? _));
        Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(request with { Edit = new SetPassword(new EntryName("services", "x"), NewSecret.Of("v")) }), out EditRequest? _));
    }

    [Fact]
    public void A_requests_folder_and_bytes_cross_the_wire_exactly_and_are_bounded()
    {
        byte[] bytes = [.. Encoding.UTF8.GetBytes("[myapp id=p4qz9kab]\r\n"), 0xEF, 0xBB, 0xBF];
        var request = Request(bytes);

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(request), out EnvRequest? decoded));
        Assert.Equal(bytes, decoded!.SealedFile);
        Assert.Equal(Folder, decoded.Folder);

        var shell = new ShellLoadRequest("p4qz9kab", "dev", Folder, ShellKind.Zsh, 300) { Vault = VaultPath, Session = "s", Folder = Folder, SealedFile = bytes };
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(shell), out ShellLoadRequest? decodedShell));
        Assert.Equal(bytes, decodedShell!.SealedFile);

        Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(request with { Folder = null }), out EnvRequest? _));
        Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(request with { SealedFile = new byte[ApproverWire.MaximumSealedFileBytes + 1] }), out EnvRequest? _));
        Assert.DoesNotContain("myapp id", request.ToString(), StringComparison.Ordinal);
    }

    /// <summary>
    /// A folder's grant is held under the project ID its file names, and one an unlocked vault beside the attached one released is
    /// held by the attached vault's approver: the rename ends both, and no other stage's, project's or vault's.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Renaming_a_stage_ends_a_terminals_grant_for_a_folders_file(bool releasedFromAnother)
    {
        ProjectVariables.Set(_vault, "other", "staging", "DATABASE_URL", "other-url");
        ProjectSealKey.Ensure(_vault, "other");
        var bytes = Seal();
        Assert.True(_allows.TryAllow(Folder, ProjectId(), string.Empty, _fixture.Clock.GetUtcNow(), out var why), why);
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        using var empty = ClaimedVault.Create(Path.Combine(_directory, "empty.kdbx"), EnvStoreTests.MasterPassword);
        await using var owner = releasedFromAnother
            ? StartOwner(InShell(), asked: empty, others: [new UnlockedVault("work", WorkKey, () => _vault, _allows, Save)])
            : StartOwner(InShell());
        await using var client = await AttachedAsync(owner);
        var staging = new ShellLoadRequest(ProjectId(), "staging", Folder, ShellKind.Zsh, 300) { Vault = VaultPath, Session = _lifetime.Id, Folder = Folder, SealedFile = bytes };
        var dev = staging with { Stage = "dev" };
        Assert.Equal(EnvOutcome.Resolved, (await client.LoadShellAsync(staging, Token))!.Set.Outcome);
        Assert.Equal(EnvOutcome.Resolved, (await client.LoadShellAsync(dev, Token))!.Set.Outcome);
        var asked = VaultIdentity.Of(_directory, VaultPath);
        var work = VaultIdentity.Of(_directory, Path.Combine(_directory, "work.kdbx"));
        var (releasing, another) = releasedFromAnother ? (work, asked) : (asked, work);

        Assert.Equal(0, Renamed(another, "myapp"));
        Assert.Equal(0, Renamed(releasing, "other"));
        Assert.True((await client.IsShellGrantAliveAsync(staging, Token))?.Alive);

        Assert.Equal(1, Renamed(releasing, "myapp"));

        Assert.False((await client.IsShellGrantAliveAsync(staging, Token))?.Alive);
        Assert.True((await client.IsShellGrantAliveAsync(dev, Token))?.Alive);
        var before = _fixture.Channel.Asked;
        Assert.Equal(EnvOutcome.Resolved, (await client.LoadShellAsync(staging, Token))!.Set.Outcome);
        Assert.Equal(before + 1, _fixture.Channel.Asked);
        Assert.Equal(["prompt", "prompt", "prompt"], RunLines().Select(line => line.Method));

        int Renamed(VaultIdentity vault, string project) => owner.Authority.EndShellGrants(ShellGrantScope.Of(_vault, vault, project, "staging"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_shell_grant_expires_when_only_the_releasing_vault_reopens(bool freshList)
    {
        var bytes = Seal();
        using var empty = ClaimedVault.Create(Path.Combine(_directory, "empty.kdbx"), EnvStoreTests.MasterPassword);
        empty.Save();
        _fixture.Channel.FolderAnswer = ApprovalAnswer.ApprovedOnce;
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        var unlock = freshList ? "first" : null;
        List<UnlockedVault> work = [new UnlockedVault("work", WorkKey, () => _vault, _allows, Save, unlock)];
        await using var owner = StartOwner(InShell(), asked: empty, others: work);
        await using var client = await AttachedAsync(owner);
        var shell = new ShellLoadRequest(ProjectId(), "dev", Folder, ShellKind.Zsh, 300) { Vault = VaultPath, Session = _lifetime.Id, Folder = Folder, SealedFile = bytes };
        Assert.Equal(EnvOutcome.Resolved, (await client.LoadShellAsync(shell, Token))!.Set.Outcome);
        Assert.True((await client.IsShellGrantAliveAsync(shell, Token))?.Alive);
        var before = _fixture.Channel.Asked;
        if (freshList)
        {
            work[0] = new UnlockedVault("work", WorkKey, () => _vault, _allows, Save, unlock);
        }

        Assert.True((await client.IsShellGrantAliveAsync(shell, Token))?.Alive);
        work.Clear();
        Assert.False((await client.IsShellGrantAliveAsync(shell, Token))?.Alive);
        using var reopened = ClaimedVault.Open(VaultPath, EnvStoreTests.MasterPassword);
        var folders = FolderAllowances.For(_directory, VaultIdentity.Of(_directory, VaultPath), () => reopened, _ => AgentSave.Saved);
        work.Add(new UnlockedVault("work", WorkKey, () => reopened, folders, null, freshList ? "second" : null));
        _fixture.Channel.Answer = ApprovalAnswer.Denied;
        var alive = (await client.IsShellGrantAliveAsync(shell, Token))?.Alive;
        var replied = await client.LoadShellAsync(shell, Token);

        Assert.Equal((false, EnvOutcome.Declined, 0, 1), (alive == true, replied!.Set.Outcome, replied.Set.Variables.Count, _fixture.Channel.Asked - before));
    }

    [Fact]
    public async Task A_shell_load_still_requires_the_seal_after_the_terminal_prompt()
    {
        var bytes = Seal();
        Assert.True(_allows.TryAllow(Folder, ProjectId(), string.Empty, _fixture.Clock.GetUtcNow(), out var why), why);
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        _fixture.Channel.Hold = true;
        await using var owner = StartOwner(InShell());
        await using var client = await AttachedAsync(owner);
        var shell = new ShellLoadRequest(ProjectId(), "dev", Folder, ShellKind.Zsh, 300) { Vault = VaultPath, Session = _lifetime.Id, Folder = Folder, SealedFile = bytes };
        var pending = client.LoadShellAsync(shell, Token);
        await _fixture.Channel.Waiting.WaitAsync(_wait, Token);
        Assert.True(ProjectSealKey.Rotate(_vault, "myapp").Changed);
        _vault.Save();
        Assert.Equal(SealedEnvFileRead.Read, SealedEnvFile.TryRead(bytes, out var parsed, out _));
        Assert.NotEqual(EnvSealCheck.Verified, parsed!.TryVerify(_vault, out _, out _));
        _fixture.Channel.Release();
        var reply = await pending;
        Assert.Equal(EnvOutcome.Unauthorized, reply!.Set.Outcome);
        Assert.Empty(reply.Set.Variables);
        Assert.False((await client.IsShellGrantAliveAsync(shell, Token))?.Alive);
    }

    [Fact]
    public async Task A_shell_load_after_Seal_again_checks_the_seal_just_written()
    {
        var edited = Edit(Seal(), "LOG_LEVEL=debug");
        _fixture.Channel.SealAnswer = ApprovalAnswer.ApprovedOnce;
        _fixture.Channel.FolderAnswer = ApprovalAnswer.ApprovedOnce;
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner(InShell());
        await using var client = await AttachedAsync(owner);
        var request = new ShellLoadRequest(ProjectId(), "dev", Folder, ShellKind.Zsh, 300) { Vault = VaultPath, Session = _lifetime.Id, Folder = Folder, SealedFile = edited };

        var reply = await client.LoadShellAsync(request, Token);

        Assert.Equal(EnvOutcome.Resolved, reply!.Set.Outcome);
        Assert.Contains(new EnvVariable("LOG_LEVEL", "debug"), reply.Set.Variables);
        Assert.Single(_fixture.Channel.SealPrompts);
        Assert.False((await client.IsShellGrantAliveAsync(request, Token))?.Alive);
        Assert.True((await client.IsShellGrantAliveAsync(request with { SealedFile = File.ReadAllBytes(FilePath) }, Token))?.Alive);
    }

    private byte[] Seal(params string[] lines)
    {
        var made = ProjectSealKey.Ensure(_vault, "myapp");
        _vault.Save();
        var bytes = Encoding.UTF8.GetBytes(SealedEnvFile.Write(made.Key!.Key, made.Key.Id, "myapp", made.Record!.Id, lines));
        File.WriteAllBytes(FilePath, bytes);
        return bytes;
    }

    private byte[] Edit(byte[] sealedBytes, string added)
    {
        var bytes = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(sealedBytes).Replace("\n#", $"\n{added}\n#", StringComparison.Ordinal));
        File.WriteAllBytes(FilePath, bytes);
        return bytes;
    }

    private string ProjectId() => ProjectRecords.Find(_vault, "myapp")!.Id;

    private string AskedKey => VaultIdentity.Of(_directory, VaultPath).Key;

    private string WorkKey => VaultIdentity.Of(_directory, Path.Combine(_directory, "work.kdbx")).Key;

    private List<AuditEntry> RunLines()
    {
        Assert.True(AuditReader.TryRead(Path.Combine(_directory, "audit.jsonl"), out var entries, out _, out var error), error);
        return [.. entries.Where(entry => entry.Tool == AuditTools.Run)];
    }

    private EnvRequest Request(byte[] bytes, string stage = "dev") =>
        new(ProjectRecords.Find(_vault, "myapp")?.Id ?? "p4qz9kab", ["npm", "start"], Folder) { Vault = VaultPath, Session = "session-one", Profile = stage, Folder = Folder, SealedFile = bytes };

    private EditRequest FolderEdit(byte[] bytes, string key) =>
        new(new EnvSetKey(string.Empty, "dev", key, null, NewSecret.Of("debug"))) { Vault = VaultPath, Session = _lifetime.Id, Folder = Folder, SealedFile = bytes };

    private async Task<EnvReply> ReleaseAsync(ServedOwner owner, byte[] bytes, string stage = "dev")
    {
        await using var client = await AttachedAsync(owner);
        var reply = await client.ReleaseEnvAsync(Request(bytes, stage), Token);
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

    private static PeerLineage InShell()
    {
        ProcessFacts[] chain =
        [
            new(500, _keypaste, 300, 300, Terminal: 0x1000003),
            new(300, _zsh, 200, 100, Terminal: 0x1000003),
            new(200, "/Applications/iTerm.app/Contents/MacOS/iTerm2", 1, 50),
        ];

        return PeerLineage.Read(500, _keypaste, new FakeTree(chain), path => path == _keypaste);
    }

    private ServedOwner StartOwner(PeerLineage? peer = null, Vault? asked = null, IReadOnlyList<UnlockedVault>? others = null, bool editing = false, bool asksForValues = false)
    {
        var served = asked ?? _vault;
        var editor = editing
            ? new SessionEditor(_fixture.Gate, lifetime => ReferenceEquals(lifetime, _lifetime) && lifetime.IsLive ? served : null, (_, edit) => Save(edit), _fixture.Clock, narrate: null, edited: null)
            : null;

        var owner = ServedOwner.Serve(new SessionAuthority(
            VaultIdentity.Of(_directory, VaultPath),
            () => _lifetime,
            _fixture.Handler,
            () => _audit,
            new SessionEnvironments(
                _fixture.Gate,
                lifetime => ReferenceEquals(lifetime, _lifetime) && lifetime.IsLive ? served : null,
                _fixture.Clock)
            {
                Folders = _allows,
                Save = Save,
                Home = _directory,
                OtherVaults = others is null ? null : () => others,
            },
            clock: _fixture.Clock,
            editor: editor,
            values: asksForValues ? new SessionValues(_fixture.Gate, (_, edit) => Save(edit), _fixture.Clock, narrate: null) : null));

        if (peer is not null)
        {
            owner.Authority.Peer = () => peer;
        }

        return owner;
    }

    private sealed class FakeTree(params ProcessFacts[] processes) : IProcessTree
    {
        public ProcessFacts? Of(int pid) => processes.FirstOrDefault(process => process.Pid == pid);
    }
}
