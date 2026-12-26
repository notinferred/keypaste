using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Views.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Projects;

/// <summary>Copy as .env on a protected stage asks in a sheet over the window, Cancel first, and Cancel copies nothing.</summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class CopyAskSheetTests
{
    private const string _prodValue = "SENTINEL-PROD-COPY-7f3a";

    [Fact]
    public Task Copy_as_env_on_a_protected_environment_opens_its_sheet_and_Cancel_copies_nothing() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-copy-ask-", vault => ProjectVariables.Set(vault, "billing", "prod", "STRIPE_KEY", _prodValue));
        var project = shell.OpenProject();
        RenderedShell.Drain();
        var sheet = shell.Named<WindowSheet>("CopySheet");
        Assert.False(sheet.IsOpen);

        project.Table.EnvironmentMenu("prod").Single(choice => choice.Words == Strings.CopyAsDotEnv).Run.Execute(null);
        RenderedShell.Drain();

        Assert.True(sheet.IsOpen, "Copy as .env on prod opened no sheet");
        var cancel = shell.Named<Button>("CancelCopy");
        var confirm = shell.Named<Button>("ConfirmCopy");
        Assert.True(cancel.IsEffectivelyVisible && confirm.IsEffectivelyVisible, "the sheet's buttons don't show");
        var buttons = cancel.GetVisualParent()!.GetVisualChildren().OfType<Button>().ToList();
        Assert.Equal([cancel, confirm], buttons);
        Assert.True(cancel.Bounds.X < confirm.Bounds.X, "Cancel isn't the first of the sheet's buttons");
        Assert.Null(shell.Clipboard.Content);

        WindowInput.Press(shell.Window, cancel);
        WindowInput.Release(shell.Window, cancel);
        RenderedShell.Drain();

        Assert.False(sheet.IsOpen, "Cancel left the sheet open");
        Assert.False(project.Copy.IsConfirmingCopy);
        Assert.Null(shell.Clipboard.Content);
    });

    [Fact]
    public Task Copy_as_env_in_the_menu_bar_copies_the_environment_the_keyboard_is_in() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-copy-menu-", vault => ProjectVariables.Set(vault, "billing", "prod", "STRIPE_KEY", _prodValue));
        shell.OpenProject();
        RenderedShell.Drain();
        var copy = shell.Commands.Menus.Single(menu => menu.Header == Strings.Project).Entries.OfType<AppCommand>().Single(command => command.Header == Strings.CopyAsDotEnv);
        Assert.False(copy.CanRun(), "Copy as .env is on with no environment chosen");

        shell.Window.GetVisualDescendants().OfType<TableCellView>().Single(view => view.Cell is { Environment: "prod", Row.Name: "STRIPE_KEY" }).Focus();
        Assert.True(copy.CanRun(), "Copy as .env is off in prod");
        copy.Run();
        RenderedShell.Drain();

        Assert.True(shell.Named<WindowSheet>("CopySheet").IsOpen, "prod was not the environment it copies");
    });
}
