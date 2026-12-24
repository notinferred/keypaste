using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

/// <summary>A box asked to take the keyboard takes it once: drawn again later, it leaves the keyboard where the person has it, and keeps it if that is there.</summary>
[Trait("Level", "UI")]
public sealed class FocusOnTests
{
    /// <summary>Saving a variable draws the stages again, and with them a stage's name left open for renaming.</summary>
    [Fact]
    public Task A_stage_being_renamed_leaves_the_keyboard_on_the_next_variable() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-old-request-", vault => ProjectVariables.Set(vault, "billing", "staging", "SENTRY_DSN", "sample"));
        var project = shell.OpenProject();
        project.Columns.Single(stage => stage.Name == "staging").Rename!.Execute(null);
        shell.Settle();
        Assert.Equal("StageRenameBox", Focused());

        shell.Tap(shell.Named<Button>("AddVariable"));
        shell.Settle();
        Assert.True(project.IsRenamingStage, "adding a variable closed the stage's name");
        Assert.Equal("NewVariableName", Focused());

        WindowInput.Type(shell.Window, "FIRST_KEY");
        shell.Window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.None);
        WindowInput.Type(shell.Window, "sample");
        WindowInput.Enter(shell.Window);
        shell.Settle();
        shell.Settle();
        Assert.Contains("FIRST_KEY", project.Variables.Select(row => row.Key));
        WindowInput.Type(shell.Window, "SECOND_KEY");

        Assert.Equal(("NewVariableName", "SECOND_KEY", "staging"), (Focused(), project.Paste.NewName, project.StageRenameTo));

        string? Focused() => (shell.Window.FocusManager!.GetFocusedElement() as Control)?.Name;
    });

    /// <summary>The vault changing elsewhere draws the stages again while a name is typed.</summary>
    [Fact]
    public Task A_stage_being_renamed_keeps_the_keyboard_when_the_stages_are_drawn_again() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-held-request-", vault => ProjectVariables.Set(vault, "billing", "staging", "SENTRY_DSN", "sample"));
        var project = shell.OpenProject();
        project.Columns.Single(stage => stage.Name == "staging").Rename!.Execute(null);
        shell.Settle();
        var before = shell.Window.FocusManager!.GetFocusedElement();
        Assert.Equal("StageRenameBox", (before as Control)?.Name);

        project.Reload();
        shell.Settle();

        var after = shell.Window.FocusManager!.GetFocusedElement();
        Assert.NotSame(before, after);
        Assert.Equal("StageRenameBox", (after as Control)?.Name);
    });

    /// <summary>Each box of the project screens that is asked takes the keyboard, and takes it again when asked anew.</summary>
    [Theory]
    [InlineData("NewProjectName")]
    [InlineData("RenameTo")]
    [InlineData("StageRenameBox")]
    [InlineData("NewVariableName")]
    [InlineData("NewVariableValue")]
    public Task A_box_takes_the_keyboard_each_time_it_is_asked(string box) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-asked-", vault => ProjectVariables.Set(vault, "billing", "staging", "SENTRY_DSN", "sample"));
        var project = shell.OpenProject();
        var screen = Assert.IsType<EnvSetsViewModel>(shell.Shell.Content);

        for (var time = 1; time <= 2; time++)
        {
            Assert.True(shell.Named<TextBox>("TitleSearch").Focus());
            shell.Settle();
            Ask();
            shell.Settle();
            Assert.Equal((time, box), (time, (shell.Window.FocusManager!.GetFocusedElement() as Control)?.Name));
        }

        void Ask()
        {
            switch (box)
            {
                case "NewProjectName":
                    screen.BeginAddCommand.Execute(null);
                    break;
                case "RenameTo":
                    project.BeginRenameCommand.Execute(null);
                    break;
                case "StageRenameBox":
                    project.Columns.Single(stage => stage.Name == "staging").Rename!.Execute(null);
                    break;
                case "NewVariableName":
                    project.Paste.FocusCommand.Execute(null);
                    break;
                default:
                    project.Paste.BeginSet("SENTRY_DSN");
                    break;
            }
        }
    });
}
