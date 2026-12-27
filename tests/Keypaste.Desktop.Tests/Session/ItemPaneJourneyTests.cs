using System.Reflection;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Audit;
using Keypaste.Core.Ipc;
using Keypaste.Core.Requests;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.Views.Items;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Cards;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Desktop.Views.Vaults;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// The item pane as a password manager's, through the app as launch composes it: a web
/// address opens through the launcher and copies, another scheme opens nothing and says why, the
/// reference and identifier wait under "…", and the Agents card shows only once agents can
/// see the item.
/// </summary>
[Trait("Level", "UI")]
public sealed class ItemPaneJourneyTests
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(15);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <remarks>Its items' names are its own: the process shares one audit log, where another test's share of a <c>Work/github</c> would count as a release of any vault's.</remarks>
    [Fact]
    public Task The_pane_opens_web_addresses_keeps_names_under_its_menu_and_shows_agent_access_when_agents_can_see() =>
        HeadlessSession.On(async () =>
        {
            using var fixture = new TempVault();
            var vault = Path.Combine(fixture.Home, "pane.kdbx");

            using (var created = ClaimedVault.Create(vault, TempVault.Password))
            {
                created.AddEntry(new VaultEntry { GroupPath = "Work", Title = "pane-login", Username = "me", Password = "gh-pane", Url = "https://github.com/login" });
                created.AddEntry(new VaultEntry { GroupPath = "Work", Title = "bookmarklet", Password = "bm-pane", Url = "javascript:alert(document.cookie)" });
                created.AddEntry(new VaultEntry { GroupPath = "Work", Title = "calculator", Password = "calc-pane", Url = "file:///C:/Windows/System32/calc.exe" });
                created.AddEntry(new VaultEntry { GroupPath = "Personal", Title = "pane-bank", Password = "bank-pane", Url = "bank.example" });
                TempVault.SeesInTheApp(created, "n5");
                created.Save();
            }

            var launcher = new RecordingLauncher();

            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            Attach(lifetime);
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Pickers = _ => new FakeVaultFilePicker(), WebLaunchers = _ => launcher };
            app.Launch(lifetime);
            lifetime.ShutdownRequested += (_, e) => e.Cancel = true;

            var main = lifetime.MainWindow!;
            main.Width = 1280;
            main.Height = 900;
            main.Show();
            var root = main.FindControl<ContentControl>("Root")!;

            var unlock = Assert.IsType<UnlockViewModel>(Assert.IsType<UnlockView>(root.Content).DataContext);
            Assert.True(unlock.Offer(vault));
            WindowInput.Drain();
            WindowInput.Click(main, Named<MaskedInput>(main, "Password"));
            WindowInput.Type(main, TempVault.Password);
            Key(main, PhysicalKey.Enter);
            await Until(() => root.Content is ShellView);
            var shell = Assert.IsType<ShellViewModel>(Assert.IsType<ShellView>(root.Content).DataContext);
            var items = Assert.IsType<EntriesViewModel>(shell.Content);
            DrawnFrame.Capture(main);

            // An https address opens through the launcher at a ⌘-click (Ctrl-click elsewhere) on its text, and its copy icon copies it.
            Select(main, items, "pane-login");
            Assert.False(Named<FieldRow>(main, "AgentAccessCard").IsEffectivelyVisible, "the card showed with no agent able to see the item");
            WindowInput.Reveal(main, Named<Control>(main, "UrlText"));
            WindowInput.CommandTap(main, Named<Control>(main, "UrlText"));
            Assert.Equal(["https://github.com/login"], launcher.Opened.Select(uri => uri.AbsoluteUri));
            WindowInput.Hover(main, Named<CopyableValue>(main, "CopyUrl"));
            Press(main, Named<CopyableValue>(main, "CopyUrl").CopyButton!);
            var copied = ClipboardContents.Hash("https://github.com/login");
            await Eventually.HoldsAsync(
                async () =>
                {
                    WindowInput.Drain();
                    return (await ClipboardContents.HashAsync(main))?.SequenceEqual(copied) == true;
                },
                _wait,
                "Copy never put the web address on the clipboard");

            // The item's menu holds a command that copies its reference, never the reference or its KeePass ID as text.
            Assert.DoesNotContain(Names(main), name => name.StartsWith("kp://", StringComparison.Ordinal));
            Assert.DoesNotContain("Copy reference", Names(main));
            var paneMenu = Named<Button>(main, "EntryMenu");
            Press(main, paneMenu);
            var rows = Menus.Rows((MenuFlyout)paneMenu.Flyout!);
            var menu = Names(TopLevel.GetTopLevel(rows.First())!);
            Assert.DoesNotContain(menu, name => name.StartsWith("kp://", StringComparison.Ordinal) || name.StartsWith("uuid ", StringComparison.Ordinal));
            Assert.Contains("Copy reference", menu);
            Assert.StartsWith("kp:///Work/pane-login", ToolTip.GetTip(rows.Single(row => row.Name == "CopyReference")) as string, StringComparison.Ordinal);
            ((MenuFlyout)paneMenu.Flyout!).Hide();

            // Any other scheme is text that opens nothing and says why.
            foreach (var title in (string[])["bookmarklet", "calculator"])
            {
                Select(main, items, title);
                WindowInput.CommandTap(main, Named<Control>(main, "UrlText"));
                Assert.True(Named<TextBlock>(main, "UrlNote").IsEffectivelyVisible, $"{title}'s address did not say why it opens nothing");
                Assert.True(Named<CopyableValue>(main, "CopyUrl").CopyButton!.IsEffectivelyEnabled);
            }

            Assert.Single(launcher.Opened);

            // After an agent receives pane-login's password, its card is there.
            var session = app.Authority!.Session.SessionId!;
            await using (var quiet = await ConnectAsync(app.Authority, vault, exposure: null))
            {
                var reply = quiet.RequestAsync(Request(vault, session), Token).AsTask();
                await Until(() => lifetime.Windows.Any(window => window is AgentCardWindow { IsVisible: true }));
                var prompt = lifetime.Windows.OfType<AgentCardWindow>().Single(window => window.IsVisible);
                await Until(() => prompt.FindControl<Button>("AllowOnce")!.IsEffectivelyEnabled && prompt.HasBeenInFront);
                DesktopApprovalTests.Click(prompt, "AllowOnce");
                Assert.Equal(AuditDecision.Granted, (await reply.WaitAsync(_wait, Token))!.Decision);

                // The timer's reading can fall here, where the attached agent can see every item.
                shell.EntryActivity!.Refresh();
            }

            // The pane shows the last reading, so one from after the agent left has to take the place of the one above.
            await Until(() => app.Authority.Clients.Count == 0, () => "the closed connection stayed attached");
            shell.EntryActivity.Refresh();

            // Agents is in Details, always shown at the pane's foot.
            Select(main, items, "pane-login");
            await Until(() => Named<FieldRow>(main, "AgentAccessCard").IsEffectivelyVisible, () => "pane-login's card never showed after its release");

            // A bridge announcing an exposure that covers bank shows bank's card, with nothing released.
            Select(main, items, "pane-bank");
            Assert.False(Named<FieldRow>(main, "AgentAccessCard").IsEffectivelyVisible);
            await using (await ConnectAsync(app.Authority, vault, exposure: ["Personal/*"]))
            {
                await Until(() => Named<FieldRow>(main, "AgentAccessCard").IsEffectivelyVisible, () => "bank's card never showed for an attached exposure");
            }

            main.Close();
        });

    /// <summary>A field's row names its kind on hover while it is read, but not while it is edited, where the tip would cover what is typed.</summary>
    [Fact]
    public Task A_field_row_keeps_its_tip_off_the_input_that_replaces_it() =>
        HeadlessSession.On(() =>
        {
            using var shell = new RenderedShell("keypaste-row-tip-");
            shell.Window.Width = 1400;
            var detail = shell.OpenPane();
            var opened = ItemEditTests.FieldRowOf(shell, "API_TOKEN");
            opened.Focus();
            Assert.True(RowKeys.Begin(opened));
            shell.Settle();
            Assert.True(detail.IsEditing);
            var input = shell.Window.GetVisualDescendants().OfType<SecretEditor>().Single(editor => editor.IsEffectivelyVisible && editor.DataContext is EditedFieldRow { OpenedName: "API_TOKEN" });
            var row = input.FindAncestorOfType<FieldRow>()!;
            Assert.Null(ToolTip.GetTip(row));

            WindowInput.Click(shell.Window, input);
            var typing = DateTime.UtcNow + TimeSpan.FromMilliseconds(ToolTip.GetShowDelay(row) * 3);

            while (DateTime.UtcNow < typing)
            {
                Thread.Sleep(100);
                WindowInput.Type(shell.Window, "x");
                Assert.False(ToolTip.GetIsOpen(row), "the row's tip opens over the input that replaces its value");
            }
        });

    private static CredentialRequest Request(string vault, string session) => new()
    {
        Entry = "Work/pane-login",
        Field = "password",
        Reason = "check the pane's agent card",
        Exposure = ["**"],
        ClientName = "claude-code",
        ClientLabel = "n5",
        Vault = vault,
        Session = session,
    };

    private static async Task<ApproverClient> ConnectAsync(AppAuthority authority, string vault, IReadOnlyList<string>? exposure)
    {
        var endpoint = Assert.IsType<AuthorityStatus.Serving>(authority.Status).Endpoint;
        var client = await ApproverClient.TryConnectAsync(endpoint, _wait, Token);
        Assert.NotNull(client);
        var attach = new AttachRequest(vault) { Client = new AttachClient("claude-code", "1.0", "n5"), Exposure = exposure };
        Assert.True((await client.AttachAsync(attach, Token))!.Attached);
        return client;
    }

    /// <summary>Chooses the item's row in the table, as a person does.</summary>
    private static void Select(Window window, EntriesViewModel items, string title)
    {
        JourneyDriver.PressRow(window, "Rows", row => row is EntryRow { Title: var shown } && shown == title);
        Assert.Equal(title, items.Selected?.Title);
    }

    private static List<string> Names(TopLevel root)
    {
        WindowInput.Drain();
        return [.. Visible(ControlAutomationPeer.CreatePeerForElement(root)).Select(peer => peer.GetName() ?? string.Empty)];
    }

    private static IEnumerable<AutomationPeer> Visible(AutomationPeer peer)
    {
        foreach (var child in peer.GetChildren())
        {
            if (child is ControlAutomationPeer { Owner.IsEffectivelyVisible: true })
            {
                yield return child;

                foreach (var descendant in Visible(child))
                {
                    yield return descendant;
                }
            }
        }
    }

    private static T Named<T>(Window window, string name)
        where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);

    private static void Press(Window window, Control control)
    {
        WindowInput.Reveal(window, control);
        WindowInput.Press(window, control);
        WindowInput.Release(window, control);
        WindowInput.Drain();
    }

    private static void Key(Window window, PhysicalKey key)
    {
        window.KeyPressQwerty(key, RawInputModifiers.None);
        window.KeyReleaseQwerty(key, RawInputModifiers.None);
        WindowInput.Drain();
    }

    private static void Attach(ClassicDesktopStyleApplicationLifetime lifetime)
    {
        var subscribe = typeof(ClassicDesktopStyleApplicationLifetime).GetMethod(
            "SubscribeGlobalEvents",
            BindingFlags.Instance | BindingFlags.NonPublic);

        Assert.True(subscribe is not null, "Avalonia no longer has SubscribeGlobalEvents; attach the lifetime another way");
        subscribe.Invoke(lifetime, null);
    }

    private static Task Until(Func<bool> condition, Func<string>? state = null) =>
        Eventually.HoldsAsync(() => { WindowInput.Drain(); return condition(); }, _wait, () => $"the app never reached that state{(state is null ? string.Empty : ": " + state())}");

    private sealed class RecordingLauncher : IWebLauncher
    {
        internal List<Uri> Opened { get; } = [];

        public Task<bool> OpenAsync(Uri address)
        {
            Opened.Add(address);
            return Task.FromResult(true);
        }
    }
}
