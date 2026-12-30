using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.VisualTree;
using Keypaste.Core.Browser;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Generator;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Desktop.Views.Vaults;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// Who may bring keypaste in front of an app whose password box has the keyboard: what the person asked for, and never a request of an agent's or
/// a browser's.
/// </summary>
/// <remarks>The system's part is a count here; that macOS then lets keypaste forward shows only in the packaged app.</remarks>
[Trait("Level", "UI")]
public sealed class ComingForwardTests
{
    [Theory]
    [InlineData(AppTray.OpenHeader)]
    [InlineData(AppTray.GenerateHeader)]
    [InlineData(AppTray.SettingsHeader)]
    public Task The_icons_menu_brings_keypaste_forward(string item) => With((running, _) =>
    {
        ClosingTheMainWindowTests.LaunchAndCloseToTray(running.App, running.Lifetime);
        Assert.Equal(0, running.Came);

        ClosingTheMainWindowTests.Item(running.App, item).Command!.Press();
        Assert.True(running.App.Main!.IsVisible);
        Assert.Equal(1, running.Came);
        return Task.CompletedTask;
    });

    /// <summary>On a Mac Open at login passes no flag, so only what the system says as the app runs tells a login from a person's open.</summary>
    [Theory]
    [InlineData(nameof(StartedBy.Open), true, true)]
    [InlineData(nameof(StartedBy.Open), false, true)]
    [InlineData(nameof(StartedBy.Login), true, false)]
    [InlineData(nameof(StartedBy.Login), false, false)]
    [InlineData(nameof(StartedBy.Unknown), true, false)]
    public Task A_start_comes_forward_only_when_the_system_says_it_was_opened(string by, bool tray, bool activate) => With(
        (running, _) =>
        {
            running.App.Launch(running.Lifetime);
            Assert.Null(running.Lifetime.MainWindow);
            var main = running.App.Main!;
            Assert.False(main.IsVisible);
            bool? askedForKeyboard = null;
            main.Opened += (_, _) => askedForKeyboard = main.ShowActivated;

            running.Started!(Enum.Parse<StartedBy>(by));
            WindowInput.Drain();
            Assert.Same(main, running.Lifetime.MainWindow);
            Assert.True(main.IsVisible);
            Assert.True(running.Dock.Last());
            Assert.False(running.App.Authority!.Session.IsUnlocked);
            Assert.Equal(activate, askedForKeyboard);
            Assert.Equal(activate ? 1 : 0, running.Came);
            Assert.True(main.ShowActivated);
            return Task.CompletedTask;
        },
        tray);

    /// <summary>macOS hands over a file before it says the start finished, which has opened the window by then.</summary>
    [Fact]
    public Task A_window_a_handed_file_opened_first_stays_open() => With((running, _) =>
    {
        running.App.Launch(running.Lifetime);
        running.App.OpenWindow();
        running.Started!(StartedBy.Login);
        WindowInput.Drain();
        Assert.True(running.App.Main!.IsVisible);
        Assert.Equal(0, running.Came);
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_Docks_Open_vault_does() => With((running, _) =>
    {
        ClosingTheMainWindowTests.LaunchAndCloseToTray(running.App, running.Lifetime);
        running.App.Menus!.Dock.OfType<AppCommand>().Single(command => command.Header.StartsWith("Open vault", StringComparison.Ordinal)).Run();
        Assert.True(running.App.Main!.IsVisible);
        Assert.Equal(1, running.Came);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Quit_with_a_new_login_typed_brings_its_question_forward() => With(async (running, vault) =>
    {
        var items = await NewLoginAsync(running, vault);
        Assert.Equal(0, running.Came);
        items.NewItem!.Username = "typed";
        running.App.Main!.Hide();

        ClosingTheMainWindowTests.Item(running.App, AppTray.QuitHeader).Command!.Press();
        Assert.True(running.App.Main.IsVisible);
        Assert.Equal(1, running.Came);
    });

    /// <summary>The Dock's Quit is the person's; a logout or a restart may find nobody there, so its question only opens the window.</summary>
    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public Task A_quit_the_system_passes_on_brings_its_question_forward_only_when_a_person_asked(bool person, int came) => With(async (running, vault) =>
    {
        var items = await NewLoginAsync(running, vault);
        items.NewItem!.Username = "typed";
        running.App.Main!.Hide();
        running.QuitByPerson = person;

        Assert.False(running.Lifetime.TryShutdown());
        Assert.True(running.App.Main.IsVisible);
        Assert.Equal(came, running.Came);
    });

    /// <summary>The unlocked vault's New login puts the window up without the keyboard, the one request that shows the window itself.</summary>
    [Fact]
    public Task A_browsers_New_login_on_an_open_vault_never_does() => With(async (running, vault) =>
    {
        await NewLoginAsync(running, vault);
        Assert.True(running.App.Main!.IsVisible);
        Assert.Equal(0, running.Came);
    });

    [Fact]
    public Task A_second_start_brings_the_running_one_forward() => With(async (running, home) =>
    {
        ClosingTheMainWindowTests.LaunchAndCloseToTray(running.App, running.Lifetime);
        var starting = Task.Run(() => AppClaim.AskToShow(home, TimeSpan.FromSeconds(10), out _), TestContext.Current.CancellationToken);
        await ClosingTheMainWindowTests.Until(() => starting.IsCompleted);
        Assert.True(await starting);
        Assert.True(running.App.Main!.IsVisible);
        Assert.Equal(1, running.Came);
    });

    [Theory]
    [InlineData(BrowserShow.Open)]
    [InlineData(BrowserShow.Unlock)]
    public Task A_browsers_request_never_does(BrowserShow what) => With(async (running, _) =>
    {
        ClosingTheMainWindowTests.LaunchAndCloseToTray(running.App, running.Lifetime);
        var asked = running.App.Vaults!.Pairings.ShowAsync(what, "agents", NewLoginPage.None, "Chrome", TestContext.Current.CancellationToken);
        await ClosingTheMainWindowTests.Until(() => asked.IsCompleted);
        WindowInput.Drain();
        Assert.Equal(0, running.Came);
    });

    /// <summary>A start for a request that found keypaste closed shows what the request needs, and nobody pressed anything.</summary>
    [Fact]
    public Task A_start_for_a_request_never_does() => With((running, _) =>
    {
        running.App.Launch(running.Lifetime, forRequest: true);
        Assert.Null(running.Started);
        WindowInput.Drain();
        Assert.Equal(0, running.Came);
        return Task.CompletedTask;
    });

    /// <summary>Outside an app bundle the system is not asked, so the message it sends is a Dock click.</summary>
    [Fact]
    public Task Where_the_system_was_not_asked_its_message_opens_the_window() => With(
        (running, _) =>
        {
            ClosingTheMainWindowTests.LaunchAndCloseToTray(running.App, running.Lifetime);
            running.App.OpenWindowAtPersonsAct();
            running.App.Main!.Hide();
            running.App.OnActivated(null, new ActivatedEventArgs(ActivationKind.Reopen));
            Assert.True(running.App.Main.IsVisible);
            return Task.CompletedTask;
        },
        opens: false);

    /// <summary>A reopen that macOS refused sends no message, so the next one is a Dock click.</summary>
    [Fact]
    public Task A_refused_opening_waits_for_no_message() => With((running, _) =>
    {
        ClosingTheMainWindowTests.LaunchAndCloseToTray(running.App, running.Lifetime);
        running.App.OpenWindowAtPersonsAct();
        running.Refuse!();
        WindowInput.Drain();
        running.App.Main!.Hide();
        running.App.OnActivated(null, new ActivatedEventArgs(ActivationKind.Reopen));
        Assert.True(running.App.Main.IsVisible);
        return Task.CompletedTask;
    });

    /// <summary>Generate password in the icon's menu opens the generator alone, and a lock from the app's own chord in it closes it.</summary>
    [Fact]
    public Task The_icons_Generate_opens_the_generator_without_the_apps_window() => With(async (running, vault) =>
    {
        await UnlockAsync(running, vault);
        running.App.Main!.Hide();

        ClosingTheMainWindowTests.Item(running.App, AppTray.GenerateHeader).Command!.Press();
        WindowInput.Drain();
        var generator = Assert.IsType<GeneratorWindow>(Assert.Single(running.Lifetime.Windows, window => window.IsVisible));
        Assert.Null(generator.Owner);
        Assert.Equal(1, running.Came);
        var value = generator.GetVisualDescendants().OfType<SelectableReveal>().Single();
        Assert.True(value.IsRevealed);

        await running.App.Vaults!.LockAllAsync(VaultLockReason.Manual);
        WindowInput.Drain();
        Assert.False(generator.IsVisible);
        Assert.False(value.IsRevealed);
    });

    /// <summary>With every vault locked, Generate password asks for the unlock and goes on to the generator after it.</summary>
    [Fact]
    public Task The_icons_Generate_goes_on_after_the_unlock_it_asked_for() => With(async (running, vault) =>
    {
        await UnlockAsync(running, vault, () => ClosingTheMainWindowTests.Item(running.App, AppTray.GenerateHeader).Command!.Press());
        WindowInput.Drain();
        Assert.Contains(running.Lifetime.Windows, window => window is GeneratorWindow { IsVisible: true });
    });

    /// <summary>Quit gives the clipboard back, so the generator that could copy again goes first.</summary>
    [Fact]
    public Task Quit_closes_the_generator_before_it_gives_the_clipboard_back() => With(async (running, vault) =>
    {
        await UnlockAsync(running, vault);
        ClosingTheMainWindowTests.Item(running.App, AppTray.GenerateHeader).Command!.Press();
        WindowInput.Drain();
        var generator = running.Lifetime.Windows.OfType<GeneratorWindow>().Single();

        ClosingTheMainWindowTests.Item(running.App, AppTray.QuitHeader).Command!.Press();

        Assert.False(generator.IsVisible);
    });

    private static async Task UnlockAsync(Running running, string home, Action? closed = null)
    {
        ClosingTheMainWindowTests.LaunchAndCloseToTray(running.App, running.Lifetime);
        closed?.Invoke();
        var unlock = Assert.IsType<UnlockViewModel>(Assert.IsType<UnlockView>(Root(running)).DataContext);
        Assert.True(unlock.Offer(Path.Combine(home, "agents.kdbx")));

        foreach (var c in TempVault.Password)
        {
            unlock.Type(c);
        }

        await unlock.UnlockAsync();
        await ClosingTheMainWindowTests.Until(() => Root(running) is ShellView);
    }

    private static async Task<EntriesViewModel> NewLoginAsync(Running running, string home)
    {
        await UnlockAsync(running, home);
        _ = running.App.Vaults!.Pairings.ShowAsync(BrowserShow.NewLogin, "agents", NewLoginPage.Of("https://github.com/login"), "Chrome", TestContext.Current.CancellationToken);
        await ClosingTheMainWindowTests.Until(() => Items(running) is { NewItem: not null });
        return Items(running)!;
    }

    private static object? Root(Running running) => running.App.Main!.FindControl<ContentControl>("Root")!.Content;

    private static EntriesViewModel? Items(Running running) => ((Root(running) as ShellView)?.DataContext as ShellViewModel)?.Content as EntriesViewModel;

    private static Task With(Func<Running, string, Task> test, bool tray = true, bool opens = true) => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        _ = ClosingTheMainWindowTests.Vault(fixture);
        Assert.True(AppClaim.TryAcquire(fixture.Home, out var claim));
        using var held = claim;
        using var lifetime = new ClassicDesktopStyleApplicationLifetime();
        ClosingTheMainWindowTests.Attach(lifetime);
        var running = new Running { Lifetime = lifetime };
        using var app = running.App = new App
        {
            Claim = claim,
            KeyDerivation = CheapKeyDerivation.Policy,
            Preferences = ClosingTheMainWindowTests.Tray(fixture, tray),
            QuickUnlockKeys = () => null,
            Pickers = _ => new FakeVaultFilePicker(),
            DockIcon = running.Dock.Add,
            AskedByPerson = _ => running.QuitByPerson,
            FollowStart = tell => running.Started = tell,
            OpenAgain = refused =>
            {
                running.Came++;
                running.Refuse = refused;
                return opens;
            },
        };
        lifetime.ShutdownRequested += (_, e) => e.Cancel = true;
        await test(running, fixture.Home);
    });

    private sealed class Running
    {
        internal required ClassicDesktopStyleApplicationLifetime Lifetime { get; init; }

        internal App App { get; set; } = null!;

        internal int Came { get; set; }

        internal bool QuitByPerson { get; set; }

        internal List<bool> Dock { get; } = [];

        internal Action<StartedBy>? Started { get; set; }

        internal Action? Refuse { get; set; }
    }
}
