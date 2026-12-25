using System.Reflection;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Browser;
using Keypaste.Core.Requests;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Desktop.Views.Vaults;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// The window with two vaults open, as <see cref="App.Launch"/> composes it: a vault locked alone leaves the other open in
/// the window, with the locked one's unlock form in view, a page's list reaches the right view, and Lock locks both.
/// </summary>
/// <remarks>The lifetime is attached as <see cref="ClosingTheMainWindowTests"/> attaches it, and the app is disposed rather than quit.</remarks>
[Trait("Level", "UI")]
public sealed class SeveralVaultsWindowTests
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    [Fact]
    public Task Locking_the_vault_the_window_was_built_on_keeps_the_other_open_with_its_unlock_form_in_view() =>
        WithOneLockedBesideAnother(async (app, main, acme, rebuilt) =>
        {
            Assert.Same(acme.Session, rebuilt.Anchor);
            Assert.True(acme.Session.IsUnlocked);
            Assert.Equal("test", Assert.IsType<LockedVaultViewModel>(rebuilt.Content).Unlock.Heading);

            _ = app.Vaults!.Pairings.ShowAsync(BrowserShow.NewLogin, "acme", NewLoginPage.Of("https://github.com/login"), "Chrome", CancellationToken.None);
            await Until(() => rebuilt.Content is EntriesViewModel { NewItem: not null } items ? items : null);
            Assert.Equal("https://github.com", Assert.IsType<EntriesViewModel>(rebuilt.Content).NewItem!.Url);

            await rebuilt.LockCommand.ExecuteAsync(null);

            await Until(() => Root(main) as UnlockView);
            Assert.Empty(app.Vaults!.Unlocked);
        });

    /// <summary>The window's strip and notices are drawn from the screen in view too, and draw no second form to unlock with.</summary>
    [Fact]
    public Task A_locked_vaults_form_is_in_the_window_once() =>
        WithOneLockedBesideAnother((_, main, _, rebuilt) =>
        {
            Assert.IsType<LockedVaultViewModel>(rebuilt.Content);
            WindowInput.Drain();
            DrawnFrame.AssertDrawn(main);

            Assert.Single(main.GetVisualDescendants().OfType<LockedVaultView>());
            Assert.Single(main.GetVisualDescendants().OfType<MaskedInput>(), box => box.Name == "Password" && box.IsEffectivelyVisible);
            Assert.Single(PeersOf(ControlAutomationPeer.CreatePeerForElement(main)), peer => peer is ControlAutomationPeer { Owner: MaskedInput { Name: "Password" } });
            return Task.CompletedTask;
        });

    [Fact]
    public Task The_Agents_status_is_hidden_while_the_vault_in_view_is_locked_and_back_once_it_unlocks() =>
        WithOneLockedBesideAnother(async (_, main, _, rebuilt) =>
        {
            var agents = rebuilt.FootPlaces.Single(place => place.Destination.Kind == DestinationKind.AgentActivity);
            var locked = Assert.IsType<LockedVaultViewModel>(rebuilt.Content);

            Assert.False(agents.ShowsDot, "the Agents row drew its dot while the vault in view was locked");
            Assert.Empty(agents.DotWords);
            Assert.DoesNotContain(main.GetVisualDescendants().OfType<Border>(), dot => dot.Classes.Contains("place-mark") && dot.IsEffectivelyVisible);

            foreach (var c in TempVault.Password)
            {
                locked.Unlock.Type(c);
            }

            await locked.Unlock.UnlockAsync();
            await Until(() => rebuilt.Content is LockedVaultViewModel ? null : rebuilt.Content);

            var warning = !rebuilt.AgentsServing || rebuilt.AgentsRefusing;
            var words = !rebuilt.AgentsServing ? "Not answering agents" : rebuilt.AgentsRefusing ? "Refusing agents" : "Answering agents";
            var foot = Assert.IsType<ShellView>(Root(main)).FindControl<ListBox>("FootNav")!;
            var row = Assert.IsType<ListBoxItem>(foot.ContainerFromItem(agents));
            Assert.Equal(warning, agents.ShowsDot);
            Assert.Equal(warning, row.GetVisualDescendants().OfType<Border>().Single(dot => dot.Name == "AgentsDot").IsEffectivelyVisible);
            Assert.Equal(words, agents.DotWords);
            Assert.Contains(words, AutomationProperties.GetName(row), StringComparison.Ordinal);
            Assert.Contains(words, Assert.IsType<string>(ToolTip.GetTip(row)), StringComparison.Ordinal);
        });

    /// <summary>The window with two vaults open, the one it was built on then locked alone, so the other is the shell's and the locked one's form is in view.</summary>
    private static Task WithOneLockedBesideAnother(Func<App, Window, OpenVault, ShellViewModel, Task> test) =>
        HeadlessSession.On(async () =>
        {
            using var fixture = new TempVault();
            var acmePath = Path.Combine(fixture.Home, "acme.kdbx");

            using (var created = ClaimedVault.Create(acmePath, TempVault.Password))
            {
                created.AddEntry(new VaultEntry { Title = "github", Username = "maya@acme.dev", Password = "acme-gh-9Qe2" });
                created.Save();
            }

            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            Attach(lifetime);
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = new DesktopPreferences(fixture.Home) };
            app.Launch(lifetime);
            var main = lifetime.MainWindow!;
            main.Show();

            var unlock = Assert.IsType<UnlockViewModel>(Assert.IsType<UnlockView>(Root(main)).DataContext);
            Assert.True(unlock.Offer(fixture.Path_));

            foreach (var c in TempVault.Password)
            {
                unlock.Type(c);
            }

            await unlock.UnlockAsync();
            var first = await Until(() => Shell(main));
            var vaults = app.Vaults!;
            var acme = vaults.Add(acmePath);

            using (var master = TempVault.Secret(TempVault.Password))
            {
                Assert.Equal(UnlockOutcome.Opened, acme.Session.TryUnlock(acmePath, master.Value));
            }

            vaults.LockAlone(vaults.InView);

            var rebuilt = await Until(() => Shell(main) is { } shell && shell != first ? shell : null);
            await test(app, main, acme, rebuilt);
        });

    private static IEnumerable<AutomationPeer> PeersOf(AutomationPeer peer) => peer.GetChildren().SelectMany(PeersOf).Prepend(peer);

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
        T? value = null;
        await Eventually.HoldsAsync(() => { WindowInput.Drain(); return (value = found()) is not null; }, _wait, "the app never reached that state");
        return value!;
    }
}
