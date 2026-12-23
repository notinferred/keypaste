using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Settings;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Desktop.Views.Vaults;
using Xunit;
using static Keypaste.Desktop.Tests.Session.JourneyDriver;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// Through the app as launch composes it, Environments shows both projects,
/// where each value lives, the entry two stages share and the tag that puts its entry in no
/// project; it adds an entry to a stage, takes another out, replaces the shared value, saves a
/// variable typed in the add row as its own item with no item asked for, imports a <c>.env</c>,
/// sets the project's folder and moves the plain <c>.env</c> found there into keypaste, and a declined
/// or refused act writes nothing. Every value lands where <c>keypaste run</c> reads it.
/// </summary>
/// <remarks>
/// Driven as <see cref="OneHomeJourneyTests"/> is, pressing controls where the window draws them,
/// with every frame held to the amber rule. The vault is written through Core in a project layout
/// KeePassXC reads in <c>Keypaste.Core.Tests.KeePassXC.ProjectsTests</c>.
/// </remarks>
[Trait("Level", "UI")]
public sealed class ProjectsJourneyTests
{
    private const string _webKey = "web-journey-c4";
    private const string _webProdKey = "web-prod-journey-c4";
    private const string _stripeKey = "stripe-journey-c4";
    private const string _replaced = "stripe-replaced-c4";
    private const string _imported = "imported-journey-c4";
    private const string _typed = "typed-journey-c4";
    private const string _moved = "moved-journey-c4";

    [Fact]
    public Task The_projects_screen_shows_where_values_live_and_changes_entries_only_when_asked() =>
        HeadlessSession.On(async () =>
        {
            using var fixture = new TempVault();
            var vault = Path.Combine(fixture.Home, "projects.kdbx");
            var stripe = new EntryName("services", "Stripe");
            var mail = new EntryName("services", "Mail");
            var queue = new EntryName("services", "Queue");
            EntryName Own(string key) => EnvStore.VariableItem("billing", key);

            using (var created = ClaimedVault.Create(vault, TempVault.Password))
            {
                Seed(created, "apps", "Web", "WEB_KEY", _webKey, "env:web");
                Seed(created, "apps", "WebProd", "WEB_KEY", _webProdKey, "env:web:prod");
                Seed(created, "services", "Stripe", "STRIPE_KEY", _stripeKey, "env:billing", "env:billing:staging");
                Seed(created, "services", "Mail", "MAIL_KEY", "mail-journey-c4", "env:billing");
                Seed(created, "services", "Odd", "ODD_KEY", "odd-journey-c4", "env:billing:Prod");
                Seed(created, "services", "Queue", "QUEUE_KEY", "queue-journey-c4");
                created.Save();
            }

            var billingDirectory = Directory.CreateDirectory(Path.Combine(fixture.Home, "billing")).FullName;
            File.WriteAllText(Path.Combine(billingDirectory, ".env"), $"FOLDER_KEY={_moved}\n");

            var dotEnv = Path.Combine(fixture.Home, "billing.env");
            File.WriteAllText(dotEnv, $"IMPORTED_KEY={_imported}\n");
            var references = Path.Combine(fixture.Home, EnvReferenceFile.FileName);
            var picker = new FakeVaultFilePicker { DotEnvPath = dotEnv, ReferencePath = references };

            {
                using var lifetime = new ClassicDesktopStyleApplicationLifetime();
                Attach(lifetime);
                var preferences = new DesktopPreferences(fixture.Home);
                preferences.Update(AppSettings.Default with { StayInTray = true, CloseAsked = true });

                using var app = new App
                {
                    KeyDerivation = CheapKeyDerivation.Policy,
                    Preferences = preferences,
                    Pickers = _ => picker,
                };
                app.Launch(lifetime);
                lifetime.ShutdownRequested += (_, e) => e.Cancel = true;

                var main = lifetime.MainWindow!;
                main.Width = 1280;
                main.Height = 800;
                main.Show();
                var root = main.FindControl<ContentControl>("Root")!;

                var unlock = Assert.IsType<UnlockViewModel>(Assert.IsType<UnlockView>(root.Content).DataContext);
                Assert.True(unlock.Offer(vault, null));
                WindowInput.Drain();
                WindowInput.Click(main, Named<MaskedInput>(main, "Password"));
                WindowInput.Type(main, TempVault.Password);
                Key(main, PhysicalKey.Enter, RawInputModifiers.None);
                await Until(() => root.Content is ShellView);
                var shell = Assert.IsType<ShellViewModel>(Assert.IsType<ShellView>(root.Content).DataContext);
                var unlocked = app.Authority!.Session.Unlocked!;
                DrawnFrame.Capture(main);

                // Both projects under the vault's Environments, each value's entry, the entry two stages share and the ignored tag.
                PressRow(main, "Nav", row => row is ProjectRow { Name: "billing" });
                var screen = Assert.IsType<EnvSetsViewModel>(shell.Content);
                var names = AutomationNames(main);
                Assert.Contains("web", names);
                Assert.Contains("billing", names);
                Assert.Contains("From Stripe", names);
                Assert.DoesNotContain("From Mail", names);
                Assert.Contains("Add stage", names);
                Assert.Contains("Odd's tag Prod isn't a stage name.", names);
                Assert.DoesNotContain("Run in a terminal", names);
                AccentElements.AssertOne(main, null, "a project's keys and entries, which has no primary action while nothing is open");

                // An entry added to staging, under Edit's Items in each stage: asked first, nothing written when declined.
                ChooseFromMore(main, "ProjectItems");
                Assert.Contains("also dev", AutomationNames(main));
                Press(main, ByName<Button>(main, "Add an item to staging"));
                AccentElements.AssertOne(main, null, "the add-entry form, which has no action until an item is chosen");
                Fill(main, "Find an item", "Queue");
                PressRow(main, "EntryCandidates", candidate => candidate is EnvEntryCandidate { Display: "Queue" });
                Assert.Contains("Queue adds QUEUE_KEY to staging.", AutomationNames(main));
                AssertOneRevealed(main, Named<Button>(main, "ConfirmTagChange"), "adding an entry, asked");
                Unchanged(vault, () => Press(main, Named<Button>(main, "CancelTagChange")));
                PressRow(main, "EntryCandidates", candidate => candidate is EnvEntryCandidate { Display: "Queue" });
                Press(main, Named<Button>(main, "ConfirmTagChange"));
                Assert.Null(screen.Error);
                Assert.Contains("env:billing:staging", Saved(vault, queue));

                // Mail taken out of dev, kept with its field; declined first.
                Press(main, ByName<Button>(main, "Remove Mail from dev"));
                Assert.Contains("Leaving billing/dev: MAIL_KEY.", AutomationNames(main));
                AccentElements.AssertOne(main, null, "taking an entry out, asked, whose Remove is the danger tint");
                Unchanged(vault, () => Press(main, Named<Button>(main, "CancelTagChange")));
                Press(main, ByName<Button>(main, "Remove Mail from dev"));
                Press(main, Named<Button>(main, "ConfirmTagChange"));
                Assert.Null(screen.Error);
                Assert.Empty(Saved(vault, mail));
                Assert.NotNull(unlocked.ReadField(mail, "MAIL_KEY"));

                // The shared value replaced, its form naming both stages; cancelled first.
                Press(main, Named<Button>(main, "ItemsDone"));
                var project = screen.OpenProject!;
                // Replace value… is the row's menu's, which ContextMenuTests opens; here its command, as that menu runs it.
                Variable(project, "STRIPE_KEY").ReplaceCommand.Execute(null);
                WindowInput.Drain();
                Assert.Contains(
                    "New value for STRIPE_KEY on services/Stripe, which billing/dev and billing/staging read. The old one stays in the item's history.",
                    AutomationNames(main));
                AssertOneRevealed(main, ByCommand(main, project.ConfirmReplaceCommand), "replacing the shared value");
                Unchanged(vault, () => Press(main, ByCommand(main, project.CancelReplaceCommand)));
                Variable(project, "STRIPE_KEY").ReplaceCommand.Execute(null);
                WindowInput.Drain();
                WindowInput.Click(main, Named<MaskedInput>(main, "ReplacementEnvValue"));
                WindowInput.Type(main, _replaced);
                Press(main, ByCommand(main, project.ConfirmReplaceCommand));
                Assert.Null(screen.Error);
                Assert.Equal(_replaced, unlocked.ReadField(stripe, "STRIPE_KEY"));

                // A variable typed in the add row lands on its own item at once, no item asked for: the name in capitals as it is
                // typed, = moving to the Value; a name core refuses says why under the row on Save and writes nothing.
                Press(main, Named<Button>(main, "AddVariable"));
                WindowInput.Click(main, Named<TextBox>(main, "NewVariableName"));
                WindowInput.Type(main, "url=" + _typed);
                Assert.Equal("URL", project.Paste.NewName);
                Assert.DoesNotContain(_typed, AutomationNames(main));
                Unchanged(vault, () => Key(main, PhysicalKey.Enter, RawInputModifiers.None));
                Assert.NotNull(project.Paste.NewProblem);
                Key(main, PhysicalKey.Escape, RawInputModifiers.None);
                Assert.True(project.Paste.HasDraft, "Escape lost what was typed without asking");
                Press(main, Named<Button>(main, "ConfirmDiscard"));
                Assert.False(project.Paste.HasDraft);
                Press(main, Named<Button>(main, "AddVariable"));
                WindowInput.Click(main, Named<TextBox>(main, "NewVariableName"));
                WindowInput.Type(main, "new key=" + _typed);
                Assert.DoesNotContain(_typed, AutomationNames(main));
                Key(main, PhysicalKey.Enter, RawInputModifiers.None);
                Assert.Null(screen.Error);
                Assert.False(project.Paste.IsPreviewing);
                Assert.Equal(["env:billing"], Saved(vault, Own("NEW_KEY")));
                Assert.Equal(_typed, unlocked.ReadField(Own("NEW_KEY"), "NEW_KEY"));
                Assert.True(unlocked.Fields(Own("NEW_KEY"))!.Single(field => field.Name == "NEW_KEY").IsProtected);

                // A .env from anywhere imported, its file kept as it was, after its review.
                ChooseFromMore(main, "ProjectImportEnv");
                await Until(() => project.Folder.IsReviewingMove, () => screen.Error ?? "no review");
                AssertOneRevealed(main, Named<Button>(main, "ConfirmMove"), "the import's review");
                Press(main, Named<Button>(main, "ImportKeep"));
                Assert.Null(screen.Error);
                Assert.True(File.Exists(dotEnv));
                Assert.Equal(_imported, unlocked.ReadField(Own("IMPORTED_KEY"), "IMPORTED_KEY"));

                // The sealed file, for keypaste run and the hook to verify and load.
                ChooseFromMore(main, "ProjectExportEnv");
                await Until(() => File.Exists(references));
                Assert.StartsWith($"[billing id={Core.Projects.ProjectRecords.Find(unlocked, "billing")!.Id}]\n# keypaste-seal: 1 ", File.ReadAllText(references), StringComparison.Ordinal);

                // The folder this computer allowed is the project's, as a run's Allow this folder records it; the plain .env found there is
                // offered against dev, then moved once asked. No folder line or stage form is left to set it, and nothing writes projects.json.
                Assert.Null(main.GetVisualDescendants().OfType<Control>().FirstOrDefault(control => control.Name is "FolderLine" or "ChangeFolder" or "FolderStage"));
                var session = app.Authority!.Session;
                Assert.True(session.Read(open =>
                    session.FoldersOf(open)!.TryRemove(fixture.Home, out _)
                    && session.FoldersOf(open)!.TryAllow(billingDirectory, Core.Projects.ProjectRecords.Find(open, "billing")!.Id, string.Empty, DateTimeOffset.UnixEpoch, out _), false));
                project.Folder.Refresh(project.Folder.Stages);
                Assert.False(File.Exists(Path.Combine(fixture.Home, "projects.json")));
                Assert.True(project.Folder.OffersMove);
                Assert.Contains("1 variable that isn't in dev yet", project.Folder.BannerText, StringComparison.Ordinal);
                var offer = Named<ToastBox>(main, "MoveBanner");
                var import = ByCommand(main, project.Folder.BeginMoveCommand);
                Assert.Equal("Import…", import.Content);
                var source = Path.Combine(billingDirectory, ".env");
                var beforeImport = File.ReadAllBytes(source);
                Unchanged(vault, () => Press(main, import));
                Assert.True(project.Folder.IsReviewingMove);
                Assert.False(offer.IsEffectivelyVisible);
                Assert.Equal("FOLDER_KEY", Assert.Single(project.Folder.MoveRows).Key);
                Assert.DoesNotContain(_moved, AutomationNames(main));
                Unchanged(vault, () => Press(main, ByCommand(main, project.Folder.CancelMoveCommand)));
                Assert.True(offer.IsEffectivelyVisible);

                // Dismiss the discovery, then choose the very same file from the project's menu.
                var dismiss = ByCommand(main, project.Folder.DismissCommand);
                Assert.Equal("Dismiss", AutomationProperties.GetName(dismiss));
                Unchanged(vault, () => Press(main, dismiss));
                project.Folder.Refresh(project.Folder.Stages);
                Assert.False(offer.IsEffectivelyVisible);
                Assert.False(project.Folder.OffersMove);
                Assert.True(project.Folder.ChooseFileCommand.CanExecute(null));
                picker.DotEnvPath = source;
                Unchanged(vault, () => ChooseFromMore(main, "ProjectImportEnv"));
                await Until(() => project.Folder.IsReviewingMove, () => screen.Error ?? "no review after dismissal");
                Assert.Equal(PathIdentity.Canonical(billingDirectory), picker.StartedIn);
                Assert.Equal(beforeImport, File.ReadAllBytes(source));
                Assert.False(File.Exists(Path.Combine(billingDirectory, EnvReferenceFile.FileName)));
                // The row's own words; its type menu and link command are objects of their own, compared by what they say.
                Assert.Equal(
                    [("FOLDER_KEY", "new", string.Empty, false, "→ field on billing · dev", "FOLDER_KEY, field on billing, stage dev", (FieldType?)FieldType.Secret)],
                    project.Folder.MoveRows.Select(row => (row.Key, row.Change, row.Also, row.IsRefused, row.Destination, row.Spoken, row.Type)));
                Assert.DoesNotContain(_moved, AutomationNames(main));
                AssertOneRevealed(main, Named<Button>(main, "ConfirmMove"), "moving the folder's .env");
                Press(main, Named<Button>(main, "ConfirmMove"));
                Assert.Null(screen.Error);
                Assert.Equal(_moved, unlocked.ReadField(Own("FOLDER_KEY"), "FOLDER_KEY"));
                Assert.False(File.Exists(Path.Combine(billingDirectory, ".env")));
                Assert.StartsWith("# keypaste-seal: 1 ", File.ReadAllLines(Path.Combine(billingDirectory, EnvReferenceFile.FileName)).Last(), StringComparison.Ordinal);
                Assert.False(project.Folder.OffersMove);

                // What the app wrote is what keypaste run resolves.
                using (var reread = ClaimedVault.Open(vault, TempVault.Password))
                {
                    Assert.Equal(
                        ["FOLDER_KEY", "IMPORTED_KEY", "NEW_KEY", "STRIPE_KEY"],
                        EnvResolution.List(reread, "billing", "dev").Variables.Select(variable => variable.Key).Order(StringComparer.Ordinal));
                }

                // A lock forgets what the screen held.
                Chord(main, PhysicalKey.L);
                await Until(() => root.Content is UnlockView);
                main.Close();
            }
        });

    private static void Seed(Vault vault, string group, string title, string key, string value, params string[] tags)
    {
        var entry = new EntryName(group, title);
        vault.AddEntry(new VaultEntry { GroupPath = group, Title = title, Password = title + "-login" });
        Assert.True(vault.SetFields(entry, [new FieldWrite(key, value)]));

        foreach (var tag in tags)
        {
            Assert.True(vault.AddTag(entry, tag));
        }
    }

    /// <summary>The tags the saved file holds for an entry, read by a second open as another program would.</summary>
    private static IReadOnlyList<string> Saved(string vault, EntryName entry)
    {
        using var reopened = ClaimedVault.Open(vault, TempVault.Password);
        return reopened.Tags(entry) ?? [];
    }

    private static void Unchanged(string vault, Action act)
    {
        var before = File.ReadAllBytes(vault);
        act();
        Assert.Equal(before, File.ReadAllBytes(vault));
    }

    private static void AssertOneRevealed(Window window, Control primary, string at)
    {
        WindowInput.Reveal(window, primary);
        AccentElements.AssertOne(window, primary, at);
    }

    private static void ChooseFromMore(Window window, string item)
    {
        Press(window, Named<Button>(window, "ProjectMore"));
        var menu = Assert.IsAssignableFrom<MenuFlyout>(Named<Button>(window, "ProjectMore").Flyout);
        var entry = menu.Items.OfType<MenuItem>().Single(candidate => candidate.Name == item);
        if (item == "ProjectImportEnv")
        {
            Assert.Equal("Import .env…", entry.Header);
            Assert.True(entry.IsEffectivelyVisible && entry.IsEffectivelyEnabled);
        }

        entry.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        menu.Hide();
        WindowInput.Drain();
    }

    private static void Fill(Window window, string field, string text)
    {
        var box = ByName<TextBox>(window, field);
        WindowInput.Click(window, box);
        box.Clear();
        WindowInput.Type(window, text);
    }

    private static T ByName<T>(Window window, string name)
        where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(control => control.IsEffectivelyVisible && AutomationProperties.GetName(control) == name);

    private static Button ByCommand(Window window, System.Windows.Input.ICommand command) =>
        window.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible && ReferenceEquals(button.Command, command));

    private static EnvVariableRow Variable(EnvProjectViewModel project, string key) =>
        project.Variables.Single(variable => variable.Key == key);
}
