using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Session;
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
                Assert.DoesNotContain(Current(main).Toasts.Shown, IsNotice);
                return;
            }

            await UnlockAsync(main, other.Path_);
            Assert.Same(before.Anchor, Current(main).Anchor);
            Assert.DoesNotContain(Current(main).Toasts.Shown, IsNotice);
            await vaults.LockAllAsync(VaultLockReason.Manual);
            await ClosingTheMainWindowTests.Until(() => Root(main) is UnlockView);
            await UnlockAsync(main, fixture.Path_);
            AssertOpensOnly(Current(main), Current(main).Anchor);
        });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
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
            if (target.Session.IsUnlocked)
            {
                AssertOpensOnly(after, target.Session);
                return;
            }

            Assert.DoesNotContain(after.Toasts.Shown, IsNotice);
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
                await ClosingTheMainWindowTests.Until(() => Current(main).Toasts.Shown.Any(IsNotice));
                AssertOpensOnly(Current(main), vault);
            }
            else
            {
                Assert.DoesNotContain(Current(main).Toasts.Shown, IsNotice);
            }
        });

    private static SecretField Draft(ShellViewModel shell, AppVaultSession vault)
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
        var notice = Assert.Single(shell.Toasts.Shown, IsNotice);
        notice.ActCommand.Press();
        Rendering.WindowInput.Drain();
        Assert.Same(vault, shell.VaultInView.Session);
        Assert.Equal("example", shell.EntriesInView!.Detail!.Title);
        Assert.DoesNotContain(shell.Toasts.Shown, IsNotice);
    }

    private static bool IsNotice(Toast notice) => notice.Message == Resources.UseText.ChangesNotSavedAtLock("example");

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
