using System.Text;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Audit;
using Keypaste.Core.Internal;
using Keypaste.Core.Ipc;
using Keypaste.Core.Requests;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Security;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Cards;
using Keypaste.Desktop.Views.Sheets;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Desktop.Views.Vaults;
using Xunit;
using static Keypaste.Desktop.Tests.Session.JourneyDriver;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// From the four places, through the app as launch composes it, every act is reached, and the sidebar lists the vault's places, its
/// projects and its folders, with Suggestions, Security, Agents and Settings at its foot.
/// </summary>
/// <remarks>
/// <para>
/// Controls are pressed where the window draws them, and keys typed into it, so a control that is
/// hidden, covered or unbound fails here; no command is called directly.
/// </para>
/// <para>
/// As in <see cref="ClosingTheMainWindowTests"/>, the lifetime is attached through its internal
/// <c>SubscribeGlobalEvents</c> and the shutdown a closed window asks for is cancelled, because this
/// assembly shares one dispatcher. The vault is locked before the window closes: with a shell
/// showing, quitting calls a <c>Shutdown</c> that cannot be cancelled.
/// </para>
/// <para>
/// The home is the process's own (<see cref="IsolatedHome"/>), which other tests write to, so the
/// journey asserts only on records carrying its own client name.
/// </para>
/// </remarks>
[Collection(nameof(ProcessHomeAccount))]
[Trait("Level", "UI")]
public sealed class FourPlacesJourneyTests
{
    private const string _client = "four-places-journey";

    /// <summary>The bridge's client label, which History names the agent by.</summary>
    private const string _label = "four-places";
    private const string _sourcePassword = "foreign-source-password";

    [Fact]
    public Task Every_act_is_reached_from_the_four_places() =>
        HeadlessSession.On(async () =>
        {
            using var fixture = new TempVault();
            var vault = Path.Combine(fixture.Home, "journey.kdbx");

            using (var created = ClaimedVault.Create(vault, TempVault.Password))
            {
                created.AddEntry(new VaultEntry { GroupPath = "Work", Title = "github", Username = "me", Password = "gh-journey" });
                ProjectVariables.Set(created, "billing", "STRIPE_KEY", "sk-journey");
                TempVault.SeesInTheApp(created, _label);
                created.Save();
            }

            var foreign = Path.Combine(fixture.Home, "foreign.kdbx");
            KeePassInterop.WriteForeignUnchecked(foreign, Encoding.UTF8.GetBytes(_sourcePassword), null, "Argon2id", "ChaCha20");
            var picker = new FakeVaultFilePicker { ExistingPath = foreign };
            using var server = new FakeShareServer { Now = DateTimeOffset.UtcNow, AccountRequired = true, ConfirmAtOnce = true };
            using var account = AppsHomeAccount.SignedOut();

            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            Attach(lifetime);
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Pickers = _ => picker, ShareTransport = server };
            app.Launch(lifetime);
            lifetime.ShutdownRequested += (_, e) => e.Cancel = true;

            var main = lifetime.MainWindow!;
            main.Width = 1280;
            main.Height = 800;
            main.Show();
            var root = main.FindControl<ContentControl>("Root")!;

            // Unlock through the unlock screen, as a person does.
            var unlock = Assert.IsType<UnlockViewModel>(Assert.IsType<UnlockView>(root.Content).DataContext);
            Assert.True(unlock.Offer(vault, null));
            WindowInput.Drain();
            WindowInput.Click(main, Named<MaskedInput>(main, "Password"));
            WindowInput.Type(main, TempVault.Password);
            Key(main, PhysicalKey.Enter, RawInputModifiers.None);
            await Until(() => root.Content is ShellView);
            var shell = Assert.IsType<ShellViewModel>(Assert.IsType<ShellView>(root.Content).DataContext);
            DrawnFrame.Capture(main);

            // The sidebar heads the vault in view and lists its places, then Suggestions, Security, Agents and Settings at its foot; there is one search, in the title bar.
            Assert.Equal(shell.VaultInView.Title, Named<Button>(main, "VaultHeading").GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "VaultTitle").Text);
            // Suggestions lists at least the import, for so small a vault; how many more depends on this computer.
            await Until(() => shell.Suggestions.Rows.Count > 0);
            DrawnFrame.Capture(main);
            var foot = Names(Named<ListBox>(main, "FootNav"));
            Assert.StartsWith("Suggestions", foot[0], StringComparison.Ordinal);
            Assert.StartsWith("Security", foot[1], StringComparison.Ordinal);
            Assert.StartsWith("Agents", foot[2], StringComparison.Ordinal);
            Assert.Equal(["Settings"], foot[3..]);
            var sidebar = Names(Named<ListBox>(main, "Nav"));
            Assert.Equal(["All items", "Trash", "Projects", "billing", "Folders", "Work"], sidebar);
            Assert.DoesNotContain(main.GetVisualDescendants().OfType<Control>(), control => control.Name is "Search" or "McpCard");
            Assert.Equal(["TitleSearch"], main.GetVisualDescendants().OfType<Keypaste.Desktop.Controls.SearchField>().Where(box => box.IsEffectivelyVisible).Select(box => box.Name));

            // An item found by the one search, in the vault's one flat list.
            Chord(main, PhysicalKey.Digit1);
            Chord(main, PhysicalKey.F);
            WindowInput.Type(main, "git");
            main.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            main.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            WindowInput.Drain();
            var items = Assert.IsType<EntriesViewModel>(shell.Content);
            PressRow(main, "Rows", row => row is EntryRow { Title: "github" });
            Assert.Equal("github", items.Selected?.Title);
            AccentElements.AssertOne(main, null, "Items, an item open");

            // A project's variables, from Projects; the vault's All items returns to the items.
            PressRow(main, "Nav", row => row is ProjectRow { Name: "billing" });
            var env = Assert.IsType<EnvSetsViewModel>(shell.Content);
            Assert.Equal(["STRIPE_KEY"], env.OpenProject!.Table.Keys.Select(key => key.Name));
            Assert.True(Named<Button>(main, "ImportEnv").IsEffectivelyEnabled);
            AccentElements.AssertOne(main, Named<Button>(main, "NewKey"), "a project's table, whose primary action is New key while nothing waits to be saved");
            Assert.False(shell.HasBack);
            PressRow(main, "Nav", row => row is PlaceRow { Place: ItemPlace.All, IsTop: false });
            Assert.IsType<EntriesViewModel>(shell.Content);

            // A KDBX import, from the File menu's Import.
            app.Menus!.All.Single(command => command.Header == AppCommands.ImportHeader).Run();
            WindowInput.Drain();
            // DESIGN 204's sheet comes first: a KeePass file, chosen, then Continue.
            await Until(() => shell.HasImportSheet);
            Press(main, Named<Button>(main, "ChooseImportFile"));
            await Until(() => shell.ImportSheet is { } sheet && sheet.ContinueCommand.CanExecute(null));
            Press(main, Named<Button>(main, "ContinueImport"));
            await Until(() => shell.Import is not null);
            Press(main, Named<Button>(main, "ChooseCopy"));
            WindowInput.Click(main, Named<MaskedInput>(main, "ImportPassword"));
            WindowInput.Type(main, _sourcePassword);
            Press(main, main.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible && ReferenceEquals(button.Command, shell.Import!.UnlockCommand)));
            await Until(() => shell.Import is { CanConfirm: true });
            AccentElements.AssertOne(main, Named<Button>(main, "ImportConfirm"), "the import dialog");
            Press(main, Named<Button>(main, "ImportConfirm"));
            await Until(() => !shell.HasImport);
            Assert.Contains(app.Authority!.Session.Unlocked!.ReadEntries(), entry => entry.Title == "Checking");

            // Share…, from the item header's own button.
            Chord(main, PhysicalKey.Digit1);
            items = Assert.IsType<EntriesViewModel>(shell.Content);
            PressRow(main, "Rows", row => row is EntryRow { Title: "github" });
            Press(main, Named<Button>(main, "ShareItem"));
            Assert.True(shell.HasShare);

            // Signed out, the sheet signs in by an emailed link first, asking for the terms of use before the first link is mailed.
            Press(main, Named<TextBox>(main, "SignInEmail"));
            WindowInput.Type(main, "journey@acme.dev");
            AccentElements.AssertOne(main, Named<Button>(main, "SendSignInLink"), "the share dialog signed out");
            Press(main, Named<Button>(main, "SendSignInLink"));
            await Until(() => main.OwnedWindows.OfType<TermsAgreementWindow>().Any());
            Assert.Empty(server.Mailed);
            var terms = main.OwnedWindows.OfType<TermsAgreementWindow>().Single();
            DrawnFrame.Capture(terms);
            WindowInput.Tap(terms, Named<Button>(terms, "Agree"));
            await Until(() => !main.OwnedWindows.OfType<TermsAgreementWindow>().Any(), () => "the terms window is still open");
            await Until(() => shell.Share is { NeedsAccount: false });
            Assert.Equal("journey@acme.dev", Assert.Single(server.Mailed));
            WindowInput.Drain();

            // A disabled primary button is drawn grey, not in the accent, so the frame is read only once Create link can be pressed.
            await Until(() => CreateLink(main) is { IsEffectivelyEnabled: true }, () => CreateLinkState(main, shell.Share));
            AccentElements.AssertOne(main, Named<Button>(main, "CreateLink"), $"the share dialog ({CreateLinkState(main, shell.Share)})");
            Press(main, Named<Button>(main, "CreateLink"));
            await Until(() => main.GetVisualDescendants().OfType<Control>().Any(control => control.Name == "SharedLink" && control.IsEffectivelyVisible));
            AccentElements.AssertOne(main, Named<Button>(main, "CopySharedLink"), "the share dialog with its link made");
            WindowInput.Escape(main);
            Assert.False(shell.HasShare);
            Assert.Single(server.Shares);

            // An agent's request, approved in the app's own prompt, which the app records before it answers.
            var session = app.Authority.Session.SessionId!;
            await using var client = await ConnectAsync(app.Authority, vault);
            var reply = client.RequestAsync(Request(vault, session), Token).AsTask();
            await Until(() => lifetime.Windows.Any(window => window is AgentCardWindow { IsVisible: true }));
            var prompt = lifetime.Windows.OfType<AgentCardWindow>().Single(window => window.IsVisible);
            await Until(() => prompt.FindControl<Button>("AllowOnce")!.IsEffectivelyEnabled && prompt.HasBeenInFront);
            DesktopApprovalTests.Click(prompt, "AllowOnce");
            var answered = await reply.WaitAsync(Wait, Token);
            Assert.Equal(AuditDecision.Granted, answered!.Decision);

            // Security › Activity log: the records and the chain's check.
            Chord(main, PhysicalKey.Digit3);
            main.GetVisualDescendants().OfType<ListBox>().Single(list => list is { Name: "PlaceSections", IsEffectivelyVisible: true }).SelectedItem = SecuritySectionChoice.ActivityLog;
            Dispatcher.UIThread.RunJobs();
            var log = Assert.IsType<LogViewModel>(shell.Content);
            AccentElements.AssertOne(main, null, "Activity");
            // The app reads and checks the log off the screen's thread and posts the rows back, so they arrive after the press.
            await Until(() => log.Rows.Any(row => row.Actor == _label), () => $"Activity shows {log.Rows.Count} rows, none from {_label}");
            log.VerifyCommand.Press();
            Assert.True(log.VerdictShown);
            AccentElements.AssertOne(main, null, "Activity, its verdict shown");

            // Security › Shared links: the share links, revoked.
            Chord(main, PhysicalKey.Digit3);
            AccentElements.AssertOne(main, null, "Security");
            // The toasts the share and the prompt left, the clipboard's countdown among them, lie over the content until closed.
            // Each is held as the pointer on it holds it, before anything else runs: its clock is the system's, and one that ran out
            // while the window drew the pointer's way to it would leave no Close to press.
            var toasts = shell.Toasts.Shown.ToList();
            toasts.ForEach(toast => toast.Hold());

            foreach (var toast in toasts)
            {
                Press(main, main.GetVisualDescendants().OfType<Button>().First(button => button.IsEffectivelyVisible && ReferenceEquals(button.Command, toast.CloseCommand)));
            }

            if (shell.Clipboard.IsCounting)
            {
                Press(main, main.GetVisualDescendants().OfType<Button>().First(button => button.IsEffectivelyVisible && ReferenceEquals(button.Command, shell.Clipboard.ClearNowCommand)));
            }

            main.GetVisualDescendants().OfType<ListBox>().Single(list => list is { Name: "PlaceSections", IsEffectivelyVisible: true }).SelectedItem = SecuritySectionChoice.SharedLinks;
            Dispatcher.UIThread.RunJobs();
            var links = Assert.IsType<SharingViewModel>(shell.Content);
            await Until(() => links.Rows.Count == 1);
            AccentElements.AssertOne(main, null, "share links");
            DrawnFrame.Capture(main);
            Press(main, main.GetVisualDescendants().OfType<Button>().First(button => button.IsEffectivelyVisible && ReferenceEquals(button.Command, links.RevokeRowCommand)));
            Assert.Single(server.Shares);
            Press(main, main.GetVisualDescendants().OfType<Button>().First(button => button is { Name: "ConfirmRevoke", IsEffectivelyVisible: true }));
            await Until(() => server.Shares.Count == 0);

            // Security, then Trash from the vault's places, then the lock, before the window closes.
            Chord(main, PhysicalKey.Digit3);
            Assert.IsType<RecommendationsViewModel>(shell.Content);
            Chord(main, PhysicalKey.Digit1);
            PressRow(main, "Nav", row => row is PlaceRow { Place: ItemPlace.Trash });
            Assert.IsType<TrashViewModel>(shell.Content);
            AccentElements.AssertOne(main, null, "Trash");
            Chord(main, PhysicalKey.L);
            await Until(() => root.Content is UnlockView);
            main.Close();
        });

    private static CredentialRequest Request(string vault, string session) => new()
    {
        Entry = "Work/github",
        Field = "password",
        Reason = "run the journey's deploy",
        Exposure = ["**"],
        ClientName = _client,
        ClientLabel = _label,
        Vault = vault,
        Session = session,
    };

    /// <summary>What the automation tree names each row of a list, as a screen reader reads them.</summary>
    private static List<string> Names(ListBox list)
    {
        List<string> names = [];
        Walk(ControlAutomationPeer.CreatePeerForElement(list));
        return names;

        void Walk(AutomationPeer peer)
        {
            if (peer.GetAutomationControlType() == AutomationControlType.ListItem)
            {
                names.Add(peer.GetName());
                return;
            }

            foreach (var child in peer.GetChildren())
            {
                Walk(child);
            }
        }
    }

    private static Button? CreateLink(Window window) =>
        window.GetVisualDescendants().OfType<Button>().SingleOrDefault(button => button.Name == "CreateLink");

    /// <summary>Whether Create link is enabled, visible and drawn on top where it is pressed, and why the sheet says no link can be made, if it does.</summary>
    private static string CreateLinkState(Window window, SharingViewModel? share)
    {
        if (CreateLink(window) is not { } button)
        {
            return "Create link is not in the window";
        }

        var centre = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window);
        var onTop = centre is { } at && window.GetVisualAt(at)?.GetSelfAndVisualAncestors().Contains(button) == true;
        return $"Create link enabled: {button.IsEffectivelyEnabled}, visible: {button.IsEffectivelyVisible}, "
            + $"drawn: {button.IsArrangeValid && button.Bounds.Width > 0 && button.Bounds.Height > 0} at {button.Bounds}, on top at its centre: {onTop}; "
            + $"needs an account: {share?.NeedsAccount}, unavailable: {share?.Unavailable ?? "no"}";
    }

    private static async Task<ApproverClient> ConnectAsync(AppAuthority authority, string vault)
    {
        var endpoint = Assert.IsType<AuthorityStatus.Serving>(authority.Status).Endpoint;
        var client = await ApproverClient.TryConnectAsync(endpoint, Wait, Token);
        Assert.NotNull(client);
        Assert.True((await client.AttachAsync(new AttachRequest(vault) { Client = new AttachClient(_client, "1.0", _label) }, Token))!.Attached);
        return client;
    }
}
