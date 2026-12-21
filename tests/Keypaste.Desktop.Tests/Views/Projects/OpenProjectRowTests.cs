using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Projects;

/// <summary>Projects heads its list with the project it opened and chooses its stage in view, and the sidebar marks that project's row (A70).</summary>
[Trait("Level", "UI")]
public sealed class OpenProjectRowTests
{
    [Fact]
    public Task The_list_draws_the_environment_Environments_opened_as_chosen() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();

        using (var vault = ClaimedVault.Open(fixture.Path_, TempVault.Password))
        {
            ProjectVariables.Set(vault, "acme-api", "DATABASE_URL", "db-1");
            ProjectVariables.Set(vault, "acme-web", "VERCEL_TOKEN", "vt-2");
            vault.Save();
        }

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));

        using (var master = TempVault.Secret(TempVault.Password))
        {
            Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(fixture.Path_, master.Value));
        }

        using var shell = new ShellViewModel(session, fixture.Home, null, clock: new ManualClock(AppClock.Start));
        var window = new MainWindow { Width = 1280, Height = 800 };
        window.FindControl<ContentControl>("Root")!.Content = new ShellView { DataContext = shell };
        window.Show();

        shell.Current = Destinations.Of(DestinationKind.EnvSets);
        WindowInput.Drain();

        // The open project heads the list, its stages under it with the one in view chosen.
        Assert.Equal("acme-api", window.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "ProjectTitle").Text);
        var stages = window.GetVisualDescendants().OfType<ListBox>().Single(box => box.Name == "StageRows");
        Assert.Equal("dev", Assert.IsType<EnvProfileColumn>(stages.SelectedItem).Name);
        var heading = Assert.IsType<ListBoxItem>(stages.ContainerFromItem(ProjectListHeading.Stages));
        Assert.False(heading.Focusable);
        Assert.False(heading.IsEffectivelyEnabled);
        Assert.Equal(11.5, heading.GetVisualDescendants().OfType<TextBlock>().Single().FontSize);
        Assert.True(Assert.IsType<ListBoxItem>(stages.ContainerFromItem(stages.SelectedItem!)).Focusable);
        var list = window.GetVisualDescendants().OfType<ListBox>().Single(box => box.Name == "EnvironmentRows");
        Assert.Equal(["acme-api", "acme-web"], list.Items.OfType<EnvListRow>().Select(row => row.Name));
        var nav = window.GetVisualDescendants().OfType<ListBox>().Single(box => box.Name == "Nav");
        Assert.Equal(shell.ProjectRowNamed("acme-api"), nav.SelectedItem);
        window.Close();
    });
}
