using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Sheets;

/// <summary>In the smallest window, a sheet that brings variables in keeps its sides inside the window and its buttons whole, whatever scrolls between.</summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class SheetsInTheSmallestWindowTests
{
    [Fact]
    public Task Import_with_a_project_to_choose_fits() => HeadlessSession.On(() =>
    {
        using var shell = Opened();
        Shrink(shell);

        shell.Shell.ImportCommand.Execute(null);
        shell.Shell.ImportSheet!.IsDotEnv = true;
        shell.Settle();

        AssertFits(shell, shell.Named<Button>("ContinueImport"));
    });

    [Fact]
    public Task A_long_import_check_fits() => HeadlessSession.On(async () =>
    {
        using var shell = Opened();
        var project = shell.OpenProject();
        Shrink(shell);

        shell.Clipboard.Plant(string.Join('\n', Enumerable.Range(0, 30).Select(at => $"NAME_{at}=sample-{at}")));
        await project.Table.PasteCommand.ExecuteAsync(null);
        shell.Settle();

        AssertFits(shell, shell.Named<Button>("ConfirmImport"));
    });

    [Fact]
    public Task A_file_changed_by_hand_fits() => HeadlessSession.On(() =>
    {
        using var shell = Opened();
        var project = shell.OpenProject();
        Shrink(shell);
        var files = (ProjectFilesStandIn)shell.Shell.ProjectFiles;
        files.Set("billing", new ProjectFolder(Path.Combine(Path.GetTempPath(), "billing"), "dev") { KeepsFile = true, Stop = EnvFileStop.ChangedByHand });
        files.Edits = _ => [.. Enumerable.Range(0, 30).Select(at => Edited(shell, $"NAME_{at}", $"sample-{at}"))];

        project.ShowPage(ProjectPage.Here);
        shell.Settle();
        project.Files.Rows[0].Act!.Execute(null);
        shell.Settle();

        AssertFits(shell, shell.Named<Button>("TakeTheirs"));
    });

    private static HandEdit Edited(RenderedShell shell, string key, string text)
    {
        var value = new SecretField(shell.Shell.Clipboard);
        value.Load(text);
        return new HandEdit(key) { Value = value };
    }

    private static RenderedShell Opened() => new("keypaste-smallest-sheets-", vault =>
    {
        ProjectVariables.Set(vault, "billing", "SENTRY_DSN", "kept");
        ProjectVariables.Set(vault, "shop", "SHARED", "kept");
    }, picker: new FakeVaultFilePicker());

    private static void Shrink(RenderedShell shell)
    {
        shell.Window.Width = WindowChrome.MinimumWidth;
        shell.Window.Height = WindowChrome.MinimumHeight;
        shell.Settle();
    }

    private static void AssertFits(RenderedShell shell, Button last)
    {
        var sheet = last.FindAncestorOfType<SheetBox>()!;
        var box = In(shell, sheet);
        var button = In(shell, last);

        Assert.True(box.Left > 0 && box.Right < shell.Window.ClientSize.Width, $"the sheet runs from {box.Left} to {box.Right}");
        Assert.True(box.Bottom <= shell.Window.ClientSize.Height, $"the sheet ends at {box.Bottom}");
        Assert.True(button.Bottom <= box.Bottom - sheet.Padding.Bottom, $"{last.Name} ends at {button.Bottom}, too near the sheet's end at {box.Bottom}");
    }

    private static Rect In(RenderedShell shell, Control control) =>
        new Rect(control.Bounds.Size).TransformToAABB(control.TransformToVisual(shell.Window)!.Value);
}
