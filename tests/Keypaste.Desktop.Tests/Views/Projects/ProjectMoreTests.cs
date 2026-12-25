using Avalonia.Automation;
using Avalonia.Controls;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.ViewModels.Projects;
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

    /// <summary>Copy as .env lists the project's environments and copies as an environment's own ⋯ does: dev at once, and prod only once its question is answered.</summary>
    [Fact]
    public Task It_copies_the_environment_chosen_and_asks_first_for_a_protected_one() => HeadlessSession.On(() =>
    {
        using var shell = Open(1280, out var project);
        var more = shell.Named<Button>("ProjectMore");

        var (menu, _) = Menus.Open(more);
        var copy = Menus.Item(menu, "CopyEnvironment");
        var environments = copy.Items.OfType<MenuItem>().ToList();
        Assert.Equal(project.Table.Environments, environments.Select(item => item.Header));

        Menus.Choose(menu, environments.Single(item => Equals(item.Header, "dev")));
        shell.Settle();
        Assert.Contains("STRIPE_KEY=", shell.Clipboard.Content, StringComparison.Ordinal);
        var copied = shell.Clipboard.Content;

        (menu, _) = Menus.Open(more);
        Menus.Choose(menu, Menus.Item(menu, "CopyEnvironment").Items.OfType<MenuItem>().Single(item => Equals(item.Header, "prod")));
        shell.Settle();
        Assert.True(shell.Named<WindowSheet>("CopySheet").IsOpen, "Copy as .env on prod asked nothing");
        Assert.Equal(copied, shell.Clipboard.Content);
    });

    /// <summary>A copied environment holds its values in the open, so it is marked a secret and leaves the clipboard when any copied secret does. It is what the vault holds: an unsaved change isn't in it.</summary>
    [Fact]
    public Task What_it_copies_is_the_saved_values_marked_a_secret_and_cleared_in_time() => HeadlessSession.On(async () =>
    {
        using var shell = Open(1280, out var project);
        var key = project.Table.Rows.First(row => row["dev"].HasValue).Name;
        var saved = project.Table.Rows.Single(row => row.Name == key)["dev"].Read();
        project.Table.Type(key, "dev", "made-up-unsaved");
        Assert.True(project.Table.HasChanges);

        var (menu, _) = Menus.Open(shell.Named<Button>("ProjectMore"));
        Menus.Choose(menu, Menus.Item(menu, "CopyEnvironment").Items.OfType<MenuItem>().Single(item => Equals(item.Header, "dev")));
        shell.Settle();

        Assert.True(shell.Clipboard.ContentWasSetAsASecret);
        Assert.Contains(saved!, shell.Clipboard.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("made-up-unsaved", shell.Clipboard.Content, StringComparison.Ordinal);

        Assert.Equal(Strings.SavedValuesOnly, shell.Named<ToastBox>("ClipboardToast").Details);

        var stays = shell.Shell.Preferences.ClearsCopiedAfter();
        shell.Clock.Advance(stays - TimeSpan.FromSeconds(1));
        await shell.Shell.Clipboard.SettledAsync();
        Assert.NotNull(shell.Clipboard.Content);
        shell.Clock.Advance(TimeSpan.FromSeconds(2));
        await shell.Shell.Clipboard.SettledAsync();
        Assert.Null(shell.Clipboard.Content);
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
