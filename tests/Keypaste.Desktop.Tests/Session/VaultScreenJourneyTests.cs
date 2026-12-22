using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.VisualTree;
using Keypaste.Core.Home;
using Keypaste.Core.Settings;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Desktop.Views.Vaults;
using Xunit;
using static Keypaste.Desktop.Tests.Session.JourneyDriver;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// The vault screen as <see cref="App.Launch"/> composes it on a computer that has opened no vault: only what keypaste can't work
/// without. With no KeePass file found it is the create form at once, Open a file… and the terms of use at its foot; with files found
/// they come first, then Create a vault. No tour, no terms step, no unlock-method step and no terminal step: a new vault starts with its
/// password alone, the terms are linked and never agreed to here, and Help has no tour.
/// </summary>
/// <remarks>
/// Each test keeps the preferences in a home of its own; the app's vaults are the process's home, so these take turns with the other
/// tests that launch it there and start from a home that has opened no vault.
/// </remarks>
[Collection(nameof(ProcessHomeAccount))]
[Trait("Level", "UI")]
public sealed class VaultScreenJourneyTests
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    [Fact]
    public Task With_no_KeePass_file_found_the_screen_is_the_create_form_and_creating_opens_the_vault_and_agrees_to_nothing() =>
        HeadlessSession.On(async () =>
        {
            using var home = new TempHome();
            NoVaultOpenedHere();
            var preferences = new DesktopPreferences(home.Path);
            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            Attach(lifetime);
            using var app = new App
            {
                KeyDerivation = CheapKeyDerivation.Policy,
                Preferences = preferences,
                KeePassXcConfigs = () => [],
                Pickers = _ => new FakeVaultFilePicker { NewPath = home.FreeVaultPath },
            };
            app.Launch(lifetime);
            var main = lifetime.MainWindow!;
            main.Show();

            var unlock = UnlockOf(main);
            var first = Assert.IsType<FirstRunViewModel>(unlock.FirstRun);
            Assert.Equal(FirstRunStep.Form, first.Step);
            Assert.True(unlock.IsCreating, "the screen with no KeePass file found was not the create form");
            WindowInput.Drain();
            Assert.True(Named<MaskedInput>(main, "NewPassword").IsEffectivelyVisible);
            Assert.DoesNotContain(main.GetVisualDescendants().OfType<Button>(), button => button.Name is "CancelCreate" or "OpenAnotherVault" && button.IsEffectivelyVisible);
            Assert.True(Named<Button>(main, "OpenAFile").IsEffectivelyVisible, "Open a file… was not at the foot");
            Assert.True(Named<Button>(main, "ReadTerms").IsEffectivelyVisible, "the terms of use were not linked at the foot");
            Assert.DoesNotContain(main.GetVisualDescendants().OfType<ToggleSwitch>(), toggle => toggle.IsEffectivelyVisible);
            Assert.DoesNotContain(main.GetVisualDescendants().OfType<CheckBox>(), box => box.IsEffectivelyVisible);

            // Created where the person chose, with the password alone, and the vault shows at once.
            await unlock.ChangeLocationCommand.ExecuteAsync(null);
            Assert.Equal(Path.GetFileNameWithoutExtension(home.FreeVaultPath), unlock.NewVaultTitle);
            TypeNew(unlock, TempHome.Password);
            Press(main, Named<Button>(main, "Create"));

            var shell = await Until(() => Shell(main));
            Assert.True(File.Exists(home.FreeVaultPath));
            Assert.Null(preferences.Current.TermsAgreed);
            Assert.Null(AppSettings.Load(KeypasteHome.SettingsPath(home.Path)).TermsAgreed);
            Assert.Null(Core.Recent.RecentVaults.Load(KeypasteHome.RecentPath(Environment.GetEnvironmentVariable(KeypasteHome.EnvironmentVariable)))
                .Single(vault => string.Equals(vault.Path, home.FreeVaultPath, StringComparison.Ordinal)).KeyfilePath);
            Assert.DoesNotContain(app.Menus!.Menus.SelectMany(menu => menu.Entries).OfType<AppCommand>(), command => command.Header.Contains("tour", StringComparison.OrdinalIgnoreCase));

            // A computer that has opened a vault shows the lock, not the vault screen.
            await app.Vaults!.LockAllAsync(VaultLockReason.Manual);
            var locked = await Until(() => (Root(main) as UnlockView)?.DataContext as UnlockViewModel);
            Assert.Null(locked.FirstRun);
            Assert.Equal(home.FreeVaultPath, locked.SelectedPath);
        });

    [Fact]
    public Task With_KeePass_files_found_they_come_first_then_Create_and_one_opens_on_its_password() =>
        HeadlessSession.On(async () =>
        {
            using var home = new TempHome();
            using var found = new TempVault();
            NoVaultOpenedHere();
            var ini = Path.Combine(home.Path, "keepassxc.ini");
            File.WriteAllText(ini, $"[General]\nLastDatabases={found.Path_.Replace(@"\", @"\\", StringComparison.Ordinal)}\n");
            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            Attach(lifetime);
            using var app = new App
            {
                KeyDerivation = CheapKeyDerivation.Policy,
                Preferences = new DesktopPreferences(home.Path),
                KeePassXcConfigs = () => [ini],
                Pickers = _ => new FakeVaultFilePicker { NewPath = home.FreeVaultPath },
            };
            app.Launch(lifetime);
            var main = lifetime.MainWindow!;
            main.Show();

            var unlock = UnlockOf(main);
            var first = Assert.IsType<FirstRunViewModel>(unlock.FirstRun);
            Assert.Equal(FirstRunStep.Choose, first.Step);
            Assert.False(unlock.IsCreating);
            WindowInput.Drain();
            Assert.True(Named<ListBox>(main, "KeePassXcList").IsEffectivelyVisible);
            Assert.True(Named<Button>(main, "CreateVault").IsEffectivelyVisible);
            Assert.True(Named<Button>(main, "OpenAFile").IsEffectivelyVisible);
            Assert.True(Named<Button>(main, "ReadTerms").IsEffectivelyVisible);

            // Create a vault, then Back to the files found, which forgets what was typed.
            Press(main, Named<Button>(main, "CreateVault"));
            Assert.True(unlock.IsCreating);
            WindowInput.Drain();
            Assert.True(Named<Button>(main, "CancelCreate").IsEffectivelyVisible, "the create form offered no Back to the files found");
            TypeNew(unlock, TempHome.Password);
            Press(main, Named<Button>(main, "CancelCreate"));
            Assert.Equal(FirstRunStep.Choose, first.Step);
            Assert.False(unlock.IsCreating);
            Assert.Equal(0, unlock.NewMaskedLength);

            first.SelectedKeePassXc = first.KeePassXc[0];
            Assert.Equal(FirstRunStep.Form, first.Step);
            Assert.Equal(found.Path_, unlock.SelectedPath);
            foreach (var c in TempVault.Password)
            {
                unlock.Type(c);
            }

            await unlock.UnlockAsync();
            await Until(() => Shell(main));
        });

    /// <summary>Empties the process home's list of vaults opened here, as on a computer that has opened none.</summary>
    internal static void NoVaultOpenedHere() =>
        Core.Recent.RecentVaults.Save(KeypasteHome.RecentPath(Environment.GetEnvironmentVariable(KeypasteHome.EnvironmentVariable)), []);

    [Fact]
    public Task Open_a_file_from_the_create_form_opens_the_file_and_Back_returns_to_the_create_form() =>
        HeadlessSession.On(async () =>
        {
            using var home = new TempHome();
            using var file = new TempVault();
            using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: home.Path);
            using var unlock = new UnlockViewModel(session, home.Path, new FakeVaultFilePicker { ExistingPath = file.Path_ }, () => { });
            var first = unlock.FirstRun!;
            Assert.True(unlock.IsCreating);
            Assert.False(unlock.OffersBackFromCreate);
            Assert.True(unlock.OffersOpenAFile);

            await first.ChooseFileCommand.ExecuteAsync(null);
            Assert.False(unlock.IsCreating);
            Assert.True(unlock.ShowsOpenFile);
            Assert.Equal(file.Path_, unlock.SelectedPath);
            Assert.False(unlock.OffersOpenAFile, "Open a file… stayed at the foot of the form opening a file");

            await first.BackCommand.ExecuteAsync(null);
            Assert.True(unlock.IsCreating, "Back with no files found did not return to the create form");
            Assert.Null(unlock.SelectedPath);
        });

    [Fact]
    public void A_vault_handed_to_the_create_form_opens_on_its_password()
    {
        using var home = new TempHome();
        using var file = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: home.Path);
        using var unlock = new UnlockViewModel(session, home.Path, new FakeVaultFilePicker(), () => { });
        unlock.TypeNew('x');

        Assert.True(unlock.Offer(file.Path_));

        Assert.False(unlock.IsCreating, "a vault handed over left the create form up");
        Assert.True(unlock.ShowsOpenFile);
        Assert.Equal(0, unlock.NewMaskedLength);
    }

    [Fact]
    public async Task Create_refuses_an_empty_or_unmatched_password_before_any_write_and_keeps_what_was_typed()
    {
        using var home = new TempHome();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: home.Path);
        using var unlock = new UnlockViewModel(session, home.Path, new FakeVaultFilePicker(), () => { });
        unlock.BeginCreate(home.FreeVaultPath);

        await unlock.CreateAsync();
        Assert.True(unlock.IsError);
        Assert.False(File.Exists(home.FreeVaultPath));

        foreach (var c in "correct-horse")
        {
            unlock.TypeNew(c);
        }

        Assert.Equal(Strings.StrengthWeak, unlock.NewStrength);
        unlock.TypeConfirm('x');
        await unlock.CreateAsync();
        Assert.True(unlock.IsError);
        Assert.False(File.Exists(home.FreeVaultPath));
        Assert.Equal("correct-horse".Length, unlock.NewMaskedLength);
        Assert.True(unlock.IsCreating);
    }

    private static UnlockViewModel UnlockOf(Window main) => Assert.IsType<UnlockViewModel>(Assert.IsType<UnlockView>(Root(main)).DataContext);

    private static void TypeNew(UnlockViewModel unlock, string password)
    {
        foreach (var c in password)
        {
            unlock.TypeNew(c);
            unlock.TypeConfirm(c);
        }
    }

    private static object? Root(Window main) => main.FindControl<ContentControl>("Root")!.Content;

    private static ShellViewModel? Shell(Window main) => (Root(main) as ShellView)?.DataContext as ShellViewModel;

    private static async Task<T> Until<T>(Func<T?> found)
        where T : class
    {
        T? value = null;
        await Eventually.HoldsAsync(() => { WindowInput.Drain(); return (value = found()) is not null; }, _wait, "the app never reached that state");
        return value!;
    }
}
