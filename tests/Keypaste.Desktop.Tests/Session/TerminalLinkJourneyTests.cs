using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core.Install;
using Keypaste.Core.Ipc;
using Keypaste.Core.Linking;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Desktop.Views.Vaults;
using Xunit;
using static Keypaste.Desktop.Tests.Session.JourneyDriver;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// Each start keeps the terminal's link and Open at login current once, before the app runs, a start the running app takes
/// included, though a request's start only once it holds the claim; Settings links it from the button the install exercise presses,
/// and nothing offers it before then: a first vault opens with no terminal step.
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

    [Fact]
    public Task A_first_vault_on_a_Macs_installed_app_opens_with_no_terminal_step_and_Settings_holds_the_link_and_the_line() =>
        HeadlessSession.On(async () =>
        {
            // Settings' line needs the CLI's link target beside the app, which a Windows install never has: its MSI puts keypaste on PATH.
            Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no terminal link to offer.");
            using var fixture = new TempVault();
            using var home = new TempHome();
            var link = FakeCliLink.At(CliLinkState.Absent);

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
            Assert.NotNull(unlock.FirstRun);
            Assert.True(unlock.Offer(fixture.Path_, null));
            WindowInput.Drain();
            WindowInput.Click(main, Named<MaskedInput>(main, "Password"));
            WindowInput.Type(main, TempVault.Password);
            Key(main, PhysicalKey.Enter, RawInputModifiers.None);

            // The vault opens at once: no terminal step, no strip, and nothing linked until the person asks in Settings.
            await Until(() => root.Content is ShellView);
            WindowInput.Drain();
            Assert.DoesNotContain(main.GetVisualDescendants().OfType<Control>(), control => control.Name is "TerminalLinkOffer" or "LinkCommand");
            Assert.Equal(0, link.Links);

            // Settings › General holds the link, and on a Mac, where Link asks for an administrator's password, the line for the person's own shell file.
            var shell = Assert.IsType<ShellViewModel>(Assert.IsType<ShellView>(root.Content).DataContext);

            // That agents and the CLI use this vault is news that leaves by itself, not a notice that covers the rows until it is closed.
            Assert.Null(shell.Notice);
            Assert.Equal(UnlockViewModel.ChosenNotice, shell.Said());

            Chord(main, PhysicalKey.Digit4);
            var settings = Assert.IsType<SettingsViewModel>(shell.Content);
            WindowInput.Drain();
            Assert.True(Named<ToggleSwitch>(main, "LinkCli").IsEffectivelyVisible, "Settings offered no terminal switch");
            // Elsewhere the line's row is hidden before it is ever laid out, so it holds no line at all.
            Assert.Equal(OperatingSystem.IsMacOS(), main.GetVisualDescendants().OfType<TextBlock>().Any(line => line.Name == "CliPathLine" && line.IsEffectivelyVisible));
            Assert.StartsWith("export PATH=\"$PATH\":", settings.CliPathLine, StringComparison.Ordinal);
            Assert.Equal(0, link.Links);

            // A later lock and unlock is no vault screen.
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
        string? unreachable = null;
        using var listening = claim.Listen(() => Task.CompletedTask, why => unreachable = why);
        var link = FakeCliLink.At(CliLinkState.OtherCopy, linkedTo: _olderImage);
        using var said = new StringWriter();

        var exit = Program.Run(atLogin ? ["--background"] : [], home.Path, link, NoSecondApp, said, Wait);

        Assert.True(exit == 0, $"the second start returned {exit} and said \"{said.ToString().Trim()}\"; {Listener(claim, unreachable)}; requests that had arrived: {claim.Requests}");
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
            // A30: the row names the path the switch links, and the switch is off until it is linked.
            Assert.Equal(link.LinkPath, Named<TextBlock>(main, "CliLinkPath").Text);
            var terminal = Named<ToggleSwitch>(main, "LinkCli");
            Assert.False(terminal.IsChecked);
            Assert.Contains("Use keypaste from the terminal", AutomationNames(main));

            // The switch turns at the press and is disabled while the link is written on another thread, so it is read once enabled again.
            Press(main, terminal);
            await Until(() => terminal.IsEnabled && terminal.IsChecked == true, () => link.Links.ToString(System.Globalization.CultureInfo.InvariantCulture));

            Assert.Equal(1, link.Links);
            Assert.Equal(link.LinkPath, Named<TextBlock>(main, "CliLinkPath").Text);

            // Turned off, the switch takes the link away again.
            Press(main, terminal);
            await Until(() => terminal.IsEnabled && terminal.IsChecked == false, () => link.Unlinks.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal(1, link.Unlinks);

            Chord(main, PhysicalKey.L);
            await Until(() => root.Content is UnlockView);
            main.Close();
        });

    private static int NoSecondApp(AppClaim _) =>
        throw new InvalidOperationException("a start ran a second app beside the running one");

    // Asked once a start has failed, since a listener can also close after it opened.
    private static string Listener(AppClaim claim, string? unreachable) =>
        unreachable is not null ? $"the running app's listener failed: {unreachable}"
        : ApproverEndpoint.MayListen(claim.Endpoint) ? "the running app's listener was open"
        : "the running app's listener was not open";

    private static AppClaim Claim(TempHome home)
    {
        Assert.True(AppClaim.TryAcquire(home.Path, out var claim));
        return claim;
    }
}
