using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;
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

        DrawNewItem(window, shell, clipboard, output);
        DrawSheets(window, shell, picker, output);
        window.Close();
    }

    /// <summary>New item: the kind menu from its icon, a database switched to a server in each way of showing what was carried, and a database's kept connection string.</summary>
    private static void DrawNewItem(Window window, ShellViewModel shell, FakeClipboard clipboard, string output)
    {
        shell.Current = Destinations.Of(DestinationKind.Entries);
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);

        entries.BeginAddOfKindCommand.Press(ItemTemplate.Database);
        var form = entries.NewItem!;
        form.Title = "billing db";
        clipboard.Plant("postgres://app:demo-conn-pw@db.acme.internal:6543/billing?sslmode=require&connect_timeout=10");
        var paste = form.ConnectionString.Paste();
        Eventually.Holds(() => { WindowInput.Drain(); return paste.IsCompleted; }, TimeSpan.FromSeconds(30), "the paste never finished");
        WindowInput.Drain();
        ScreenDrawing.Save(window, output, "newitem-db-pasted");

        var connection = window.GetVisualDescendants().OfType<MaskedInput>().Single(input => input.Name == "NewItemConnectionString");
        var revealed = connection.GetVisualDescendants().OfType<RevealedValue>().Single();
        revealed.BeginReveal();
        ScreenDrawing.Save(window, output, "newitem-db-connection-revealed");
        revealed.EndReveal();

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
}
