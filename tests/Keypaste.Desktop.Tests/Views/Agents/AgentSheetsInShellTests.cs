using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Agents;

/// <summary>
/// Agents' sheets in the shell, as the app shows them: over the whole window, under the shell's own asks and toasts, which stay on top
/// and answer while a sheet is open, and gone from the window once the sheet closes and the place changes.
/// </summary>
[Trait("Level", "UI")]
public sealed class AgentSheetsInShellTests
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    [Fact]
    public Task A_sheet_lies_under_the_shells_own_asks_and_leaves_with_its_place() => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home), null, () => new AgentsFirstLevelTests.Person());

        using (var master = TempVault.Secret(TempVault.Password))
        {
            Assert.Equal(UnlockOutcome.Opened, authority.Session.TryUnlock(fixture.Path_, master.Value));
        }

        var tools = new FakeTools(Path.Combine(fixture.Home, "computer")).ClaudeCode(connected: false);
        using var shell = new ShellViewModel(authority.Session, fixture.Home, authority, clock: clock, post: UiThread.Post) { Tools = () => tools.Connector() };
        var window = new Window { Width = 1280, Height = 800, Content = new ShellView { DataContext = shell } };
        window.Show();
        shell.Current = Destinations.Of(DestinationKind.AgentActivity);
        var agents = Assert.IsType<AgentActivityViewModel>(shell.Content);
        await agents.Looking.WaitAsync(_wait, TestContext.Current.CancellationToken);
        WindowInput.Drain();

        agents.StartConnectCommand.Execute(null);
        WindowInput.Drain();
        var host = window.GetVisualDescendants().OfType<Panel>().Single(WindowSheet.GetHostsSheets);
        var sheet = host.Children.OfType<Border>().Single(border => border.Name == "ConnectSheet");
        Assert.True(sheet.IsEffectivelyVisible);

        // The sheet sits just over the window's content, under the shell's notices, asks, waits and toasts, which follow it.
        Assert.True(host.Children.IndexOf(sheet) > 0);
        Assert.All(
            host.Children.Where(child => child.Name is "Notices" or "ToastStack" or "Cue"),
            shells => Assert.True(host.Children.IndexOf(shells) > host.Children.IndexOf(sheet), $"{shells.Name} lies under the sheet"));

        // An ask that arrives on its own, the handed file's, shows over the open sheet and takes a click.
        using var other = new TempVault();
        shell.AskOpenHanded(other.Path_, () => { });
        WindowInput.Drain();
        // A hit test reads the last drawn frame, so one is drawn first.
        _ = DrawnFrame.Capture(window);

        var keep = window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "KeepVault");
        Assert.True(keep.IsEffectivelyVisible);
        var hit = window.InputHitTest(WindowDrag.Centre(window, keep)) as Visual;
        Assert.True(
            hit == keep || hit?.GetVisualAncestors().Contains(keep) == true,
            $"a click on Cancel reached {hit?.GetType().Name} {(hit as Control)?.Name} under {string.Join(" > ", hit?.GetVisualAncestors().OfType<Control>().Take(4).Select(control => control.GetType().Name + "#" + control.Name) ?? [])}");
        keep.Command!.Execute(null);
        WindowInput.Drain();
        Assert.False(shell.HasHandedPrompt);

        // Esc closes the sheet from inside it; then the place changes and its sheet leaves the window.
        var inside = sheet.GetVisualDescendants().OfType<Button>().First(button => button.IsEffectivelyVisible && button.IsEnabled);
        inside.Focus(NavigationMethod.Tab);
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        WindowInput.Drain();
        Assert.False(agents.HasSheet);
        Assert.False(sheet.IsEffectivelyVisible);

        shell.Current = Destinations.Of(DestinationKind.Entries);
        WindowInput.Drain();
        Assert.DoesNotContain(host.Children, child => child.Name == "ConnectSheet");
        window.Close();
    });
}
