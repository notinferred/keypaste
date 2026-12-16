using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core.Install;
using Keypaste.Core.Linking;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.Views;
using Xunit;
using static Keypaste.Desktop.Tests.Session.JourneyDriver;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// Each start keeps the terminal's link and Open at login current once, before the app runs, a start the running app takes
/// included, though a request's start only once it holds the claim; Settings links it from the button the install exercise presses,
/// and a Mac's installed app offers it once, as first run's terminal step, off until the person turns it on.
/// </summary>
[Collection(nameof(ProcessHomeAccount))]
[Trait("Level", "UI")]
public sealed class TerminalLinkJourneyTests
{
    private const string _olderImage = "/home/person/Downloads/keypaste-0.4.0.AppImage";

    [Fact]
    public void A_start_keeps_the_link_current_once_before_the_app_runs()
    {
        using var home = new TempHome();
        var link = FakeCliLink.At(CliLinkState.OtherCopy, linkedTo: _olderImage);
        var keptBeforeTheApp = 0;

        Assert.Equal(7, Program.Run([], home.Path, link, _ => { keptBeforeTheApp = link.KeepCurrents; return 7; }, TextWriter.Null, Wait));

        Assert.Equal(1, keptBeforeTheApp);
        Assert.Equal(1, link.KeepCurrents);
    }

    // S-0007: Open at login named a Mac bundle since moved, so it started nothing and Settings read it as off.
    [Fact]
    public void A_start_keeps_Open_at_login_current_once_before_the_app_runs()
    {
        using var home = new TempHome();
        var login = new RecordingLoginItem();
        var keptBeforeTheApp = 0;

        Assert.Equal(7, Program.Run([], home.Path, null, _ => { keptBeforeTheApp = login.KeepCurrents; return 7; }, TextWriter.Null, Wait, loginItem: login));

        Assert.Equal(1, keptBeforeTheApp);
        Assert.Equal(1, login.KeepCurrents);
    }

    // During keypaste uninstall, which holds the claim, a copy a request started exits writing nothing the removal takes out.
    [Fact]
    public void A_start_by_a_request_keeps_nothing_current_until_it_holds_the_claim_T81()
    {
        using var home = new TempHome();
        var link = FakeCliLink.At(CliLinkState.OtherCopy, linkedTo: _olderImage);
        var login = new RecordingLoginItem();
        string[] forRequest = [InstalledApp.StartFlag, Path.Combine(home.Path, "vault.kdbx")];

        Assert.True(AppClaim.TryAcquire(home.Path, out var uninstalling));
        using (uninstalling)
        {
            Assert.Equal(0, Program.Run(forRequest, home.Path, link, _ => throw new InvalidOperationException("a second app ran"), TextWriter.Null, Wait, loginItem: login));
            Assert.Equal((0, 0), (link.KeepCurrents, login.KeepCurrents));
        }

        var keptBeforeTheApp = 0;
        Assert.Equal(7, Program.Run(forRequest, home.Path, link, _ => { keptBeforeTheApp = link.KeepCurrents; return 7; }, TextWriter.Null, Wait, loginItem: login));
        Assert.Equal((1, 1, 1), (keptBeforeTheApp, link.KeepCurrents, login.KeepCurrents));
    }

    // An uninstall that finished between a request's look and its copy taking the claim leaves that copy nothing to set up again.
    [Fact]
    public void Only_the_persons_own_start_clears_the_mark_an_uninstall_left_and_a_requests_start_exits_on_it_T81()
    {
        using var home = new TempHome();
        var link = FakeCliLink.At(CliLinkState.OtherCopy, linkedTo: _olderImage);
        UninstalledMark.Leave(home.Path, DateTimeOffset.UnixEpoch);

        Assert.Equal(0, Program.Run([InstalledApp.StartFlag, Path.Combine(home.Path, "vault.kdbx")], home.Path, link, _ => throw new InvalidOperationException("a request's start ran the app"), TextWriter.Null, Wait));
        Assert.True(UninstalledMark.IsLeft(home.Path), "a request's start cleared the mark");
        Assert.Equal(0, link.KeepCurrents);

        Assert.Equal(7, Program.Run([], home.Path, null, _ => 7, TextWriter.Null, Wait));
        Assert.False(UninstalledMark.IsLeft(home.Path), "the person's start left the mark");
    }

    [Theory]
    [InlineData(InstalledBy.App, UpdateKind.MacBundle, CliLinkState.Absent, null, false, true)]
    [InlineData(InstalledBy.App, UpdateKind.MacBundle, CliLinkState.Absent, "/opt/homebrew/bin/keypaste", false, false)]
    [InlineData(InstalledBy.App, UpdateKind.MacBundle, CliLinkState.ThisCopy, null, false, false)]
    [InlineData(InstalledBy.App, UpdateKind.MacBundle, CliLinkState.Absent, null, true, false)]
    [InlineData(InstalledBy.App, UpdateKind.LinuxAppImage, CliLinkState.Absent, null, false, false)]
    [InlineData(InstalledBy.DiskImage, null, CliLinkState.Absent, null, false, false)]
    [InlineData(InstalledBy.Homebrew, null, CliLinkState.Absent, null, false, false)]
    public void Only_a_Macs_installed_app_that_Terminal_cant_find_offers_the_link(InstalledBy by, UpdateKind? kind, CliLinkState state, string? thisCopyAt, bool translocated, bool offered)
    {
        var route = new InstallRoute(by, kind is { } updates ? new UpdateTarget(updates, Architecture.X64, "/Applications/keypaste.app") : null, null);
        var link = FakeCliLink.At(state, translocated: translocated, thisCopyAt: thisCopyAt).Read();

        Assert.Equal(offered, App.OffersTerminalLink(route, link));
        Assert.False(App.OffersTerminalLink(route, null));
    }

    [Fact]
    public Task First_run_on_a_Macs_installed_app_shows_the_terminal_switch_off_after_the_vault_opens_and_no_strip_after_an_unlock() =>
        HeadlessSession.On(async () =>
        {
            // The step needs the CLI's link target beside the app, which a Windows install never has: its MSI puts keypaste on PATH.
            Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no terminal link to offer.");
            using var fixture = new TempVault();
            using var home = new TempHome();
            var link = FakeCliLink.At(CliLinkState.Absent);
            FirstRunTourTests.NoVaultOpenedHere();

            // Its own app.toml, which no test running beside it rewrites.
            var preferences = new DesktopPreferences(home.Path);

            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            Attach(lifetime);
            using var app = new App
            {
                KeyDerivation = CheapKeyDerivation.Policy,
                Preferences = preferences,
                CliLinkFor = () => link,
                RouteFor = () => new InstallRoute(InstalledBy.App, new UpdateTarget(UpdateKind.MacBundle, Architecture.Arm64, "/Applications/keypaste.app"), null),
            };
            app.Launch(lifetime);
            lifetime.ShutdownRequested += (_, e) => e.Cancel = true;

            var main = lifetime.MainWindow!;
            main.Width = 1280;
            main.Height = 800;
            main.Show();
            var root = main.FindControl<ContentControl>("Root")!;

            var unlock = Assert.IsType<UnlockViewModel>(Assert.IsType<UnlockView>(root.Content).DataContext);
            var first = Assert.IsType<FirstRunViewModel>(unlock.FirstRun);
            Assert.True(unlock.Offer(fixture.Path_, null));
            Assert.Equal(FirstRunStep.Form, first.Step);
            WindowInput.Drain();
            WindowInput.Click(main, Named<MaskedInput>(main, "Password"));
            WindowInput.Type(main, TempVault.Password);
            Key(main, PhysicalKey.Enter, RawInputModifiers.None);

            // Right after the vault is opened, before the window shows it: the one switch, off, which has linked nothing.
            await Until(() => first.IsTerminal, () => $"step: {first.Step}");
            Assert.IsType<UnlockView>(root.Content);
            var step = Assert.IsType<TerminalStepViewModel>(first.Terminal);
            Assert.False(step.IsOn, "the terminal switch was on before the person turned it on");
            WindowInput.Drain();
            var toggle = Named<ToggleSwitch>(main, "LinkCommand");
            Assert.True(toggle.IsEffectivelyVisible);
            Assert.False(toggle.IsChecked);
            Assert.Equal(0, link.Links);

            // Turned on, it links as Settings › General's link does.
            Press(main, toggle);
            await Until(() => link.Links == 1 && !step.IsLinking, () => $"links: {link.Links}");
            Assert.True(step.IsOn);

            Press(main, Named<Button>(main, "TerminalContinue"));
            await Until(() => root.Content is ShellView);
            WindowInput.Drain();
            Assert.DoesNotContain(main.GetVisualDescendants().OfType<Control>(), control => control.Name == "TerminalLinkOffer");

            // A later lock and unlock is not first run: no terminal step, and no strip about the terminal.
            Chord(main, PhysicalKey.L);
            await Until(() => root.Content is UnlockView);
            var again = Assert.IsType<UnlockViewModel>(Assert.IsType<UnlockView>(root.Content).DataContext);
            Assert.Null(again.FirstRun);
            main.Close();
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_start_the_running_app_takes_still_keeps_the_link_current(bool atLogin)
    {
        using var home = new TempHome();
        using var claim = Claim(home);
        using var listening = claim.Listen(() => Task.CompletedTask, _ => { });
        var link = FakeCliLink.At(CliLinkState.OtherCopy, linkedTo: _olderImage);

        Assert.Equal(0, Program.Run(atLogin ? ["--background"] : [], home.Path, link, NoSecondApp, TextWriter.Null, Wait));

        Assert.Equal(atLogin ? 0 : 1, claim.Requests);
        Assert.Equal(1, link.KeepCurrents);
    }

    [Fact]
    public Task Settings_links_the_terminals_keypaste() =>
        HeadlessSession.On(async () =>
        {
            using var fixture = new TempVault();
            var link = FakeCliLink.At(CliLinkState.Absent);


            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            Attach(lifetime);
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, CliLinkFor = () => link };
            app.Launch(lifetime);
            lifetime.ShutdownRequested += (_, e) => e.Cancel = true;

            Assert.Equal(0, link.Links);

            var main = lifetime.MainWindow!;
            main.Width = 1280;
            main.Height = 800;
            main.Show();
            var root = main.FindControl<ContentControl>("Root")!;

            var unlock = Assert.IsType<UnlockViewModel>(Assert.IsType<UnlockView>(root.Content).DataContext);
            Assert.True(unlock.Offer(fixture.Path_, null));
            WindowInput.Drain();
            WindowInput.Click(main, Named<MaskedInput>(main, "Password"));
            WindowInput.Type(main, TempVault.Password);
            Key(main, PhysicalKey.Enter, RawInputModifiers.None);
            await Until(() => root.Content is ShellView);
            var shell = Assert.IsType<ShellViewModel>(Assert.IsType<ShellView>(root.Content).DataContext);

            Chord(main, PhysicalKey.Digit4);
            Assert.IsType<SettingsViewModel>(shell.Content);
            Assert.StartsWith("Link this app's keypaste at", Named<TextBlock>(main, "CliLinkLine").Text, StringComparison.Ordinal);
            Assert.Contains("Link the keypaste command", AutomationNames(main));

            Press(main, Named<Button>(main, "LinkCli"));
            await Until(
                () => Named<TextBlock>(main, "CliLinkLine").Text?.StartsWith("A terminal runs this app's keypaste", StringComparison.Ordinal) == true,
                () => Named<TextBlock>(main, "CliLinkLine").Text ?? string.Empty);

            Assert.Equal(1, link.Links);
            Assert.DoesNotContain("Link the keypaste command", AutomationNames(main));

            Chord(main, PhysicalKey.L);
            await Until(() => root.Content is UnlockView);
            main.Close();
        });

    private static int NoSecondApp(AppClaim _) =>
        throw new InvalidOperationException("a start ran a second app beside the running one");

    private static AppClaim Claim(TempHome home)
    {
        Assert.True(AppClaim.TryAcquire(home.Path, out var claim));
        return claim;
    }
}
