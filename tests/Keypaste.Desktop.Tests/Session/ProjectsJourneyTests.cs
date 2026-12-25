using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Projects;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Desktop.Views.Vaults;
using Xunit;
using static Keypaste.Desktop.Tests.Session.JourneyDriver;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// Through the app as launch composes it, Projects shows both projects and one of them as a table: a value another item gives is changed in
/// its cell with every place named first, a key is added as its own item with no item asked for, and a <c>.env</c> is checked, then imported,
/// from anywhere and from the project's folder. What is typed waits for one Save, and an act put away or refused writes nothing. Every value
/// lands where <c>keypaste run</c> reads it.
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
            EntryName Own(string key) => EnvStore.VariableItem("billing", key);

            using (var created = ClaimedVault.Create(vault, TempVault.Password))
            {
                Seed(created, "apps", "Web", "WEB_KEY", _webKey, "env:web");
                Seed(created, "apps", "WebProd", "WEB_KEY", _webProdKey, "env:web:prod");
                Seed(created, "services", "Stripe", "STRIPE_KEY", _stripeKey, "env:billing", "env:billing:staging");
                Seed(created, "services", "Mail", "MAIL_KEY", "mail-journey-c4", "env:billing");
                Seed(created, "services", "Odd", "ODD_KEY", "odd-journey-c4", "env:billing:Prod");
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
                preferences.Update(settings => settings with { StayInTray = true, CloseAsked = true });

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
                Assert.Contains("STRIPE_KEY", names);
                Assert.Contains("MAIL_KEY", names);
                Assert.Contains("Odd's tag env:billing:Prod isn't an environment's name, so no environment reads it", names);
                Assert.DoesNotContain("Run in a terminal", names);
                AccentElements.AssertOne(main, Named<Button>(main, "NewKey"), "a project's table, whose primary action is New key while nothing waits to be saved");

                // A value another item gives, typed over in its cell: every place that changes is named first, Escape puts it back, and
                // what is kept waits, unsaved, until Save.
                var project = screen.OpenProject!;
                var stripeCell = Cell(main, "STRIPE_KEY", "dev");
                Unchanged(vault, () =>
                {
                    WindowInput.Tap(main, stripeCell);
                    WindowInput.Drain();
                    Assert.Contains("Stripe", Named<TextBlock>(main, "AlsoChanges").Text, StringComparison.Ordinal);
                    Assert.Contains("staging", Named<TextBlock>(main, "AlsoChanges").Text, StringComparison.Ordinal);
                    WindowInput.Type(main, "never-kept");
                    Key(main, PhysicalKey.Escape, RawInputModifiers.None);
                });
                Assert.False(project.Table.HasChanges);
                Unchanged(vault, () =>
                {
                    WindowInput.Tap(main, stripeCell);
                    WindowInput.Type(main, _replaced);
                    Key(main, PhysicalKey.Enter, RawInputModifiers.None);
                });
                Assert.Equal(2, project.Table.ChangeCount);
                Assert.DoesNotContain(_replaced, AutomationNames(main));
                AssertOneRevealed(main, Named<Button>(main, "SaveChanges"), "a project's table with changes to save");
                Press(main, Named<Button>(main, "SaveChanges"));
                Assert.Null(screen.Error);
                Assert.Equal(_replaced, unlocked.ReadField(stripe, "STRIPE_KEY"));

                // A new key: a name core refuses says why under the row and writes nothing; the next lands on its own item, no item asked for.
                Press(main, Named<Button>(main, "NewKey"));
                WindowInput.Type(main, "url");
                Unchanged(vault, () => Key(main, PhysicalKey.Enter, RawInputModifiers.None));
                Assert.NotNull(project.Table.NewKey!.Problem);
                WindowInput.Type(main, "NEW_KEY");
                Key(main, PhysicalKey.Tab, RawInputModifiers.None);
                WindowInput.Type(main, _typed);
                Unchanged(vault, () => Key(main, PhysicalKey.Enter, RawInputModifiers.None));
                Assert.Null(project.Table.NewKey);
                Assert.DoesNotContain(_typed, AutomationNames(main));
                Press(main, Named<Button>(main, "SaveChanges"));
                Assert.Null(screen.Error);
                Assert.Equal(["env:billing"], Saved(vault, Own("NEW_KEY")));
                Assert.Equal(_typed, unlocked.ReadField(Own("NEW_KEY"), "NEW_KEY"));
                Assert.True(unlocked.Fields(Own("NEW_KEY"))!.Single(field => field.Name == "NEW_KEY").IsProtected);

                // A .env from anywhere, checked before it is imported, its file kept as it was.
                Press(main, Named<Button>(main, "ImportEnv"));
                await Until(() => project.IsImporting, () => screen.Error ?? "no import check");
                AssertOneRevealed(main, Named<Button>(main, "ConfirmImport"), "the import check");
                Assert.DoesNotContain(_imported, AutomationNames(main));
                Press(main, Named<Button>(main, "ConfirmImport"));
                Assert.Null(screen.Error);
                Assert.True(File.Exists(dotEnv));
                Assert.Equal(_imported, unlocked.ReadField(Own("IMPORTED_KEY"), "IMPORTED_KEY"));

                // The sealed file, for keypaste run and the hook to verify and load.
                app.Menus!.All.Single(command => command.Header == Strings.ExportEnvKeypasteLabel).Run();
                await Until(() => File.Exists(references));
                Assert.StartsWith($"[billing id={Core.Projects.ProjectRecords.Find(unlocked, "billing")!.Id}]\n# keypaste-seal: 1 ", File.ReadAllText(references), StringComparison.Ordinal);

                // The .env of the project's folder: a check that is cancelled writes nothing, and its import links the folder.
                picker.DotEnvPath = Path.Combine(billingDirectory, ".env");
                Press(main, Named<Button>(main, "ImportEnv"));
                await Until(() => project.IsImporting, () => screen.Error ?? "no import check");
                Assert.Equal("FOLDER_KEY", Assert.Single(project.Import!.Lines).Name);
                Unchanged(vault, () => Press(main, Named<Button>(main, "CancelImport")));
                Press(main, Named<Button>(main, "ImportEnv"));
                await Until(() => project.IsImporting, () => screen.Error ?? "no import check");
                Press(main, Named<Button>(main, "ConfirmImport"));
                Assert.Null(screen.Error);
                Assert.Equal(_moved, unlocked.ReadField(Own("FOLDER_KEY"), "FOLDER_KEY"));
                Assert.Equal([billingDirectory], project.Files.Folders.Select(folder => folder.Path));

                // What the app wrote is what keypaste run resolves.
                using (var reread = ClaimedVault.Open(vault, TempVault.Password))
                {
                    Assert.Equal(
                        ["FOLDER_KEY", "IMPORTED_KEY", "MAIL_KEY", "NEW_KEY", "STRIPE_KEY"],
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

    private static TableCellView Cell(Window window, string key, string environment) =>
        window.GetVisualDescendants().OfType<TableCellView>().Single(view => view.Cell is { } cell && cell.Row.Name == key && cell.Environment == environment);
}
