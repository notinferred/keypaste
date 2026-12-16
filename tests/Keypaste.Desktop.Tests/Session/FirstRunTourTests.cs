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
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.Views;
using Xunit;
using static Keypaste.Desktop.Tests.Session.JourneyDriver;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// First run as <see cref="App.Launch"/> composes it on a computer that has opened no vault: welcome, the tour, the terms, then creating a
/// vault and how it unlocks, and the vault. The terms are linked, never agreed to; the tour never shows on its own after that, only from
/// Help › Take the tour, in the same full-window step.
/// </summary>
/// <remarks>
/// Each test keeps the preferences in a home of its own; the app's vaults are the process's home, so these take turns with the other
/// tests that launch it there and start from a home that has opened no vault.
/// </remarks>
[Collection(nameof(ProcessHomeAccount))]
[Trait("Level", "UI")]
public sealed class FirstRunTourTests
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    [Fact]
    public Task First_run_goes_welcome_tour_terms_create_and_how_it_unlocks_then_the_vault_and_agrees_to_nothing() =>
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
                Pickers = _ => new FakeVaultFilePicker { NewPath = home.FreeVaultPath },
            };
            app.Launch(lifetime);
            var main = lifetime.MainWindow!;
            main.Show();

            var unlock = UnlockOf(main);
            var first = Assert.IsType<FirstRunViewModel>(unlock.FirstRun);
            Assert.Equal(FirstRunStep.Welcome, first.Step);
            WindowInput.Drain();
            Assert.True(Named<Button>(main, "GetStarted").IsEffectivelyVisible);
            Assert.True(Named<Button>(main, "OpenKeePassFile").IsEffectivelyVisible);
            Assert.False(main.GetVisualDescendants().OfType<UnlockForm>().Single(form => form.Name == "Form").IsVisible, "the unlock form showed beside the welcome");

            Press(main, Named<Button>(main, "GetStarted"));
            Assert.Equal(FirstRunStep.Tour, first.Step);
            Assert.Equal(4, TourViewModel.Cards.Count);
            Assert.Equal(Strings.TourAgentTitle, TourViewModel.Cards[1].Title);

            for (var card = 0; card < TourViewModel.Cards.Count; card++)
            {
                Assert.Equal(Strings.Next, first.Tour!.NextLabel);
                first.Tour.NextCommand.Execute(null);
            }

            // The terms step links the terms of use and agrees to nothing: no answer is written, and Continue needs none.
            Assert.Equal(FirstRunStep.Terms, first.Step);
            WindowInput.Drain();
            Assert.True(Named<Button>(main, "ReadTerms").IsEffectivelyVisible);
            Assert.DoesNotContain(main.GetVisualDescendants().OfType<CheckBox>(), box => box.IsEffectivelyVisible);
            Assert.True(Named<Button>(main, "TermsContinue").IsEnabled);
            Press(main, Named<Button>(main, "TermsContinue"));
            Assert.Null(preferences.Current.TermsAgreed);
            Assert.Null(AppSettings.Load(KeypasteHome.SettingsPath(home.Path)).TermsAgreed);

            Assert.Equal(FirstRunStep.Form, first.Step);
            Assert.True(unlock.IsCreatingDetails);
            await unlock.ChangeLocationCommand.ExecuteAsync(null);
            Assert.Equal(Path.GetFileNameWithoutExtension(home.FreeVaultPath), unlock.NewVaultTitle);
            TypeNew(unlock, TempHome.Password);
            unlock.ChooseMethodsCommand.Execute(null);
            Assert.True(unlock.IsChoosingMethods, unlock.Message);
            await unlock.CreateAsync();

            var shell = await Until(() => Shell(main));
            WindowInput.Drain();
            Assert.False(shell.HasTour, "the tour showed again on its own after first run");
            Assert.True(File.Exists(home.FreeVaultPath));
            Assert.Null(AppSettings.Load(KeypasteHome.SettingsPath(home.Path)).TermsAgreed);

            // Help › Take the tour shows the same step over the window, from its first card, and Done ends it.
            Find(app.Menus!, Strings.TakeTheTour).Run();
            Assert.True(shell.HasTour, "Help › Take the tour did not show the tour");
            Assert.Equal(0, shell.Tour!.Index);
            Assert.False(shell.Tour.ShowsBack, "the first card offered Back with no step before it");
            for (var card = 0; card < TourViewModel.Cards.Count; card++)
            {
                shell.Tour!.NextCommand.Execute(null);
            }

            Assert.False(shell.HasTour, "Done on the last card left the tour up");
            Assert.Equal([Strings.TourDone], shell.Toasts.Shown.Select(toast => toast.Message));

            // A computer that has opened a vault shows the lock, not first run.
            await app.Vaults!.LockAllAsync(VaultLockReason.Manual);
            var locked = await Until(() => (Root(main) as UnlockView)?.DataContext as UnlockViewModel);
            Assert.Null(locked.FirstRun);
            Assert.Equal(home.FreeVaultPath, locked.SelectedPath);
        });

    /// <summary>Empties the process home's list of vaults opened here, as on a computer that has opened none.</summary>
    internal static void NoVaultOpenedHere() =>
        Core.Recent.RecentVaults.Save(KeypasteHome.RecentPath(Environment.GetEnvironmentVariable(KeypasteHome.EnvironmentVariable)), []);

    [Fact]
    public Task Back_walks_first_run_back_through_its_steps_and_keeps_the_new_passwords_until_creating_is_left() =>
        HeadlessSession.On(() =>
        {
            using var home = new TempHome();
            using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: home.Path);
            using var unlock = new UnlockViewModel(session, home.Path, new FakeVaultFilePicker(), () => { });
            var first = unlock.FirstRun!;

            first.GetStartedCommand.Execute(null);
            first.Tour!.BackCommand.Execute(null);
            Assert.Equal(FirstRunStep.Welcome, first.Step);

            first.GetStartedCommand.Execute(null);
            first.Tour!.SkipCommand.Execute(null);
            Assert.Equal(FirstRunStep.Terms, first.Step);
            first.BackCommand.Execute(null);
            Assert.Equal(FirstRunStep.Tour, first.Step);
            Assert.True(first.Tour!.IsLast, "Back from the terms did not return to the tour's last card");

            first.Tour.NextCommand.Execute(null);
            first.ContinueCommand.Execute(null);
            unlock.BeginCreate(home.FreeVaultPath);
            TypeNew(unlock, TempHome.Password);
            unlock.ChooseMethodsCommand.Execute(null);
            Assert.True(unlock.IsChoosingMethods);

            unlock.BackFromCreateCommand.Execute(null);
            Assert.True(unlock.IsCreatingDetails);
            Assert.Equal(TempHome.Password.Length, unlock.NewMaskedLength);

            unlock.BackFromCreateCommand.Execute(null);
            Assert.False(unlock.IsCreating);
            Assert.Equal(0, unlock.NewMaskedLength);
            Assert.Equal(FirstRunStep.Terms, first.Step);
            return Task.CompletedTask;
        });

    [Fact]
    public void Creating_moves_on_to_how_it_unlocks_only_once_both_passwords_match()
    {
        using var home = new TempHome();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: home.Path);
        using var unlock = new UnlockViewModel(session, home.Path, new FakeVaultFilePicker(), () => { });
        unlock.BeginCreate(home.FreeVaultPath);

        unlock.ChooseMethodsCommand.Execute(null);
        Assert.False(unlock.IsChoosingMethods);
        Assert.True(unlock.IsError);

        foreach (var c in "correct-horse")
        {
            unlock.TypeNew(c);
        }

        Assert.Equal(Strings.StrengthWeak, unlock.NewStrength);
        unlock.TypeConfirm('x');
        unlock.ChooseMethodsCommand.Execute(null);
        Assert.False(unlock.IsChoosingMethods);
        Assert.True(unlock.IsError);

        unlock.ClearConfirm();
        foreach (var c in "correct-horse")
        {
            unlock.TypeConfirm(c);
        }

        unlock.ChooseMethodsCommand.Execute(null);
        Assert.True(unlock.IsChoosingMethods);
        Assert.False(unlock.WantsKeyfile);
        Assert.False(unlock.WantsHardwareKey);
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

    private static AppCommand Find(AppCommands commands, string header) =>
        commands.Menus.SelectMany(menu => menu.Entries).OfType<AppCommand>().Single(command => command.Header == header);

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
