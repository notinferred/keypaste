using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core.Browser;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Recent;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Notifications;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Desktop.Views.Vaults;
using Keypaste.Messages.Requests;
using Xunit;
using static Keypaste.Desktop.Tests.Session.ClosingTheMainWindowTests;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// The app composed by launch, with Touch ID's prompt after the master password still waiting: keypaste isn't handed back to the browser,
/// a request's card stays, and the window's close and the person's lock end the unlock.
/// </summary>
[Trait("Level", "UI")]
public sealed class UnlockAfterPromptInTheAppTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public Task The_browser_is_handed_back_to_after_the_answer_and_not_before() => With(async running =>
    {
        await running.UnlockAsync(running.Form);
        await running.LockAsync();
        _ = running.App.Vaults!.Pairings.ShowAsync(BrowserShow.Unlock, "agents", NewLoginPage.None, "Chrome", CancellationToken.None);
        running.Keys.Response = KeyOutcome.Cancelled;
        await Until(() => running.Keys.Asked == 2 && !running.Form.Busy);
        using var prompt = new HeldPrompt(running.Keys);

        var unlocking = running.UnlockAsync(running.Form);
        await Until(() => prompt.IsUp);
        WindowInput.Drain();

        Assert.Equal(0, running.Hidden);
        Assert.False(running.Session.IsUnlocked);
        prompt.Answer();
        await unlocking;
        await Until(() => running.Hidden == 1);
        Assert.True(running.Session.IsUnlocked);
    });

    [Fact]
    public Task The_unlock_card_stays_with_its_request_waiting_until_the_answer() => With(async running =>
    {
        running.Main.Hide();
        var token = await running.AskAsync(running.Vault);
        await Until(() => running.App.UnlockCard is { IsActive: true });
        var card = running.App.UnlockCard!;
        using var prompt = new HeldPrompt(running.Keys);

        var form = Assert.IsType<UnlockViewModel>(card.DataContext);
        var unlocking = running.UnlockAsync(form);
        await Until(() => prompt.IsUp && form.IsKeepingQuickUnlock);

        Assert.True(card.IsVisible, "the card left while Touch ID still asked");
        Assert.Contains(form.KeepingNote, Words(card));
        Assert.Same(card, Assert.Single(running.Lifetime.Windows, window => window.IsVisible));
        Assert.Equal(UnlockWaitState.Waiting, running.App.WaitingList!.StateOf(token));

        prompt.Answer();
        await unlocking;
        await Until(() => running.App.UnlockCard is null && running.Root is ShellView);
        Assert.Equal(UnlockWaitState.Unlocked, running.App.WaitingList.StateOf(token));
    });

    /// <summary>The vault open beside it is locked from the terminal while Touch ID asks: the vault the answer opens is the one the window then shows, never the unlock screen over an open vault.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_vault_that_opens_after_the_one_beside_it_locked_is_shown(bool card) => With(async running =>
    {
        var acmePath = Path.Combine(running.Fixture.Home, "acme.kdbx");
        File.Copy(running.Fixture.Path_, acmePath);
        await running.UnlockAsync(running.Form);
        var acme = running.App.Vaults!.Add(acmePath);
        UnlockViewModel form;

        if (card)
        {
            running.Main.Hide();
            await running.AskAsync(acmePath);
            await Until(() => running.App.UnlockCard is not null);
            form = Assert.IsType<UnlockViewModel>(running.App.UnlockCard!.DataContext);
        }
        else
        {
            await Until(() => running.Main.IsActive);
            _ = running.App.Vaults.Pairings.ShowAsync(BrowserShow.Unlock, "acme", NewLoginPage.None, "Chrome", CancellationToken.None);
            await Until(() => running.Shell.Content is LockedVaultViewModel);
            form = Assert.IsType<LockedVaultViewModel>(running.Shell.Content).Unlock;
        }

        using var prompt = new HeldPrompt(running.Keys);
        var unlocking = running.UnlockAsync(form, acmePath);
        await Until(() => prompt.IsUp);
        await running.App.Vaults.LockAloneAsync(running.App.Vaults.InView, VaultLockReason.Requested);
        await Until(() => running.Root is UnlockView);
        Assert.Empty(running.App.Vaults.Unlocked);

        prompt.Answer();
        await unlocking;

        await Until(() => running.Root is ShellView);
        Assert.Same(acme.Session, Assert.Single(running.App.Vaults.Unlocked).Session);
        Assert.Same(acme.Session, running.Shell.Anchor);
    });

    [Fact]
    public Task Closing_the_window_while_the_prompt_waits_leaves_the_vault_locked() => With(async running =>
    {
        using var prompt = new HeldPrompt(running.Keys);
        var unlocking = running.UnlockAsync(running.Form);
        await Until(() => prompt.IsUp);

        running.Main.Close();
        await Until(() => running.CanClaim());
        await unlocking;
        prompt.Answer();
        await Until(() => running.Keys.Forgotten > 0);

        Assert.False(running.Session.IsUnlocked);
        Assert.False(running.Session.CanResume(running.Vault));
        Assert.IsType<UnlockView>(running.Root);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task The_persons_lock_reaches_an_unlock_whose_prompt_waits(bool tray) => With(async running =>
    {
        var item = running.App.Tray!.Menu.Items.OfType<NativeMenuItem>().Single(item => item.Header == AppTray.LockHeader);
        using var prompt = new HeldPrompt(running.Keys);
        var unlocking = running.UnlockAsync(running.Form);
        await Until(() => prompt.IsUp);
        running.App.Tray.Refresh();

        Assert.True(item.IsEnabled, "the menu bar offered no Lock while Touch ID asked");
        Assert.Equal("Locked", ((NativeMenuItem)running.App.Tray.Menu.Items[0]).Header);

        if (tray)
        {
            item.Command!.Execute(null);
        }
        else
        {
            running.Main.KeyPressQwerty(PhysicalKey.L, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control);
        }

        await Until(() => running.CanClaim());

        // The prompt is still up, and the screen no longer says to answer it.
        await unlocking;
        WindowInput.Drain();
        Assert.DoesNotContain(running.Form.KeepingNote, Words(running.Main));
        Assert.Contains("Unlock", Words(running.Main));
        Assert.DoesNotContain("Unlocking…", Words(running.Main));

        prompt.Answer();
        await Until(() => running.Keys.Forgotten > 0);
        running.App.Tray.Refresh();

        Assert.Equal((false, false), (running.Session.IsUnlocked, item.IsEnabled));
    });

    /// <summary>The command a terminal runs, in a process of its own, against the app composed by launch: it ends the one unlock it names.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Keypaste_lock_in_a_terminal_ends_an_unlock_whose_prompt_waits(bool beside) => With(async running =>
    {
        var path = running.Vault;
        var session = running.Session;
        var form = running.Form;

        if (beside)
        {
            await running.UnlockAsync(form);
            path = Path.Combine(running.Fixture.Home, "acme.kdbx");
            File.Copy(running.Fixture.Path_, path);
            session = running.App.Vaults!.Add(path).Session;
            _ = running.App.Vaults.Pairings.ShowAsync(BrowserShow.Unlock, "acme", NewLoginPage.None, "Chrome", CancellationToken.None);
            await Until(() => running.Shell.Content is LockedVaultViewModel);
            form = Assert.IsType<LockedVaultViewModel>(running.Shell.Content).Unlock;
        }

        Assert.True(form.Offer(path));
        await UntilListening(running, path);
        using var prompt = new HeldPrompt(running.Keys);
        var unlocking = running.UnlockAsync(form, path);
        await Until(() => prompt.IsUp);

        var (exit, said) = await LockFromTerminalAsync(running, path);

        Assert.Equal((0, $"  ✓ locked {path} · agents paused"), (exit, said));
        Assert.False(session.CanLock);
        var forgotten = running.Keys.Forgotten;
        await unlocking;
        prompt.Answer();
        await Until(() => running.Keys.Forgotten > forgotten);
        Assert.False(session.IsUnlocked);
        Assert.False(session.CanResume(path));
        Assert.Equal(beside, running.Session.IsUnlocked);

        // With nothing asking there is nothing to lock, as before.
        Assert.Equal((0, $"  nothing to lock: no keypaste app using {KeypasteHome.EnvironmentVariable}={running.App.Vaults!.Home} has {path} unlocked"), await LockFromTerminalAsync(running, path));
    });

    /// <summary>A request for a vault whose unlock already asks puts up no second form for it, whose own prompt would ask twice.</summary>
    [Fact]
    public Task A_request_for_a_vault_already_asking_puts_up_no_second_card() => With(async running =>
    {
        var acmePath = Path.Combine(running.Fixture.Home, "acme.kdbx");
        File.Copy(running.Fixture.Path_, acmePath);
        await running.UnlockAsync(running.Form);
        running.App.Vaults!.Add(acmePath);
        _ = running.App.Vaults.Pairings.ShowAsync(BrowserShow.Unlock, "acme", NewLoginPage.None, "Chrome", CancellationToken.None);
        await Until(() => running.Shell.Content is LockedVaultViewModel);
        var form = Assert.IsType<LockedVaultViewModel>(running.Shell.Content).Unlock;
        using var prompt = new HeldPrompt(running.Keys);
        var unlocking = running.UnlockAsync(form, acmePath);
        await Until(() => prompt.IsUp);
        running.Main.Hide();

        var token = await running.AskAsync(acmePath);
        await Until(() => running.App.WaitingList!.StateOf(token) == UnlockWaitState.Waiting);
        WindowInput.Drain();

        Assert.Null(running.App.UnlockCard);
        prompt.Answer();
        await unlocking;
        await Until(() => running.App.WaitingList!.StateOf(token) == UnlockWaitState.Unlocked);
        Assert.Null(running.App.UnlockCard);
    });

    private static Task UntilListening(Running running, string vault) =>
        Until(() => Keypaste.Messages.Ipc.ApproverEndpoint.MayListen(LockedAppEndpoint.NameFor(VaultIdentity.Of(running.App.Vaults!.Home, vault))));

    private static async Task<(int Exit, string Said)> LockFromTerminalAsync(Running running, string vault)
    {
        var program = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "Keypaste.Cli", "release", OperatingSystem.IsWindows() ? "keypaste.exe" : "keypaste"));
        var start = new ProcessStartInfo(program, ["lock", "--vault", vault]) { RedirectStandardError = true, StandardErrorEncoding = System.Text.Encoding.UTF8, CreateNoWindow = true };
        start.Environment[KeypasteHome.EnvironmentVariable] = running.App.Vaults!.Home;
        using var command = Process.Start(start)!;
        var said = command.StandardError.ReadToEndAsync(Token);
        await command.WaitForExitAsync(Token);
        return (command.ExitCode, (await said).TrimEnd());
    }

    private static List<string?> Words(Window window) =>
        [.. window.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(text => text.Text)];

    private static Task With(Func<Running, Task> test) => HeadlessSession.On(async () =>
    {
        using var running = new Running();
        await test(running);
    });

    private sealed class Running : IDisposable
    {
        private readonly AppClaim _claim;

        internal Running()
        {
            Vault = ClosingTheMainWindowTests.Vault(Fixture);
            Assert.True(AppClaim.TryAcquire(Fixture.Home, out var claim));
            _claim = claim;

            // The app's home is every test's, so the unlock screen shows this vault only once it is the recent one there.
            RecentVaults.Save(KeypasteHome.RecentPath(KeypasteHome.Resolve(Environment.GetEnvironmentVariable(KeypasteHome.EnvironmentVariable))), [new RecentVault(Vault, DateTimeOffset.UnixEpoch)]);
            Attach(Lifetime);
            App = new App
            {
                KeyDerivation = CheapKeyDerivation.Policy,
                Preferences = Tray(Fixture, stays: true),
                Claim = claim,
                Notifications = new NoSystemNotifications(),
                QuickUnlockKeys = () => Keys,
                HideApp = () => Hidden++,
            };
            App.Launch(Lifetime);
            Lifetime.ShutdownRequested += (_, e) => e.Cancel = true;
            Main.Show();
        }

        internal TempVault Fixture { get; } = new();

        internal FakeQuickUnlockKeys Keys { get; } = new(MachineQuickUnlock.TouchIdName);

        internal ClassicDesktopStyleApplicationLifetime Lifetime { get; } = new();

        internal App App { get; }

        internal string Vault { get; }

        internal int Hidden { get; private set; }

        internal Window Main => App.Main!;

        internal AppVaultSession Session => App.Vaults!.InView.Session;

        internal object? Root => Main.FindControl<ContentControl>("Root")!.Content;

        internal UnlockViewModel Form => Assert.IsType<UnlockViewModel>(Assert.IsType<UnlockView>(Root).DataContext);

        internal ShellViewModel Shell => Assert.IsType<ShellViewModel>(Assert.IsType<ShellView>(Root).DataContext);

        internal Task UnlockAsync(UnlockViewModel form, string? path = null)
        {
            Session.TurnedOnEarlier(path ?? Vault);
            Assert.True(form.Offer(path ?? Vault));

            foreach (var c in TempVault.Password)
            {
                form.Type(c);
            }

            return form.UnlockAsync();
        }

        internal async Task LockAsync()
        {
            await App.Vaults!.LockAllAsync(VaultLockReason.Manual);
            await Until(() => Root is UnlockView);
        }

        internal async Task<string> AskAsync(string vault)
        {
            var name = LockedAppEndpoint.NameFor(VaultIdentity.Of(KeypasteHome.Resolve(Environment.GetEnvironmentVariable(KeypasteHome.EnvironmentVariable)), vault));

            if (Root is UnlockView)
            {
                Assert.True(Form.Offer(vault));
            }

            await Until(() => Keypaste.Messages.Ipc.ApproverEndpoint.MayListen(name));
            var (token, refusal) = await LockedAppEndpoint.WaitAsync(name, UnlockWaitKind.Agent, "claude-code", "a value", Token);
            Assert.True(token is not null, refusal);
            return token;
        }

        /// <summary>Whether the vault is free for another process to unlock, as it is once a lock has ended its unlock.</summary>
        internal bool CanClaim()
        {
            if (!VaultClaim.TryAcquire(App.Vaults!.Home, Vault, OwnerKind.DesktopApp, out var claim, out _, out _))
            {
                return false;
            }

            claim.Dispose();
            return true;
        }

        public void Dispose()
        {
            App.Dispose();
            Lifetime.Dispose();
            _claim.Dispose();
            Fixture.Dispose();
        }
    }
}
