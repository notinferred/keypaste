using Avalonia.Controls;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

/// <summary>A box asked to take the keyboard takes it once: drawn again later, it leaves the keyboard where the person has it, and keeps it if that is there.</summary>
[Trait("Level", "UI")]
public sealed class FocusOnTests
{
    /// <summary>Each box of the project screens that is asked takes the keyboard, and takes it again when asked anew.</summary>
    [Theory]
    [InlineData("NewProjectName")]
    [InlineData("RenameTo")]
    [InlineData("EnvironmentName")]
    public Task A_box_takes_the_keyboard_each_time_it_is_asked(string box) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-asked-", vault => ProjectVariables.Set(vault, "billing", "staging", "SENTRY_DSN", "sample"));
        var project = shell.OpenProject();
        var screen = Assert.IsType<EnvSetsViewModel>(shell.Shell.Content);

        for (var time = 1; time <= 2; time++)
        {
            project.StopNaming();
            shell.Settle();
            project.Table.Open("staging");
            shell.Settle();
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
                default:
                    project.BeginRenameEnvironment("staging");
                    break;
            }
        }
    });
}
