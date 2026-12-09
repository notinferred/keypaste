using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Keypaste.Core.Audit;
using Keypaste.Core.Settings;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.Views;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// The tour as <see cref="App.Launch"/> composes it: shown once on this computer, after a vault is created or first opened here,
/// never after an unlock of a vault opened here before, never again on its own after Skip tour or Done, and from Help › Take the tour.
/// </summary>
/// <remarks>Each test keeps the preferences in a home of its own, so whether the tour was seen is that test's alone.</remarks>
[Trait("Level", "UI")]
public sealed class FirstRunTourTests
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public Task Creating_a_vault_shows_the_tour_once_and_Done_names_Help_while_its_later_unlock_shows_none() =>
        HeadlessSession.On(async () =>
        {
            using var home = new TempHome();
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
            await unlock.StartCreateAsync();
            TypeNew(unlock, TempHome.Password);
            await unlock.CreateAsync();

            var shell = await Until(() => Shell(main) is { HasTour: true } shown ? shown : null);
            Assert.True(preferences.Current.TourSeen, "the tour shown on its own was not kept as seen");
            Assert.True(AppSettings.Load(KeypasteHome.SettingsPath(home.Path)).TourSeen, "app.toml does not say the tour was seen");

            var tour = shell.Tour!;
            for (var card = 0; card < TourViewModel.Cards.Count; card++)
            {
                tour.NextCommand.Execute(null);
            }

            Assert.False(shell.HasTour, "Done on the last card left the tour up");
            Assert.Equal([Strings.TourDone], shell.Toasts.Shown.Select(toast => toast.Message));

            await LockAndUnlockAsync(app, main, home.FreeVaultPath);

            var again = await Until(() => Shell(main) is { } rebuilt && rebuilt != shell ? rebuilt : null);
            Assert.False(again.HasTour, "the tour showed again after an unlock of the vault it had already shown for");

            Find(app.Menus!, Strings.TakeTheTour).Run();
            Assert.True(again.HasTour, "Help › Take the tour did not show the tour");
            Assert.Equal(0, again.Tour!.Index);
        });

    [Fact]
    public Task Opening_a_vault_first_shows_the_tour_and_Skip_names_Help_while_an_unlock_of_a_vault_opened_here_before_shows_none() =>
        HeadlessSession.On(async () =>
        {
            using var fixture = new TempVault();
            using var home = new TempHome();
            var preferences = new DesktopPreferences(home.Path);
            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            Attach(lifetime);
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = preferences };
            app.Launch(lifetime);
            var main = lifetime.MainWindow!;
            main.Show();

            var unlock = UnlockOf(main);
            Assert.True(unlock.Offer(fixture.Path_));
            Type(unlock, TempVault.Password);
            await unlock.UnlockAsync();

            var shell = await Until(() => Shell(main) is { HasTour: true } shown ? shown : null);
            shell.Tour!.NextCommand.Execute(null);
            shell.Tour!.SkipCommand.Execute(null);

            Assert.False(shell.HasTour, "Skip tour left the tour up");
            Assert.Equal([Strings.TourSkipped], shell.Toasts.Shown.Select(toast => toast.Message));

            // As a computer that never saw it would be, so only the vault having been opened here before keeps it away.
            preferences.Record(settings => settings with { TourSeen = false });
            await LockAndUnlockAsync(app, main, fixture.Path_);

            var again = await Until(() => Shell(main) is { } rebuilt && rebuilt != shell ? rebuilt : null);
            WindowInput.Drain();
            Assert.False(again.HasTour, "the tour showed after an unlock of a vault opened on this computer before");
        });

    [Fact]
    public Task A_tour_seen_on_this_computer_never_shows_on_its_own_for_another_new_vault() =>
        HeadlessSession.On(async () =>
        {
            using var fixture = new TempVault();
            using var home = new TempHome();
            File.WriteAllText(KeypasteHome.SettingsPath(home.Path), "[[tour]]\nseen = 1\n");
            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            Attach(lifetime);
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = new DesktopPreferences(home.Path) };
            app.Launch(lifetime);
            var main = lifetime.MainWindow!;
            main.Show();

            var unlock = UnlockOf(main);
            Assert.True(unlock.Offer(fixture.Path_));
            Type(unlock, TempVault.Password);
            await unlock.UnlockAsync();

            var shell = await Until(() => Shell(main));
            WindowInput.Drain();
            Assert.False(shell.HasTour, "the tour showed on its own after Skip tour or Done had already ended it on this computer");
        });

    private static async Task LockAndUnlockAsync(App app, Window main, string path)
    {
        await app.Vaults!.LockAllAsync(VaultLockReason.Manual);
        var unlock = await Until(() => (Root(main) as UnlockView)?.DataContext as UnlockViewModel);
        Assert.True(unlock.Offer(path));
        Type(unlock, TempVault.Password);
        await unlock.UnlockAsync();
    }

    private static UnlockViewModel UnlockOf(Window main) => Assert.IsType<UnlockViewModel>(Assert.IsType<UnlockView>(Root(main)).DataContext);

    private static void Type(UnlockViewModel unlock, string password)
    {
        foreach (var c in password)
        {
            unlock.Type(c);
        }
    }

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

    private static void Attach(ClassicDesktopStyleApplicationLifetime lifetime)
    {
        var subscribe = typeof(ClassicDesktopStyleApplicationLifetime).GetMethod(
            "SubscribeGlobalEvents",
            BindingFlags.Instance | BindingFlags.NonPublic);

        Assert.True(subscribe is not null, "Avalonia no longer has SubscribeGlobalEvents; attach the lifetime another way");
        subscribe.Invoke(lifetime, null);
    }

    private static async Task<T> Until<T>(Func<T?> found)
        where T : class
    {
        var deadline = DateTime.UtcNow + _wait;

        while (true)
        {
            if (found() is { } value)
            {
                return value;
            }

            Assert.True(DateTime.UtcNow < deadline, "the app never reached that state");
            WindowInput.Drain();
            await Task.Delay(20, Token);
        }
    }
}
