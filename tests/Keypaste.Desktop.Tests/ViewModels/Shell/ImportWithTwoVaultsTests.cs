using System.Text;
using Keypaste.Core;
using Keypaste.Core.Internal;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.ViewModels.Sheets;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Shell;

/// <summary>With two vaults open, an import goes into the vault its sheet names, whatever the file's kind, an export copies the one its sheet names, and either ends when that vault locks.</summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class ImportWithTwoVaultsTests
{
    private const string _sourcePassword = "import-source";

    [Theory]
    [InlineData("csv")]
    [InlineData("json")]
    [InlineData("kdbx")]
    public Task The_items_land_in_the_vault_the_sheet_names(string kind) => WithAcmeInView(async (shell, acme, picker) =>
    {
        var before = (Names(shell.Session), Names(acme.Session));
        await ContinueWith(shell, picker, Source(shell, kind), "Items come into the acme vault.");

        await ConfirmAsync(shell.Shell);

        Assert.Equal(before.Item1, Names(shell.Session));
        Assert.True(Names(acme.Session).Count > before.Item2.Count, "nothing landed in acme");
    });

    [Theory]
    [InlineData("csv")]
    [InlineData("json")]
    [InlineData("kdbx")]
    public Task Locking_the_named_vault_midway_imports_nothing_into_the_other(string kind) => WithAcmeInView(async (shell, acme, picker) =>
    {
        var before = Names(shell.Session);
        await ContinueWith(shell, picker, Source(shell, kind), "Items come into the acme vault.");
        await PreparedAsync(shell.Shell);

        shell.Shell.Vaults!.LockAlone(acme);
        shell.Settle();

        Assert.False(shell.Shell.HasImport);
        Assert.Equal(before, Names(shell.Session));
        Assert.True(shell.Session.IsUnlocked);
    });

    /// <summary>Back from an export's review returns to the vault it was going into, even when the other came into view meanwhile.</summary>
    [Fact]
    public Task Back_from_the_review_names_the_same_vault() => WithAcmeInView(async (shell, _, picker) =>
    {
        await ContinueWith(shell, picker, Source(shell, "csv"), "Items come into the acme vault.");
        await PreparedAsync(shell.Shell);
        shell.Shell.ShowVaultOf(shell.Session);

        shell.Shell.ExportImport!.BackCommand.Press();
        shell.Settle();

        Assert.Equal("Items come into the acme vault.", shell.Shell.ImportSheet!.Sub);
    });

    /// <summary>The sheet names a vault, so it goes when that vault locks rather than send the file to another.</summary>
    [Fact]
    public Task The_sheet_closes_when_its_vault_locks() => WithAcmeInView((shell, acme, _) =>
    {
        shell.Shell.ImportEnvCommand.Press();
        Assert.True(shell.Shell.HasImportSheet);

        shell.Shell.Vaults!.LockAlone(acme);
        shell.Settle();

        Assert.False(shell.Shell.HasImportSheet);
        Assert.False(shell.Shell.HasImport);
        return Task.CompletedTask;
    });

    /// <summary>A file dropped on the window lands in the vault in view, as one chosen in the sheet does.</summary>
    [Fact]
    public Task A_dropped_export_lands_in_the_vault_in_view() => WithAcmeInView(async (shell, acme, _) =>
    {
        var before = Names(shell.Session);
        Assert.IsType<FileDrop>(shell.Shell.OfferFile(Source(shell, "csv"))).Take();

        await ConfirmAsync(shell.Shell);

        Assert.Equal(before, Names(shell.Session));
        Assert.Contains(Names(acme.Session), name => name.EndsWith("site", StringComparison.Ordinal));
    });

    /// <summary>The project chosen is the named vault's, even when the other vault, with one of the same name, came into view meanwhile.</summary>
    [Fact]
    public Task A_dotenv_goes_into_the_named_vaults_project() => WithAcmeInView(async (shell, acme, picker) =>
    {
        picker.DotEnvPath = Path.Combine(shell.Home, ".env");
        await File.WriteAllTextAsync(picker.DotEnvPath, "ADDED=1\n", TestContext.Current.CancellationToken);
        shell.Shell.ImportEnvCommand.Press();
        var sheet = shell.Shell.ImportSheet!;
        Assert.Equal(["billing", "shop"], sheet.Projects);
        await sheet.ChooseCommand.PressAsync();
        sheet.Project = "billing";
        shell.Shell.ShowVaultOf(shell.Session);

        sheet.ContinueCommand.Press();
        shell.Settle();
        var folder = Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).OpenProject!.Folder;
        Assert.True(folder.IsReviewingMove);
        await folder.ImportKeepCommand.PressAsync();

        Assert.Equal(["ADDED", "SHARED"], Variables(acme.Session));
        Assert.Equal(["STRIPE_KEY"], Variables(shell.Session));
    });

    /// <summary>An item tagged into no project once went to the first one; the person chooses it, from the item's own vault.</summary>
    [Fact]
    public Task Import_as_variables_asks_which_project_an_untagged_item_goes_into() => WithAcmeInView((shell, acme, _) =>
    {
        shell.Shell.ShowVaultOf(acme.Session);
        var items = shell.Show<EntriesViewModel>(Navigation.DestinationKind.Entries);
        items.ImportAsVariables!(new EntryName(string.Empty, "notes"), acme.Session);
        shell.Settle();

        Assert.IsType<EntriesViewModel>(shell.Shell.Content);
        var sheet = Assert.IsType<ImportSheetViewModel>(shell.Shell.ImportSheet);
        Assert.Equal(["billing", "shop"], sheet.Projects);
        Assert.Null(sheet.Project);
        Assert.False(sheet.ContinueCommand.CanExecute(null));

        sheet.Project = "shop";
        sheet.ContinueCommand.Press();
        shell.Settle();
        var project = Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).OpenProject!;
        Assert.Equal("shop", project.Name);
        Assert.True(project.Paste.IsPreviewing);
        Assert.Equal(["FROM_NOTES"], project.Paste.Rows.Select(row => row.Key));
        return Task.CompletedTask;
    });

    /// <summary>The sheet's name, its count and the copy it writes are one vault's, whichever vault Settings was on.</summary>
    [Theory]
    [InlineData("items")]
    [InlineData("settings on the other vault before")]
    [InlineData("settings on the other vault now")]
    public Task An_export_copies_the_vault_its_sheet_names(string from) => WithAcmeInView(async (shell, acme, picker) =>
    {
        if (from != "items")
        {
            shell.Show<SettingsViewModel>(Navigation.DestinationKind.Settings).ShowVault!(new VaultChoice("vault", shell.Session));
            shell.Settle();
        }

        if (from == "settings on the other vault before")
        {
            shell.Show<EntriesViewModel>(Navigation.DestinationKind.Entries);
        }

        var held = Names(acme.Session);
        Assert.NotEqual(Names(shell.Session).Count, held.Count);
        picker.ExportPath = Path.Combine(shell.Home, "copy.kdbx");

        shell.Shell.ExportCommand.Press();
        var sheet = shell.Shell.ExportSheet!;
        Assert.Equal(("Export acme", $"{held.Count} items"), (sheet.Title, sheet.Sub));
        Assert.Equal("Encrypted. Opens with this vault's master password.", sheet.OpensWith);
        sheet.ExportCommand.Press();
        await Assert.IsType<SettingsViewModel>(shell.Shell.Content).ExportCommand.ExecutionTask!;

        Assert.StartsWith("acme-copy-", picker.SuggestedExportName, StringComparison.Ordinal);
        using var copy = ClaimedVault.Open(picker.ExportPath, RenderedShell.Master);
        Assert.Equal(held, NamesOf(copy));
    });

    [Fact]
    public Task Locking_the_vault_an_export_names_closes_its_sheet_and_copies_no_other() => WithAcmeInView((shell, acme, picker) =>
    {
        picker.ExportPath = Path.Combine(shell.Home, "copy.kdbx");
        shell.Shell.ExportCommand.Press();
        var sheet = shell.Shell.ExportSheet!;

        shell.Shell.Vaults!.LockAlone(acme);
        shell.Settle();
        Assert.Null(shell.Shell.ExportSheet);

        sheet.ExportCommand.Press();
        shell.Settle();
        Assert.Equal(0, picker.ExportCalls);
        Assert.False(File.Exists(picker.ExportPath));
        return Task.CompletedTask;
    });

    /// <summary>Back returns to the sheet of the vault the export was for, which offers only that vault's projects, whichever project is open.</summary>
    [Fact]
    public Task Back_offers_no_project_of_the_other_vault() => WithAcmeInView(async (shell, acme, picker) =>
    {
        await ContinueWith(shell, picker, Source(shell, "csv"), "Items come into the acme vault.");
        await shell.Shell.ExportImport!.ReadAsync();
        shell.Shell.ShowVaultOf(shell.Session);
        ProjectVariables.Set(shell.Session.Unlocked!, "only-here", "KEY", "1");
        shell.Show<EnvSetsViewModel>(Navigation.DestinationKind.EnvSets).OpenCommand.Press("only-here");
        shell.Settle();
        Assert.Equal("only-here", ((EnvSetsViewModel)shell.Shell.Content!).OpenProject?.Name);

        shell.Shell.ExportImport.BackCommand.Press();

        var sheet = shell.Shell.ImportSheet!;
        Assert.Equal("Items come into the acme vault.", sheet.Sub);
        sheet.IsDotEnv = true;
        Assert.Equal(["billing", "shop"], sheet.Projects);
        Assert.Null(sheet.Project);
    });

    [Fact]
    public Task Import_as_variables_with_no_project_starts_one_in_the_items_vault() => WithAcmeInView((shell, acme, _) =>
    {
        var items = shell.Show<EntriesViewModel>(Navigation.DestinationKind.Entries);
        shell.Shell.ShowVaultOf(shell.Session);
        shell.Settle();

        items.ImportAsVariables!(new EntryName(string.Empty, "notes"), acme.Session);
        shell.Settle();

        Assert.Equal("acme", shell.Shell.VaultTitle);
        var projects = Assert.IsType<EnvSetsViewModel>(shell.Shell.Content);
        Assert.True(projects.IsAdding);
        Assert.Contains("acme", projects.NewProjectLine, StringComparison.Ordinal);
        return Task.CompletedTask;
    }, withProjects: false);

    /// <summary>Two vaults open, the second in view with projects of its own, one named as the first vault's is.</summary>
    internal static Task WithAcmeInView(Func<RenderedShell, OpenVault, FakeVaultFilePicker, Task> check, bool withProjects = true) => HeadlessSession.On(async () =>
    {
        var picker = new FakeVaultFilePicker();
        using var shell = new RenderedShell("keypaste-two-vaults-", secondVault: "acme", picker: picker);
        var acme = shell.Shell.Vaults!.All.Single(vault => vault.Session != shell.Session);
        var write = await acme.Session.WriteAsync(
            vault =>
            {
                if (withProjects)
                {
                    ProjectVariables.Set(vault, "billing", "SHARED", "acme-kept");
                    ProjectVariables.Set(vault, "shop", "SHARED", "acme-kept");
                }

                vault.AddEntry(new VaultEntry { Title = "notes", Notes = "FROM_NOTES=sample\n" });
                return true;
            },
            changed => changed);
        Assert.Null(write.Problem("seed acme"));
        shell.Shell.ShowVaultOf(acme.Session);
        shell.Settle();
        Assert.Equal("acme", shell.Shell.VaultTitle);
        await check(shell, acme, picker);
    });

    private static async Task ContinueWith(RenderedShell shell, FakeVaultFilePicker picker, string source, string named)
    {
        await shell.Shell.ImportCommand.PressAsync();
        var sheet = shell.Shell.ImportSheet!;
        Assert.Equal(named, sheet.Sub);
        picker.ExistingPath = source;
        await sheet.ChooseCommand.PressAsync();
        sheet.ContinueCommand.Press();
        shell.Settle();
    }

    /// <summary>Brings the open dialog to where its import can be pressed.</summary>
    private static async Task PreparedAsync(ShellViewModel shell)
    {
        if (shell.ExportImport is { } export)
        {
            await export.ReadAsync();
            Assert.True(export.CanConfirm, export.Message);
            return;
        }

        var import = shell.Import!;
        foreach (var c in _sourcePassword)
        {
            import.TypePassword(c);
        }

        await import.UnlockAsync();
        Assert.True(import.IsDecrypted, import.Message);
    }

    private static async Task ConfirmAsync(ShellViewModel shell)
    {
        await PreparedAsync(shell);

        if (shell.ExportImport is { } export)
        {
            await export.ConfirmCommand.PressAsync();
        }
        else
        {
            await shell.Import!.ConfirmCommand.PressAsync();
        }
    }

    private static string Source(RenderedShell shell, string kind)
    {
        var path = Path.Combine(shell.Home, $"source.{kind}");

        switch (kind)
        {
            case "csv":
                File.WriteAllText(path, "\"Group\",\"Title\",\"Username\",\"Password\",\"URL\",\"Notes\"\n\"Root\",\"site\",\"maya\",\"kpxc-pw-site\",\"\",\"\"\n");
                break;
            case "json":
                File.WriteAllText(path, """{ "encrypted": false, "folders": [], "items": [ { "id": "one", "type": 1, "name": "Bank", "login": { "password": "bw-pw-bank" } } ] }""");
                break;
            default:
                KeePassInterop.WriteForeignUnchecked(path, Encoding.UTF8.GetBytes(_sourcePassword), null, "Argon2id", "ChaCha20");
                break;
        }

        return path;
    }

    private static List<string> Names(AppVaultSession session) =>
        session.Read(NamesOf, []);

    private static List<string> NamesOf(Vault vault) =>
        [.. vault.ReadEntries().Select(entry => $"{entry.GroupPath}/{entry.Title}").Order(StringComparer.Ordinal)];

    private static List<string> Variables(AppVaultSession session) =>
        session.Read(vault => EnvResolution.List(vault, "billing", "dev").Variables.Select(variable => variable.Key).Order(StringComparer.Ordinal).ToList(), []);
}
