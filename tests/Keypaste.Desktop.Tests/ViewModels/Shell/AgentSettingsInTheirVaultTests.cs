using Keypaste.Core.Tests;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Views.Agents;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Vaults;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Shell;

/// <summary>The settings that decide a request open in the vault it is for, whichever is in view.</summary>
[Trait("Level", "UI")]
public sealed class AgentSettingsInTheirVaultTests
{
    private static readonly DecidingSettings _projects = new(AgentsSample.Claude) { Access = [new AccessSetting(AccessActions.Use, new AccessPlace { Stages = StageKind.Any })] };

    [Fact]
    public Task Another_vault_comes_into_view_with_its_own_settings() => ImportWithTwoVaultsTests.WithAcmeInView((shell, acme, _) =>
    {
        using var first = new AgentsSample().WithClaude();
        using var second = new AgentsSample("shopfront").WithClaude();
        shell.Shell.AgentsOf = session => session == acme.Session ? (second, second) : (first, first);
        shell.Show<AgentsViewModel>(DestinationKind.AgentActivity);

        shell.Shell.OpenAgents(shell.Session, screen => screen.OpenSettings(_projects));
        shell.Settle();
        Assert.NotEqual("acme", shell.Shell.VaultTitle);
        var screen = Assert.IsType<AgentsViewModel>(shell.Shell.Content);
        Assert.Single(screen.Page!.Access.Projects, row => row.IsMarked);

        shell.Shell.OpenAgents(acme.Session, screen => screen.OpenSettings(_projects));
        shell.Settle();
        Assert.Equal("acme", shell.Shell.VaultTitle);
        Assert.Contains(Assert.IsType<AgentsViewModel>(shell.Shell.Content).Page!.Access.Projects, row => row.FullName.StartsWith("shopfront", StringComparison.Ordinal));
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_locked_vault_shows_its_unlock_form_and_a_closed_one_changes_nothing() => ImportWithTwoVaultsTests.WithAcmeInView((shell, acme, _) =>
    {
        shell.Shell.ShowVaultOf(shell.Session);
        shell.Shell.Vaults!.LockAlone(acme);
        shell.Settle();

        shell.Shell.OpenAgents(acme.Session, screen => screen.OpenSettings(_projects));
        shell.Settle();
        Assert.Equal("acme", Assert.IsType<LockedVaultViewModel>(shell.Shell.Content).Unlock.Heading);

        var content = shell.Shell.Content;
        using AppVaultSession closed = new(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: shell.Home);
        shell.Shell.OpenAgents(closed, screen => screen.OpenSettings(_projects));
        shell.Settle();
        Assert.Same(content, shell.Shell.Content);
        return Task.CompletedTask;
    });

    [Fact]
    public Task What_is_being_typed_is_asked_about_first() => ImportWithTwoVaultsTests.WithAcmeInView((shell, acme, _) =>
    {
        using var on = new AgentsSample().WithClaude();
        shell.Shell.AgentsOf = _ => (on, on);
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        items.Selected = items.Rows.Single(row => row.Title == "notes");
        shell.Settle();
        items.Detail!.EditCommand.Press();
        items.Detail.NewNotes.Replace("typed");

        shell.Shell.OpenAgents(acme.Session, screen => screen.OpenSettings(_projects));
        Assert.True(shell.Shell.HasDiscardPrompt);
        Assert.Same(items, shell.Shell.Content);

        shell.Shell.ConfirmDiscardCommand.Press();
        shell.Settle();
        Assert.Single(Assert.IsType<AgentsViewModel>(shell.Shell.Content).Page!.Access.Projects, row => row.IsMarked);
        return Task.CompletedTask;
    });
}
