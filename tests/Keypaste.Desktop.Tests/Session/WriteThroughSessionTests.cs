using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Browser;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// The desktop's one write path: an edit, its save, and each way that fails as an outcome a screen answers.
/// </summary>
[Trait("Level", "Integration")]
public sealed class WriteThroughSessionTests
{
    [Fact]
    public void An_edit_that_changes_the_vault_is_saved()
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
        Unlock(session, fixture);

        var write = session.Write(vault => Add(vault, "MINE"), added => added);

        Assert.Equal(WriteOutcome.Saved, write.Outcome);
        Assert.True(write.Value);
        Assert.Null(write.Problem("add this again"));
        Assert.Contains("MINE", TitlesOnDisk(fixture));
    }

    /// <summary>A saved search that the merge of another program's save had to leave out is not told saved, and what else is changed still is.</summary>
    [Fact]
    public void A_saved_search_a_merge_could_not_keep_is_not_told_saved()
    {
        const string another = """{"version":3,"searches":{"work":"tag:work"}}""";
        using var fixture = new TempVault();
#pragma warning disable CA2000 // The authority owns the session, as it does at launch.
        using var authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home), null, () => new NobodyToAsk());
#pragma warning restore CA2000
        var session = authority.Session;
        Unlock(session, fixture);

        void AnotherShape() => ForeignEdit.InFile(fixture.Path_, TempVault.Password, database => database.RootGroup.CustomData.Set(SmartGroups.CustomDataKey, another));

        AnotherShape();
        var search = session.Write(
            vault =>
            {
                vault.WriteSmartGroups([SmartGroups.New("mine", [new(SmartRule.TagIs, "mine")])]);
                return true;
            },
            changed => changed);

        Assert.Equal(WriteOutcome.Failed, search.Outcome);
        Assert.Equal("This keypaste can't read this vault's saved searches. Update keypaste to change them.", search.Problem("try again"));
        Assert.Equal(another, ForeignEdit.Read(fixture.Path_, TempVault.Password, database => database.RootGroup.CustomData.Get(SmartGroups.CustomDataKey)));

        AnotherShape();
        Assert.Equal(WriteOutcome.Saved, session.Write(vault => Add(vault, "MINE"), added => added).Outcome);
        Assert.Contains("MINE", TitlesOnDisk(fixture));
    }

    /// <summary>A save can derive the vault's key for a second or more at a strong setting, so the window's writes leave its thread free and say they are saving (D.6).</summary>
    [Fact]
    public async Task A_write_from_the_window_runs_off_its_thread_and_is_saving_until_it_returns()
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
        Unlock(session, fixture);
        var caller = Environment.CurrentManagedThreadId;
        using var editing = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var changes = 0;
        session.WritingChanged += (_, _) => changes++;
        int? editedOn = null;

        var write = session.WriteAsync(
            vault =>
            {
                editedOn = Environment.CurrentManagedThreadId;
                editing.Set();
                release.Wait(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
                return Add(vault, "MINE");
            },
            added => added);

        Assert.True(editing.Wait(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken), "the edit never ran");
        Assert.False(write.IsCompleted, "the write returned before its edit finished");
        Assert.True(session.IsWriting);
        release.Set();
        var written = await write;

        Assert.Equal(WriteOutcome.Saved, written.Outcome);
        Assert.NotEqual(caller, editedOn);
        Assert.False(session.IsWriting);
        Assert.Equal(2, changes);
        Assert.Contains("MINE", TitlesOnDisk(fixture));
    }

    /// <summary>Writes the window starts run one at a time in the order they were started, so a later change never lands first (D.6).</summary>
    [Fact]
    public async Task Writes_from_the_window_run_in_the_order_they_were_started()
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
        Unlock(session, fixture);
        using var release = new ManualResetEventSlim();
        System.Collections.Concurrent.ConcurrentQueue<string> ran = new();

        var first = session.WriteAsync(
            vault =>
            {
                release.Wait(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
                ran.Enqueue("first");
                return Add(vault, "FIRST");
            },
            added => added);
        var second = session.WriteAsync(vault => { ran.Enqueue("second"); return Add(vault, "SECOND"); }, added => added);
        var third = session.WriteAsync(vault => { ran.Enqueue("third"); return Add(vault, "THIRD"); }, added => added);
        release.Set();
        await Task.WhenAll(first, second, third);

        Assert.Equal(["first", "second", "third"], ran);
        Assert.All(new[] { first, second, third }, write => Assert.Equal(WriteOutcome.Saved, write.Result.Outcome));
    }

    /// <summary>A lock during a write from the window closes the vault at once and lets that write reach the file; one still waiting for it writes nothing, and the window is told so.</summary>
    [Fact]
    public async Task A_lock_during_a_write_from_the_window_finishes_it_and_refuses_the_one_waiting()
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
        Unlock(session, fixture);
        using var editing = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();

        var write = session.WriteAsync(
            vault =>
            {
                editing.Set();
                release.Wait(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
                return Add(vault, "MINE");
            },
            added => added);
        Assert.True(editing.Wait(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken), "the edit never ran");
        var waiting = session.WriteAsync(vault => Add(vault, "WAITING"), added => added);
        session.Lock(VaultLockReason.Manual);
        Assert.False(session.IsUnlocked);
        release.Set();
        var refused = await waiting;

        Assert.Equal(WriteOutcome.Saved, (await write).Outcome);
        Assert.Equal(WriteOutcome.Locked, refused.Outcome);
        Assert.Equal("The vault is locked. Unlock it, then try again.", refused.Problem("try again"));
        var onDisk = TitlesOnDisk(fixture);
        Assert.Contains("MINE", onDisk);
        Assert.DoesNotContain("WAITING", onDisk);
        Assert.False(session.IsWriting);
    }

    /// <summary>Quitting and the locks nobody asked for wait for a write the window was saving, within the bound quitting gives the uses' save, so the change reaches the file (D.6).</summary>
    [Theory]
    [InlineData(nameof(VaultLockReason.Shutdown))]
    [InlineData(nameof(VaultLockReason.Idle))]
    [InlineData(nameof(VaultLockReason.Slept))]
    [InlineData(nameof(VaultLockReason.ScreenLocked))]
    public async Task Quitting_or_an_auto_lock_waits_for_a_write_from_the_window_to_reach_the_file(string why)
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
        Unlock(session, fixture);
        using var editing = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();

        var write = session.WriteAsync(
            vault =>
            {
                editing.Set();
                release.Wait(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
                return Add(vault, "MINE");
            },
            added => added);
        Assert.True(editing.Wait(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken), "the edit never ran");
        var reason = Enum.Parse<VaultLockReason>(why);
        var quitting = Task.Run(() => session.Lock(reason), TestContext.Current.CancellationToken);
        release.Set();
        await quitting;

        Assert.Equal(WriteOutcome.Saved, (await write).Outcome);
        Assert.Contains("MINE", TitlesOnDisk(fixture));
    }

    [Fact]
    public void An_edit_that_changes_nothing_writes_nothing()
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
        Unlock(session, fixture);
        var before = File.ReadAllBytes(fixture.Path_);

        var write = session.Write(vault => vault.Find("absent") is not null, found => found);

        Assert.Equal(WriteOutcome.NothingToSave, write.Outcome);
        Assert.False(write.Value);
        Assert.Null(write.Problem("try again"));
        Assert.Equal(before, File.ReadAllBytes(fixture.Path_));
    }

    [Fact]
    public void A_locked_session_runs_no_edit()
    {
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        var ran = false;

        var write = session.Write(
            _ =>
            {
                ran = true;
                return true;
            },
            _ => true);

        Assert.Equal(WriteOutcome.Locked, write.Outcome);
        Assert.False(ran);
        Assert.Equal("The vault is locked. Unlock it, then try again.", write.Problem("try again"));
    }

    /// <summary>The case every screen caught for itself: the file keeps the other save, and the edit stays open and unwritten.</summary>
    [Fact]
    public void Another_programs_save_is_one_outcome_and_overwrites_nothing()
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
        Unlock(session, fixture);
        SaveElsewhere(fixture, "ELSEWHERE");

        var write = session.Write(vault => Add(vault, "MINE"), added => added);

        Assert.Equal(WriteOutcome.ChangedOnDisk, write.Outcome);
        Assert.True(write.Value);
        Assert.Equal(
            "Something else changed this vault since you opened it. Reload to see it, then delete this again.",
            write.Problem("delete this again"));

        var onDisk = TitlesOnDisk(fixture);
        Assert.Contains("ELSEWHERE", onDisk);
        Assert.DoesNotContain("MINE", onDisk);

        var state = session.Unlocked!.SaveState();
        Assert.Equal(VaultSaveStatus.ChangedOnDisk, state.Status);
        Assert.False(state.Unwritten);
        Assert.Null(session.Unlocked.Find("MINE"));
    }

    [Fact]
    public void After_a_reload_the_same_edit_is_saved_beside_the_other_programs()
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
        Unlock(session, fixture);
        SaveElsewhere(fixture, "ELSEWHERE");
        Assert.Equal(WriteOutcome.ChangedOnDisk, session.Write(vault => Add(vault, "MINE"), added => added).Outcome);

        Assert.Equal(ReloadOutcome.Reloaded, session.Reload().Outcome);
        var write = session.Write(vault => Add(vault, "MINE"), added => added);

        Assert.Equal(WriteOutcome.Saved, write.Outcome);
        var onDisk = TitlesOnDisk(fixture);
        Assert.Contains("ELSEWHERE", onDisk);
        Assert.Contains("MINE", onDisk);
    }

    /// <summary>A field another program added gets its type saved with the reload, so nothing is left unsaved and no request is refused for it.</summary>
    [Fact]
    public void A_reload_saves_the_type_it_gives_a_field_another_program_added()
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
        Unlock(session, fixture);
        Assert.Equal(WriteOutcome.Saved, session.Write(vault => Add(vault, "MINE"), added => added).Outcome);
        ForeignEdit.InFile(fixture.Path_, TempVault.Password, database =>
            database.RootGroup.GetEntries(true).First().Strings.Set("API key", new KeePassLib.Security.ProtectedString(true, "added elsewhere")));

        Assert.Equal(ReloadOutcome.Reloaded, session.Reload().Outcome);

        Assert.Equal(VaultSaveStatus.Saved, session.Unlocked!.SaveState().Status);
        Assert.Empty(session.Unsaved);
    }

    /// <summary>As the settings screen's export meets it: the edit itself finds the change, so nothing of it is in the vault.</summary>
    [Fact]
    public void A_change_on_disk_the_edit_finds_leaves_nothing_unwritten()
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
        Unlock(session, fixture);
        SaveElsewhere(fixture, "ELSEWHERE");
        var destination = Path.Combine(fixture.Home, "copy.kdbx");

        var write = session.Write(
            vault =>
            {
                vault.ExportTo(destination);
                return true;
            },
            _ => false);

        Assert.Equal(WriteOutcome.ChangedOnDisk, write.Outcome);
        Assert.False(File.Exists(destination));
    }

    [Fact]
    public void An_edit_the_core_refuses_fails_with_its_reason_and_nothing_unwritten()
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
        Unlock(session, fixture);
        var before = File.ReadAllBytes(fixture.Path_);

        var write = session.Write(
            vault =>
            {
                vault.ExportTo(vault.Path);
                return true;
            },
            _ => false);

        Assert.Equal(WriteOutcome.Failed, write.Outcome);
        Assert.False(write.Value);
        Assert.StartsWith("That is the vault itself.", write.Reason, StringComparison.Ordinal);
        Assert.Equal(write.Reason, write.Problem("try again"));
        Assert.Equal(before, File.ReadAllBytes(fixture.Path_));
    }

    [Fact]
    public void A_save_the_core_refuses_fails_with_its_reason_and_takes_the_edit_back()
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
        Unlock(session, fixture);

        // The first save after an unlock keeps a copy first; a file where the backup directory must go fails it.
        File.WriteAllText(VaultBackups.DirectoryFor(fixture.Path_), "not a directory");
        var before = File.ReadAllBytes(fixture.Path_);

        var write = session.Write(vault => Add(vault, "MINE"), added => added);

        Assert.Equal(WriteOutcome.Failed, write.Outcome);
        Assert.True(write.Value);
        Assert.False(string.IsNullOrEmpty(write.Reason));
        Assert.Equal(write.Reason, write.Problem("try again"));
        Assert.Equal(before, File.ReadAllBytes(fixture.Path_));
        Assert.Null(session.Unlocked!.Find("MINE"));
        Assert.False(session.HasUnsaved);
    }

    /// <summary>An edit taken back leaves an earlier unsaved one, by its name too, since that one is still in the open vault and no save has written it.</summary>
    [Fact]
    public async Task An_edit_taken_back_leaves_what_was_unsaved_before_it()
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
        Unlock(session, fixture);
        File.WriteAllText(VaultBackups.DirectoryFor(fixture.Path_), "not a directory");
        session.Unlocked!.AddEntry(new VaultEntry { Title = "EARLIER" });

        var write = await session.WriteAsync(vault => Add(vault, "MINE"), added => added);

        Assert.Equal(WriteOutcome.Failed, write.Outcome);
        Assert.Null(session.Unlocked!.Find("MINE"));
        Assert.NotNull(session.Unlocked.Find("EARLIER"));
        Assert.Equal(["EARLIER"], session.Unsaved.Select(name => name.Title));
    }

    /// <summary>An edit that changed something and then has nothing to save leaves none of it for the next save to write.</summary>
    [Fact]
    public void An_edit_that_changes_something_then_says_nothing_is_to_save_is_taken_back()
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
        Unlock(session, fixture);

        var write = session.Write(vault => Add(vault, "MINE"), _ => false);

        Assert.Equal((WriteOutcome.NothingToSave, true), (write.Outcome, write.Value));
        Assert.Null(session.Unlocked!.Find("MINE"));
        Assert.False(session.HasUnsaved);
        Assert.Equal(WriteOutcome.Saved, session.Write(vault => Add(vault, "OTHER"), added => added).Outcome);
        Assert.DoesNotContain("MINE", TitlesOnDisk(fixture));
    }

    /// <summary>
    /// A person's save waiting while an agent's change or a browser's is refused or fails lands as soon as that one lets the vault go,
    /// before the asker hears back: it stays in the open vault and in the file, and the next save goes through.
    /// </summary>
    [Theory]
    [InlineData("an agent's, refused")]
    [InlineData("an agent's, failed")]
    [InlineData("a browser's, failed")]
    public void A_save_that_waited_for_a_change_that_was_not_made_is_kept(string change)
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home);
        var pairings = new OwnerPairings(BrowserPairings.In(Path.Combine(fixture.Home, "browsers")));
        Unlock(session, fixture);

        if (change == "a browser's, failed")
        {
            var key = Convert.ToBase64String(new byte[32]);
            var paired = new PairingVault(session.Unlocked!, edit => SessionHost.Saved(session.Write(edit, changed => changed)));
            Assert.True(pairings.File.TryAdd([paired], "laptop", BrowserIdentity.ChromeWebStore, key, clock.GetUtcNow(), out var problem), problem);

            // The first save after an unlock is the one that keeps a copy first, which is how this test fails it.
            session.Lock(VaultLockReason.Manual);
            Unlock(session, fixture);
        }

        var backups = VaultBackups.DirectoryFor(fixture.Path_);
        var aside = backups + "-aside";
        var lifetime = session.Lifetime!;

        if (change != "an agent's, refused")
        {
            if (Directory.Exists(backups))
            {
                Directory.Move(backups, aside);
            }

            File.WriteAllText(backups, "not a directory");
        }

        AgentSave Write(SessionLifetime asked, Func<Vault, bool> edit)
        {
            var saved = SessionHost.Saved(session.WriteFor(asked, edit, changed => changed));

            if (File.Exists(backups))
            {
                File.Delete(backups);
            }

            Assert.Equal(WriteOutcome.Saved, session.Write(vault => Add(vault, "PERSONS"), added => added).Outcome);
            return saved;
        }

        if (change == "a browser's, failed")
        {
            using var gate = new ApprovalGate(new NobodyToAsk(), clock, ApprovalLimits.Default);
            var browsers = new SessionBrowsers(VaultIdentity.Of(fixture.Home, fixture.Path_), lifetime, gate, session.UnlockedFor, Write, () => null, pairings, clock, narrate: null, notKept: null);
            Assert.False(browsers.Remove("laptop").Removed);
        }
        else
        {
            var made = LoggedWrite.Run(Write, lifetime, vault => Add(vault, "AGENTS"), () => change == "an agent's, failed");
            Assert.False(made.Made);
        }

        Assert.NotNull(session.Unlocked!.Find("PERSONS"));
        Assert.Null(session.Unlocked.Find("AGENTS"));
        Assert.False(session.HasUnsaved);
        Assert.Equal(WriteOutcome.Saved, session.Write(vault => Add(vault, "LATER"), added => added).Outcome);
        var onDisk = TitlesOnDisk(fixture);
        Assert.Contains("PERSONS", onDisk);
        Assert.Contains("LATER", onDisk);
        Assert.DoesNotContain("AGENTS", onDisk);
    }

    /// <summary>An edit core refuses halfway leaves nothing of the half it made.</summary>
    [Fact]
    public void An_edit_refused_halfway_leaves_no_half()
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
        Unlock(session, fixture);

        var write = session.Write(
            vault =>
            {
                vault.AddEntry(new VaultEntry { Title = "MINE" });
                vault.CreateEntry(new VaultEntry { Title = "MINE" }, [], [], null);
                return true;
            },
            added => added);

        Assert.Equal(WriteOutcome.Failed, write.Outcome);
        Assert.Null(session.Unlocked!.Find(new EntryName(string.Empty, "MINE")));
        Assert.False(session.HasUnsaved);
        Assert.Equal(WriteOutcome.Saved, session.Write(vault => Add(vault, "OTHER"), added => added).Outcome);
        Assert.DoesNotContain("MINE", TitlesOnDisk(fixture));
    }

    /// <summary>An edit refused halfway leaves nothing of itself for the next save, a reload or a lock to carry, on an item that was there before it too.</summary>
    [Fact]
    public void An_edit_refused_halfway_is_carried_by_no_save_reload_or_lock()
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
        Unlock(session, fixture);
        var kept = EntryName.Of(session.Unlocked!.ReadEntries()[0]);

        Refuse();
        Assert.Equal(WriteOutcome.Saved, session.Write(vault => Add(vault, "NEXT"), added => added).Outcome);
        AssertNothingLeft();

        Refuse();
        Assert.Equal(ReloadOutcome.Reloaded, session.Reload().Outcome);
        AssertNothingLeft();

        Refuse();
        session.Lock(VaultLockReason.Manual);
        Unlock(session, fixture);
        AssertNothingLeft();

        void Refuse()
        {
            Assert.Equal(WriteOutcome.Failed, session.Write(Halfway, added => added).Outcome);
            AssertNothingLeft();
            Assert.False(session.HasUnsaved);
        }

        bool Halfway(Vault vault)
        {
            Add(vault, "HALF");
            Assert.True(vault.AddTag(kept, "half"));
            throw new VaultException("refused halfway");
        }

        void AssertNothingLeft()
        {
            using var onDisk = ClaimedVault.Open(fixture.Path_, TempVault.Password);

            foreach (var vault in (Vault[])[session.Unlocked!, onDisk])
            {
                Assert.Null(vault.Find("HALF"));
                Assert.DoesNotContain("half", vault.Tags(kept)!);
            }
        }
    }

    /// <summary>An edit whose own save another program's save refused, but which the merge then wrote, is saved and stays.</summary>
    [Fact]
    public async Task An_edit_a_merge_wrote_is_not_taken_back()
    {
        using var fixture = new TempVault();
#pragma warning disable CA2000
        using var authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home), null, () => new NobodyToAsk());
#pragma warning restore CA2000
        var session = authority.Session;
        Unlock(session, fixture);
        SaveElsewhere(fixture, "ELSEWHERE");

        var write = await session.WriteAsync(vault => Add(vault, "MINE"), added => added);

        Assert.Equal(WriteOutcome.Saved, write.Outcome);
        Assert.Null(write.Problem("add this again"));
        Assert.False(session.HasUnsaved);
        Assert.NotNull(session.Unlocked!.Find("MINE"));
        var onDisk = TitlesOnDisk(fixture);
        Assert.Contains("ELSEWHERE", onDisk);
        Assert.Contains("MINE", onDisk);
    }

    [Fact]
    public void A_vault_that_locks_during_the_edit_is_reported_locked()
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
        Unlock(session, fixture);

        var write = session.Write(
            vault =>
            {
                session.Lock(VaultLockReason.Idle);
                return Add(vault, "MINE");
            },
            added => added);

        Assert.Equal(WriteOutcome.Locked, write.Outcome);
        Assert.Equal("The vault is locked. Unlock it, then try again.", write.Problem("add this again"));
        Assert.DoesNotContain("MINE", TitlesOnDisk(fixture));
    }

    /// <summary>
    /// What an agent's settings change or a terminal's edit saves goes through the unlock it was asked under:
    /// once that unlock has ended, the next one's vault is never written, and the edit is not even run.
    /// </summary>
    [Fact]
    public void An_edit_for_an_unlock_that_ended_is_refused_as_locked_and_the_next_unlock_keeps_its_vault()
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
        Unlock(session, fixture);
        var asked = session.Lifetime!;
        session.Lock(VaultLockReason.Manual);
        Unlock(session, fixture);
        var ran = false;

        var write = session.WriteFor(
            asked,
            vault =>
            {
                ran = true;
                return Add(vault, "MINE");
            },
            added => added);

        Assert.Equal(WriteOutcome.Locked, write.Outcome);
        Assert.False(ran);
        Assert.DoesNotContain("MINE", TitlesOnDisk(fixture));
        Assert.Null(session.Unlocked!.Find("MINE"));
        Assert.Equal(WriteOutcome.Saved, session.WriteFor(session.Lifetime!, vault => Add(vault, "MINE"), added => added).Outcome);
    }

    [Fact]
    public void Something_else_disposed_while_the_vault_stays_open_is_not_taken_for_a_lock()
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
        Unlock(session, fixture);

        Assert.Throws<ObjectDisposedException>(
            () => session.Write<bool>(_ => throw new ObjectDisposedException("draft"), _ => true));
        Assert.True(session.IsUnlocked);
    }

    private static bool Add(Vault vault, string title)
    {
        vault.AddEntry(new VaultEntry { Title = title, Password = "x" });
        return true;
    }

    private static void Unlock(AppVaultSession session, TempVault fixture)
    {
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(fixture.Path_, master.Value));
    }

    private static void SaveElsewhere(TempVault fixture, string title)
    {
        using var other = ClaimedVault.Open(fixture.Path_, TempVault.Password);
        other.AddEntry(new VaultEntry { Title = title, Password = "y" });
        other.Save();
    }

    private static List<string> TitlesOnDisk(TempVault fixture)
    {
        using var reopened = ClaimedVault.Open(fixture.Path_, TempVault.Password);
        return [.. reopened.ReadEntries().Select(entry => entry.Title)];
    }
}
