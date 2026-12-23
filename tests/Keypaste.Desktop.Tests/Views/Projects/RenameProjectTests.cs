using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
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
        var box = Begin(shell, width);

        Assert.True(box.IsFocused);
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

    // The folder this computer allowed for the project, whose file names it.
    private static string Linked(RenderedShell shell)
    {
        var folder = Directory.CreateDirectory(Path.Combine(shell.Home, "work")).FullName;
        shell.Session.Write(vault => ProjectSealKey.Ensure(vault, "billing").Changed, changed => changed);
        using var read = shell.Session.Read();
        Assert.True(shell.Session.FoldersOf(read.Vault!)!.TryAllow(folder, ProjectRecords.Find(read.Vault!, "billing")!.Id, string.Empty, DateTimeOffset.UnixEpoch, out var problem), problem);
        var file = Path.Combine(folder, EnvReferenceFile.FileName);
        File.WriteAllText(file, "STRIPE_KEY=kp://billing/dev/STRIPE_KEY\n");
        return file;
    }
}
