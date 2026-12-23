using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Projects;

/// <summary>Delete project… asks in a sheet that lists what goes, and does all of it or nothing.</summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class DeleteProjectTests
{
    [Fact]
    public Task The_sheet_lists_the_linked_folder_and_deleting_unlinks_it() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-delete-link-");
        Link(shell);
        var project = shell.OpenProject();

        project.BeginDeleteCommand.Press();
        shell.Settle();

        Assert.True(shell.Named<Button>("CancelRemoval").IsFocused);
        Assert.Equal(["dev", "work"], project.Removal!.Rows.Select(row => Path.GetFileName(row.Name)));
        var path = shell.Window.GetVisualDescendants().OfType<TextBlock>().Single(text => text.IsEffectivelyVisible && text.Text == project.Removal.Rows[^1].Name && text.Classes.Contains("lands"));
        Assert.Equal((TextTrimming.PrefixCharacterEllipsis, path.Text), (path.TextTrimming, ToolTip.GetTip(path)));
        await project.ConfirmRemovalCommand.ExecuteAsync(null);
        shell.Settle();

        Assert.Empty(Names(shell.Session));
        Assert.Empty(Links(shell));
    });

    /// <summary>A stage that lacks a variable, in view when Delete is chosen, doesn't make the project look smaller than what goes.</summary>
    [Theory]
    [InlineData("dev")]
    [InlineData("prod")]
    public Task The_sheet_counts_every_stages_variables_whichever_is_in_view(string stage) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-delete-counts-", vault =>
        {
            ProjectVariables.Set(vault, "shop", "dev", "PORT", "80");
            ProjectVariables.Set(vault, "shop", "prod", "PORT", "443");
            ProjectVariables.Set(vault, "shop", "prod", "SENTRY_DSN", "dsn");
        });
        var screen = shell.Show<EnvSetsViewModel>(DestinationKind.EnvSets);
        screen.OpenCommand.Press("shop");
        screen.OpenProject!.SelectedProfile = stage;

        screen.OpenProject.BeginDeleteCommand.Press();

        Assert.Equal("2 stages, 2 variables", screen.OpenProject.Removal!.Rows[0].Amount);
    });

    /// <summary>A vault that keeps no Trash loses the typed values for good, so the sheet says so.</summary>
    [Fact]
    public Task Without_a_Trash_the_sheet_says_the_values_are_erased() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-delete-erases-", vault => vault.SetRecyclesDeletedEntries(false));
        var project = shell.OpenProject();

        project.BeginDeleteCommand.Press();

        Assert.Equal("Removes the project and everything listed, and erases the values typed in it. The items its values come from stay.", project.Removal!.Statement);
    });

    /// <summary>An item that leaves its last protected stage with the project is named, since agents then need not ask for it live.</summary>
    [Fact]
    public Task The_sheet_names_an_item_that_loses_its_protection() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-delete-loosens-", vault =>
        {
            foreach (var (title, tags) in ((string, string[])[])[("Postgres", ["env:billing:prod"]), ("Resend", ["env:billing", "env:billing:prod"]), ("Stripe", ["env:billing:prod", "env:shop:prod"]), ("Sentry", ["env:billing"])])
            {
                var item = new EntryName("services", title);
                vault.AddEntry(new VaultEntry { GroupPath = item.GroupPath, Title = item.Title });
                Assert.All(tags, tag => Assert.True(vault.AddTag(item, tag)));
            }
        });
        var project = shell.OpenProject();

        project.BeginDeleteCommand.Press();

        Assert.Equal(("Postgres and Resend", "agents may no longer have to ask"), project.Removal!.Rows.Select(row => (row.Name, row.Amount)).Last());
    });

    [Fact]
    public Task A_failed_save_deletes_nothing_and_keeps_the_link() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-delete-fails-");
        Link(shell);
        var project = shell.OpenProject();
        project.BeginDeleteCommand.Press();
        File.WriteAllText(shell.Session.VaultPath!, "not a vault");

        await project.ConfirmRemovalCommand.ExecuteAsync(null);
        shell.Settle();

        Assert.Equal(["billing"], Names(shell.Session));
        Assert.Equal(RenderedShell.EnvValue, shell.Session.Read(vault => EnvResolution.List(vault, "billing", "dev").Variables.Single().Value, null));
        Assert.Single(Links(shell));
        Assert.NotNull(Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).Error);
    });

    [Fact]
    public Task Locking_the_vault_midway_closes_the_sheet_and_deletes_nothing() => ImportWithTwoVaultsTests.WithAcmeInView((shell, acme, _) =>
    {
        shell.OpenProject().BeginDeleteCommand.Press();
        shell.Settle();
        Assert.True(shell.Named<Button>("ConfirmRemoval").IsEffectivelyVisible);

        shell.Shell.Vaults!.LockAlone(acme);
        shell.Shell.CountWhenAVaultChanged();
        shell.Settle();

        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<Button>(), button => button.Name == "ConfirmRemoval" && button.IsEffectivelyVisible);
        Assert.Equal(["billing"], Names(shell.Session));
        return Task.CompletedTask;
    });

    [Fact]
    public Task Only_the_vault_in_views_project_goes() => ImportWithTwoVaultsTests.WithAcmeInView(async (shell, acme, _) =>
    {
        var project = shell.OpenProject();
        project.BeginDeleteCommand.Press();
        await project.ConfirmRemovalCommand.ExecuteAsync(null);
        shell.Settle();

        Assert.Equal(["shop"], Names(acme.Session));
        Assert.Equal(["billing"], Names(shell.Session));
    });

    private static IReadOnlyList<string> Names(AppVaultSession session) => session.Read(vault => ProjectCatalog.Read(vault).Names, []);

    private static IReadOnlyList<FolderAllowance> Links(RenderedShell shell) => shell.Session.Read(vault => shell.Session.FoldersOf(vault)!.All(), []);

    private static void Link(RenderedShell shell)
    {
        var folder = Directory.CreateDirectory(Path.Combine(shell.Home, "work")).FullName;
        shell.Session.Write(vault => ProjectSealKey.Ensure(vault, "billing").Changed, changed => changed);
        using var read = shell.Session.Read();
        Assert.True(shell.Session.FoldersOf(read.Vault!)!.TryAllow(folder, ProjectRecords.Find(read.Vault!, "billing")!.Id, string.Empty, DateTimeOffset.UnixEpoch, out var problem), problem);
    }
}
