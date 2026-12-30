using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.Views.Cards;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Cards;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// Draws New item's change of kind and a new database's kept connection string to PNGs, in the dark theme, for a
/// choice between the ways carry-over is shown (F-3). It runs only when KEYPASTE_FIELD_SCREENS_OUT names a folder:
/// <code>
/// KEYPASTE_FIELD_SCREENS_OUT=/tmp/fields bash scripts/verify.sh test Keypaste.Desktop.Tests.Rendering.ImportScreensExport
/// </code>
/// </summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class ImportScreensExport
{
    private const string _variable = "KEYPASTE_FIELD_SCREENS_OUT";
    private const string _master = "correct horse battery staple";

    [Fact]
    public Task The_new_item_screens_are_drawn_to_files() => HeadlessSession.On(() =>
    {
        var output = Environment.GetEnvironmentVariable(_variable);
        Assert.SkipWhen(string.IsNullOrEmpty(output), $"{_variable} is not set");
        Directory.CreateDirectory(output!);
        InterfaceZoom.Set(100);
        PlatformTheme.Set(Avalonia.Platform.PlatformThemeVariant.Dark);
        Draw(output!);
    });

    /// <summary>Draws the New item frames into <paramref name="output"/>.</summary>
    internal static void Draw(string output)
    {
        using var demo = new ScreenDrawing.DemoVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));

        using (var master = TempVault.Secret(_master))
        {
            Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(demo.Path, master.Value));
        }

        var clipboard = new FakeClipboard();
        var picker = new FakeVaultFilePicker();
        using var shell = new ShellViewModel(session, demo.Home, null, clipboard: clipboard, clock: new ManualClock(AppClock.Start), picker: picker);
        var window = new MainWindow { Width = 1280, Height = 900 };
        window.FindControl<ContentControl>("Root")!.Content = new ShellView { DataContext = shell };
        window.Show();
        WindowInput.Drain();

        DrawNewItem(window, session, shell, clipboard, output);
        DrawSheets(window, shell, picker, output);
        window.Close();
    }

    /// <summary>New item: the kind menu from its icon, a database switched to a server in each way of showing what was carried, and a database's kept connection string.</summary>
    private static void DrawNewItem(Window window, AppVaultSession session, ShellViewModel shell, FakeClipboard clipboard, string output)
    {
        shell.Current = Destinations.Of(DestinationKind.Entries);
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);

        entries.BeginAddOfKindCommand.Press(ItemTemplate.Database);
        var form = entries.NewItem!;
        form.Title = "billing db";
        Shot("db-app-1-choose");
        clipboard.Plant("postgres://app:demo-conn-pw@db.acme.internal:6543/billing?sslmode=require&connect_timeout=10");
        var paste = form.Database!.PasteCommand.ExecuteAsync(null);
        Eventually.Holds(() => { WindowInput.Drain(); return paste.IsCompleted; }, TimeSpan.FromSeconds(30), "the paste never finished");
        Shot("db-app-2-pasted");
        form.Database.ShowsAdvanced = true;
        Shot("db-app-2b-advanced");
        form.Database.ShowsAdvanced = false;
        form.Database.Port = "54a2";
        form.Database.PortLeft();
        Shot("db-app-2c-wrong-port");
        form.Database.Port = string.Empty;
        clipboard.Plant("postgresql+ssh://deploy@bastion.internal/app:demo-conn-pw@db.internal/newsletter");
        paste = form.Database.PasteCommand.ExecuteAsync(null);
        Eventually.Holds(() => { WindowInput.Drain(); return paste.IsCompleted; }, TimeSpan.FromSeconds(30), "the paste never finished");
        Shot("db-app-2d-kept");
        form.Database.UndoPasteCommand.Execute(null);

        void Shot(string name)
        {
            WindowInput.Drain();
            ScreenDrawing.Save(window, output, name);
        }

        var tile = window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "NewItemTile");
        var (kinds, drawn) = Menus.Open(tile);
        ScreenDrawing.Save(window, output, "newitem-kind-menu", sheet: true);
        ScreenDrawing.Save(drawn, output, "newitem-kind-menu-popup", sheet: true);
        kinds.Hide();
        WindowInput.Drain();
        Menus.WaitOutTheExit(kinds);

        form.SwitchTemplateCommand.Execute(ItemTemplate.Server);
        WindowInput.Drain();

        ScreenDrawing.Save(window, output, "newitem-kind-noted");

        entries.CancelAddCommand.Press();
        WindowInput.Drain();
        DrawDatabases(session, shell, Shot);
        DrawSaveCard(output);
    }

    /// <summary>DESIGN 204 and 206: the import sheet with another app's export chosen and its warning, and the export sheet, over Items.</summary>
    private static void DrawSheets(Window window, ShellViewModel shell, FakeVaultFilePicker picker, string output)
    {
        shell.Current = Destinations.Of(DestinationKind.Entries);
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);
        entries.Selected = entries.Rows[0];

        shell.ImportCommand.Execute(null);
        var import = shell.ImportSheet!;
        import.IsExport = true;
        picker.ExistingPath = Path.Combine(Path.GetTempPath(), "bitwarden_export_20261213.json");
        var choosing = import.ChooseCommand.ExecuteAsync(null);
        Eventually.Holds(() => { WindowInput.Drain(); return choosing.IsCompleted; }, TimeSpan.FromSeconds(10), "Choose never finished");
        WindowInput.Drain();
        ScreenDrawing.Save(window, output, "import-sheet");
        import.CancelCommand.Execute(null);

        shell.ExportCommand.Execute(null);
        WindowInput.Drain();
        ScreenDrawing.Save(window, output, "export-sheet");
        shell.ExportSheet!.CancelCommand.Execute(null);
        WindowInput.Drain();
    }

    // An agent's save of a field a database's address is written from.
    private static void DrawSaveCard(string output)
    {
        using var on = new AgentCardSample();
        var options = AgentCardSample.Unsaved("Options") with { Title = "Newsletter database" };
        var card = new AgentCardWindow(on.Card(on.Ask(AskedFor.Save, "Add a connection timeout.", null, string.Empty, options) with { KeyHasValue = true, Address = AddressChange.Changes })) { ShowActivated = false };
        card.Show();
        WindowInput.Drain();
        ScreenDrawing.Save(card, output, "db-app-8-card", sheet: true);
        card.Close();
    }

    // A saved database, its Edit, another user of its server, and an older one whose connections differ.
    private static void DrawDatabases(AppVaultSession session, ShellViewModel shell, Action<string> shot)
    {
        session.Write(
            vault =>
            {
                void Add(string title, string user, string host, string? url, string? paste, bool? follows, params FieldWrite[] more) => vault.CreateEntry(
                    new VaultEntry { Title = title, Username = user, Password = "demo/pw@1", Kind = ItemKind.Database },
                    [
                        new FieldWrite(DatabaseEngines.EngineField, "PostgreSQL", Protect: false), new FieldWrite(IndexedEntry.HostField, host, Protect: false),
                        new FieldWrite(DatabaseEngines.DatabaseField, "newsletter", Protect: false), .. more,
                        .. url is null ? [] : new[] { new FieldWrite(DatabaseEngines.UrlField, url, Protect: true) }, .. paste is null ? [] : new[] { new FieldWrite(DatabaseEngines.ConnectionStringField, paste, Protect: true) },
                    ],
                    [], totp: null, addressFollows: follows);
                var ssl = new FieldWrite(DatabaseEngines.SslModeField, "require", Protect: false);
                const string url = "postgresql://{USERNAME}:{PASSWORD}@{S:Host}/{S:Database}?sslmode={S:SSL mode}";
                Add("Newsletter reports", "reports", "db.internal", url, null, true, ssl, new FieldWrite("Access", "Reads only", Protect: false));
                Add("Older database", "app", "db2.internal", "postgresql://{USERNAME}@{S:Host}/{S:Database}", "postgres://app:old-demo@db.internal:5432/newsletter?sslmode=require", null, new FieldWrite(DatabaseEngines.PortField, "5433", Protect: false));
                return true;
            },
            _ => true);
        shell.Current = Destinations.Of(DestinationKind.Settings);
        shell.Current = Destinations.Of(DestinationKind.Entries);
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);
        WindowInput.Drain();
        entries.BeginAddOfKindCommand.Press(ItemTemplate.Database);
        var made = entries.NewItem!;
        made.Title = "Newsletter database";
        made.Password.Replace("demo/pw@1");
        made.Database!.EngineChoice = "PostgreSQL";
        (made.Database.Host, made.Database.Username, made.Database.DatabaseName) = ("db.internal", "app", "newsletter");
        made.Database.Ssl = made.Database.SslRows.Single(row => row.Label == Keypaste.Desktop.Resources.Strings.SslAlways);
        entries.ConfirmAddCommand.Press();
        WindowInput.Drain();
        shot("db-app-3-saved");
        entries.Detail!.EditCommand.Press();
        entries.Detail.DatabaseEdit!.Host = "db3.internal";
        shot("db-app-4-edit");
        entries.Detail.CancelCommand.Press();
        entries.Detail.AddUserCommand.Press();
        shot("db-app-5-another-user");
        entries.CancelAddCommand.Press();
        entries.Selected = entries.Rows.Single(row => row.Title == "Older database");
        shot("db-app-6-older");
        entries.Detail!.VersionColumns[0].UseCommand.Press();
        shot("db-app-7-older-chosen");
        entries.Detail.CancelCommand.Press();
        WindowInput.Drain();
    }
}
