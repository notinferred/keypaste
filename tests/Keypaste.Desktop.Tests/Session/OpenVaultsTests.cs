using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Browser;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Online;
using Keypaste.Core.Projects;
using Keypaste.Core.Requests;
using Keypaste.Core.Settings;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.ViewModels.Agents;
using Keypaste.Desktop.Tests.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Search;
using Keypaste.Desktop.ViewModels.Security;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Suggestions;
using Keypaste.Desktop.ViewModels.Vaults;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// Two vaults open in one app at once: each its own session, claim and pipe, one prompt in front of the person at a time
/// whichever vault asks, rules kept apart, one browser pairing for both, and every person's lock locking both.
/// </summary>
[Trait("Level", "Integration")]
public sealed class OpenVaultsTests : IDisposable
{
    private static readonly TimeSpan _connect = TimeSpan.FromSeconds(10);

    private readonly TempVault _fixture = new();
    private readonly ManualClock _clock = new(AppClock.Start);

    // Another program's clock, a minute behind the app's, so its stamps come before any edit made in the app.
    private readonly ManualClock _otherProgram = new(AppClock.Start - TimeSpan.FromMinutes(1));
    private readonly Dictionary<AppVaultSession, HeldPrompt> _prompts = [];
    private PeerLineage? _peer;
    private readonly OpenVaults _vaults;
    private readonly OpenVault _personal;
    private readonly OpenVault _acme;

    public OpenVaultsTests()
    {
        using (var acme = ClaimedVault.Create(AcmePath, TempVault.Password, _otherProgram))
        {
            acme.AddEntry(new VaultEntry { Title = "example", Password = "acme-secret-5Rt8Lw2" });
            acme.Save();
            TempVault.Sees(acme, TempVault.Agent);
        }

        _fixture.Sees();

        // The open vaults own every session and authority made here.
#pragma warning disable CA2000
        _vaults = new OpenVaults(
            new AppVaultSession(CheapKeyDerivation.Policy, _clock, home: _fixture.Home),
            () => new AppVaultSession(CheapKeyDerivation.Policy, _clock, home: _fixture.Home),
            (vaults, session) =>
            {
                var prompt = new HeldPrompt();
                _prompts[session] = prompt;
                return new AppAuthority(session, approverOverride: null, () => prompt, turns: vaults.Turns, otherKeys: () => vaults.KeysBesides(session), pairings: vaults.Pairings, otherVaults: () => vaults.UnlockedBesides(session), started: authority => authority.Peer = () => _peer ?? PipeCaller.Lineage);
            });
#pragma warning restore CA2000
        _personal = _vaults.InView;
        _acme = _vaults.Add();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string AcmePath => Path.Combine(_fixture.Home, "acme.kdbx");

    public void Dispose()
    {
        _vaults.Dispose();
        _fixture.Dispose();
    }

    [Fact]
    public void Both_vaults_unlock_at_once_each_with_its_own_claim_session_and_pipe()
    {
        UnlockBoth();

        var personal = Assert.IsType<AuthorityStatus.Serving>(_personal.Authority.Status);
        var acme = Assert.IsType<AuthorityStatus.Serving>(_acme.Authority.Status);
        Assert.NotEqual(personal.Endpoint, acme.Endpoint);
        Assert.NotEqual(personal.Session, acme.Session);
        Assert.Equal(ApproverEndpoint.Prefix + _personal.Session.Identity!.Key, personal.Endpoint);
        Assert.Equal(ApproverEndpoint.Prefix + _acme.Session.Identity!.Key, acme.Endpoint);
        Assert.Equal([_fixture.Path_, AcmePath], LocalAccount.Vaults(_fixture.Home));
    }

    /// <summary>A place opened by its file names that vault while locked, for the sidebar and a page's list, and gives way to another session that opens the file.</summary>
    [Fact]
    public void A_locked_place_names_its_vault_and_gives_way_to_the_session_that_opens_its_file()
    {
        Unlock(_personal.Session, _fixture.Path_);
        _vaults.Close(_acme);
        var acme = _vaults.Add(AcmePath);

        Assert.Same(acme, _vaults.Add(AcmePath));
        Assert.Equal(AcmePath, _vaults.PathOf(acme.Session));
        Assert.Same(acme, _vaults.Named("acme"));
        Assert.Equal(["acme"], _vaults.Pairings.Locked());

        var other = _vaults.Add();
        Unlock(other.Session, AcmePath);

        Assert.DoesNotContain(acme, _vaults.Listed);
        Assert.Same(other, _vaults.Holding(AcmePath));
        Assert.Empty(_vaults.Pairings.Locked());
    }

    /// <summary>A computer that slept past the idle limit wakes with the lock still to run, and a browser asks what is locked meanwhile.</summary>
    [Fact]
    public void A_vault_past_its_idle_limit_is_named_as_locked_before_its_lock_runs()
    {
        UnlockBoth();
        Assert.Empty(_vaults.Pairings.Locked());

        _clock.AdvanceWallOnly(AppVaultSession.DefaultIdleTimeout);

        Assert.True(_acme.Session.IsUnlocked);
        Assert.Equal([Path.GetFileNameWithoutExtension(_fixture.Path_), "acme"], _vaults.Pairings.Locked());
    }

    /// <summary>A sync tool's save of the second vault is merged by that vault's own watch within the poll, said in the title bar while it is in view, and leaves the first alone.</summary>
    [Fact]
    public async Task Another_programs_save_of_the_second_vault_is_merged_within_five_seconds_and_the_first_is_untouched()
    {
        UnlockBoth();
        using var shell = new ShellViewModel(_personal.Session, _fixture.Home, _personal.Authority, clock: _clock) { Vaults = _vaults };
        ShowIn(shell, "acme", ItemPlace.All);
        var personalSaved = _personal.Session.Unlocked!.SaveState().SavedAt;
        Assert.True(_acme.Session.Merges);

        using (var other = ClaimedVault.Open(AcmePath, TempVault.Password))
        {
            other.AddEntry(new VaultEntry { Title = "synced", Password = "from-another-device" });
            other.Save();
        }

        // A merge that started is a new task, which may already have finished when the loop looks.
        var before = _acme.Watch.Merging;

        for (var tick = 0; tick < 5 && ReferenceEquals(_acme.Watch.Merging, before); tick++)
        {
            _clock.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.False(ReferenceEquals(_acme.Watch.Merging, before), "the second vault's watch did not start a merge within five seconds");
        await _acme.Watch.Merging.WaitAsync(_connect, Token);

        Assert.NotNull(_acme.Session.Unlocked!.Find(new EntryName(string.Empty, "synced")));
        Assert.Contains("synced", Assert.IsType<EntriesViewModel>(shell.Content).Rows.Select(row => row.Title));
        Assert.StartsWith("updated ", shell.VaultSaveWords, StringComparison.Ordinal);
        Assert.Contains(AcmePath, shell.VaultStatusDetail, StringComparison.Ordinal);
        Assert.Equal(string.Empty, shell.VaultMenuRows.Single(row => row.Title == "acme").SaveMark);

        Assert.Null(_personal.Session.Unlocked!.Find(new EntryName(string.Empty, "synced")));
        Assert.Equal(VaultSaveStatus.Saved, _personal.Session.Unlocked!.SaveState().Status);
        Assert.Equal(personalSaved, _personal.Session.Unlocked!.SaveState().SavedAt);
        Assert.True(_personal.Watch.Merging.IsCompleted);
    }

    /// <summary>A project in the second vault shows that vault's variables, and a line pasted into it is saved there, not in the first vault.</summary>
    [Fact]
    public async Task A_project_in_the_second_vault_reads_and_writes_that_vault()
    {
        using (var acme = ClaimedVault.Open(AcmePath, TempVault.Password))
        {
            ProjectVariables.Set(acme, "acme-api", "DATABASE_URL", "acme-db");
            acme.Save();
        }

        UnlockBoth();
        using var shell = new ShellViewModel(_personal.Session, _fixture.Home, _personal.Authority, clock: _clock)
        {
            Vaults = _vaults,
        };

        ShowIn(shell, "acme", ItemPlace.Environments);

        var project = Assert.IsType<EnvSetsViewModel>(shell.Content).OpenProject!;
        Assert.Equal(["DATABASE_URL"], project.Variables.Select(variable => variable.Key));
        await EnvPasting.SaveAsync(project, "QUEUE_URL=acme-queue");

        Assert.Equal("acme-queue", _acme.Session.Unlocked!.ReadField(EnvStore.VariableItem("acme-api", "QUEUE_URL"), "QUEUE_URL"));
        Assert.Empty(EnvResolution.List(_personal.Session.Unlocked!, "acme-api", "dev").Variables);
    }

    /// <summary>Suggestions' Connect connects the tool to the vault in view, whichever vault Agents showed last.</summary>
    [Fact]
    public Task Connect_in_Suggestions_reaches_the_vault_in_view() => HeadlessSession.On(async () =>
    {
        UnlockBoth();
        var computer = new FakeTools(Path.Combine(_fixture.Home, "computer")).ClaudeCode(connected: false);
        using var shell = new ShellViewModel(_personal.Session, _fixture.Home, _personal.Authority, clock: _clock, post: UiThread.Post) { Vaults = _vaults, Tools = () => computer.Connector() };
        shell.LookForSuggestions();
        await shell.LookingForSuggestions;
        WindowInput.Drain();
        shell.Current = Destinations.Of(DestinationKind.AgentActivity);
        ShowIn(shell, "acme", ItemPlace.All);

        await shell.Suggestions.Rows.Single(row => row.Suggestion.Kind == SetUpKind.AITool).ActCommand.ExecuteAsync(null);

        var agents = Assert.IsType<AgentActivityViewModel>(shell.Content);
        await Eventually.HoldsAsync(() => agents.Connection is { AddedLines.Length: > 0 }, _connect, () => $"Connect planned nothing: {agents.Connection?.Message}");
        Assert.Contains("acme.kdbx", agents.Connection!.AddedLines, StringComparison.Ordinal);
        Assert.DoesNotContain("test.kdbx", agents.Connection.AddedLines, StringComparison.Ordinal);
    });

    /// <summary>Your change to the second vault meeting another program's change to the same item is merged and saved there, the notice naming that vault.</summary>
    [Fact]
    public async Task A_conflict_on_the_second_vault_is_merged_there_and_the_notice_names_it()
    {
        UnlockBoth();
        using var shell = new ShellViewModel(_personal.Session, _fixture.Home, _personal.Authority, clock: _clock) { Vaults = _vaults };

        using (var other = ClaimedVault.Open(AcmePath, TempVault.Password, _otherProgram))
        {
            Assert.True(other.UpdateEntry(other.Find("example")! with { Password = "theirs-example" }));
            other.Save();
        }

        var write = _acme.Session.Write(vault => vault.UpdateEntry(vault.Find("example")! with { Password = "mine-example" }), changed => changed);
        await _acme.Watch.Merging.WaitAsync(_connect, Token);

        Assert.Equal(WriteOutcome.Saved, write.Outcome);
        Assert.Equal(
            "Merged another program's save of acme.kdbx. example's older copy is in its History.",
            shell.Notice);
        Assert.Contains(_acme.Session.Unlocked!.ReadHistory(new EntryName(string.Empty, "example"))!, revision => revision.Fields.Password == "theirs-example");

        Assert.DoesNotContain(_personal.Session.Unlocked!.ReadHistory(new EntryName(string.Empty, "example"))!, revision => revision.Fields.Password == "theirs-example");
        Assert.Equal(VaultSaveStatus.Saved, _personal.Session.Unlocked!.SaveState().Status);
    }

    [Fact]
    public void A_vault_another_place_holds_is_refused()
    {
        Unlock(_personal.Session, _fixture.Path_);
        var third = _vaults.Add();

        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.HeldElsewhere, third.Session.TryUnlock(_fixture.Path_, master.Value));
    }

    [Theory]
    [InlineData(nameof(VaultLockReason.Manual))]
    [InlineData(nameof(VaultLockReason.Closed))]
    public void A_persons_lock_of_either_vault_locks_both(string kind)
    {
        UnlockBoth();

        _acme.Session.Lock(Enum.Parse<VaultLockReason>(kind));

        Assert.False(_personal.Session.IsUnlocked);
        Assert.False(_acme.Session.IsUnlocked);
        Assert.IsType<AuthorityStatus.Locked>(_personal.Authority.Status);
    }

    [Fact]
    public void Keypaste_lock_and_a_lock_alone_lock_one_vault()
    {
        UnlockBoth();

        _acme.Session.Lock(VaultLockReason.Requested);
        Assert.True(_personal.Session.IsUnlocked);

        Unlock(_acme.Session, AcmePath);
        _vaults.LockAlone(_personal);
        Assert.False(_personal.Session.IsUnlocked);
        Assert.True(_acme.Session.IsUnlocked);
    }

    [Fact]
    public void The_idle_lock_of_the_vault_unlocked_first_locks_both()
    {
        Unlock(_personal.Session, _fixture.Path_);
        _clock.Advance(TimeSpan.FromMinutes(10));
        Unlock(_acme.Session, AcmePath);

        _clock.Advance(AppVaultSession.DefaultIdleTimeout - TimeSpan.FromMinutes(10));

        Assert.False(_personal.Session.IsUnlocked);
        Assert.False(_acme.Session.IsUnlocked);
    }

    [Fact]
    public void A_persons_activity_keeps_every_vault_open()
    {
        UnlockBoth();

        _clock.Advance(AppVaultSession.DefaultIdleTimeout - TimeSpan.FromMinutes(5));
        _vaults.Touch();
        _clock.Advance(TimeSpan.FromMinutes(10));

        Assert.True(_personal.Session.IsUnlocked);
        Assert.True(_acme.Session.IsUnlocked);
    }

    /// <summary>A request to the second vault waits behind the prompt the first put up, and is asked only once that is answered (THREATS.md T-11).</summary>
    [Fact]
    public async Task One_prompt_is_in_front_of_the_person_at_a_time_whichever_vault_asks()
    {
        UnlockBoth();
        var personalPrompt = _prompts[_personal.Session];
        var acmePrompt = _prompts[_acme.Session];

        await using var personal = await AttachAsync(_personal, _fixture.Path_);
        await using var acme = await AttachAsync(_acme, AcmePath);
        var first = personal.Client.RequestAsync(Request(_fixture.Path_, personal.Session), Token).AsTask();
        await personalPrompt.Shown.WaitAsync(_connect, Token);

        var second = acme.Client.RequestAsync(Request(AcmePath, acme.Session), Token).AsTask();
        Eventually.Holds(() => _vaults.Turns.Waiting == 1, _connect, "the second vault's request never waited its turn");
        Assert.False(acmePrompt.Shown.IsCompleted, "the second vault's prompt showed beside the first");

        personalPrompt.Answer(ApprovalAnswer.ApprovedOnce);
        Assert.Equal(AuditDecision.Granted, (await first.WaitAsync(_connect, Token))?.Decision);

        await acmePrompt.Shown.WaitAsync(_connect, Token);
        acmePrompt.Answer(ApprovalAnswer.Denied);
        Assert.Equal(AuditDecision.Denied, (await second.WaitAsync(_connect, Token))?.Decision);
    }

    /// <summary>A bridge scoped to one vault reaches that vault's owner alone: the other vault's name on its pipe is refused.</summary>
    [Fact]
    public async Task An_agent_scoped_to_one_vault_cannot_reach_the_other()
    {
        UnlockBoth();
        var endpoint = Assert.IsType<AuthorityStatus.Serving>(_personal.Authority.Status).Endpoint;

        await using var client = await ApproverClient.TryConnectAsync(endpoint, _connect, Token);
        Assert.NotNull(client);
        var refused = await client.AttachAsync(new AttachRequest(AcmePath), Token);
        Assert.False(refused?.Attached);

        var attached = await client.AttachAsync(new AttachRequest(_fixture.Path_), Token);
        var reply = await client.RequestAsync(Request(AcmePath, attached!.Session!), Token);

        Assert.Equal(AuditDecision.Denied, reply?.Decision);
        Assert.Null(reply?.Value);
        Assert.False(_prompts[_acme.Session].Shown.IsCompleted);
    }

    /// <summary>A terminal attached to one vault holds its grant there for a folder whose project is in the other: renaming the stage in the other ends it.</summary>
    [Fact]
    public Task Renaming_a_stage_in_one_vault_ends_the_grant_a_terminal_attached_to_the_other_holds() => EndsTheGrantAsync(async project =>
    {
        project.Columns.Single(column => column.Name == "staging").Rename!.Execute(null);
        project.StageRenameTo = "qa";
        await project.ConfirmRenameStageCommand.ExecuteAsync(null);
        Assert.Equal("qa", project.SelectedProfile);
    });

    /// <summary>Deleting the project ends it too, whichever stage the terminal loaded.</summary>
    [Fact]
    public Task Deleting_a_project_in_one_vault_ends_the_grant_a_terminal_attached_to_the_other_holds() => EndsTheGrantAsync(async project =>
    {
        project.BeginDeleteCommand.Press();
        await project.ConfirmRemovalCommand.ExecuteAsync(null);
        Assert.Empty(_acme.Session.Read(vault => ProjectCatalog.Read(vault).Names, []));
    });

    /// <summary>Removing the stage ends it, as renaming it does.</summary>
    [Fact]
    public Task Removing_a_stage_in_one_vault_ends_the_grant_a_terminal_attached_to_the_other_holds() => EndsTheGrantAsync(async project =>
    {
        project.Columns.Single(column => column.Name == "staging").Remove!.Execute(null);
        await project.ConfirmRemovalCommand.ExecuteAsync(null);
        Assert.DoesNotContain(project.Columns, column => column.Name == "staging");
    });

    /// <summary>A project that couldn't be deleted is still there, so what a terminal was allowed stays.</summary>
    [Fact]
    public Task A_delete_whose_save_fails_leaves_the_grant() => EndsTheGrantAsync(
        async project =>
        {
            project.BeginDeleteCommand.Press();
            var held = File.ReadAllBytes(AcmePath);
            File.WriteAllText(AcmePath, "not a vault");
            await project.ConfirmRemovalCommand.ExecuteAsync(null);
            File.WriteAllBytes(AcmePath, held);
            Assert.Equal(["acme-api"], _acme.Session.Read(vault => ProjectCatalog.Read(vault).Names, []));
        },
        ends: false);

    private async Task EndsTheGrantAsync(Func<EnvProjectViewModel, Task> change, bool ends = true)
    {
        UnlockBoth();
        _peer = DesktopShellApprovalTests.InShell("/System/Applications/Utilities/Terminal.app/Contents/MacOS/Terminal");
        var folder = Directory.CreateDirectory(Path.Combine(_fixture.Home, "work")).FullName;
        var acme = _acme.Session.Unlocked!;
        ProjectVariables.Set(acme, "acme-api", "staging", "API_KEY", "value");
        var made = ProjectSealKey.Ensure(acme, "acme-api");
        acme.Save();
        var bytes = System.Text.Encoding.UTF8.GetBytes(SealedEnvFile.Write(made.Key!.Key, made.Key.Id, "acme-api", made.Record!.Id, []));
        Assert.True(_acme.Session.FoldersOf(acme)!.TryAllow(folder, made.Record.Id, string.Empty, _clock.GetUtcNow(), out var why), why);
        await using var terminal = await AttachAsync(_personal, _fixture.Path_);
        var load = new ShellLoadRequest(made.Record.Id, "staging", folder, ShellKind.Zsh, 300) { Vault = _fixture.Path_, Session = terminal.Session, Folder = folder, SealedFile = bytes };
        _prompts[_personal.Session].Answer(ApprovalAnswer.ApprovedOnce);
        Assert.Equal(EnvOutcome.Resolved, (await terminal.Client.LoadShellAsync(load, Token))?.Set.Outcome);
        Assert.True((await terminal.Client.IsShellGrantAliveAsync(load, Token))?.Alive);

        using var shell = new ShellViewModel(_personal.Session, _fixture.Home, _personal.Authority, clock: _clock) { Vaults = _vaults };
        ShowIn(shell, "acme", ItemPlace.Environments);
        var project = Assert.IsType<EnvSetsViewModel>(shell.Content).OpenProject!;
        await change(project);

        Assert.Equal(!ends, (await terminal.Client.IsShellGrantAliveAsync(load, Token))?.Alive);
    }

    [Fact]
    public void A_rule_changed_for_one_vault_leaves_the_others_rules_alone()
    {
        UnlockBoth();

        var changed = _acme.Authority.ChangeRules(TempVault.Agent, rules => rules.Ruling(FieldType.Secret, AccessRule.Block, TempVault.Agent));

        Assert.True(changed.Changed, changed.Reason);
        Assert.True(_acme.Authority.TryRules(out var acme, out _));
        Assert.True(_personal.Authority.TryRules(out var personal, out _));
        Assert.Equal(AccessRule.Block, acme.RuleFor(new RuledType(FieldType.Secret), TempVault.Agent));
        Assert.Null(personal.RuleFor(new RuledType(FieldType.Secret), TempVault.Agent));
    }

    [Fact]
    public void Prompts_name_each_vault_beside_its_item()
    {
        Unlock(_personal.Session, _fixture.Path_);
        Assert.Equal("test", OpenVaults.NameShown(_personal.Session));

        Unlock(_acme.Session, AcmePath);
        Assert.Equal("test", OpenVaults.NameShown(_personal.Session));
        Assert.Equal("acme", OpenVaults.NameShown(_acme.Session));
    }

    [Fact]
    public void The_vault_menu_lists_each_open_vault_on_its_own_session_and_a_locked_one_as_locked()
    {
        UnlockBoth();
        using var shell = new ShellViewModel(_personal.Session, _fixture.Home, authority: null, clock: _clock) { Vaults = _vaults };
        Assert.Equal("test", shell.VaultHeading.Title);
        Assert.Equal(["All items", "Trash"], shell.SidebarRows.Take(2).Select(row => row.ToString()!.Split(',')[0]));
        Assert.All(shell.SidebarRows.OfType<PlaceRow>().Where(row => !row.IsTop), row => Assert.Equal("test", row.Vault!.Title));
        Assert.Equal([("test", true), ("acme", false)], shell.VaultMenuRows.Select(row => (row.Title, row.IsInView)));

        // A lock of acme alone reaches the vault menu at the next status tick.
        _vaults.LockAlone(_acme);
        _clock.Advance(TimeSpan.FromSeconds(1));

        var acme = shell.VaultMenuRows.Single(row => row.Title == "acme");
        Assert.True(acme.IsLocked);
        Assert.Equal("locked", acme.State);

        shell.ShowVaultFromMenuCommand.Execute(acme);
        Assert.Equal("acme", shell.VaultHeading.Title);
        Assert.DoesNotContain(shell.SidebarRows, row => row is SectionRow);
        var locked = Assert.IsType<LockedVaultViewModel>(shell.Content);
        Assert.Equal("acme", locked.Unlock.Heading);
        Assert.Equal("acme.kdbx", locked.Unlock.SelectedName);
        Assert.Equal(AcmePath, locked.Unlock.SelectedPath);

        Unlock(_acme.Session, AcmePath);
        _clock.Advance(TimeSpan.FromSeconds(1));
        shell.GoTo(1);
        ShowIn(shell, "acme", ItemPlace.All);

        var items = Assert.IsType<EntriesViewModel>(shell.Content);
        Assert.Equal(["example"], items.Rows.Select(row => row.Title));
        Assert.Equal("acme", shell.VaultHeading.Title);
        Assert.Equal("1", AllCountOf(shell, "acme"));
        Assert.Equal("unlocked", shell.VaultMenuRows.Single(row => row.Title == "acme").State);
    }

    [Fact]
    public async Task A_vault_opened_into_the_account_unlocks_from_its_own_form_on_its_own_session()
    {
        Unlock(_personal.Session, _fixture.Path_);
        _vaults.Close(_acme);
        var picker = new FakeVaultFilePicker { ExistingPath = AcmePath };
        using var shell = new ShellViewModel(_personal.Session, _fixture.Home, authority: null, clock: _clock, picker: picker) { Vaults = _vaults };

        await shell.OpenVaultCommand.ExecuteAsync(null);

        var acme = Assert.Single(_vaults.Listed, vault => vault != _personal);
        var form = Assert.IsType<LockedVaultViewModel>(shell.Content);
        Assert.Equal("acme", form.Unlock.Heading);
        Assert.Equal("acme", shell.VaultHeading.Title);
        Assert.Equal(shell.SidebarRows.OfType<PlaceRow>().Single(row => row.Place == ItemPlace.All), shell.SelectedSidebarRow);
        Assert.True(_personal.Session.IsUnlocked);

        foreach (var character in TempVault.Password)
        {
            form.Unlock.Type(character);
        }

        await form.Unlock.UnlockAsync();

        Assert.True(acme.Session.IsUnlocked);
        var items = Assert.IsType<EntriesViewModel>(shell.Content);
        Assert.Equal("acme", shell.VaultHeading.Title);
        Assert.Equal(["example"], items.Rows.Select(row => row.Title));
        Assert.NotEqual(
            Assert.IsType<AuthorityStatus.Serving>(_personal.Authority.Status).Endpoint,
            Assert.IsType<AuthorityStatus.Serving>(acme.Authority.Status).Endpoint);
        Assert.Equal([_fixture.Path_, AcmePath], LocalAccount.Vaults(_fixture.Home));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Switching_vaults_keeps_a_saved_copy_warning_until_its_owner_locks_or_closes(bool close)
    {
        UnlockBoth();
        using var shell = new ShellViewModel(_personal.Session, _fixture.Home, authority: null, clock: _clock) { Vaults = _vaults };
        shell.Toasts.SavedCopy("personal/example.txt", _personal.Session.Identity!.Key);
        ShowIn(shell, "acme", ItemPlace.All);
        shell.Toasts.SavedCopy("acme/owner.txt", _acme.Session.Identity!.Key);
        ShowIn(shell, "test", ItemPlace.All);
        Assert.Contains(shell.Toasts.Shown, toast => toast.Message == "acme/owner.txt");

        if (close)
        {
            shell.CloseVault(shell.Account.Vaults.Single(vault => vault.Title == "acme"));
        }
        else
        {
            _vaults.LockAlone(_acme);
            _clock.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.Equal("personal/example.txt", Assert.Single(shell.Toasts.Shown).Message);
    }

    [Fact]
    public void Closing_a_vault_takes_it_out_of_the_account_and_the_sidebar_and_leaves_its_file()
    {
        UnlockBoth();
        using var shell = new ShellViewModel(_personal.Session, _fixture.Home, authority: null, clock: _clock) { Vaults = _vaults };
        ShowIn(shell, "acme", ItemPlace.All);

        shell.CloseVault(shell.Account.Vaults.Single(vault => vault.Title == "acme"));

        Assert.False(_acme.Session.IsUnlocked);
        Assert.Equal(["test"], shell.VaultMenuRows.Select(row => row.Title));
        Assert.Equal("test", shell.VaultHeading.Title);
        Assert.Contains(shell.SidebarRows, row => row is PlaceRow { Vault.Title: "test", Place: ItemPlace.All });
        Assert.Equal([_fixture.Path_], LocalAccount.Vaults(_fixture.Home));
        Assert.True(File.Exists(AcmePath));
        Assert.IsType<EntriesViewModel>(shell.Content);
    }

    /// <summary>
    /// A closed vault is forgotten everywhere it was listed, so the unlock screen does not offer it again and agents, the CLI
    /// and the browser are not left on it: the chosen vault becomes the most recent one still there.
    /// </summary>
    [Fact]
    public void Closing_a_vault_forgets_it_in_the_recent_list_and_the_account_and_chooses_another_in_its_place()
    {
        UnlockBoth();
        var recent = KeypasteHome.RecentPath(_fixture.Home);
        Assert.True(Core.Recent.RecentVaults.Save(recent, [new(AcmePath, _clock.GetUtcNow()), new(_fixture.Path_, _clock.GetUtcNow().AddHours(-1))]));
        Assert.Equal(ChooseOutcome.Chosen, ChosenVault.Choose(_fixture.Home, AcmePath, onlyIfNone: false));
        using var shell = new ShellViewModel(_personal.Session, _fixture.Home, authority: null, clock: _clock) { Vaults = _vaults };

        shell.CloseVault(shell.Account.Vaults.Single(vault => vault.Title == "acme"));

        Assert.Equal([_fixture.Path_], Core.Recent.RecentVaults.Load(recent).Select(vault => vault.Path));
        Assert.Equal([_fixture.Path_], LocalAccount.Vaults(_fixture.Home));
        Assert.Equal(_fixture.Path_, ChosenVault.Read(_fixture.Home));
        Assert.True(File.Exists(AcmePath));
    }

    [Fact]
    public void The_account_lists_its_other_vaults_locked_after_an_unlock_and_a_pages_unlock_shows_that_vaults_form()
    {
        UnlockBoth();
        _vaults.Close(_acme);
        Assert.Equal([_fixture.Path_, AcmePath], LocalAccount.Vaults(_fixture.Home));

        _vaults.HoldAccount();
        using var shell = new ShellViewModel(_personal.Session, _fixture.Home, authority: null, clock: _clock) { Vaults = _vaults };

        var acme = shell.VaultMenuRows.Single(row => row.Title == "acme");
        Assert.True(acme.IsLocked);
        Assert.Equal(1, _vaults.Listed.Count(vault => _vaults.PathOf(vault.Session) == AcmePath));

        Assert.NotNull(shell.ShowLocked(acme.Vault.Session));

        Assert.Equal("acme", Assert.IsType<LockedVaultViewModel>(shell.Content).Unlock.Heading);
        Assert.Equal("acme", shell.VaultHeading.Title);
    }

    /// <summary>
    /// A page's New login… opens in the site's vault titled with the page's site, its origin as the website and the username that
    /// vault uses most, none of it a draft yet; its Save and its Cancel put the browser back in front, and a person's own New login does not.
    /// </summary>
    [Fact]
    public void A_pages_new_login_starts_from_its_site_in_the_sites_vault_and_hands_back_to_the_browser_after_Save_or_Cancel()
    {
        UnlockBoth();
        Assert.True(_acme.Session.Write(
            vault =>
            {
                vault.AddEntry(new VaultEntry { Title = "gitlab", Username = "maya@acme.dev", Password = "acme-gl-4Tr8" });
                vault.AddEntry(new VaultEntry { Title = "jira", Username = "maya@acme.dev", Password = "acme-jr-2Wq5" });
                vault.AddEntry(new VaultEntry { Title = "aws", Username = "admin@acme.dev", Password = "acme-aw-7Pk1" });
                return true;
            },
            added => added).Outcome == WriteOutcome.Saved);
        var handedBack = 0;
        using var shell = new ShellViewModel(_personal.Session, _fixture.Home, authority: null, clock: _clock) { Vaults = _vaults, HandBack = () => handedBack++ };

        shell.StartLogin("acme", NewLoginPage.Of("https://www.github.com/login?return_to=%2Fsettings"), awaitsClick: false);

        var items = Assert.IsType<EntriesViewModel>(shell.Content);
        var form = Assert.IsType<NewItemViewModel>(items.NewItem);
        Assert.Equal("acme", shell.VaultHeading.Title);
        Assert.Equal(ItemPlace.All, items.Place);
        Assert.Equal(ItemTemplate.Login, form.Template);
        Assert.Equal("github.com", form.Title);
        Assert.Equal("https://www.github.com", form.Url);
        Assert.Equal("maya@acme.dev", form.Username);
        Assert.Null(form.UnsavedDraft);

        items.CancelAddCommand.Press();
        Assert.Null(items.NewItem);
        Assert.Equal(1, handedBack);

        shell.StartLogin("acme", NewLoginPage.Of("https://www.github.com/login"), awaitsClick: false);
        items = Assert.IsType<EntriesViewModel>(shell.Content);
        items.ConfirmAddCommand.Press();
        Assert.Null(items.NewItem);
        Assert.Equal(2, handedBack);
        Assert.Equal("maya@acme.dev", _acme.Session.Unlocked!.Find(new EntryName(string.Empty, "github.com"))?.Username);

        items.BeginAddOfKindCommand.Press(ItemTemplate.Login);
        Assert.Equal(string.Empty, items.NewItem?.Username);
        items.CancelAddCommand.Press();
        Assert.Equal(2, handedBack);
    }

    /// <summary>With several vaults open a new item goes to the one in view, which New's menu names, and to the other once it is in view.</summary>
    [Fact]
    public void A_new_item_goes_to_the_vault_in_view()
    {
        UnlockBoth();
        using var shell = new ShellViewModel(_personal.Session, _fixture.Home, authority: null, clock: _clock) { Vaults = _vaults };

        foreach (var (vault, title) in new[] { ("test", "first"), ("acme", "second") })
        {
            ShowIn(shell, vault, ItemPlace.All);
            Assert.True(shell.AddsToOneOfSeveralVaults);
            Assert.Equal($"New in {vault}", shell.NewItemHeading);
            shell.NewItemOfKindCommand.Press(ItemTemplate.Login);
            var items = Assert.IsType<EntriesViewModel>(shell.Content);
            Assert.Equal($"{vault} › No folder", items.NewItem!.LocationLine);
            items.NewItem.Title = title;
            items.ConfirmAddCommand.Press();
            Assert.Equal(title, items.Selected?.Title);
        }

        Assert.Equal((true, false), (Holds(_personal, "first"), Holds(_acme, "first")));
        Assert.Equal((false, true), (Holds(_personal, "second"), Holds(_acme, "second")));

        static bool Holds(OpenVault vault, string title) => vault.Session.Unlocked!.Find(new EntryName(string.Empty, title)) is not null;
    }

    /// <summary>Favorites and Shared with me list every open vault, so a lock of the vault in view leaves them open, and a new item goes to another, which New's menu names.</summary>
    [Theory]
    [InlineData(nameof(ItemPlace.Favorites))]
    [InlineData(nameof(ItemPlace.Shared))]
    public void Once_the_vault_in_view_locks_News_menu_names_the_vault_the_item_goes_to(string place)
    {
        var workPath = Path.Combine(_fixture.Home, "work.kdbx");
        using (var work = ClaimedVault.Create(workPath, TempVault.Password))
        {
            work.CreateEntry(new VaultEntry { Title = "received", Password = "work-secret-8Kp3" }, [], [Core.Online.ShareReceipt.SharedTag], null);
            work.Save();
        }

        UnlockBoth();
        Assert.True(_acme.Session.Write(vault => vault.AddTag(new EntryName(string.Empty, "example"), Favorites.Tag), tagged => tagged).Outcome == WriteOutcome.Saved);
        var third = _vaults.Add();
        Unlock(third.Session, workPath);
        using var shell = new ShellViewModel(_personal.Session, _fixture.Home, authority: null, clock: _clock) { Vaults = _vaults };
        ShowIn(shell, "acme", ItemPlace.All);
        shell.SelectedSidebarRow = shell.Place(Enum.Parse<ItemPlace>(place));
        Assert.Equal("New in acme", shell.NewItemHeading);

        _vaults.LockAlone(_acme);
        _clock.Advance(TimeSpan.FromSeconds(1));

        Assert.True(shell.AddsToOneOfSeveralVaults);
        Assert.Equal(shell.Place(Enum.Parse<ItemPlace>(place)), shell.SelectedSidebarRow);
        Assert.Equal(Enum.Parse<ItemPlace>(place), Assert.IsType<EntriesViewModel>(shell.Content).Place);
        var heading = shell.NewItemHeading;
        shell.NewItemOfKindCommand.Press(ItemTemplate.Login);
        var items = Assert.IsType<EntriesViewModel>(shell.Content);
        items.NewItem!.Title = "added";
        items.ConfirmAddCommand.Press();

        var holder = Assert.Single(shell.Account.Vaults, vault => vault.Session.Unlocked?.Find(new EntryName(string.Empty, "added")) is not null);
        Assert.Equal($"New in {holder.Title}", heading);
    }

    /// <summary>
    /// Favorites lists every open vault, so another vault's lock takes its items out and leaves the New item form as it is typed;
    /// that vault's items come back with its unlock, and the form saves in its own vault.
    /// </summary>
    [Theory]
    [InlineData("test", true)]
    [InlineData("test", false)]
    [InlineData("acme", true)]
    public void Another_vaults_lock_keeps_the_New_item_form_open_on_Favorites(string inView, bool typed)
    {
        UnlockBoth();
        var (own, other) = inView == "test" ? (_personal, _acme) : (_acme, _personal);
        Assert.Equal(WriteOutcome.Saved, _acme.Session.Write(vault => vault.AddTag(new EntryName(string.Empty, "example"), Favorites.Tag), added => added).Outcome);
        Assert.Equal(WriteOutcome.Saved, _personal.Session.Write(vault => vault.AddTag(new EntryName(string.Empty, "example"), Favorites.Tag), added => added).Outcome);
        using var shell = new ShellViewModel(own.Session, _fixture.Home, authority: null, clock: _clock) { Vaults = _vaults };
        ShowIn(shell, inView, ItemPlace.All);
        shell.SelectedSidebarRow = shell.Place(ItemPlace.Favorites);
        shell.NewItemOfKindCommand.Press(ItemTemplate.Login);
        var items = Assert.IsType<EntriesViewModel>(shell.Content);
        var form = items.NewItem!;
        Assert.Equal(2, items.Rows.Count);

        if (typed)
        {
            form.Title = "added";
        }

        _vaults.LockAlone(other);
        _clock.Advance(TimeSpan.FromSeconds(1));

        if (!typed)
        {
            // An empty form has nothing to lose, so the place is read again as it always was.
            Assert.Single(Assert.IsType<EntriesViewModel>(shell.Content).Rows);
            return;
        }

        Assert.Same(items, shell.Content);
        Assert.Same(form, items.NewItem);
        Assert.Equal("added", form.Title);
        Assert.Same(own.Session, Assert.Single(items.Rows).Vault);
        Assert.Equal([own.Session], items.Vaults);
        Assert.Null(shell.DiscardPrompt);
        Assert.Empty(shell.Toasts.Shown);

        Unlock(other.Session, ReferenceEquals(other, _acme) ? AcmePath : _fixture.Path_);
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Same(form, items.NewItem);
        Assert.Equal(2, items.Rows.Count);

        items.ConfirmAddCommand.Press();
        Assert.False(items.IsAdding);
        Assert.NotNull(own.Session.Unlocked!.Find(new EntryName(string.Empty, "added")));
        Assert.Null(other.Session.Unlocked!.Find(new EntryName(string.Empty, "added")));
    }

    /// <summary>
    /// An item in Edit with something changed stays, as typed, while a vault other than its own locks, the list's own vault included: only the list
    /// beside it is read again. With nothing changed there is nothing to keep.
    /// </summary>
    [Theory]
    [InlineData("acme", "acme", true)]
    [InlineData("test", "acme", true)]
    [InlineData("acme", "acme", false)]
    public void Another_vaults_lock_keeps_an_Edit_open_on_Favorites(string listOf, string edited, bool typed)
    {
        using var shell = FavoritesOf(listOf);
        var (own, other) = edited == "acme" ? (_acme, _personal) : (_personal, _acme);
        var items = Assert.IsType<EntriesViewModel>(shell.Content);
        var pane = EditIn(items, own.Session);

        if (typed)
        {
            pane.DraftUsername = "typed-user";
            pane.NewPassword.Clear();
            pane.NewPassword.Type('p');
        }

        _vaults.LockAlone(other);
        _clock.Advance(TimeSpan.FromSeconds(1));

        var after = Assert.IsType<EntriesViewModel>(shell.Content);
        Assert.Same(own.Session, Assert.Single(after.Rows).Vault);
        Assert.Equal([own.Session], after.Vaults);

        if (!typed)
        {
            Assert.NotSame(pane, after.Detail);
            return;
        }

        Assert.Same(pane, after.Detail);
        Assert.True(pane.IsEditing);
        Assert.Equal(("typed-user", 1), (pane.DraftUsername, pane.NewPassword.Length));
        Assert.NotNull(after.Selected);
        Assert.Null(shell.DiscardPrompt);
        Assert.Empty(shell.Toasts.Shown);

        Unlock(other.Session, ReferenceEquals(other, _acme) ? AcmePath : _fixture.Path_);
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Same(pane, after.Detail);
        Assert.Equal(2, after.Rows.Count);

        pane.SaveCommand.Press();
        Assert.False(pane.IsEditing);
        Assert.Null(after.Error);
        using var saved = ClaimedVault.Open(AcmePath, TempVault.Password);
        var item = saved.Find(_example)!;
        Assert.Equal(("typed-user", "p"), (item.Username, item.Password));
        Assert.NotEqual("typed-user", other.Session.Unlocked!.Find(_example)!.Username);
    }

    /// <summary>
    /// The edited item changed or went in the vault while the list beside it is read again: the edit stays, its Save writes only what was typed
    /// over the item as it is now, the value it replaces kept in the history, and the Save of an item that went says so and keeps what was typed.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_Edit_kept_through_another_vaults_lock_overwrites_nothing_unsaid(bool gone)
    {
        using var shell = FavoritesOf("acme");
        var items = Assert.IsType<EntriesViewModel>(shell.Content);
        var pane = EditIn(items, _acme.Session);
        pane.DraftUsername = "typed-user";
        Assert.Equal(WriteOutcome.Saved, _acme.Session.Write(
            vault => gone ? vault.RemoveEntry(_example) == DeletionOutcome.Recycled : vault.EditItem(_example, new ItemEdit { Username = "their-user", Url = "https://their.example", RemovedTags = [Favorites.Tag] }).Outcome == ItemEditOutcome.Edited,
            changed => changed).Outcome);

        _vaults.LockAlone(_personal);
        _clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Same(items, shell.Content);
        Assert.Same(pane, items.Detail);
        Assert.Equal((true, "typed-user"), (pane.IsEditing, pane.DraftUsername));

        pane.SaveCommand.Press();

        if (gone)
        {
            Assert.Contains("no longer in this vault", items.Error, StringComparison.Ordinal);
            Assert.Equal((true, "typed-user"), (pane.IsEditing, pane.DraftUsername));
            Assert.Null(_acme.Session.Unlocked!.Find(_example));
            return;
        }

        Assert.False(pane.IsEditing);
        using var saved = ClaimedVault.Open(AcmePath, TempVault.Password);
        var item = saved.Find(_example)!;
        Assert.Equal(("typed-user", "https://their.example"), (item.Username, item.Url));
        Assert.Contains(saved.ReadHistory(_example)!, revision => revision.Fields.Username == "their-user");
    }

    private static readonly EntryName _example = new(string.Empty, "example");

    // Favorites holding each vault's one item, listed from the named vault, in a window built on acme.
    private ShellViewModel FavoritesOf(string vault)
    {
        UnlockBoth();
        Assert.Equal(WriteOutcome.Saved, _acme.Session.Write(open => open.AddTag(_example, Favorites.Tag), added => added).Outcome);
        Assert.Equal(WriteOutcome.Saved, _personal.Session.Write(open => open.AddTag(_example, Favorites.Tag), added => added).Outcome);
        var shell = new ShellViewModel(_acme.Session, _fixture.Home, authority: null, clock: _clock) { Vaults = _vaults };
        ShowIn(shell, vault, ItemPlace.All);
        shell.SelectedSidebarRow = shell.Place(ItemPlace.Favorites);
        Assert.Equal(2, Assert.IsType<EntriesViewModel>(shell.Content).Rows.Count);
        return shell;
    }

    private static EntryDetailViewModel EditIn(EntriesViewModel items, AppVaultSession vault)
    {
        items.Selected = items.Rows.Single(row => ReferenceEquals(row.Vault, vault));
        var pane = items.Detail!;
        pane.EditCommand.Press();
        Assert.True(pane.IsEditing);
        return pane;
    }

    /// <summary>New's Folder… and Project… go where its menu says, as an item does, also when the vault in view and the window's own are locked.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Once_the_vault_in_view_locks_a_new_folder_and_project_go_to_the_vault_News_menu_names(bool ownLocksToo)
    {
        var workPath = Path.Combine(_fixture.Home, "work.kdbx");
        using (var work = ClaimedVault.Create(workPath, TempVault.Password))
        {
            work.Save();
        }

        UnlockBoth();
        Assert.Equal(WriteOutcome.Saved, _acme.Session.Write(open => open.AddTag(_example, Favorites.Tag), added => added).Outcome);
        Unlock(_vaults.Add().Session, workPath);
        using var shell = new ShellViewModel(_personal.Session, _fixture.Home, authority: null, clock: _clock) { Vaults = _vaults };
        ShowIn(shell, "acme", ItemPlace.All);
        shell.SelectedSidebarRow = shell.Place(ItemPlace.Favorites);
        _vaults.LockAlone(_acme);

        if (ownLocksToo)
        {
            _vaults.LockAlone(_personal);
        }

        _clock.Advance(TimeSpan.FromSeconds(1));
        var named = shell.NewItemHeading["New in ".Length..];

        shell.NewFolderCommand.Press(null);
        Assert.Equal($"New folder in {named}", shell.FolderPrompt?.Heading);
        shell.FolderPrompt!.CancelCommand.Press();

        shell.NewProjectCommand.Press();
        var screen = Assert.IsType<EnvSetsViewModel>(shell.Content);
        screen.NewProject = "fresh";
        screen.ConfirmAddCommand.Press();
        ProjectVariables.Set(shell.Account.Vaults.Single(vault => vault.Title == named).Session.Unlocked!, "probe", "KEY", "value");
        screen.Reload();
        Assert.Contains("probe", screen.Projects);
    }

    /// <summary>On Settings with the vault in view locked, New's item, Folder… and Project… go to the unlocked vault its menu names.</summary>
    [Theory]
    [InlineData("Login")]
    [InlineData("Folder…")]
    [InlineData("Project…")]
    public void While_the_vault_in_view_is_locked_New_makes_everything_in_the_vault_its_menu_names(string row)
    {
        UnlockBoth();
        using var shell = new ShellViewModel(_personal.Session, _fixture.Home, authority: null, clock: _clock) { Vaults = _vaults };
        ShowIn(shell, "acme", ItemPlace.All);
        _vaults.LockAlone(_acme);
        _clock.Advance(TimeSpan.FromSeconds(1));
        shell.Current = Destinations.Of(DestinationKind.Settings);
        Assert.Equal("New in test", shell.NewItemHeading);

        switch (row)
        {
            case "Login":
                shell.NewItemOfKindCommand.Press(ItemTemplate.Login);
                Assert.NotNull(Assert.IsType<EntriesViewModel>(shell.Content).NewItem);
                Assert.Equal("test", shell.VaultHeading.Title);
                break;
            case "Folder…":
                shell.NewFolderCommand.Execute(null);
                Assert.Equal("New folder in test", shell.FolderPrompt!.Heading);
                break;
            default:
                shell.NewProjectCommand.Press();
                Assert.True(Assert.IsType<EnvSetsViewModel>(shell.Content).IsAdding);
                Assert.Equal("test", shell.VaultHeading.Title);
                break;
        }
    }

    /// <summary>Favorites shows by the vault in view, whichever other open vault has a starred item.</summary>
    [Fact]
    public void Favorites_shows_only_while_the_vault_in_view_has_a_starred_item()
    {
        UnlockBoth();
        Assert.True(_acme.Session.Write(vault => vault.AddTag(new EntryName(string.Empty, "example"), Favorites.Tag), tagged => tagged).Outcome == WriteOutcome.Saved);
        using var shell = new ShellViewModel(_personal.Session, _fixture.Home, authority: null, clock: _clock) { Vaults = _vaults };
        Assert.DoesNotContain(shell.SidebarRows, row => row is PlaceRow { Place: ItemPlace.Favorites });

        ShowIn(shell, "acme", ItemPlace.Favorites);
        Assert.Equal(["example"], Assert.IsType<EntriesViewModel>(shell.Content).Rows.Select(row => row.Title));

        ShowIn(shell, "test", ItemPlace.All);
        Assert.DoesNotContain(shell.SidebarRows, row => row is PlaceRow { Place: ItemPlace.Favorites });
    }

    /// <summary>An edit of one vault counts its places again, and a vault locked or unlocked since its count is counted with it.</summary>
    [Fact]
    public void An_edit_counts_its_vaults_places_and_a_vault_locked_or_unlocked_since_its_count()
    {
        UnlockBoth();
        using var shell = new ShellViewModel(_personal.Session, _fixture.Home, authority: null, clock: _clock) { Vaults = _vaults };

        Assert.True(_acme.Session.Write(vault => { vault.AddEntry(new VaultEntry { Title = "github", Username = "maya@acme.dev", Password = "acme-gh-9Qe2" }); return true; }, added => added).Outcome == WriteOutcome.Saved);
        Assert.Equal(("1", "2"), (AllCountOf(shell, "test"), AllCountOf(shell, "acme")));

        _vaults.LockAlone(_acme);
        Assert.True(_personal.Session.Write(vault => { vault.AddEntry(new VaultEntry { Title = "notes", Password = "test-notes-7Hn3" }); return true; }, added => added).Outcome == WriteOutcome.Saved);
        Assert.Equal("2", AllCountOf(shell, "test"));

        Unlock(_acme.Session, AcmePath);
        Assert.True(_personal.Session.Write(vault => { vault.AddEntry(new VaultEntry { Title = "keys", Password = "test-keys-4Rd8" }); return true; }, added => added).Outcome == WriteOutcome.Saved);
        Assert.Equal(("3", "2"), (AllCountOf(shell, "test"), AllCountOf(shell, "acme")));
    }

    [Fact]
    public void A_search_of_all_vaults_names_each_items_vault_and_lists_its_own_again_once_cleared()
    {
        UnlockBoth();
        using var shell = new ShellViewModel(_personal.Session, _fixture.Home, authority: null, clock: _clock) { Vaults = _vaults };
        ShowIn(shell, "acme", ItemPlace.All);
        var bar = shell.SearchBar;

        bar.ScopeChoices.Single(choice => choice.Scope == SearchScope.AllVaults).Command.Execute(SearchScope.AllVaults);
        bar.Run("example");
        Assert.Equal(["acme", "test"], Assert.IsType<EntriesViewModel>(shell.Content).Rows.Select(row => row.VaultName).Order(StringComparer.Ordinal));

        bar.Clear();
        Assert.Equal(["example"], Assert.IsType<EntriesViewModel>(shell.Content).Rows.Select(row => row.Title + row.VaultName));
        Assert.Equal("acme", shell.VaultHeading.Title);
    }

    [Fact]
    public void All_vaults_is_offered_only_while_several_vaults_are_unlocked_and_falls_back_to_This_vault_when_the_others_lock()
    {
        UnlockBoth();
        using var shell = new ShellViewModel(_personal.Session, _fixture.Home, authority: null, clock: _clock) { Vaults = _vaults };
        ShowIn(shell, "test", ItemPlace.All);
        var bar = shell.SearchBar;

        Assert.Equal([SearchScope.ThisVault, SearchScope.AllVaults], bar.ScopeChoices.Select(choice => choice.Scope));
        bar.ScopeChoices.Single(choice => choice.Scope == SearchScope.AllVaults).Command.Execute(SearchScope.AllVaults);
        Assert.Equal(SearchScope.AllVaults, bar.Scope);

        // A lock of acme alone reaches the shell at the next status tick.
        _vaults.LockAlone(_acme);
        _clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(SearchScope.ThisVault, bar.Scope);
        Assert.Equal([SearchScope.ThisVault], bar.ScopeChoices.Select(choice => choice.Scope));
        Assert.False(bar.HasScopeChoice);
    }

    /// <summary>Favorites and Shared with me list every open vault, so a search from them starts over all of them, says so and counts them; This vault keeps to the one in view.</summary>
    [Theory]
    [InlineData(nameof(ItemPlace.Favorites))]
    [InlineData(nameof(ItemPlace.Shared))]
    public void A_search_from_a_place_of_every_open_vault_covers_what_its_scope_says(string place)
    {
        using var shell = SearchingFrom(place);
        var bar = shell.SearchBar;

        Assert.Equal((SearchScope.AllVaults, "All vaults"), (bar.Scope, bar.ScopeLabel));
        Assert.Equal([SearchScope.ThisVault, SearchScope.AllVaults], bar.ScopeChoices.Select(choice => choice.Scope));
        Assert.Equal(["2 items", "2 open"], bar.ScopeChoices.Select(choice => choice.Detail));
        Assert.Equal("Search 5 items", shell.SearchPlaceholder);

        bar.Run("tag:counted");
        Assert.Equal(5, Found(shell).Count);
        bar.Run("only-acme");
        Assert.Equal(["only-acme"], Found(shell));

        Choose(bar, SearchScope.ThisVault);
        Assert.Empty(Found(shell));
        Assert.True(Assert.IsType<EntriesViewModel>(shell.Content).ListEmptyOffersAllVaults);
        Assert.Equal("Search 2 items", shell.SearchPlaceholder);
        bar.Run("tag:counted");
        Assert.Equal(2, Found(shell).Count);
        Assert.Null(shell.SaveSearchProblem);

        Choose(bar, SearchScope.AllVaults);
        Assert.Equal(5, Found(shell).Count);
        Assert.NotNull(shell.SaveSearchProblem);
    }

    /// <summary>A place's scope is its own: neither the one it starts with nor one chosen there goes along to another place.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Leaving_a_place_of_every_open_vault_leaves_its_scope(bool searching)
    {
        using var shell = SearchingFrom(nameof(ItemPlace.Favorites));
        var bar = shell.SearchBar;

        if (searching)
        {
            bar.Run("tag:counted");
        }

        Choose(bar, SearchScope.ThisVault);
        shell.SelectedSidebarRow = shell.Place(ItemPlace.Shared);
        Assert.Equal(SearchScope.AllVaults, bar.Scope);
        Assert.Equal(searching ? 5 : 2, Found(shell).Count);

        shell.SelectedSidebarRow = shell.SidebarRows.OfType<FolderRow>().Single();
        Assert.Equal(SearchScope.ThisVault, bar.Scope);
        Assert.Equal(["received"], Found(shell));

        shell.SelectedSidebarRow = shell.Place(ItemPlace.Favorites);
        Assert.Equal(SearchScope.AllVaults, bar.Scope);
        shell.SelectedSidebarRow = shell.Place(ItemPlace.Trash);
        Assert.Equal(SearchScope.ThisVault, bar.Scope);
        shell.SelectedSidebarRow = shell.Place(ItemPlace.Favorites);
        shell.SelectedSidebarRow = shell.Place(ItemPlace.All);
        Assert.Equal(SearchScope.ThisVault, bar.Scope);
    }

    /// <summary>From Favorites a locked vault in view has nothing to search, so only All vaults is left, over those still open.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_locked_vault_in_view_is_not_offered_as_the_scope(bool chosen)
    {
        using var shell = SearchingFrom(nameof(ItemPlace.Favorites));
        var bar = shell.SearchBar;

        if (chosen)
        {
            Choose(bar, SearchScope.ThisVault);
        }

        bar.Run("tag:counted");
        _vaults.LockAlone(_personal);
        _clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(SearchScope.AllVaults, bar.Scope);
        Assert.Equal([(SearchScope.AllVaults, "1 open")], bar.ScopeChoices.Select(choice => (choice.Scope, choice.Detail)));
        Assert.Equal("Search 3 items", shell.SearchPlaceholder);
        bar.Run("tag:counted");
        Assert.Equal(3, Found(shell).Count);
    }

    /// <summary>With one vault open Favorites searches This vault, as every place does, and All vaults again once another opens.</summary>
    [Fact]
    public void Favorites_with_one_vault_open_searches_This_vault()
    {
        using var shell = SearchingFrom(nameof(ItemPlace.Favorites));
        var bar = shell.SearchBar;
        _vaults.LockAlone(_acme);
        _clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(SearchScope.ThisVault, bar.Scope);
        Assert.False(bar.HasScopeChoice);
        Assert.Equal("Search 2 items", shell.SearchPlaceholder);
        bar.Run("tag:counted");
        Assert.Equal(2, Found(shell).Count);

        Unlock(_acme.Session, AcmePath);
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(SearchScope.AllVaults, bar.Scope);
        Assert.Equal(5, Found(shell).Count);
    }

    // Two open vaults, "test" in view with two items and acme with three, one a match only there; each has a favorite and one received from a share, and every item is tagged.
    private ShellViewModel SearchingFrom(string place)
    {
        UnlockBoth();
        Add(_personal, "received", "Kept");
        Add(_acme, "received", string.Empty);
        Add(_acme, "only-acme", string.Empty);

        foreach (var open in new[] { _personal, _acme })
        {
            Assert.Equal(WriteOutcome.Saved, open.Session.Write(vault => vault.AddTag(_example, Favorites.Tag) & vault.ReadEntries().All(entry => vault.AddTag(EntryName.Of(entry), "counted")), added => added).Outcome);
        }

        var shell = new ShellViewModel(_personal.Session, _fixture.Home, authority: null, clock: _clock) { Vaults = _vaults };
        ShowIn(shell, "test", ItemPlace.All);
        shell.SelectedSidebarRow = shell.Place(Enum.Parse<ItemPlace>(place));
        return shell;

        static void Add(OpenVault open, string title, string folder) =>
            Assert.Equal(WriteOutcome.Saved, open.Session.Write(vault => Tagged(vault, new VaultEntry { GroupPath = folder, Title = title, Password = "test-share-8Kp3" }), added => added).Outcome);

        static bool Tagged(Vault vault, VaultEntry entry)
        {
            vault.AddEntry(entry);
            return entry.Title != "received" || vault.AddTag(new EntryName(entry.GroupPath, entry.Title), ShareReceipt.SharedTag);
        }
    }

    private static void Choose(SearchBarViewModel bar, SearchScope scope) => bar.ScopeChoices.Single(choice => choice.Scope == scope).Command.Execute(scope);

    private static IReadOnlyList<string> Found(ShellViewModel shell) => [.. Assert.IsType<EntriesViewModel>(shell.Content).Rows.Select(row => row.Title)];

    /// <summary>One vault is in view at a time; a search of All vaults lists every unlocked vault's items, each naming its vault, and acts on each item's own vault.</summary>
    [Fact]
    public void A_search_of_All_vaults_lists_every_unlocked_vault_and_acts_on_each_items_own_vault()
    {
        UnlockBoth();
        Assert.True(_acme.Session.Write(vault => { vault.AddEntry(new VaultEntry { Title = "github", Username = "maya@acme.dev", Password = "acme-gh-9Qe2" }); return true; }, added => added).Outcome == WriteOutcome.Saved);
        using var shell = new ShellViewModel(_personal.Session, _fixture.Home, authority: null, clock: _clock) { Vaults = _vaults };

        ShowIn(shell, "test", ItemPlace.All);
        Assert.Equal(["example"], Assert.IsType<EntriesViewModel>(shell.Content).Rows.Select(row => row.Title));
        shell.SearchBar.ScopeChoices.Single(choice => choice.Scope == SearchScope.AllVaults).Command.Execute(SearchScope.AllVaults);
        shell.SearchBar.Run("example");

        var items = Assert.IsType<EntriesViewModel>(shell.Content);
        Assert.Equal(["example · acme", "example · test"], items.Rows.Select(row => $"{row.Title} · {row.VaultName}").Order(StringComparer.Ordinal));

        items.Selected = items.Rows.Single(row => row is { Title: "example", VaultName: "acme" });
        Assert.Equal("acme", items.ItemVaultTitle);
        Assert.NotNull(items.Detail);

        // The item's header and Location name its vault while several vaults' items are listed (A05, A13).
        Assert.Equal($"{items.Detail!.KindLabel} · acme", items.Detail.Subtitle);
        Assert.Equal("acme › No folder", items.Detail.LocationLine);

        items.DeleteCommand.Press();

        if (items.IsConfirmingDelete)
        {
            items.ConfirmDeleteCommand.Press();
        }

        Assert.Null(_acme.Session.Unlocked!.Find(new EntryName(string.Empty, "example")));
        Assert.NotNull(_personal.Session.Unlocked!.Find(new EntryName(string.Empty, "example")));
        Assert.Equal(["example · test"], Assert.IsType<EntriesViewModel>(shell.Content).Rows.Select(row => $"{row.Title} · {row.VaultName}"));
    }

    [Fact]
    public async Task Lock_locks_every_vault_and_a_vaults_own_lock_keeps_the_other_open()
    {
        UnlockBoth();
        using var shell = new ShellViewModel(_personal.Session, _fixture.Home, authority: null, clock: _clock) { Vaults = _vaults };
        ShowIn(shell, "test", ItemPlace.All);

        await shell.LockAloneAsync(shell.Account.Vaults.Single(vault => vault.Title == "acme"));
        _clock.Advance(TimeSpan.FromSeconds(1));

        Assert.True(_personal.Session.IsUnlocked);
        Assert.Equal(["test"], Assert.IsType<EntriesViewModel>(shell.Content).Rows.Select(row => row.VaultName.Length == 0 ? "test" : row.VaultName).Distinct());
        Assert.True(shell.VaultMenuRows.Single(row => row.Title == "acme").IsLocked);

        Unlock(_acme.Session, AcmePath);
        await shell.LockCommand.ExecuteAsync(null);

        Assert.False(_personal.Session.IsUnlocked);
        Assert.False(_acme.Session.IsUnlocked);
    }

    /// <summary>Security's kinds keep one order whichever vault holds them: a kind only the second vault has takes its own place, not the end.</summary>
    [Fact]
    public async Task Security_lists_every_vaults_findings_in_one_order_of_kinds()
    {
        using (var personal = ClaimedVault.Open(_fixture.Path_, TempVault.Password))
        {
            personal.AddEntry(new VaultEntry { Title = "Mail", Password = "hunter2" });
            personal.Save();
        }

        using (var acme = ClaimedVault.Open(AcmePath, TempVault.Password))
        {
            acme.AddEntry(new VaultEntry { Title = "GitLab", Password = "Zq8#vT2!pL9@xR4$mN7&wB5^" });
            acme.AddEntry(new VaultEntry { Title = "Jira", Password = "Zq8#vT2!pL9@xR4$mN7&wB5^" });
            acme.Save();
        }

        UnlockBoth();
        using var shell = new ShellViewModel(_personal.Session, _fixture.Home, _personal.Authority, clock: _clock) { Vaults = _vaults };
        shell.Current = Navigation.Destinations.Of(Navigation.DestinationKind.Recommendations);
        var security = Assert.IsType<RecommendationsViewModel>(shell.Content);
        await Task.WhenAll([security.Checking, .. security.AlsoShown.Select(other => other.Checking)]).WaitAsync(_connect, Token);

        Assert.Equal(["Reused", "Weak"], security.Sections.Where(section => section.IsHeading).Select(section => section.Title).Take(2));
        Assert.Same(_acme.Session, security.Sections[1].Finding!.Owner.Session);
    }

    [Fact]
    public void Settings_Agents_and_Security_act_on_the_vault_their_picker_chose()
    {
        UnlockBoth();
        using var shell = new ShellViewModel(_personal.Session, _fixture.Home, _personal.Authority, clock: _clock) { Vaults = _vaults };

        shell.Current = Navigation.Destinations.Of(Navigation.DestinationKind.Settings);
        var settings = Assert.IsType<SettingsViewModel>(shell.Content);
        Assert.Equal(["test", "acme"], settings.VaultChoices.Select(choice => choice.Title));
        Assert.Equal("test", settings.ShownVault?.Title);
        settings.ShownVault = settings.VaultChoices.Single(choice => choice.Title == "acme");
        var acmeSettings = Assert.IsType<SettingsViewModel>(shell.Content);
        Assert.Equal("acme", acmeSettings.ShownVault?.Title);
        Assert.True(acmeSettings.ShowsThisVault);
        Assert.EndsWith("acme.kdbx", acmeSettings.VaultLocation, StringComparison.Ordinal);

        shell.Current = Navigation.Destinations.Of(Navigation.DestinationKind.AgentActivity);
        var agents = Assert.IsType<AgentActivityViewModel>(shell.Content);
        Assert.Equal("test", agents.ShownVault?.Title);
        Assert.Equal([("test", true), ("acme", false)], agents.VaultMenu.Select(choice => (choice.Label, choice.IsChosen)));
        agents.VaultMenu.Single(choice => choice.Label == "acme").Command.Execute(null);
        Assert.Equal("acme", Assert.IsType<AgentActivityViewModel>(shell.Content).VaultMenu.Single(choice => choice.IsChosen).Label);

        shell.Current = Navigation.Destinations.Of(Navigation.DestinationKind.Recommendations);
        var security = Assert.IsType<RecommendationsViewModel>(shell.Content);
        Assert.Equal(["All vaults", "test", "acme"], security.VaultChoices.Select(choice => choice.Title));
        Assert.Equal([("All vaults", true), ("test", false), ("acme", false)], security.VaultMenu.Select(choice => (choice.Label, choice.IsChosen)));
        Assert.Equal("test", security.VaultHeading);
        Assert.Equal(["acme"], security.AlsoShown.Select(check => check.VaultHeading));
        Assert.Same(_acme.Session, security.AlsoShown[0].Session);

        security.VaultMenu.Single(choice => choice.Label == "acme").Command.Execute(null);
        var acmeOnly = Assert.IsType<RecommendationsViewModel>(shell.Content);
        Assert.Same(_acme.Session, acmeOnly.Session);
        Assert.Empty(acmeOnly.AlsoShown);
        Assert.Equal(string.Empty, acmeOnly.VaultHeading);
    }

    /// <summary>A copy of a vault holds its items' UUIDs, so an item's Share reads the vault it is listed under, and Share links act on Settings' vault.</summary>
    [Fact]
    public async Task Share_reads_the_items_own_vault_and_share_links_follow_the_vault_Settings_chose()
    {
        var example = new EntryName(string.Empty, "example");
        string uuid;
        using (var personal = ClaimedVault.Open(_fixture.Path_, TempVault.Password))
        {
            uuid = personal.Find(example)!.Uuid!;
        }

        ForeignEdit.InFile(AcmePath, TempVault.Password, database => database.RootGroup.GetEntries(true)
            .Single(entry => entry.Strings.ReadSafe(KeePassLib.PwDefs.TitleField) == "example")
            .SetUuid(new KeePassLib.PwUuid(Convert.FromHexString(uuid)), bAlsoChangeHistoryUuids: true));
        UnlockBoth();
        using var server = new FakeShareServer { Now = _clock.GetUtcNow() };
        TestAccount.SignIn(_fixture.Home);
        var clipboard = new FakeClipboard();
        using var shell = new ShellViewModel(_personal.Session, _fixture.Home, authority: null, clipboard: clipboard, clock: _clock) { Vaults = _vaults, ShareTransport = server };

        ShowIn(shell, "acme", ItemPlace.All);
        var items = Assert.IsType<EntriesViewModel>(shell.Content);
        items.Selected = items.Rows.Single(row => row.Title == "example");
        Assert.Equal(uuid, items.Detail!.Name.Uuid, ignoreCase: true);
        shell.ShareCommand.Press(items.Detail!.Name);
        await shell.Share!.CreateCommand.PressAsync();

        Assert.True(shell.Share.IsMade, shell.Share.Error);
        shell.Share.CancelCommand.Execute(null);
        Assert.False(shell.HasShare);
        Assert.True(ShareLink.TryParse(clipboard.Content!, out var id, out var key));
        Assert.True(ShareCrypto.TryOpen(server.Shares[id].Envelope, key, [], out var payload, out var error), error);
        Assert.Equal("acme-secret-5Rt8Lw2", Assert.Single(payload.Fields).Value);
        Assert.Single(new ShareStore(_acme.Session.Unlocked!).List());
        Assert.Empty(new ShareStore(_personal.Session.Unlocked!).List());

        shell.OpenSection(SecuritySectionChoice.SharedLinks);
        var acmeLinks = Assert.IsType<SharingViewModel>(shell.Content);
        await acmeLinks.RefreshCommand.PressAsync();
        Assert.Single(acmeLinks.Rows);

        shell.Current = Navigation.Destinations.Of(Navigation.DestinationKind.Settings);
        var settings = Assert.IsType<SettingsViewModel>(shell.Content);
        Assert.Equal("acme", settings.ShownVault?.Title);
        settings.ShownVault = settings.VaultChoices.Single(choice => choice.Title == "test");
        shell.OpenSection(SecuritySectionChoice.SharedLinks);
        var personalLinks = Assert.IsType<SharingViewModel>(shell.Content);
        await personalLinks.RefreshCommand.PressAsync();
        Assert.Empty(personalLinks.Rows);

        // The share dialog and Share links go with their vault's lock, though the window's own vault stays open.
        ShowIn(shell, "acme", ItemPlace.All);
        items = Assert.IsType<EntriesViewModel>(shell.Content);
        items.Selected = items.Rows.Single(row => row.Title == "example");
        shell.ShareCommand.Press(items.Detail!.Name);
        var share = shell.Share!;
        share.PassphraseChoice = SharePassphraseChoice.Generated;
        Assert.True(share.Passphrase.HasValue);

        _vaults.LockAlone(_acme);
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.False(shell.HasShare);
        Assert.True(share.Passphrase.IsZeroed, "the passphrase outlived its vault's lock");

        Unlock(_acme.Session, AcmePath);
        _clock.Advance(TimeSpan.FromSeconds(1));
        shell.Current = Navigation.Destinations.Of(Navigation.DestinationKind.Settings);
        settings = Assert.IsType<SettingsViewModel>(shell.Content);
        settings.ShownVault = settings.VaultChoices.Single(choice => choice.Title == "acme");
        shell.OpenSection(SecuritySectionChoice.SharedLinks);
        acmeLinks = Assert.IsType<SharingViewModel>(shell.Content);
        await acmeLinks.RefreshCommand.PressAsync();
        Assert.Single(acmeLinks.Rows);

        _vaults.LockAlone(_acme);
        _clock.Advance(TimeSpan.FromSeconds(1));
        var linksAfterLock = Assert.IsType<SharingViewModel>(shell.Content);
        Assert.NotSame(acmeLinks, linksAfterLock);
        await linksAfterLock.RefreshCommand.PressAsync();
        Assert.Empty(linksAfterLock.Rows);
    }

    [Fact]
    public async Task One_pairing_made_through_one_vault_serves_the_other_after_that_one_locks()
    {
        UnlockBoth();
        var key = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));

        string? personalHash;

        await using (var personal = await BrowserAsync(_personal, _fixture.Path_))
        {
            personalHash = personal.DatabaseHash;
            var paired = await personal.Link.PairAsync(new BrowserPairRequest(key) { Vault = _fixture.Path_, Session = personal.Session }, Token);
            Assert.Equal("laptop", paired?.Pairing);
        }

        _vaults.LockAlone(_personal);
        await using var acme = await BrowserAsync(_acme, AcmePath);
        var check = await acme.Link.CheckAsync(new BrowserCheckRequest("laptop", key) { Vault = AcmePath, Session = acme.Session }, Token);

        Assert.Equal(BrowserOutcome.Done, check?.Outcome);
        Assert.Equal(personalHash, acme.DatabaseHash);
    }

    private static async Task<Browsing> BrowserAsync(OpenVault vault, string path)
    {
        var endpoint = Assert.IsType<AuthorityStatus.Serving>(vault.Authority.Status).Endpoint;
        var link = await BrowserLink.TryConnectAsync(endpoint, _connect, Token);
        Assert.NotNull(link);
        var attached = await link.AttachAsync(new AttachRequest(path) { Browser = Core.Browser.BrowserIdentity.ChromeWebStore.Caller }, Token);
        Assert.True(attached?.Attached, attached?.Reason);
        return new Browsing(link, attached!.Session!, attached.DatabaseHash);
    }

    private sealed record Browsing(BrowserLink Link, string Session, string? DatabaseHash) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Link.DisposeAsync();
    }

    private void UnlockBoth()
    {
        Unlock(_personal.Session, _fixture.Path_);
        Unlock(_acme.Session, AcmePath);
    }

    private static string AllCountOf(ShellViewModel shell, string vault) =>
        shell.Account.Vaults.Single(section => section.Title == vault).CountOf(ItemPlace.All).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A vault chosen from the vault menu, then one of its places.</summary>
    private static void ShowIn(ShellViewModel shell, string vault, ItemPlace place)
    {
        if (shell.VaultHeading.Title != vault)
        {
            shell.ShowVaultFromMenuCommand.Execute(shell.VaultMenuRows.Single(row => row.Title == vault));
        }

        shell.SelectedSidebarRow = shell.Place(place);
    }

    private static void Unlock(AppVaultSession session, string path)
    {
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(path, master.Value));
    }

    private static async Task<Attached> AttachAsync(OpenVault vault, string path)
    {
        var endpoint = Assert.IsType<AuthorityStatus.Serving>(vault.Authority.Status).Endpoint;
        var client = await ApproverClient.TryConnectAsync(endpoint, _connect, Token);
        Assert.NotNull(client);
        var attached = await client.AttachAsync(new AttachRequest(path) { Client = new AttachClient("Claude Code", "2.1.0", TempVault.Agent) }, Token);
        Assert.True(attached?.Attached, attached?.Reason);
        return new Attached(client, attached!.Session!);
    }

    private static CredentialRequest Request(string vault, string session) => new()
    {
        Entry = "example",
        Field = "password",
        Reason = "deploy",
        Exposure = ["**"],
        ClientLabel = TempVault.Agent,
        Vault = vault,
        Session = session,
    };

    private sealed record Attached(ApproverClient Client, string Session) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Client.DisposeAsync();
    }

    /// <summary>A person who sees a prompt and answers it when the test says.</summary>
    private sealed class HeldPrompt : IApprovalChannel
    {
        private readonly TaskCompletionSource _shown = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<ApprovalAnswer> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal Task Shown => _shown.Task;

        internal void Answer(ApprovalAnswer answer) => _answer.TrySetResult(answer);

        public ValueTask<ApprovalAnswer> AskAsync(ApprovalPrompt prompt, CancellationToken cancellationToken) => HeldAsync(cancellationToken);

        public ValueTask<ApprovalAnswer> AskAsync(ShellLoadPrompt prompt, CancellationToken cancellationToken) => HeldAsync(cancellationToken);

        private async ValueTask<ApprovalAnswer> HeldAsync(CancellationToken cancellationToken)
        {
            _shown.TrySetResult();
            return await _answer.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        public ValueTask<PairingAnswer> AskAsync(PairingPrompt prompt, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new PairingAnswer(ApprovalAnswer.ApprovedOnce, "laptop"));
    }
}
