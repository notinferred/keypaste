using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Projects;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Projects;

/// <summary>Rename project… edits the name where it reads, its sidebar row or the title over the rail, with no form, and the folder's references follow it unasked.</summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class RenameProjectTests
{
    [Fact]
    public Task The_name_is_typed_in_its_sidebar_row_and_the_folders_references_follow() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-rename-row-");
        var file = Linked(shell);
        var box = Begin(shell);

        Assert.True(box.IsFocused);
        Assert.Equal("billing", box.Text);
        var row = Assert.IsType<ListBoxItem>(box.FindAncestorOfType<ListBoxItem>());
        Assert.Same(shell.Named<ListBox>("Nav"), row.FindAncestorOfType<ListBox>());
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<Card>(), card => card.IsEffectivelyVisible && card.Name == "RenameForm");
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<CheckBox>(), check => check.IsEffectivelyVisible);

        Retype(shell, box, "payments");
        WindowInput.Enter(shell.Window);
        shell.Settle();

        Assert.Equal("payments", OpenIn(shell)?.Name);
        Assert.Equal("STRIPE_KEY=kp://payments/dev/STRIPE_KEY\n", File.ReadAllText(file));
        var renamed = shell.Named<ListBox>("Nav").ContainerFromItem(shell.Shell.ProjectRowNamed("payments")!)!;
        Assert.True(renamed.IsFocused, "saving the name left the keyboard on nothing");
    });

    /// <summary>The row keeps its height, its icon and its count, and the name its place, size and weight; what it is goes to a screen reader alone.</summary>
    [Fact]
    public Task Its_row_stays_as_it_was_but_for_the_line_under_it() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-rename-drawn-", vault => ProjectVariables.Set(vault, "website", "SITE_KEY", "site-value"));
        shell.OpenProject();
        shell.Window.Width = 1280;
        shell.Settle();
        var nav = shell.Named<ListBox>("Nav");
        var row = nav.ContainerFromItem(shell.Shell.ProjectRowNamed("billing")!)!;
        var (height, name) = (row.Bounds.Height, DrawnName.Of(shell, row, "billing"));
        var count = shell.Shell.ProjectRowNamed("billing")!.CountText;
        var next = Top(shell, "website");

        var box = Begin(shell);

        row = box.FindAncestorOfType<ListBoxItem>()!;
        Assert.Equal(height, row.Bounds.Height);
        Assert.Equal(next, Top(shell, "website"));
        name.AssertIs(DrawnName.Of(shell, box));
        var said = row.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(text => text.Text).ToList();
        Assert.Equal([count], said);
        Assert.Equal("Project name", AutomationProperties.GetName(box));
        var line = row.GetVisualDescendants().OfType<Border>().Single(border => border.Classes.Contains("name-line"));
        Assert.Equal(row.Bounds.Width, line.Bounds.Width);
        Assert.NotEqual(default, line.BoxShadow);

        double Top(RenderedShell window, string project) =>
            nav.ContainerFromItem(window.Shell.ProjectRowNamed(project)!)!.TranslatePoint(default, window.Window)!.Value.Y;
    });

    [Fact]
    public Task A_name_already_taken_says_so_under_it_and_saves_nothing() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-rename-taken-", vault => ProjectVariables.Set(vault, "website", "SITE_KEY", "site-value"));
        var box = Begin(shell);

        Retype(shell, box, "website");
        WindowInput.Enter(shell.Window);
        shell.Settle();

        Assert.True(OpenIn(shell)!.IsRenaming);
        var problem = shell.Named<TextBlock>("RenameProblem");
        Assert.Contains("already a project", problem.Text, StringComparison.Ordinal);
        Assert.Same(box.FindAncestorOfType<ListBoxItem>(), problem.FindAncestorOfType<ListBoxItem>());
        WindowInput.Escape(shell.Window);
        shell.Settle();
        Assert.Equal(["billing", "website"], shell.Shell.Projects.Select(project => project.Name));
        Assert.True(shell.Named<ListBox>("Nav").ContainerFromItem(shell.Shell.ProjectRowNamed("billing")!)!.IsFocused);
    });

    [Fact]
    public Task Return_on_the_name_it_has_leaves_it() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-rename-same-");
        Begin(shell);

        WindowInput.Enter(shell.Window);
        shell.Settle();

        Assert.False(OpenIn(shell)!.IsRenaming);
        Assert.Equal("billing", OpenIn(shell)!.Name);
    });

    [Theory]
    [InlineData(1000)]
    [InlineData(720)]
    public Task Over_the_rail_the_name_is_typed_in_the_title(int width) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-rename-rail-");
        shell.OpenProject();
        shell.Window.Width = width;
        shell.Settle();
        var name = DrawnName.Of(shell, shell.Named<Button>("ProjectMenu"), "billing");
        var box = Begin(shell, width);

        Assert.True(box.IsFocused);
        name.AssertIs(DrawnName.Of(shell, box));
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<TextBlock>(), text => text is { Text: "Project name", IsEffectivelyVisible: true });
        Assert.Null(box.FindAncestorOfType<ListBoxItem>());
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<Button>(), button => button.Name == "ProjectMenu" && button.IsEffectivelyVisible);
        Retype(shell, box, "payments");
        WindowInput.Enter(shell.Window);
        shell.Settle();

        Assert.Equal("payments", OpenIn(shell)?.Name);
        Assert.True(shell.Named<Button>("ProjectMenu").IsFocused, "saving the name left the keyboard on nothing");
    });

    [Fact]
    public Task A_name_being_typed_is_asked_about_before_another_place_opens() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-rename-leave-", vault => ProjectVariables.Set(vault, "website", "SITE_KEY", "site-value"));
        Retype(shell, Begin(shell), "payments");

        shell.Shell.SelectedSidebarRow = shell.Shell.ProjectRowNamed("website");
        shell.Settle();

        Assert.True(shell.Shell.HasDiscardPrompt);
        Assert.Equal("billing", OpenIn(shell)!.Name);
        shell.Shell.KeepDraftCommand.Press();
        shell.Settle();
        Assert.Equal("payments", OpenIn(shell)!.RenameTo);
    });

    /// <summary>A save the file refuses leaves the vault, the folder's file and the name being typed as they were.</summary>
    [Fact]
    public Task A_failed_save_changes_nothing() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-rename-fails-");
        var file = Linked(shell);
        Retype(shell, Begin(shell), "payments");
        var project = OpenIn(shell)!;
        File.WriteAllText(shell.Session.VaultPath!, "not a vault");

        await project.ConfirmRenameCommand.ExecuteAsync(null);
        shell.Settle();

        Assert.True(project.IsRenaming);
        Assert.NotNull(Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).Error);
        Assert.Equal(["billing"], shell.Session.Read(vault => ProjectCatalog.Read(vault).Names, []));
        Assert.Equal("STRIPE_KEY=kp://billing/dev/STRIPE_KEY\n", File.ReadAllText(file));
    });

    /// <summary>What agents are blocked from in the project stays blocked under its new name, and under its own when the save fails.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task What_agents_are_blocked_from_follows_the_name(bool fails) => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-rename-rules-", secondVault: "acme");
        var session = shell.Session;
        var rules = new SealedAgentRules(
            AgentRulesFile.For(session.Home, session.Identity!),
            () => session.Unlocked,
            edit => SessionHost.Saved(session.Write(edit, changed => changed)));
        var scope = new TypeRule(new RuledType(FieldType.Secret), Agent: null, ThisVault: false, "billing", AccessRule.Block);
        Assert.True(rules.TryChange(held => held.Setting(scope, AccessRule.Block, confirmed: true), out var problem), problem);
        Assert.Equal((AccessRule.Block, AccessRule.Ask), (Rule("billing"), Rule("payments")));
        Retype(shell, Begin(shell), "payments");

        if (fails)
        {
            File.WriteAllText(shell.Session.VaultPath!, "not a vault");
        }

        await OpenIn(shell)!.ConfirmRenameCommand.ExecuteAsync(null);
        shell.Settle();

        Assert.Equal(fails ? (AccessRule.Block, AccessRule.Ask) : (AccessRule.Ask, AccessRule.Block), (Rule("billing"), Rule("payments")));

        AccessRule Rule(string project)
        {
            using var read = shell.Session.Read();
            return shell.Session.ReadAgentRules(read.Vault!).ForTarget(new RuledType(FieldType.Secret), null, [project]).Rule;
        }
    });

    /// <summary>Every folder linked to the project follows its new name, and one whose file can't be written is named while the rest follow.</summary>
    [Fact]
    public Task Every_linked_folder_follows_and_one_that_cant_is_named() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-rename-folders-");
        var first = Linked(shell, "one");
        var second = Linked(shell, "two");
        var third = Linked(shell, "three");
        using var held = new ReadOnlyFile(second);
        Retype(shell, Begin(shell), "payments");

        WindowInput.Enter(shell.Window);
        shell.Settle();

        Assert.Equal("payments", OpenIn(shell)?.Name);
        Assert.Equal("STRIPE_KEY=kp://payments/dev/STRIPE_KEY\n", File.ReadAllText(first));
        Assert.Equal("STRIPE_KEY=kp://payments/dev/STRIPE_KEY\n", File.ReadAllText(third));
        var error = Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).Error;
        Assert.Contains(Path.Combine("two", EnvReferenceFile.FileName), error, StringComparison.Ordinal);
        Assert.DoesNotContain(Path.Combine("one", EnvReferenceFile.FileName), error, StringComparison.Ordinal);
    });

    /// <summary>A stage's new name reaches every linked folder too.</summary>
    [Fact]
    public Task Every_linked_folder_follows_a_renamed_stage() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-rename-stage-folders-", vault => ProjectVariables.Set(vault, "billing", "staging", "STRIPE_KEY", "value"));
        var files = new[] { Linked(shell, "one", "staging"), Linked(shell, "two", "staging"), Linked(shell, "three", "staging") };
        using var held = new ReadOnlyFile(files[2]);
        var project = shell.OpenProject();
        project.Columns.Single(column => column.Name == "staging").Rename!.Execute(null);
        project.StageRenameTo = "qa";

        await project.ConfirmRenameStageCommand.ExecuteAsync(null);
        shell.Settle();

        Assert.All(files[..2], file => Assert.Equal("STRIPE_KEY=kp://billing/qa/STRIPE_KEY\n", File.ReadAllText(file)));
        Assert.Contains(Path.Combine("three", EnvReferenceFile.FileName), Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).Error, StringComparison.Ordinal);
    });

    [Fact]
    public Task Only_the_vault_in_views_project_is_renamed() => ImportWithTwoVaultsTests.WithAcmeInView((shell, acme, _) =>
    {
        Retype(shell, Begin(shell), "payments");
        WindowInput.Enter(shell.Window);
        shell.Settle();

        Assert.Equal(["payments", "shop"], Names(acme.Session));
        Assert.Equal(["billing"], Names(shell.Session));
        return Task.CompletedTask;
    });

    private static IReadOnlyList<string> Names(AppVaultSession session) => session.Read(vault => ProjectCatalog.Read(vault).Names, []);

    private static EnvProjectViewModel? OpenIn(RenderedShell shell) => Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).OpenProject;

    private static TextBox Begin(RenderedShell shell, int width = 1280)
    {
        shell.OpenProject();
        shell.Window.Width = width;
        shell.Frame();
        OpenIn(shell)!.BeginRenameCommand.Press();
        shell.Settle();
        return shell.Named<TextBox>("RenameTo");
    }

    private static void Retype(RenderedShell shell, TextBox box, string name)
    {
        box.SelectAll();
        WindowInput.Type(shell.Window, name);
    }

    // A folder this computer allowed for the project, whose file names it.
    private static string Linked(RenderedShell shell, string name = "work", string stage = "dev")
    {
        var folder = Directory.CreateDirectory(Path.Combine(shell.Home, name)).FullName;
        shell.Session.Write(vault => ProjectSealKey.Ensure(vault, "billing").Changed, changed => changed);
        using var read = shell.Session.Read();
        Assert.True(shell.Session.FoldersOf(read.Vault!)!.TryAllow(folder, ProjectRecords.Find(read.Vault!, "billing")!.Id, string.Empty, DateTimeOffset.UnixEpoch, out var problem), problem);
        var file = Path.Combine(folder, EnvReferenceFile.FileName);
        File.WriteAllText(file, $"STRIPE_KEY=kp://billing/{stage}/STRIPE_KEY\n");
        return file;
    }

    /// <summary>A file that can't be written until this is disposed, so the fixture can clear its folder.</summary>
    private sealed class ReadOnlyFile : IDisposable
    {
        private readonly string _file;

        internal ReadOnlyFile(string file)
        {
            _file = file;
            File.SetAttributes(file, FileAttributes.ReadOnly);
        }

        public void Dispose() => File.SetAttributes(_file, FileAttributes.Normal);
    }
}
