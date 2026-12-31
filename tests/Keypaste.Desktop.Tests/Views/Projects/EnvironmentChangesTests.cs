using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.ViewModels.Projects;
using Keypaste.Desktop.Tests.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Projects;

/// <summary>Renaming and removing an environment, or its project: each says first what it changes, and a save that fails or a lock leaves the vault as it was.</summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class EnvironmentChangesTests
{
    private static readonly EntryName _stripe = new("services", "Stripe");

    [Fact]
    public Task Removing_an_environment_names_what_goes_and_trashes_only_its_own_values() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-remove-environment-", vault =>
        {
            Seed(vault);
            TempVault.Sees(vault);
            TempVault.Refuses(vault, "billing", "prod");
        });
        var project = shell.OpenProject();
        project.BeginRemoveEnvironment("prod");
        shell.Settle();

        Assert.True(shell.Named<Button>("CancelRemoval").IsFocused);
        Assert.Equal("Delete prod?", project.Removal!.Question);
        Assert.Equal(
            [("2 values", "to Trash", "A_KEY and B_KEY"), ("1 linked value", "its item stays", "STRIPE_SECRET"), ("Stripe", "agents may do more with it", null)],
            project.Removal.Rows.Select(row => (row.Name, row.Amount, row.Detail)));

        await project.ConfirmRemovalCommand.ExecuteAsync(null);
        shell.Settle();

        Assert.Equal(["dev", "staging"], project.Table.Environments);
        AssertSaved(shell, vault =>
        {
            Assert.Equal(["dev", "staging"], Environments(vault));
            Assert.Equal(2, vault.ReadRecycled().Count);
            Assert.Empty(vault.Tags(_stripe) ?? []);
        });
    });

    /// <summary>The question names what else uses the environment: what isn't saved, the folders that keep it and the AI tools that read it without asking; and dev, which stays, says why.</summary>
    [Fact]
    public Task Deleting_names_the_unsaved_changes_folders_and_agents_and_dev_says_why_it_stays() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-remove-environment-uses-", vault =>
        {
            Seed(vault);
            TestRules.Keep(vault, rules => rules.SayingIn(vault, Access.AccessActions.Use, Model.AccessRule.Allow, TestRules.Environment(vault, "billing", "staging"), "Cursor"));
        });
        var project = shell.OpenProject();
        var folder = Path.Combine(shell.Home, "billing");
        shell.Files.Set("billing", new ProjectFolder(folder, "staging") { KeepsFile = true });
        project.Table.Type("PORT", "staging", "9090");

        project.BeginRemoveEnvironment("staging");
        shell.Settle();
        var rows = project.Removal!.Rows;
        Assert.Contains(rows, row => row.Name == "1 unsaved change" && row.Detail == "PORT");
        Assert.Contains(rows, row => row.IsPath && row.Name.EndsWith(".env", StringComparison.Ordinal) && row.Detail!.StartsWith("The file stays on disk", StringComparison.Ordinal));
        Assert.Contains(rows, row => row.Name == "Cursor" && row.Detail == "Uses staging without asking. That ends.");

        await project.ConfirmRemovalCommand.ExecuteAsync(null);
        shell.Settle();
        Assert.DoesNotContain("staging", project.Table.Environments);
        Assert.False(project.Table.HasChanges);
        Assert.Contains(shell.Shell.Toasts.Shown, toast => toast.Message == "Deleted staging." && toast.Details!.Contains("still on disk", StringComparison.Ordinal));

        var dev = project.EnvironmentMenu("dev");
        Assert.All(dev.TakeLast(2), choice => Assert.Null(choice.Run));
        Assert.Contains("a command uses it when it names no environment", dev[^1].Why, StringComparison.Ordinal);
    });

    [Fact]
    public Task Cancel_removes_nothing_and_an_item_still_refused_says_nothing_of_agents() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-remove-environment-cancel-", vault =>
        {
            Seed(vault);
            Assert.True(vault.AddTag(_stripe, "env:shop:prod"));
            TempVault.Refuses(vault, "billing", "prod");
            TempVault.Refuses(vault, "shop", "prod");
        });
        var project = shell.OpenProject();
        project.BeginRemoveEnvironment("prod");
        Assert.DoesNotContain(project.Removal!.Rows, row => row.Amount.Contains("agents", StringComparison.Ordinal));

        project.CancelRemovalCommand.Press();

        Assert.False(project.IsConfirmingRemoval);
        AssertSaved(shell, vault => Assert.Equal(["dev", "prod", "staging"], Environments(vault).Order(StringComparer.Ordinal)));
    });

    [Fact]
    public Task A_removal_that_cant_be_saved_removes_nothing() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-remove-environment-fails-", Seed);
        var project = shell.OpenProject();
        project.BeginRemoveEnvironment("prod");
        File.WriteAllText(shell.Session.VaultPath!, "not a vault");

        await project.ConfirmRemovalCommand.ExecuteAsync(null);
        shell.Settle();

        Assert.Contains("prod", shell.Session.Read(Environments, []));
        Assert.Equal(0, shell.Session.Read(vault => vault.ReadRecycled().Count, -1));
        Assert.True(project.IsConfirmingRemoval);
        Assert.Contains(project.RemovalProblem!, shell.Window.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(text => text.Text));
    });

    [Fact]
    public Task A_lock_with_the_question_open_removes_nothing_in_either_vault() => ImportWithTwoVaultsTests.WithAcmeInView((shell, acme, _) =>
    {
        SeedBoth(shell.Session, acme.Session);
        var project = shell.OpenProject();
        project.BeginRemoveEnvironment("prod");
        shell.Settle();

        var path = acme.Session.VaultPath!;
        shell.Shell.Vaults!.LockAlone(acme);
        shell.Shell.CountWhenAVaultChanged();
        shell.Settle();

        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<Button>(), button => button.Name == "ConfirmRemoval" && button.IsEffectivelyVisible);
        Assert.Contains("prod", shell.Session.Read(Environments, []));
        using var reopened = ClaimedVault.Open(path, RenderedShell.Master);
        Assert.Contains("prod", Environments(reopened));
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_name_another_environment_has_is_refused_and_Cancel_keeps_the_old_one() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-rename-environment-taken-", Seed);
        var project = shell.OpenProject();
        project.BeginRenameEnvironment("staging");
        project.Naming!.Name = "prod";

        Assert.NotNull(project.Naming!.Problem);
        Assert.False(project.Naming!.ConfirmCommand.CanExecute(null));

        project.Naming!.CancelCommand.Press();
        Assert.Null(project.Naming);
        Assert.Contains("staging", project.Table.Environments);
    });

    [Fact]
    public Task A_new_name_for_production_moves_the_linked_items_tag() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-rename-environment-loose-", Seed);
        var before = File.ReadAllBytes(shell.Session.VaultPath!);
        var project = shell.OpenProject();
        project.BeginRenameEnvironment("prod");
        project.Naming!.Name = "release";

        Assert.Equal(before, File.ReadAllBytes(shell.Session.VaultPath!));

        await project.Naming!.ConfirmCommand.ExecuteAsync(null);
        shell.Settle();

        Assert.Contains("release", project.Table.Environments);
        AssertSaved(shell, vault => Assert.Equal(["env:billing:release"], vault.Tags(_stripe)));
    });

    [Fact]
    public Task A_rename_that_cant_be_saved_keeps_the_environment_and_the_name_being_typed() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-rename-environment-fails-", Seed);
        var project = shell.OpenProject();
        project.BeginRenameEnvironment("staging");
        project.Naming!.Name = "qa";
        File.WriteAllText(shell.Session.VaultPath!, "not a vault");

        await project.Naming!.ConfirmCommand.ExecuteAsync(null);
        shell.Settle();

        Assert.Equal((false, "qa"), (project.Naming!.IsNew, project.Naming.Name));
        Assert.NotNull(project.Naming!.Problem);
        Assert.Contains("staging", shell.Session.Read(Environments, []));
    });

    [Fact]
    public Task A_rename_reaches_the_vault_in_view_alone_and_none_that_locked_meanwhile() => ImportWithTwoVaultsTests.WithAcmeInView(async (shell, acme, _) =>
    {
        SeedBoth(shell.Session, acme.Session);
        var project = shell.OpenProject();
        await project.RenameEnvironmentAsync("prod", "release");
        shell.Settle();
        Assert.Contains("release", acme.Session.Read(Environments, []));
        Assert.DoesNotContain("release", shell.Session.Read(Environments, []));

        project.BeginRenameEnvironment("staging");
        project.Naming!.Name = "qa";
        var path = acme.Session.VaultPath!;
        shell.Shell.Vaults!.LockAlone(acme);
        await project.Naming!.ConfirmCommand.ExecuteAsync(null);

        using var reopened = ClaimedVault.Open(path, RenderedShell.Master);
        Assert.Contains("staging", Environments(reopened));
    });

    [Fact]
    public Task Changes_in_one_vaults_project_never_reach_the_other_vault() => ImportWithTwoVaultsTests.WithAcmeInView(async (shell, acme, _) =>
    {
        SeedBoth(shell.Session, acme.Session);
        var table = shell.OpenProject().Table;
        table.BeginEdit(table.Find("PORT")!["dev"]);
        table.EditText!.Load("8080");
        table.EndEdit();
        Assert.True(await table.SaveAllAsync());

        Assert.Equal("8080", acme.Session.Read(vault => Value(vault, "dev", "PORT"), null));
        Assert.Equal("80", shell.Session.Read(vault => Value(vault, "dev", "PORT"), null));
    });

    /// <summary>A project's items may share a name, as KeePass allows, so each change goes by the item and not by its name.</summary>
    [Fact]
    public Task Two_items_of_one_name_both_follow_a_renamed_environment_and_project() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-twins-rename-", Twins);
        var project = shell.OpenProject();
        Assert.All((string[])["HOME_KEY", "TWIN_KEY"], key => Assert.True(project.Table.Find(key)!["prod"].HasValue));
        await project.RenameEnvironmentAsync("prod", "production");
        shell.Settle();
        AssertSaved(shell, vault => Assert.Equal(["HOME_KEY", "TWIN_KEY"], Keys(vault, "billing", "production")));

        project = Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).OpenProject!;
        project.BeginRenameCommand.Press();
        project.RenameTo = "payments";
        await project.ConfirmRenameCommand.ExecuteAsync(null);
        shell.Settle();
        AssertSaved(shell, vault => Assert.Equal(["HOME_KEY", "TWIN_KEY"], Keys(vault, "payments", "production")));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Two_items_of_one_name_both_go_to_Trash(bool withProject) => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-twins-remove-", Twins);
        var project = shell.OpenProject();

        if (withProject)
        {
            project.BeginDeleteCommand.Press();
        }
        else
        {
            project.BeginRemoveEnvironment("prod");
        }

        await project.ConfirmRemovalCommand.ExecuteAsync(null);
        shell.Settle();

        AssertSaved(shell, vault =>
        {
            Assert.Empty(Keys(vault, "billing", "prod"));
            Assert.Equal(2, vault.ReadRecycled().Count(entry => entry.Title == ProjectVariables.Home("billing", "prod").Title));
        });
    });

    /// <summary>A key two items disagree on shows no value and gives none, and its menu lists what each says: using one leaves that one alone.</summary>
    [Theory]
    [InlineData("first")]
    [InlineData("second")]
    public Task A_key_on_two_items_shows_no_value_and_its_menu_settles_it(string value) => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-twins-choose-", vault =>
        {
            ProjectVariables.Set(vault, "billing", "dev", "PORT", "80");
            ProjectVariables.Set(vault, "billing", "prod", "API_TOKEN", "first");
            ProjectVariables.AddTwin(vault, "billing", "prod", "API_TOKEN", "second");
        });
        var table = shell.OpenProject().Table;
        shell.Settle();
        var cell = table.Find("API_TOKEN")!["prod"];
        Assert.True(cell.NeedsAChoice);
        Assert.Null(cell.Read());
        Assert.Contains("API_TOKEN", table.NotIn("prod"));
        await table.CopyAsync(cell);
        Assert.Null(shell.Clipboard.Content);

        var view = shell.Window.TableCell("API_TOKEN", "prod");
        Assert.DoesNotContain(view.GetVisualDescendants(), part => part is RevealedValue);
        view.OpenMenu();
        shell.Settle();
        view.Menu!.ItemsSource!.OfType<MenuItem>().Single(item => item.Name == "CellChoose").Command!.Execute(null);
        shell.Settle();

        var choices = Assert.IsType<ValueChoicesViewModel>(Assert.IsAssignableFrom<Control>(view.Opened!.Content).DataContext);
        Assert.Equal(2, choices.Rows.Select(row => row.From).Distinct(StringComparer.Ordinal).Count());
        table.ItemChoices(cell).Single(choice => choice.Value == value).Use();
        Assert.True(cell.IsChanged);
        Assert.Equal(value, cell.Read());
        Assert.True(await table.SaveAllAsync());

        Assert.False(table.Find("API_TOKEN")!["prod"].NeedsAChoice);
        AssertSaved(shell, vault => Assert.Equal(value, Value(vault, "prod", "API_TOKEN")));
    });

    /// <summary>A value that points at an item no longer there says so in its cell, and a value typed over it settles it.</summary>
    [Fact]
    public Task A_reference_to_nothing_says_so_in_its_cell_and_a_typed_value_settles_it() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-broken-reference-", vault =>
            ProjectVariables.Set(vault, "billing", "dev", "SENTRY_DSN", "{REF:P@I:00000000000000000000000000000000}"));
        var table = shell.OpenProject().Table;
        var cell = table.Find("SENTRY_DSN")!["dev"];
        Assert.NotNull(cell.Problem);
        Assert.StartsWith("SENTRY_DSN ", cell.ProblemDetail, StringComparison.Ordinal);

        table.BeginEdit(cell);
        table.EditText!.Load("made-up");
        table.EndEdit();
        Assert.True(await table.SaveAllAsync());

        Assert.Null(table.Find("SENTRY_DSN")!["dev"].Problem);
        AssertSaved(shell, vault => Assert.Equal("made-up", Value(vault, "dev", "SENTRY_DSN")));
    });

    private static void AssertSaved(RenderedShell shell, Action<Vault> check)
    {
        using var reopened = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        check(reopened);
    }

    private static List<string> Environments(Vault vault) => [.. ProjectCatalog.Read(vault).Find("billing")!.Environments.Select(environment => environment.Name)];

    private static IReadOnlyList<string> Keys(Vault vault, string project, string environment) =>
        [.. EnvResolution.List(vault, project, environment).Variables.Select(variable => variable.Key).Order(StringComparer.Ordinal)];

    private static string? Value(Vault vault, string environment, string key) =>
        EnvResolution.List(vault, "billing", environment).Variables.SingleOrDefault(variable => variable.Key == key)?.Value;

    private static void SeedBoth(params AppVaultSession[] sessions) =>
        Assert.All(sessions, session => Assert.Equal(WriteOutcome.Saved, session.Write(vault => { Seed(vault); return true; }, changed => changed).Outcome));

    private static void Seed(Vault vault)
    {
        ProjectVariables.Set(vault, "billing", "dev", "PORT", "80");
        ProjectVariables.Set(vault, "billing", "staging", "PORT", "81");
        var store = new EnvStore(vault);
        Assert.Null(store.Set("billing", "prod", "A_KEY", "value").Refusal);
        Assert.Null(store.Set("billing", "prod", "B_KEY", "value").Refusal);
        vault.AddEntry(new VaultEntry { GroupPath = _stripe.GroupPath, Title = _stripe.Title, Password = "login" });
        Assert.True(vault.SetFields(_stripe, [new FieldWrite("STRIPE_SECRET", "sk")]));
        Assert.True(vault.AddTag(_stripe, "env:billing:prod"));
    }

    private static void Twins(Vault vault)
    {
        ProjectVariables.Set(vault, "billing", "dev", "PORT", "80");
        ProjectVariables.Set(vault, "billing", "prod", "HOME_KEY", "home-value");
        ProjectVariables.AddTwin(vault, "billing", "prod", "TWIN_KEY", "twin-value");
    }
}
