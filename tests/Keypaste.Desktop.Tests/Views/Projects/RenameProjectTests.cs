using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Projects;

/// <summary>Rename project… edits the name where it reads, its sidebar row or the title over the rail, with no form.</summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class RenameProjectTests
{
    [Fact]
    public Task The_name_is_typed_in_its_sidebar_row() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-rename-row-");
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

    /// <summary>A save the file refuses leaves the vault and the name being typed as they were.</summary>
    [Fact]
    public Task A_failed_save_changes_nothing() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-rename-fails-");
        Retype(shell, Begin(shell), "payments");
        var project = OpenIn(shell)!;
        File.WriteAllText(shell.Session.VaultPath!, "not a vault");

        await project.ConfirmRenameCommand.ExecuteAsync(null);
        shell.Settle();

        Assert.True(project.IsRenaming);
        Assert.NotNull(Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).Error);
        Assert.Equal(["billing"], shell.Session.Read(vault => ProjectCatalog.Read(vault).Names, []));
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
}
