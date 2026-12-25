using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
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
    public Task Not_set_is_dim_and_the_keyboard_opens_its_missing_value_in_this_stage() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-unset-", vault => ProjectVariables.Set(vault, "billing", "prod", "SENTRY_DSN", "live"));
        var project = shell.OpenProject();
        var button = shell.Window.GetVisualDescendants().OfType<Button>()
            .Single(button => button.IsEffectivelyVisible && AutomationProperties.GetName(button) == "Set a value for SENTRY_DSN");
        var words = button.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == "Not set");
        Assert.Equal(28, button.Bounds.Height);
        Assert.Equal(12.5, words.FontSize);
        Assert.True(button.TryFindResource("KpDim", button.ActualThemeVariant, out var dim));
        Assert.Equal(((ISolidColorBrush)dim!).Color, ((ISolidColorBrush)words.Foreground!).Color);
        Assert.True(button.Focus(NavigationMethod.Tab));
        shell.Window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
        RenderedShell.Drain();
        Assert.Equal("dev", project.SelectedProfile);
        Assert.Equal("SENTRY_DSN", project.Paste.NewName);
        Assert.True(project.Rows.Single(row => row.Key == "SENTRY_DSN").IsMissingHere);
    });

    /// <summary>Not set starts where a stored value's dots start, so the column reads down one edge.</summary>
    [Fact]
    public Task Not_set_starts_where_the_values_start() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-unset-edge-", vault => ProjectVariables.Set(vault, "billing", "prod", "SENTRY_DSN", "live"));
        shell.OpenProject();
        shell.Window.Width = 1280;
        shell.Settle();

        var words = shell.Window.GetVisualDescendants().OfType<TextBlock>().Single(text => text.IsEffectivelyVisible && text.Text == "Not set");
        var value = shell.Window.GetVisualDescendants().OfType<RevealedValue>().Single(value => value.IsEffectivelyVisible);

        Assert.Equal((820d, 820d), (Left(value), Left(words)));

        double Left(Visual part) => part.TranslatePoint(default, shell.Window)!.Value.X;
    });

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
        var nav = window.GetVisualDescendants().OfType<ListBox>().Single(box => box.Name == "Nav");
        Assert.Equal(["acme-api", "acme-web"], nav.Items.OfType<ProjectRow>().Select(row => row.Name));
        Assert.Equal(shell.ProjectRowNamed("acme-api"), nav.SelectedItem);
        window.Close();
    });
}
