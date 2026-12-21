using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views;
using Keypaste.Desktop.Views.Shell;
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
    [InlineData(false)]
    [InlineData(true)]
    public Task A_partial_lock_zeros_the_draft_and_waits_for_its_own_unlock(bool editAnchor) =>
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
            vaults.LockAlone(target);
            Rendering.WindowInput.Drain();
            Assert.True(buffer.IsZeroed);
            Assert.IsType<LockedVaultViewModel>(Current(main).Content);
            var after = Current(main);
            Assert.DoesNotContain(after.Toasts.Shown, IsNotice);
            var form = Assert.IsType<LockedVaultViewModel>(after.Content).Unlock;
            await TypeAndUnlockAsync(form);
            await ClosingTheMainWindowTests.Until(() => target.Session.IsUnlocked && after.Content is not LockedVaultViewModel);
            AssertOpensOnly(after, target.Session);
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
