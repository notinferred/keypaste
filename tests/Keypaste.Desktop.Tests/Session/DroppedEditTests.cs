using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Clients;
using Keypaste.Core.Home;
using Keypaste.Core.Install;
using Keypaste.Core.Projects;
using Keypaste.Core.Removal;
using Keypaste.Core.Settings;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Security;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Desktop.Views.Vaults;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

[Trait("Level", "UI")]
public sealed class DroppedEditTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Only_the_original_vault_reports_a_dropped_edit_even_when_the_session_is_reused(bool replaceFile) =>
        HeadlessSession.On(async () =>
        {
            using var fixture = new TempVault();
            using var other = new TempVault();
            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            ClosingTheMainWindowTests.Attach(lifetime);
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = new DesktopPreferences(fixture.Home), QuickUnlockKeys = () => null };
            app.Launch(lifetime);
            var main = lifetime.MainWindow!;
            main.Show();
            await UnlockAsync(main, fixture.Path_);
            var before = Current(main);
            var buffer = Draft(before, before.Anchor);
            var vaults = app.Vaults!;
            await vaults.LockAllAsync(VaultLockReason.Manual);
            await ClosingTheMainWindowTests.Until(() => Root(main) is UnlockView);
            Assert.True(buffer.IsZeroed);

            if (replaceFile)
            {
                File.Copy(other.Path_, fixture.Path_, overwrite: true);
                await UnlockAsync(main, fixture.Path_);
                Assert.DoesNotContain(Current(main).Toasts.Lost, IsNotice);
                return;
            }

            await UnlockAsync(main, other.Path_);
            Assert.Same(before.Anchor, Current(main).Anchor);
            Assert.DoesNotContain(Current(main).Toasts.Lost, IsNotice);
            await vaults.LockAllAsync(VaultLockReason.Manual);
            await ClosingTheMainWindowTests.Until(() => Root(main) is UnlockView);
            await UnlockAsync(main, fixture.Path_);
            AssertOpensOnly(Current(main), Current(main).Anchor);
        });

    /// <summary>A copied value the vault could not keep is named until it was seen, through a lock that came before anyone was in the window, and once.</summary>
    [Fact]
    public Task A_generated_value_that_was_not_kept_is_named_through_a_lock_until_it_was_seen() =>
        HeadlessSession.On(async () =>
        {
            const string said = "The generated passphrase wasn’t kept in the generator history. There is not enough space on the disk.";
            using var fixture = new TempVault();
            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            ClosingTheMainWindowTests.Attach(lifetime);
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = new DesktopPreferences(fixture.Home), QuickUnlockKeys = () => null };
            app.Launch(lifetime);
            var main = lifetime.MainWindow!;
            main.Show();
            await UnlockAsync(main, fixture.Path_);
            var shell = Current(main);
            shell.Toasts.IsInView = false;

            using (var held = LockDuringASaveTests.Held.At(shell.Anchor.Unlocked!, "making", new VaultException("There is not enough space on the disk.")))
            {
                held.Release();
                shell.OpenGeneratorCommand.Execute(null);
                var generator = shell.Generators.Shown!;
                generator.Generator.UseWords = true;
                generator.CopyCommand.Execute(null);
                generator.CancelCommand.Execute(null);
                await ClosingTheMainWindowTests.Until(() => shell.Toasts.Lost.Count > 0);
            }

            Assert.Equal(said, shell.Toasts.Lost[0].Message);
            await app.Vaults!.LockAllAsync(VaultLockReason.Idle);
            await ClosingTheMainWindowTests.Until(() => Root(main) is UnlockView);
            await UnlockAsync(main, fixture.Path_);
            var notice = Assert.Single(Current(main).Toasts.Lost);
            Assert.Equal(said, notice.Message);

            notice.CloseCommand.Press();
            await app.Vaults!.LockAllAsync(VaultLockReason.Manual);
            await ClosingTheMainWindowTests.Until(() => Root(main) is UnlockView);
            await UnlockAsync(main, fixture.Path_);
            Assert.Empty(Current(main).Toasts.Lost);
        });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public Task A_partial_lock_reports_a_lost_draft_only_in_its_original_vault(bool editAnchor, bool lockAnchor) =>
        HeadlessSession.On(async () =>
        {
            using var fixture = new TempVault();
            using var other = new TempVault();
            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            ClosingTheMainWindowTests.Attach(lifetime);
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = new DesktopPreferences(fixture.Home), QuickUnlockKeys = () => null };
            app.Launch(lifetime);
            var main = lifetime.MainWindow!;
            main.Show();
            await UnlockAsync(main, fixture.Path_);
            var vaults = app.Vaults!;
            var first = vaults.InView;
            var second = vaults.Add(other.Path_);

            using (var master = TempVault.Secret(TempVault.Password))
            {
                Assert.Equal(UnlockOutcome.Opened, second.Session.TryUnlock(other.Path_, master.Value));
            }

            var target = editAnchor ? first : second;
            var shell = Current(main);
            shell.UnlockedElsewhere(second.Session);
            var buffer = Draft(shell, target.Session);
            var locked = lockAnchor ? first : second;
            var remaining = lockAnchor ? second : first;
            const string active = "Saved the other vault’s unencrypted copy.";
            const string privatePath = "saved-copy/owner.txt";
            shell.Toasts.SavedCopy(active, remaining.Session.Identity!.Key);
            shell.Toasts.SavedCopy(privatePath, locked.Session.Identity!.Key);
            Rendering.WindowInput.Drain();
            Assert.Contains(main.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == privatePath && text.IsEffectivelyVisible && !text.Classes.Contains("live"));
            Assert.Contains(main.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == privatePath && text.Classes.Contains("live"));
            vaults.LockAlone(locked);
            Rendering.WindowInput.Drain();
            Assert.True(buffer.IsZeroed);
            Assert.IsType<LockedVaultViewModel>(Current(main).Content);
            var after = Current(main);
            Assert.DoesNotContain(after.Toasts.Shown, toast => toast.Message == privatePath);
            Assert.DoesNotContain(main.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == privatePath);
            var stillOpen = Assert.Single(after.Toasts.Shown, toast => toast.Message == active);
            stillOpen.CloseCommand.Press();
            Assert.DoesNotContain(after.Toasts.Shown, toast => toast.Message == active);
            Assert.DoesNotContain(after.Toasts.Lost, IsNotice);
            var form = Assert.IsType<LockedVaultViewModel>(after.Content).Unlock;
            await TypeAndUnlockAsync(form);
            await ClosingTheMainWindowTests.Until(() => target.Session.IsUnlocked && after.Content is not LockedVaultViewModel);
            AssertOpensOnly(after, target.Session);
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_save_interrupted_by_lock_is_reported_only_if_it_did_not_land(bool interrupted) =>
        HeadlessSession.On(async () =>
        {
            using var fixture = new TempVault();
            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            ClosingTheMainWindowTests.Attach(lifetime);
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = new DesktopPreferences(fixture.Home), QuickUnlockKeys = () => null };
            app.Launch(lifetime);
            var main = lifetime.MainWindow!;
            main.Show();
            await UnlockAsync(main, fixture.Path_);
            var shell = Current(main);
            var vault = shell.Anchor;
            var buffer = Draft(shell, vault);
            using var release = new ManualResetEventSlim(!interrupted);
            var holding = vault.WritingAsync(() => release.Wait(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken));
            var saving = shell.EntriesInView!.Detail!.SaveCommand.ExecuteAsync(null);
            try
            {
                if (!interrupted)
                {
                    await saving;
                }

                await app.Vaults!.LockAllAsync(VaultLockReason.Manual);
                // Process the lock without draining the deliberately blocked write queue.
                Dispatcher.UIThread.RunJobs();
                Assert.IsType<UnlockView>(Root(main));
                Assert.True(buffer.IsZeroed);
                if (interrupted)
                {
                    Assert.False(holding.IsCompleted);
                }
            }
            finally
            {
                release.Set();
                await holding;
                await saving;
            }

            await UnlockAsync(main, fixture.Path_);
            if (interrupted)
            {
                await ClosingTheMainWindowTests.Until(() => Current(main).Toasts.Lost.Any(IsNotice));
                AssertOpensOnly(Current(main), vault);
            }
            else
            {
                Assert.DoesNotContain(Current(main).Toasts.Lost, IsNotice);
            }
        });

    /// <summary>What was typed in New item goes with its vault's lock, so the next unlock of that vault says the item was not saved, naming nothing typed.</summary>
    [Theory]
    [InlineData("typed", true)]
    [InlineData("failed", true)]
    [InlineData("untouched", false)]
    [InlineData("saved", false)]
    [InlineData("interrupted", true)]
    public Task A_new_item_its_vaults_lock_dropped_is_reported_after_the_unlock(string how, bool says) =>
        HeadlessSession.On(async () =>
        {
            using var fixture = new TempVault();
            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            ClosingTheMainWindowTests.Attach(lifetime);
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = new DesktopPreferences(fixture.Home), QuickUnlockKeys = () => null };
            app.Launch(lifetime);
            var main = lifetime.MainWindow!;
            main.Show();
            await UnlockAsync(main, fixture.Path_);
            var entries = Current(main).EntriesInView!;
            var form = Tests.ViewModels.Items.NewItemForm.Open(entries, how == "untouched" ? string.Empty : "typed-title");
            using var release = new ManualResetEventSlim(how != "interrupted");
            var holding = Current(main).Anchor.WritingAsync(() => release.Wait(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken));
            var saving = Task.CompletedTask;

            if (how == "failed")
            {
                File.WriteAllText(VaultBackups.DirectoryFor(fixture.Path_), "not a directory");
            }

            if (how is "failed" or "saved" or "interrupted")
            {
                saving = entries.ConfirmAddCommand.ExecuteAsync(null);
            }

            try
            {
                if (how != "interrupted")
                {
                    await saving;
                }

                Assert.Equal(how != "saved", entries.IsAdding);
                await app.Vaults!.LockAllAsync(VaultLockReason.Manual);
                Dispatcher.UIThread.RunJobs();
                Assert.IsType<UnlockView>(Root(main));
                Assert.Empty(form.Title);
            }
            finally
            {
                release.Set();
                await holding;
                await saving;
            }

            if (how == "failed")
            {
                File.Delete(VaultBackups.DirectoryFor(fixture.Path_));
            }

            await UnlockAsync(main, fixture.Path_);

            if (!says)
            {
                Assert.DoesNotContain(Current(main).Toasts.Lost, IsNewItemNotice);
                return;
            }

            await ClosingTheMainWindowTests.Until(() => Current(main).Toasts.Lost.Any(IsNewItemNotice));
            var notice = Assert.Single(Current(main).Toasts.Lost, IsNewItemNotice);
            Assert.DoesNotContain("typed-title", notice.Message, StringComparison.Ordinal);
            Assert.Null(Current(main).Anchor.Unlocked!.Find(new EntryName(string.Empty, "typed-title")));

            // Said once: after it is read, the next lock and unlock have nothing to report.
            notice.CloseCommand.Press();
            await app.Vaults!.LockAllAsync(VaultLockReason.Manual);
            await ClosingTheMainWindowTests.Until(() => Root(main) is UnlockView);
            await UnlockAsync(main, fixture.Path_);
            Assert.DoesNotContain(Current(main).Toasts.Lost, IsNewItemNotice);
        });

    /// <summary>The window is built again when the vault it was built on locks; a New item form typed for another open vault moves to the new one.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_new_item_typed_for_another_vault_outlives_the_lock_of_the_windows_own(bool onFavorites) =>
        HeadlessSession.On(async () =>
        {
            using var fixture = new TempVault();
            using var other = new TempVault();
            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            ClosingTheMainWindowTests.Attach(lifetime);
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = new DesktopPreferences(fixture.Home), QuickUnlockKeys = () => null };
            app.Launch(lifetime);
            var main = lifetime.MainWindow!;
            main.Show();
            await UnlockAsync(main, fixture.Path_);
            var vaults = app.Vaults!;
            var first = vaults.InView;
            var second = vaults.Add(other.Path_);

            using (var master = TempVault.Secret(TempVault.Password))
            {
                Assert.Equal(UnlockOutcome.Opened, second.Session.TryUnlock(other.Path_, master.Value));
            }

            Assert.Equal(WriteOutcome.Saved, second.Session.Write(vault => vault.AddTag(new EntryName(string.Empty, "example"), Core.Favorites.Tag), added => added).Outcome);
            var before = Current(main);
            before.UnlockedElsewhere(second.Session);
            before.ShowVaultOf(second.Session);
            Assert.Same(second.Session, before.VaultInView.Session);

            if (onFavorites)
            {
                before.SelectedSidebarRow = before.Place(ItemPlace.Favorites);
            }

            var form = Tests.ViewModels.Items.NewItemForm.Open(before.EntriesInView!, "typed-title");
            form.Notes = "typed notes";
            form.Password.Type('p');
            Rendering.WindowInput.Drain();

            vaults.LockAlone(first);
            Rendering.WindowInput.Drain();

            var after = Current(main);
            Assert.NotSame(before, after);
            var entries = after.EntriesInView;
            Assert.NotNull(entries);
            Assert.Same(form, entries.NewItem);
            Assert.Equal(("typed-title", "typed notes", 1), (form.Title, form.Notes, form.Password.Length));
            Assert.Same(second.Session, after.VaultInView.Session);
            Assert.DoesNotContain(after.Toasts.Lost, IsNewItemNotice);

            entries.ConfirmAddCommand.Press();
            Rendering.WindowInput.Drain();
            using var saved = ClaimedVault.Open(other.Path_, TempVault.Password);
            Assert.Equal("p", saved.Find(new EntryName(string.Empty, "typed-title"))?.Password);
        });

    /// <summary>An item of another open vault, in Edit when the window's own vault locks, moves to the window built after it, as typed.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task An_edit_of_another_vaults_item_outlives_the_lock_of_the_windows_own(bool onFavorites) =>
        HeadlessSession.On(async () =>
        {
            using var fixture = new TempVault();
            using var other = new TempVault();
            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            ClosingTheMainWindowTests.Attach(lifetime);
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = new DesktopPreferences(fixture.Home), QuickUnlockKeys = () => null };
            app.Launch(lifetime);
            var main = lifetime.MainWindow!;
            main.Show();
            await UnlockAsync(main, fixture.Path_);
            var vaults = app.Vaults!;
            var first = vaults.InView;
            var second = vaults.Add(other.Path_);
            var example = new EntryName(string.Empty, "example");

            using (var master = TempVault.Secret(TempVault.Password))
            {
                Assert.Equal(UnlockOutcome.Opened, second.Session.TryUnlock(other.Path_, master.Value));
            }

            Assert.Equal(WriteOutcome.Saved, first.Session.Write(vault => vault.AddTag(example, Core.Favorites.Tag), added => added).Outcome);
            Assert.Equal(WriteOutcome.Saved, second.Session.Write(vault => vault.AddTag(example, Core.Favorites.Tag), added => added).Outcome);
            var before = Current(main);
            before.UnlockedElsewhere(second.Session);

            if (onFavorites)
            {
                before.SelectedSidebarRow = before.Place(ItemPlace.Favorites);
                before.EntriesInView!.Selected = before.EntriesInView.Rows.Single(row => ReferenceEquals(row.Vault, second.Session));
                before.EntriesInView.Detail!.EditCommand.Press();
            }
            else
            {
                Draft(before, second.Session);
            }

            var pane = before.EntriesInView!.Detail!;
            pane.DraftUsername = "typed-user";
            pane.NewPassword.Clear();
            pane.NewPassword.Type('p');
            Rendering.WindowInput.Drain();

            vaults.LockAlone(first);
            Rendering.WindowInput.Drain();

            var after = Current(main);
            Assert.NotSame(before, after);
            var entries = after.EntriesInView;
            Assert.NotNull(entries);
            Assert.Same(pane, entries.Detail);
            Assert.Equal((true, "typed-user", 1), (pane.IsEditing, pane.DraftUsername, pane.NewPassword.Length));
            Assert.Same(second.Session, after.VaultInView.Session);
            Assert.DoesNotContain(after.Toasts.Lost, IsNotice);

            pane.SaveCommand.Press();
            Rendering.WindowInput.Drain();
            Assert.False(pane.IsEditing);
            Assert.Null(entries.Error);

            // Its copies go through the new window's clipboard, since the old one's is closed.
            pane.CopyPasswordCommand.Press();
            Rendering.WindowInput.Drain();
            Assert.Equal(1, after.Clipboard.CopyRequests);
            using var saved = ClaimedVault.Open(other.Path_, TempVault.Password);
            Assert.Equal(("typed-user", "p"), (saved.Find(example)!.Username, saved.Find(example)!.Password));
        });

    /// <summary>A quit asks before it loses what is typed in New item or an item's Edit, and asks nothing where nothing was typed.</summary>
    [Theory]
    [InlineData("new", true)]
    [InlineData("new", false)]
    [InlineData("edit", true)]
    [InlineData("edit", false)]
    public Task Quit_asks_before_it_loses_what_a_form_holds(string kind, bool typed) =>
        HeadlessSession.On(async () =>
        {
            using var fixture = new TempVault();
            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            ClosingTheMainWindowTests.Attach(lifetime);
            var preferences = new DesktopPreferences(fixture.Home);
            preferences.Update(settings => settings with { StayInTray = false, CloseAsked = true });
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = preferences, QuickUnlockKeys = () => null };
            app.Launch(lifetime);
            var main = lifetime.MainWindow!;
            main.Show();
            await UnlockAsync(main, fixture.Path_);
            var shell = Current(main);
            var entries = shell.EntriesInView!;
            SecretField notes;

            if (kind == "new")
            {
                notes = Tests.ViewModels.Items.NewItemForm.Open(entries).Password;
            }
            else
            {
                entries.Selected = entries.Rows.Single();
                entries.Detail!.EditCommand.Press();
                notes = entries.Detail.NewNotes;
            }

            if (typed)
            {
                notes.Clear();
                notes.Type('x');
            }

            Rendering.WindowInput.Drain();
            var quit = app.Menus!.All.Single(command => command.Header == Resources.Strings.QuitKeypaste);

            if (typed)
            {
                var question = kind == "new" ? "Discard this new item?" : "Discard your changes to this item?";
                quit.Run();
                Rendering.WindowInput.Drain();
                Assert.Equal(question, shell.DiscardPrompt);
                shell.KeepDraftCommand.Press();
                Assert.Equal((false, 1), (shell.HasDiscardPrompt, notes.Length));

                // Closing the window quits here, so it asks the same.
                main.Close();
                Rendering.WindowInput.Drain();
                Assert.True(main.IsVisible);
                Assert.Equal(question, shell.DiscardPrompt);
                shell.KeepDraftCommand.Press();
                Assert.Same(shell, Current(main));

                quit.Run();
                Rendering.WindowInput.Drain();
                shell.ConfirmDiscardCommand.Press();
            }
            else
            {
                quit.Run();
            }

            Rendering.WindowInput.Drain();
            Assert.Null(shell.DiscardPrompt);
            await ClosingTheMainWindowTests.Until(() => app.Vaults is null);
            Assert.True(notes.IsZeroed);
        });

    /// <summary>A quit while a form is being saved waits for the save: one that lands lets keypaste quit, and one that fails asks about what it left unsaved.</summary>
    [Theory]
    [InlineData("new", true)]
    [InlineData("new", false)]
    [InlineData("edit", true)]
    [InlineData("edit", false)]
    public Task Quit_waits_for_a_forms_save_and_asks_when_it_fails(string kind, bool fails) =>
        HeadlessSession.On(async () =>
        {
            using var fixture = new TempVault();
            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            ClosingTheMainWindowTests.Attach(lifetime);
            var preferences = new DesktopPreferences(fixture.Home);
            preferences.Update(settings => settings with { StayInTray = false, CloseAsked = true });
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = preferences, QuickUnlockKeys = () => null };
            app.Launch(lifetime);
            var main = lifetime.MainWindow!;
            main.Show();
            await UnlockAsync(main, fixture.Path_);
            var shell = Current(main);
            var entries = shell.EntriesInView!;

            if (kind == "new")
            {
                Tests.ViewModels.Items.NewItemForm.Open(entries, "typed-title");
            }
            else
            {
                entries.Selected = entries.Rows.Single();
                entries.Detail!.EditCommand.Press();
                entries.Detail.DraftUsername = "typed-username";
            }

            var form = entries.OpenForm!;
            var session = shell.Anchor;
            session.Unlocked!.AfterSerializing = bytes => fails ? throw new VaultException("There is not enough space on the disk.") : bytes;

            // Another write holds the queue, so the save is still waiting when the person quits.
            using var release = new ManualResetEventSlim();
            var holding = session.WritingAsync(() => release.Wait(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken));
            var saving = kind == "new" ? entries.ConfirmAddCommand.ExecuteAsync(null) : entries.Detail!.SaveCommand.ExecuteAsync(null);
            Assert.True(form.IsWriting);
            var quit = app.Menus!.All.Single(command => command.Header == Resources.Strings.QuitKeypaste);

            // Not Drain, which waits for the save this holds.
            quit.Run();
            main.Close();
            Dispatcher.UIThread.RunJobs();

            Assert.True(main.IsVisible);
            Assert.NotNull(app.Vaults);
            Assert.False(shell.HasDiscardPrompt);
            release.Set();
            Assert.True(await holding);
            await saving;

            if (fails)
            {
                await ClosingTheMainWindowTests.Until(() => shell.HasDiscardPrompt);
                Assert.Equal(kind == "new" ? "Discard this new item?" : "Discard your changes to this item?", shell.DiscardPrompt);
                shell.KeepDraftCommand.Press();
                Assert.Same(form, entries.OpenForm);
                Assert.NotNull(form.UnsavedChanges);
                Assert.NotNull(app.Vaults);

                quit.Run();
                Rendering.WindowInput.Drain();
                shell.ConfirmDiscardCommand.Press();
            }

            await ClosingTheMainWindowTests.Until(() => app.Vaults is null);
            Assert.False(shell.HasDiscardPrompt);

            using var file = ClaimedVault.Open(fixture.Path_, TempVault.Password);
            Assert.Equal(!fails, kind == "new"
                ? file.Find(new EntryName(string.Empty, "typed-title")) is not null
                : file.ReadEntries().Any(entry => entry.Username == "typed-username"));
        });

    /// <summary>A save that stalls holds a quit no longer than the clipboard does. Quit then asks, since closing can lose what the save still waits to write.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Quit_asks_about_a_save_that_stalls(bool stays) => WhileAFormSaves(async (app, lifetime, clock, _) =>
    {
        app.Menus!.All.Single(command => command.Header == Resources.Strings.QuitKeypaste).Run();
        Dispatcher.UIThread.RunJobs();
        Assert.NotNull(app.Vaults);

        clock.Advance(Desktop.Clipboard.ClipboardCountdown.QuitWaits);

        var shell = Current(lifetime.MainWindow!);
        await Eventually.HoldsAsync(() => { Dispatcher.UIThread.RunJobs(); return shell.HasDiscardPrompt || app.Vaults is null; }, TimeSpan.FromSeconds(10), "the quit still waits");
        Assert.Equal("Discard this new item?", shell.DiscardPrompt);

        if (stays)
        {
            shell.KeepDraftCommand.Press();
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(app.Vaults);
            Assert.True(shell.EntriesInView!.NewItem!.IsWriting);
            return;
        }

        shell.ConfirmDiscardCommand.Press();

        await Eventually.HoldsAsync(() => { Dispatcher.UIThread.RunJobs(); return app.Vaults is null; }, TimeSpan.FromSeconds(10), "the vault stayed open behind a stalled save");
    });

    /// <summary>A logout or a shutdown waits for a stalled save no longer than a quit does and installs no update. One that comes while the person's own quit waits adds nothing to it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_logout_while_a_form_saves_ends_the_app_in_time_and_installs_nothing(bool quitting) => WhileAFormSaves(async (app, lifetime, clock, updater) =>
    {
        if (quitting)
        {
            app.Menus!.All.Single(command => command.Header == Resources.Strings.QuitKeypaste).Run();
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(app.Vaults);
            clock.Advance(Desktop.Clipboard.ClipboardCountdown.QuitWaits - TimeSpan.FromSeconds(1));
        }

        lifetime.TryShutdown();
        Dispatcher.UIThread.RunJobs();
        Assert.NotNull(app.Vaults);
        clock.Advance(quitting ? TimeSpan.FromSeconds(1) : Desktop.Clipboard.ClipboardCountdown.QuitWaits);

        await Holds(() => app.Vaults is null, "a logout waited for the save");
        Assert.Empty(updater.Finished);
    });

    /// <summary>A project's save that stalls holds no lock at all, and a quit no longer than a form's does. The notice after the unlock names what a lock kept from being written.</summary>
    [Theory]
    [InlineData("lock")]
    [InlineData("lock, answered with Save")]
    [InlineData("quit")]
    [InlineData("quit, answered with Save")]
    [InlineData("logout")]
    public Task A_projects_save_that_stalls_never_holds_a_lock_or_a_quit(string leave) => WithASaveHeld(ProjectTableSample.Fill, shell =>
    {
        shell.Current = Destinations.Of(DestinationKind.EnvSets);
        var projects = (EnvSetsViewModel)shell.Content!;
        projects.OpenCommand.Execute(ProjectTableSample.Shopfront);
        var table = projects.OpenProject!.Table;
        table.Type("SESSION_SECRET", "dev", "made-up-new");

        if (!leave.EndsWith("Save", StringComparison.Ordinal))
        {
            _ = table.SaveAllAsync();
            Assert.True(table.IsSaving);
        }
    }, async (app, lifetime, clock, updater, release) =>
    {
        var shell = Current(lifetime.MainWindow!);
        var session = shell.Anchor;
        List<string?> lost = [];
        session.NotSavedAtLock += (_, dropped) => lost.Add(dropped.Item);

        if (leave == "logout")
        {
            var path = session.VaultPath!;
            lifetime.TryShutdown();
            Dispatcher.UIThread.RunJobs();
            release.Set();
            await Holds(() => app.Vaults is null, "a logout waited after the save");
            Assert.Empty(updater.Finished);
            using var file = ClaimedVault.Open(path, TempVault.Password);
            Assert.Equal("made-up-new", ProjectTable.ReadValue(file, ProjectTableSample.Shopfront, "SESSION_SECRET", "dev"));
            return;
        }

        var isQuit = leave.StartsWith("quit", StringComparison.Ordinal);
        app.Menus!.All.First(command => command.Header == (isQuit ? Resources.Strings.QuitKeypaste : Resources.Strings.LockLabel)).Run();
        Dispatcher.UIThread.RunJobs();

        if (leave.EndsWith("Save", StringComparison.Ordinal))
        {
            Assert.True(shell.OffersSave);
            shell.SaveDraftCommand.Execute(null);
        }

        if (leave != "lock")
        {
            Dispatcher.UIThread.RunJobs();
            Assert.True(session.IsUnlocked);
            clock.Advance(Desktop.Clipboard.ClipboardCountdown.QuitWaits);
        }

        if (isQuit)
        {
            await Holds(() => shell.HasDiscardPrompt || app.Vaults is null, "the quit still waits");
            Assert.Equal("Discard your changes to shopfront?", shell.DiscardPrompt);
            shell.ConfirmDiscardCommand.Press();
            await Holds(() => app.Vaults is null, "the vault stayed open behind a stalled save");
            return;
        }

        await Holds(() => !session.IsUnlocked, "the lock waited for the save");
        release.Set();
        await Holds(() => lost.Count > 0, "nothing said the change was lost");
        Assert.Equal(["shopfront"], lost);
    });

    /// <summary>A quit waits for what is being written and never writes what the person hasn't saved: it asks about that.</summary>
    [Fact]
    public Task A_quit_while_a_key_is_marked_saves_none_of_the_other_changes() => WithASaveHeld(ProjectTableSample.Fill, shell =>
    {
        shell.Current = Destinations.Of(DestinationKind.EnvSets);
        var projects = (EnvSetsViewModel)shell.Content!;
        projects.OpenCommand.Execute(ProjectTableSample.Shopfront);
        var table = projects.OpenProject!.Table;
        table.RemoveKey(table.Find("SESSION_SECRET")!);
        _ = table.SetNotSecretAsync(table.Find("SENTRY_AUTH_TOKEN")!, notSecret: true);
        Assert.True(table.IsSaving);
    }, async (app, lifetime, _, _, release) =>
    {
        var shell = Current(lifetime.MainWindow!);
        app.Menus!.All.Single(command => command.Header == Resources.Strings.QuitKeypaste).Run();
        Dispatcher.UIThread.RunJobs();
        release.Set();

        await Holds(() => shell.HasDiscardPrompt || app.Vaults is null, "the quit still waits");
        Assert.True(shell.OffersSave);
        using var read = shell.Anchor.Read();
        Assert.NotNull(ProjectTable.ReadValue(read.Vault!, ProjectTableSample.Shopfront, "SESSION_SECRET", "dev"));
        Assert.True(NotSecretKeys.Has(read.Vault!, ProjectTableSample.Shopfront, "SENTRY_AUTH_TOKEN"));
    });

    private static Task Holds(Func<bool> holds, string why) =>
        Eventually.HoldsAsync(() => { Dispatcher.UIThread.RunJobs(); return holds(); }, TimeSpan.FromSeconds(10), why);

    // Runs with a new item whose save is held in the queue until the end.
    private static Task WhileAFormSaves(Func<App, ClassicDesktopStyleApplicationLifetime, ManualClock, QuitIntoUpdateTests.ReadyUpdater, Task> then) => WithASaveHeld(null, shell =>
    {
        var entries = shell.EntriesInView!;
        _ = entries.ConfirmAddCommand.ExecuteAsync(null);
        Assert.True(entries.NewItem!.IsWriting);
    }, (app, lifetime, clock, updater, _) => then(app, lifetime, clock, updater), shell => Tests.ViewModels.Items.NewItemForm.Open(shell.EntriesInView!, "typed-title"));

    // Runs with a ready update and the vault's writes held in the queue until the end, or until the test lets them go.
    private static Task WithASaveHeld(Action<Vault>? seed, Action<ShellViewModel> save, Func<App, ClassicDesktopStyleApplicationLifetime, ManualClock, QuitIntoUpdateTests.ReadyUpdater, ManualResetEventSlim, Task> then, Action<ShellViewModel>? before = null) => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();

        if (seed is not null)
        {
            using var vault = ClaimedVault.Open(fixture.Path_, TempVault.Password);
            seed(vault);
            vault.Save();
        }

        using var lifetime = new ClassicDesktopStyleApplicationLifetime();
        ClosingTheMainWindowTests.Attach(lifetime);
        var clock = new ManualClock(AppClock.Start);
        var updater = new QuitIntoUpdateTests.ReadyUpdater();
        var preferences = new DesktopPreferences(fixture.Home);
        preferences.Update(settings => settings with { InstallUpdatesAutomatically = true });
        preferences.KeepUpdateRecords(new FoundRelease("1.0.1", clock.GetUtcNow() - TimeSpan.FromHours(49)), null);
        using var app = new App
        {
            KeyDerivation = CheapKeyDerivation.Policy,
            Preferences = preferences,
            QuickUnlockKeys = () => null,
            Clock = clock,
            UpdaterFor = (_, _) => updater,
            AskedByPerson = _ => false,
        };
        app.Launch(lifetime);
        var main = lifetime.MainWindow!;
        main.Show();
        clock.Advance(AppUpdates.FirstCheck);
        await ClosingTheMainWindowTests.Until(() => app.Updates!.IsReady);
        await UnlockAsync(main, fixture.Path_);
        before?.Invoke(Current(main));
        var release = new ManualResetEventSlim();
        _ = Current(main).Anchor.WritingAsync(() => release.Wait(TimeSpan.FromSeconds(30), CancellationToken.None));
        save(Current(main));

        try
        {
            await then(app, lifetime, clock, updater, release);
        }
        finally
        {
            // Not awaited, since an app that has ended leaves the window's thread running nothing more.
            release.Set();
        }
    });

    /// <summary>A lock that closes the quit's question answers it as staying, whether the window stays, is built again or goes back to the unlock screen, so what the quit was for is taken back.</summary>
    [Theory]
    [InlineData("update", "the form's own vault")]
    [InlineData("update", "the window's own vault")]
    [InlineData("update", "every vault")]
    [InlineData("uninstall", "the form's own vault")]
    [InlineData("uninstall", "the window's own vault")]
    [InlineData("uninstall", "every vault")]
    public Task A_lock_that_closes_the_quits_question_answers_that_the_person_stayed(string quit, string locks) =>
        HeadlessSession.On(async () =>
        {
            using var fixture = new TempVault();
            using var other = new TempVault();
            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            ClosingTheMainWindowTests.Attach(lifetime);
            var clock = new ManualClock(AppClock.Start);
            var updater = new QuitIntoUpdateTests.ReadyUpdater();
            var removal = new RecordedRemoval();
            var machine = McpClientMachine.From(name => name is "HOME" or "USERPROFILE" ? fixture.Home : null, McpClientMachine.CurrentPlatform);
            var preferences = new DesktopPreferences(fixture.Home);
            preferences.Update(settings => settings with { InstallUpdatesAutomatically = true });
            using var app = new App
            {
                KeyDerivation = CheapKeyDerivation.Policy,
                Preferences = preferences,
                QuickUnlockKeys = () => null,
                Clock = clock,
                UpdaterFor = (_, _) => updater,
                RemovalFor = () => new ComputerRemoval(machine, new NothingRuns()) { Login = new RecordingLoginItem() },
                AppRemovalFor = _ => removal.App(),
            };
            app.Launch(lifetime);
            var main = lifetime.MainWindow!;
            main.Show();
            clock.Advance(AppUpdates.FirstCheck);
            await ClosingTheMainWindowTests.Until(() => app.Updates!.IsReady);
            await UnlockAsync(main, fixture.Path_);
            var vaults = app.Vaults!;
            var first = vaults.InView;
            var second = vaults.Add(other.Path_);

            using (var master = TempVault.Secret(TempVault.Password))
            {
                Assert.Equal(UnlockOutcome.Opened, second.Session.TryUnlock(other.Path_, master.Value));
            }

            var shell = Current(main);
            shell.UnlockedElsewhere(second.Session);
            var home = KeypasteHome.Resolve(Environment.GetEnvironmentVariable(KeypasteHome.EnvironmentVariable));

            if (quit == "uninstall")
            {
                app.Menus!.All.Single(command => command.Header == Resources.Strings.UninstallKeypasteEllipsis).Run();
                await ClosingTheMainWindowTests.Until(() => shell.Removal is { IsConfirming: true });
            }

            Draft(shell, second.Session);

            if (quit == "update")
            {
                await app.Updates!.UpdateCommand.ExecuteAsync(null);
                Assert.Equal(UpdateState.Installing, app.Updates.State);
            }
            else
            {
                await shell.Removal!.RemoveCommand.ExecuteAsync(null);
                Assert.True(UninstalledMark.IsLeft(home));
            }

            Rendering.WindowInput.Drain();
            Assert.Equal("Discard your changes to this item?", shell.DiscardPrompt);

            if (locks == "every vault")
            {
                await vaults.LockAllAsync(VaultLockReason.Manual);
            }
            else
            {
                vaults.LockAlone(locks == "the form's own vault" ? second : first);
            }

            Rendering.WindowInput.Drain();

            Assert.Null(shell.DiscardPrompt);
            Assert.Equal(UpdateState.Ready, app.Updates!.State);
            Assert.False(UninstalledMark.IsLeft(home));
            Assert.Empty(updater.Finished);
            Assert.Empty(removal.Started);

            if (locks != "every vault")
            {
                Assert.Equal(locks == "the form's own vault", ReferenceEquals(shell, Current(main)));
                Assert.False(Current(main).HasDiscardPrompt);
            }
        });

    /// <summary>
    /// The lock screen comes while a change is still being saved, and after the unlock only a change that was still waiting is named: the one
    /// being saved is in the file and says nothing.
    /// </summary>
    [Theory]
    [InlineData("item", "Changes to example weren’t saved: the vault locked.")]
    [InlineData("import", "The import of export.csv wasn’t saved: the vault locked.")]
    [InlineData("vault", "Changes to {0} weren’t saved: the vault locked.")]
    [InlineData("merge", "The merge of vault (conflicted copy).kdbx wasn’t saved: the vault locked.")]
    [InlineData("rules", "Changes to agent rules weren’t saved: the vault locked.")]
    [InlineData("nothing", null)]
    [InlineData("none", null)]
    public Task A_change_waiting_at_the_lock_is_named_after_the_unlock_and_the_one_being_saved_is_not(string waiting, string? said) =>
        HeadlessSession.On(async () =>
        {
            using var fixture = new TempVault();
            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            ClosingTheMainWindowTests.Attach(lifetime);
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = new DesktopPreferences(fixture.Home), QuickUnlockKeys = () => null };
            app.Launch(lifetime);
            var main = lifetime.MainWindow!;
            main.Show();
            await UnlockAsync(main, fixture.Path_);
            var shell = Current(main);
            var session = shell.Anchor;
            var example = new EntryName(string.Empty, "example");
            using var held = LockDuringASaveTests.Held.At(session.Unlocked!, "writing");
            var saving = session.WriteAsync(vault => vault.AddTag(example, "first"), added => added);
            held.WaitUntilReached();

            if (waiting == "item")
            {
                shell.EntriesInView!.Selected = shell.EntriesInView.Rows.Single();
                var moving = shell.EntriesInView.MoveChosenAsync("Moved");
                Assert.False(moving.IsCompleted, $"the move never waited: {shell.EntriesInView.Error}");
            }
            else if (waiting == "import")
            {
                _ = session.WriteWholeAsync(
                    (vault, save) =>
                    {
                        vault.AddTag(example, "second");
                        save(vault);
                        return true;
                    },
                    DroppedEdit.Import(session.Identity, "export.csv"));
            }
            else if (waiting == "merge")
            {
                var recommendations = new RecommendationsViewModel(session, fixture.Home);
                _ = recommendations.MergeAsync(new ConflictedCopyRow(recommendations, Path.Combine(fixture.Home, "vault (conflicted copy).kdbx")));
            }
            else if (waiting == "rules")
            {
                await QueuedAsync(() => shell.Authority!.ChangeRules("claude", rules => rules.Connecting("claude")));
            }
            else if (waiting != "none")
            {
                _ = session.WriteAsync(vault => vault.AddTag(example, "second"), added => added, waiting == "nothing" ? DroppedEdit.Nothing : null);
            }

            var locking = app.Vaults!.LockAllAsync(VaultLockReason.Manual);
            // Draining the window waits for the held save, which the lock screen must not.
            await Eventually.HoldsAsync(
                () =>
                {
                    Dispatcher.UIThread.RunJobs();
                    return Root(main) is UnlockView;
                },
                TimeSpan.FromSeconds(10),
                "the lock screen waited for the save");
            Assert.False(saving.IsCompleted);
            held.Release();
            await locking;
            Assert.Equal(WriteOutcome.Saved, (await saving).Outcome);

            await UnlockAsync(main, fixture.Path_);
            await ClosingTheMainWindowTests.Until(() => said is null || Current(main).Toasts.Lost.Count > 0);
            Rendering.WindowInput.Drain();

            // The name the vault's own file gives it, for a change no caller named.
            string[] expected = said is null ? [] : [said.Replace("{0}", Path.GetFileNameWithoutExtension(fixture.Path_), StringComparison.Ordinal)];
            Assert.Equal(expected, Current(main).Toasts.Lost.Select(toast => toast.Message));
            Assert.Equal(["first"], Current(main).Anchor.Unlocked!.Tags(example));
        });

    /// <summary>Starts a change that saves where it is made, and returns once it waits for the save before it.</summary>
    private static async Task QueuedAsync(Action change)
    {
        var thread = new Thread(() => change()) { IsBackground = true };
        thread.Start();
        var waits = 0;
        await Eventually.HoldsAsync(
            () => (waits = (thread.ThreadState & ThreadState.WaitSleepJoin) != 0 ? waits + 1 : 0) > 5,
            TimeSpan.FromSeconds(10),
            "the change never waited for its turn");
    }

    internal static bool IsNewItemNotice(Toast notice) => notice.Message == Resources.Strings.NewItemNotSavedAtLock;

    internal static SecretField Draft(ShellViewModel shell, AppVaultSession vault)
    {
        var item = new EntryName(string.Empty, "example");
        var uuid = vault.Unlocked!.EntryUuid(item);
        Assert.NotNull(uuid);
        shell.OpenEntry(item with { Uuid = uuid }, vault);
        Rendering.WindowInput.Drain();
        var detail = shell.EntriesInView!.Detail;
        Assert.NotNull(detail);
        Assert.Same(vault, shell.VaultInView.Session);
        detail.EditCommand.Press();
        detail.NewNotes.Type('x');
        Assert.NotNull(detail.UnsavedDraft);
        return detail.NewNotes;
    }

    private static void AssertOpensOnly(ShellViewModel shell, AppVaultSession vault)
    {
        var notice = Assert.Single(shell.Toasts.Lost, IsNotice);
        notice.ActCommand.Press();
        Rendering.WindowInput.Drain();
        Assert.Same(vault, shell.VaultInView.Session);
        Assert.Equal("example", shell.EntriesInView!.Detail!.Title);
        Assert.DoesNotContain(shell.Toasts.Lost, IsNotice);
    }

    internal static bool IsNotice(Toast notice) => notice.Message == Resources.UseText.ChangesNotSavedAtLock("example");

    private static async Task UnlockAsync(Window main, string path)
    {
        var unlock = Assert.IsType<UnlockViewModel>(Assert.IsType<UnlockView>(Root(main)).DataContext);
        Assert.True(unlock.Offer(path));
        await TypeAndUnlockAsync(unlock);
        await ClosingTheMainWindowTests.Until(() => Root(main) is ShellView);
    }

    private static async Task TypeAndUnlockAsync(UnlockViewModel unlock)
    {
        foreach (var c in TempVault.Password)
        {
            unlock.Type(c);
        }

        await unlock.UnlockAsync();
        Rendering.WindowInput.Drain();
    }

    private static ShellViewModel Current(Window window) =>
        Assert.IsType<ShellViewModel>(Assert.IsType<ShellView>(Root(window)).DataContext);

    private static object? Root(Window main) => main.FindControl<ContentControl>("Root")!.Content;
}
