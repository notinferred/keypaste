using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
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
    public Task The_sheet_lists_the_stages_and_deleting_removes_the_project() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-delete-stages-");
        var project = shell.OpenProject();

        project.BeginDeleteCommand.Press();
        shell.Settle();

        Assert.True(shell.Named<Button>("CancelRemoval").IsFocused);
        Assert.Equal(["dev"], project.Removal!.Rows.Select(row => row.Name));
        await project.ConfirmRemovalCommand.ExecuteAsync(null);
        shell.Settle();

        Assert.Empty(Names(shell.Session));
    });

    /// <summary>A stage that lacks a variable, in view when Delete is chosen, doesn't make the project look smaller than what goes.</summary>
    [Theory]
    [InlineData("dev")]
    [InlineData("prod")]
    public Task The_sheet_counts_every_environments_keys_whichever_is_in_view(string stage) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-delete-counts-", vault =>
        {
            ProjectVariables.Set(vault, "shop", "dev", "PORT", "80");
            ProjectVariables.Set(vault, "shop", "prod", "PORT", "443");
            ProjectVariables.Set(vault, "shop", "prod", "SENTRY_DSN", "dsn");
        });
        var screen = shell.Show<EnvSetsViewModel>(DestinationKind.EnvSets);
        screen.OpenCommand.Press("shop");
        screen.OpenProject!.Table.ShowOnly(stage);

        screen.OpenProject.BeginDeleteCommand.Press();

        Assert.Equal("2 environments, 2 keys", screen.OpenProject.Removal!.Rows[0].Amount);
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

    /// <summary>An item agents never get in the project is named, since nothing refuses it once the project is gone.</summary>
    [Fact]
    public Task The_sheet_names_an_item_agents_may_do_more_with() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-delete-loosens-", vault =>
        {
            foreach (var (title, tags) in ((string, string[])[])[("Postgres", ["env:billing:prod"]), ("Resend", ["env:billing", "env:billing:prod"]), ("Stripe", ["env:billing:prod", "env:shop:prod"]), ("Sentry", ["env:billing"])])
            {
                var item = new EntryName("services", title);
                vault.AddEntry(new VaultEntry { GroupPath = item.GroupPath, Title = item.Title });
                Assert.All(tags, tag => Assert.True(vault.AddTag(item, tag)));
            }

            TempVault.Refuses(vault, "billing", "prod");
            TempVault.Refuses(vault, "shop", "prod");
        });
        var project = shell.OpenProject();

        project.BeginDeleteCommand.Press();

        Assert.Equal(("Postgres and Resend", "agents may do more with it"), project.Removal!.Rows.Select(row => (row.Name, row.Amount)).Last());
    });

    [Fact]
    public Task A_failed_save_deletes_nothing() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-delete-fails-");
        var project = shell.OpenProject();
        project.BeginDeleteCommand.Press();
        File.WriteAllText(shell.Session.VaultPath!, "not a vault");

        await project.ConfirmRemovalCommand.ExecuteAsync(null);
        shell.Settle();

        Assert.Equal(["billing"], Names(shell.Session));
        Assert.Equal(RenderedShell.EnvValue, shell.Session.Read(vault => EnvResolution.List(vault, "billing", "dev").Variables.Single().Value, null));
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
}
