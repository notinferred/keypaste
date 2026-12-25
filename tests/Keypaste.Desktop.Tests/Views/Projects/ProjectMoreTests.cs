using Avalonia.Automation;
using Avalonia.Controls;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Projects;

/// <summary>The ⋯ beside a project's name does what the app's Project menu does.</summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class ProjectMoreTests
{
    // The sidebar shows at the first width and folds to the rail at the others, where the name is a menu of its own.
    [Theory]
    [InlineData(1280)]
    [InlineData(1000)]
    [InlineData(720)]
    public Task Its_Rename_and_Delete_are_the_Project_menus(int width) => HeadlessSession.On(() =>
    {
        using var shell = Open(width, out var project);
        var more = shell.Named<Button>("ProjectMore");
        Assert.Equal("More for billing", AutomationProperties.GetName(more));

        var (menu, _) = Menus.Open(more);
        var rename = Menus.Item(menu, "RenameProject");
        var delete = Menus.Item(menu, "DeleteProject");
        var entries = shell.Commands.Menus.Single(group => group.Header == Strings.Project).Entries.OfType<AppCommand>().Select(command => command.Header).ToList();
        Assert.Contains(rename.Header, entries);
        Assert.Contains(delete.Header, entries);

        Menus.Choose(menu, rename);
        shell.Settle();
        Assert.True(project.IsRenaming);
        Assert.Equal("RenameTo", (shell.Window.FocusManager?.GetFocusedElement() as Control)?.Name);
        WindowInput.Escape(shell.Window);
        shell.Settle();

        (menu, _) = Menus.Open(more);
        Menus.Choose(menu, Menus.Item(menu, "DeleteProject"));
        shell.Settle();
        Assert.Equal(UseText.DeleteEnvironment(project.DisplayName), project.Removal?.Question);
        Assert.True(shell.Named<Button>("CancelRemoval").IsFocused, "Delete's question didn't take the keyboard");
    });

    private static RenderedShell Open(int width, out EnvProjectViewModel project)
    {
        var shell = new RenderedShell("keypaste-project-more-", vault => ProjectVariables.Set(vault, "billing", "prod", "STRIPE_KEY", "made-up"));
        project = shell.OpenProject();
        shell.Window.Width = width;
        shell.Settle();
        return shell;
    }
}
