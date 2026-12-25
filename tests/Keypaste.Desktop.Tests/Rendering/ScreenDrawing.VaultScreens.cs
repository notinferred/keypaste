using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Keypaste.Core.Tests.HardwareKeys;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Desktop.Views.Vaults;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// The vault screens' drawn states, A01 to A05 and the lock's 111 to 115, each seeded with the drawing's own data: a home folder written
/// as ~, the drawing's vault and file names, and its clock at 09:12.
/// </summary>
internal static partial class ScreenDrawing
{
    /// <summary>The vault screens' drawn states, by the IDs <see cref="DrawVaultScreenStates"/> writes.</summary>
    internal static readonly string[] VaultScreenStates =
    [
        "111-lock", "112-lock-keys", "113-lock-waiting", "115-lock-wrong",
        "A01-unlock-password--rest", "A01-unlock-password--typing", "A01-unlock-password--unlocking", "A01-unlock-password--wrong-password",
        "A01-unlock-password--key-menu", "A01-unlock-password--key-file-remembered", "A01-unlock-password--key-file-missing",
        "A01-unlock-password--hardware-key-remembered", "A01-unlock-password--hardware-key-touch", "A01-unlock-password--locked-idle",
        "A01-unlock-password--locked-from-terminal", "A01-unlock-password--file-dragged", "A01-unlock-password--file-new",
        "A01-unlock-password--file-left-unopened",
        "A02-vault-upgrade-ask--ask", "A02-vault-upgrade-ask--upgrading", "A02-vault-upgrade-ask--failed",
        "A03-vault-screen--create", "A03-vault-screen--files-found", "A03-vault-screen--ready", "A03-vault-screen--mismatch",
        "A03-vault-screen--creating", "A03-vault-screen--create-from-files",
        "A04-restore-backup--choose", "A04-restore-backup--backups-menu", "A04-restore-backup--key-file-remembered",
        "A04-restore-backup--checking", "A04-restore-backup--refused", "A04-restore-backup--confirm",
        "A05-several-vaults--locked-in-window", "A05-several-vaults--vault-menu", "A05-several-vaults--wrong-password",
    ];

    // The drawings' clock: the vault locked at 09:12, read in UTC so every machine shows the same time.
    private static readonly DateTimeOffset _vaultScreenNow = new(2026, 12, 17, 9, 12, 0, TimeSpan.Zero);

    // The pass the vault screens are drawn in: the window's width and scale, and the check each state gets once drawn (StateChecks).
    private static (int Width, double Scaling, Action<Window, string>? Check) _vaultPass = (_width, 1, null);

    /// <summary>
    /// The vault screens' drawn states, each under its state ID, from a home folder of their own written as ~, in a window
    /// <paramref name="width"/> wide at <paramref name="scaling"/>, each state handed to <paramref name="check"/> once drawn.
    /// </summary>
    internal static void DrawVaultScreenStates(string output, int width = _width, double scaling = 1, Action<Window, string>? check = null)
    {
        var home = Directory.CreateTempSubdirectory("keypaste-vault-screens-").FullName;
        var userProfile = Environment.GetEnvironmentVariable("HOME");
        _vaultPass = (width, scaling, check);

        try
        {
            // The screens write the home folder as ~, read from HOME on macOS and Linux, so the drawing's ~/Documents is this folder's.
            Environment.SetEnvironmentVariable("HOME", home);
            var vaults = new VaultScreenFiles(home);
            DrawLockStates(vaults, output);
            DrawKeyStates(vaults, output);
            DrawHandedStates(vaults, output);
            DrawUpgradeStates(vaults, output);
            DrawCreateStates(home, output);
            Environment.SetEnvironmentVariable("HOME", home);
            DrawRestoreStates(vaults, output);
            DrawLockedInWindow(vaults, output);
        }
        finally
        {
            _vaultPass = (_width, 1, null);
            Environment.SetEnvironmentVariable("HOME", userProfile);
            Directory.Delete(home, recursive: true);
        }
    }

    /// <summary>The drawings' files: Personal vault in ~/Documents, with its key file in ~/Keys, and Work in ~/Downloads.</summary>
    private sealed class VaultScreenFiles
    {
        internal VaultScreenFiles(string home)
        {
            Home = home;
            var documents = Directory.CreateDirectory(Path.Combine(home, "Documents")).FullName;
            Personal = Path.Combine(documents, "Personal.kdbx");
            Keyfile = Path.Combine(Directory.CreateDirectory(Path.Combine(home, "Keys")).FullName, "Personal.keyx");
            Work = Path.Combine(Directory.CreateDirectory(Path.Combine(home, "Downloads")).FullName, "Work.kdbx");
            File.WriteAllText(Keyfile, "drawn key file");

            foreach (var path in new[] { Work })
            {
                using var vault = ClaimedVault.Create(path, _master);
                vault.Save();
            }

            // Personal holds what the restore's confirmation draws, 341 items and 3 projects, and was written today at 09:05.
            using (var vault = ClaimedVault.Create(Personal, _master))
            {
                foreach (var project in new[] { "api", "site", "worker" })
                {
                    Assert.True(ProjectTag.TryFor(project, EnvProfileNames.Default, out var tag, out _));
                    vault.CreateEntry(new VaultEntry { Title = $".env.{project}" }, [new FieldWrite("PORT", "8080", Protect: false, Type: FieldType.Text)], [tag]);
                }

                for (var i = 1; i <= 338; i++)
                {
                    vault.AddEntry(new VaultEntry { Title = $"site{i}.example", Username = "sam", Password = $"Kq{i}-v9!Qe7#Lw2@Rz5" });
                }

                vault.Save();
            }

            // The drawings' backups, the oldest damaged; with them each foot offers Restore a backup….
            var backups = Directory.CreateDirectory(Core.VaultBackups.DirectoryFor(Personal)).FullName;
            foreach (var stamp in new[] { "20261216T194700Z", "20261215T080200Z", "20261211T173000Z" })
            {
                File.Copy(Personal, Path.Combine(backups, $"Personal.{stamp}.kdbx"));
            }

            File.WriteAllText(Path.Combine(backups, "Personal.20261202T101400Z.kdbx"), "damaged");
            File.SetLastWriteTimeUtc(Personal, new DateTime(2026, 12, 17, 9, 5, 0, DateTimeKind.Utc));
        }

        internal string Home { get; }

        internal string Personal { get; }

        internal string Keyfile { get; }

        internal string Work { get; }

        /// <summary>Makes <paramref name="path"/> the one vault this computer opened, with the key it used last.</summary>
        internal void Remember(string path, string? keyfile = null, int? slot = null) =>
            Core.Recent.RecentVaults.Save(KeypasteHome.RecentPath(Home), [new Core.Recent.RecentVault(path, _vaultScreenNow, keyfile, slot)]);
    }

    /// <summary>Shows a window in front at the pass's width and scale, as a person sees it once it is up: activated, so a field with the keyboard draws its caret.</summary>
    private static MainWindow ShowInFront(Control content)
    {
        var window = new MainWindow { Width = _vaultPass.Width, Height = _height };
        window.FindControl<ContentControl>("Root")!.Content = content;
        window.Show();

        if (_vaultPass.Scaling != 1)
        {
            window.SetRenderScaling(_vaultPass.Scaling);
        }

        window.Activate();
        WindowInput.Drain();
        return window;
    }

    /// <summary>Draws a vault screen's state under its ID, then hands it to the pass's check.</summary>
    private static void SaveState(Window window, string output, string id)
    {
        Save(window, output, id);
        _vaultPass.Check?.Invoke(window, id);
    }

    private static ManualClock VaultScreenClock() => new(_vaultScreenNow) { Zone = TimeZoneInfo.Utc };

    private static AppVaultSession VaultScreenSession(VaultScreenFiles files, SoftwareYubiKey? device = null, IQuickUnlockKeys? quickUnlock = null) =>
        new(CheapKeyDerivation.Policy, VaultScreenClock(), TimeSpan.FromMinutes(30), files.Home, hardwareKeys: device, quickUnlock: quickUnlock);

    private static void TypeInto(UnlockViewModel unlock, int count)
    {
        for (var i = 0; i < count; i++)
        {
            unlock.Type('x');
        }
    }

    /// <summary>The lock at rest, typing, unlocking and refused, why it locked, and the lock with Touch ID (111, 115) and with requests waiting (113).</summary>
    private static void DrawLockStates(VaultScreenFiles files, string output)
    {
        files.Remember(files.Personal);

        // A hardware key is plugged in, so Use a key offers both kinds, as the drawing's menu does.
        using (var session = VaultScreenSession(files, new SoftwareYubiKey(new byte[20])))
        using (var unlock = new UnlockViewModel(session, files.Home, new FakeVaultFilePicker(), () => { }))
        {
            var window = ShowInFront(new UnlockView { DataContext = unlock });
            SaveState(window, output, "A01-unlock-password--rest");
            TypeInto(unlock, 9);
            SaveState(window, output, "A01-unlock-password--typing");
            SetDrawnState(unlock, nameof(unlock.Busy), true);
            SaveState(window, output, "A01-unlock-password--unlocking");
            SetDrawnState(unlock, nameof(unlock.Busy), false);
            unlock.Type('x');
            Wait(unlock.UnlockAsync());
            Assert.True(unlock.IsPasswordRefused);
            SaveState(window, output, "A01-unlock-password--wrong-password");
            unlock.ClearPassword();
            TypeInto(unlock, 9);
            OpenKeyMenu(window, output, "A01-unlock-password--key-menu");
            window.Close();
        }

        foreach (var (reason, id) in new[] { (VaultLockReason.Idle, "A01-unlock-password--locked-idle"), (VaultLockReason.Requested, "A01-unlock-password--locked-from-terminal") })
        {
            using var session = VaultScreenSession(files);
            using var unlock = new UnlockViewModel(session, files.Home, new FakeVaultFilePicker(), () => { }, lockedBy: reason);
            var window = ShowInFront(new UnlockView { DataContext = unlock });
            SaveState(window, output, id);
            window.Close();
        }

        files.Remember(files.Personal);

        using (var session = VaultScreenSession(files))
        using (var unlock = new UnlockViewModel(session, files.Home, new FakeVaultFilePicker(), () => { }))
        {
            var window = ShowInFront(new UnlockView { DataContext = unlock });
            var clock = VaultScreenClock();
            var waiting = new WaitingToUnlock(clock);
            var vault = VaultIdentity.Of(files.Home, files.Personal);
            // Oldest first, as the list shows them: asked 33, 14 and 7 seconds ago, so 12, 31 and 38 seconds are left, as 113 draws.
            waiting.TryAdd(UnlockWaitKind.Agent, "Claude Code", vault, "DATABASE_URL", out _);
            clock.Advance(TimeSpan.FromSeconds(19));
            waiting.TryAdd(UnlockWaitKind.Browser, "Chrome", vault, "fill github.com", out _);
            clock.Advance(TimeSpan.FromSeconds(7));
            waiting.TryAdd(UnlockWaitKind.Terminal, "Terminal", vault, "run in keypaste-services", out _);
            clock.Advance(TimeSpan.FromSeconds(7));
            unlock.ShowWaiting(waiting.Waiting, clock.GetUtcNow());
            unlock.Sleep();
            SaveState(window, output, "113-lock-waiting");
            window.Close();
        }

        using (var session = VaultScreenSession(files, quickUnlock: new FakeQuickUnlockKeys(MachineQuickUnlock.TouchIdName)))
        {
            session.TurnedOnEarlier(files.Personal);

            using (var master = TempVault.Secret(_master))
            {
                Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(files.Personal, master.Value));
            }

            Assert.True(session.CanResume(session.VaultPath));
            session.Lock(VaultLockReason.Manual);
            using var unlock = new UnlockViewModel(session, files.Home, new FakeVaultFilePicker(), () => { });
            var window = ShowInFront(new UnlockView { DataContext = unlock });
            TypeInto(unlock, 9);
            SaveState(window, output, "111-lock");
            unlock.Type('x');
            Wait(unlock.UnlockAsync());
            SaveState(window, output, "115-lock-wrong");
            window.Close();
        }
    }

    /// <summary>A remembered key file, found and missing, a remembered hardware key and its touch, and both keys while the touch waits (112).</summary>
    private static void DrawKeyStates(VaultScreenFiles files, string output)
    {
        files.Remember(files.Personal, files.Keyfile);

        using (var session = VaultScreenSession(files))
        using (var unlock = new UnlockViewModel(session, files.Home, new FakeVaultFilePicker(), () => { }))
        {
            var window = ShowInFront(new UnlockView { DataContext = unlock });
            TypeInto(unlock, 9);
            SaveState(window, output, "A01-unlock-password--key-file-remembered");
            window.Close();
        }

        File.Move(files.Keyfile, files.Keyfile + ".kept");
        files.Remember(files.Personal, files.Keyfile);

        using (var session = VaultScreenSession(files))
        using (var unlock = new UnlockViewModel(session, files.Home, new FakeVaultFilePicker(), () => { }))
        {
            var window = ShowInFront(new UnlockView { DataContext = unlock });
            TypeInto(unlock, 9);
            SaveState(window, output, "A01-unlock-password--key-file-missing");
            window.Close();
        }

        File.Move(files.Keyfile + ".kept", files.Keyfile);

        var device = new SoftwareYubiKey(new byte[20]) { NeverTouched = true };
        files.Remember(files.Personal, slot: 2);

        using (var session = VaultScreenSession(files, device))
        using (var unlock = new UnlockViewModel(session, files.Home, new FakeVaultFilePicker(), () => { }, UiThread.Post))
        {
            var window = ShowInFront(new UnlockView { DataContext = unlock });
            TypeInto(unlock, 9);
            SaveState(window, output, "A01-unlock-password--hardware-key-remembered");
            var unlocking = unlock.UnlockAsync();
            Eventually.Holds(() => { WindowInput.Drain(); return unlock.IsWaitingForTouch; }, TimeSpan.FromSeconds(10), "the unlock never waited for a touch");
            SaveState(window, output, "A01-unlock-password--hardware-key-touch");
            unlock.CancelTouchCommand.Press();
            Wait(unlocking);
            window.Close();
        }

        files.Remember(files.Personal, files.Keyfile, 2);

        using (var session = VaultScreenSession(files, device))
        using (var unlock = new UnlockViewModel(session, files.Home, new FakeVaultFilePicker(), () => { }, UiThread.Post))
        {
            var window = ShowInFront(new UnlockView { DataContext = unlock });
            TypeInto(unlock, 12);
            var unlocking = unlock.UnlockAsync();
            Eventually.Holds(() => { WindowInput.Drain(); return unlock.IsWaitingForTouch; }, TimeSpan.FromSeconds(10), "the unlock never waited for a touch");
            SaveState(window, output, "112-lock-keys");
            unlock.CancelTouchCommand.Press();
            Wait(unlocking);
            window.Close();
        }
    }

    /// <summary>A vault file dragged over the lock, a file this computer hasn't opened, and one handed over while a password was typed.</summary>
    private static void DrawHandedStates(VaultScreenFiles files, string output)
    {
        files.Remember(files.Personal);

        using var session = VaultScreenSession(files);
        using var unlock = new UnlockViewModel(session, files.Home, new FakeVaultFilePicker(), () => { });
        var view = new UnlockView { DataContext = unlock };
        var window = ShowInFront(view);

        using (var dragged = WindowDrag.Files(files.Work))
        {
            // Where the drawing's pointer stands: its caption starts 12 right of and under it, at 700, 600.
            WindowDrag.Over(window, new Avalonia.Point(688, 588), dragged);
            SaveState(window, output, "A01-unlock-password--file-dragged");
        }

        window.Close();
        view = new UnlockView { DataContext = unlock };
        window = ShowInFront(view);

        TypeInto(unlock, 5);
        unlock.TakeHanded(files.Work);
        SaveState(window, output, "A01-unlock-password--file-left-unopened");
        unlock.ClearPassword();
        unlock.TakeHanded(files.Work);
        SaveState(window, output, "A01-unlock-password--file-new");
        window.Close();
    }

    /// <summary>The one-time upgrade ask, upgrading, and its save refused, which keeps the ask with Try again.</summary>
    private static void DrawUpgradeStates(VaultScreenFiles files, string output)
    {
        files.Remember(files.Personal);

        using var session = VaultScreenSession(files);
        using var unlock = new UnlockViewModel(session, files.Home, new FakeVaultFilePicker(), () => { });
        var window = ShowInFront(new UnlockView { DataContext = unlock });
        SetDrawnState(unlock, nameof(unlock.UpgradeAsk), Core.Upgrades.UpgradeNotice.Ask(files.Personal));
        SaveState(window, output, "A02-vault-upgrade-ask--ask");
        SetDrawnState(unlock, nameof(unlock.Busy), true);
        SaveState(window, output, "A02-vault-upgrade-ask--upgrading");
        SetDrawnState(unlock, nameof(unlock.Busy), false);
        SetDrawnState(unlock, nameof(unlock.UpgradeFailed), true);
        SaveState(window, output, "A02-vault-upgrade-ask--failed");
        window.Close();
    }

    /// <summary>The vault screen: the create form it opens on with no KeePass file found, its states, and the files found first.</summary>
    private static void DrawCreateStates(string home, string output)
    {
        // A computer that has opened no vault: a home of its own, whose ~/Documents holds no vault yet.
        var fresh = Directory.CreateDirectory(Path.Combine(home, "fresh")).FullName;
        Environment.SetEnvironmentVariable("HOME", fresh);
        var empty = Directory.CreateDirectory(Path.Combine(fresh, "nothing-opened")).FullName;
        var created = Path.Combine(Directory.CreateDirectory(Path.Combine(fresh, "Documents")).FullName, "Personal.kdbx");
        home = fresh;
        var picker = new FakeVaultFilePicker();

        using (var session = new AppVaultSession(CheapKeyDerivation.Policy, VaultScreenClock(), home: empty))
        using (var creating = new UnlockViewModel(session, empty, picker, () => { }))
        {
            var window = ShowInFront(new UnlockView { DataContext = creating });
            creating.BeginCreate(created);
            TypeNewAndConfirm(creating, 16, 0);
            SaveState(window, output, "A03-vault-screen--create");
            TypeNewAndConfirm(creating, 0, 16);
            SaveState(window, output, "A03-vault-screen--ready");
            SetDrawnState(creating, nameof(creating.Busy), true);
            SaveState(window, output, "A03-vault-screen--creating");
            SetDrawnState(creating, nameof(creating.Busy), false);
            creating.ConfirmInput.Backspace();
            Wait(creating.CreateAsync());
            Assert.True(creating.IsError);
            SaveState(window, output, "A03-vault-screen--mismatch");
            window.Close();
        }

        var dropbox = Directory.CreateDirectory(Path.Combine(home, "Dropbox", "KeePass")).FullName;
        var found = new[] { Path.Combine(dropbox, "Personal.kdbx"), Path.Combine(home, "Documents", "Work.kdbx") };
        foreach (var path in found)
        {
            using var vault = ClaimedVault.Create(path, _master);
            vault.Save();
        }

        var ini = Path.Combine(empty, "keepassxc.ini");
        File.WriteAllText(ini, $"[General]\nLastActiveDatabase={found[0].Replace('\\', '/')}\nLastDatabases={string.Join(",", found.Select(path => path.Replace('\\', '/')))}\n");

        using (var session = new AppVaultSession(CheapKeyDerivation.Policy, VaultScreenClock(), home: empty))
        using (var opening = new UnlockViewModel(session, empty, picker, () => { }, keePassXcConfigs: () => [ini]))
        {
            var window = ShowInFront(new UnlockView { DataContext = opening });
            SaveState(window, output, "A03-vault-screen--files-found");
            opening.BeginCreate(created);
            TypeNewAndConfirm(opening, 16, 0);
            SaveState(window, output, "A03-vault-screen--create-from-files");
            window.Close();
        }
    }

    private static void TypeNewAndConfirm(UnlockViewModel unlock, int news, int confirms)
    {
        for (var i = 0; i < news; i++)
        {
            unlock.TypeNew("q7#Vt2!pZr9@Lm4x"[i % 16]);
        }

        for (var i = 0; i < confirms; i++)
        {
            unlock.TypeConfirm("q7#Vt2!pZr9@Lm4x"[i % 16]);
        }
    }

    /// <summary>Restoring a backup: choosing one, its menu, with the key file used last, checking, refused, and the confirmation.</summary>
    private static void DrawRestoreStates(VaultScreenFiles files, string output)
    {
        foreach (var keyfile in new[] { null, files.Keyfile })
        {
            files.Remember(files.Personal, keyfile);
            using var session = VaultScreenSession(files);
            using var unlock = new UnlockViewModel(session, files.Home, new FakeVaultFilePicker(), () => { });
            var window = ShowInFront(new UnlockView { DataContext = unlock });
            unlock.StartRestoreCommand.Press();
            var restore = unlock.Restore!;

            if (keyfile is not null)
            {
                TypeIntoRestore(restore, 9);
                SaveState(window, output, "A04-restore-backup--key-file-remembered");
                window.Close();
                continue;
            }

            // Opened as a person opens it, the keyboard on it once the form has settled, so the list draws open over the form.
            WindowInput.Drain();
            var list = window.GetVisualDescendants().OfType<ComboBox>().Single(control => control.Name == "BackupList");
            list.Focus(Avalonia.Input.NavigationMethod.Pointer);
            list.IsDropDownOpen = true;
            WindowInput.Drain();
            SaveState(window, output, "A04-restore-backup--backups-menu");
            list.IsDropDownOpen = false;
            // A copy chosen, the person goes back to the password to type it.
            window.GetVisualDescendants().OfType<Keypaste.Desktop.Controls.MaskedInput>().Single(field => field.Name == "BackupPassword").Focus(Avalonia.Input.NavigationMethod.Pointer);
            WindowInput.Drain();
            TypeIntoRestore(restore, 9);
            SaveState(window, output, "A04-restore-backup--choose");
            SetDrawnState(restore, nameof(restore.Busy), true);
            SaveState(window, output, "A04-restore-backup--checking");
            SetDrawnState(restore, nameof(restore.Busy), false);
            Wait(restore.CheckAsync());
            Assert.True(restore.IsError);
            SaveState(window, output, "A04-restore-backup--refused");

            foreach (var c in _master)
            {
                restore.Type(c);
            }

            Wait(restore.CheckAsync());
            Assert.True(restore.IsConfirming, restore.Message);
            SaveState(window, output, "A04-restore-backup--confirm");
            window.Close();
        }
    }

    private static void TypeIntoRestore(RestoreBackupViewModel restore, int count)
    {
        for (var i = 0; i < count; i++)
        {
            restore.Type('x');
        }
    }

    /// <summary>A second vault locked in the main window, and its wrong password.</summary>
    private static void DrawLockedInWindow(VaultScreenFiles files, string output)
    {
        var clock = VaultScreenClock();
        var workVault = Path.Combine(Path.GetDirectoryName(files.Personal)!, "Work.kdbx");
        using (var vault = ClaimedVault.Create(workVault, _master))
        {
            vault.Save();
        }

#pragma warning disable CA2000
        using var vaults = new OpenVaults(
            new AppVaultSession(CheapKeyDerivation.Policy, clock, home: files.Home),
            () => new AppVaultSession(CheapKeyDerivation.Policy, clock, home: files.Home),
            (open, session) => new AppAuthority(session, approverOverride: null, () => new NobodyToAsk(), turns: open.Turns, otherKeys: () => open.KeysBesides(session), pairings: open.Pairings));
#pragma warning restore CA2000
        var work = vaults.Add(workVault);

        using (var master = TempVault.Secret(_master))
        {
            Assert.Equal(UnlockOutcome.Opened, vaults.InView.Session.TryUnlock(files.Personal, master.Value));
            Assert.Equal(UnlockOutcome.Opened, work.Session.TryUnlock(workVault, master.Value));
        }

        using var shell = new ShellViewModel(vaults.InView.Session, files.Home, vaults.InView.Authority, clipboard: new FakeClipboard(), clock: clock, picker: new FakeVaultFilePicker()) { Vaults = vaults };
        var window = ShowInFront(new ShellView { DataContext = shell });
        vaults.LockAlone(work);
        clock.Advance(TimeSpan.FromSeconds(1));
        shell.ShowVaultFromMenuCommand.Execute(shell.VaultMenuRows.Single(row => row.Title == "Work"));
        var locked = Assert.IsType<LockedVaultViewModel>(shell.Content).Unlock;
        SaveState(window, output, "A05-several-vaults--locked-in-window");

        // Where the rail stands in for the sidebar there is no vault heading, so the state is the locked vault beside the rail.
        if (shell.ShowsRail)
        {
            Assert.True(window.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "Rail").IsEffectivelyVisible);
            SaveState(window, output, "A05-several-vaults--vault-menu");
        }
        else
        {
            SaveMenu(window, "VaultHeading", output, "A05-several-vaults--vault-menu", _vaultPass.Check);
        }

        TypeInto(locked, 10);
        Wait(locked.UnlockAsync());
        SaveState(window, output, "A05-several-vaults--wrong-password");
        window.Close();
    }

    /// <summary>The Use a key menu open under the password.</summary>
    private static void OpenKeyMenu(Window window, string output, string id)
    {
        var button = window.GetVisualDescendants().OfType<Button>().FirstOrDefault(control => control.Name == "UseAKey" && control.IsEffectivelyVisible);
        if (button is null)
        {
            return;
        }

        var (menu, _) = Menus.Open(button);
        SaveState(window, output, id);
        menu.Hide();
        WindowInput.Drain();
        Menus.WaitOutTheExit(menu);
    }
}
