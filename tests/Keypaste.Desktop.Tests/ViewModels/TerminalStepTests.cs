using Keypaste.Core.Ipc;
using Keypaste.Core.Linking;
using Keypaste.Core.Tests;
using Keypaste.Desktop.ViewModels;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels;

/// <summary>
/// First run's terminal step on a Mac: its switch is off until the person turns it on, turning it on links as Settings › General's link
/// does, and the route for a person without an administrator's password copies one line for their own shell file, which keypaste never writes.
/// </summary>
[Trait("Level", "Unit")]
public sealed class TerminalStepTests
{
    private const string _program = "/Applications/keypaste.app/Contents/MacOS/keypaste";

    [Fact]
    public async Task The_switch_is_off_until_turned_on_and_on_links_the_command_once()
    {
        var link = FakeCliLink.At(CliLinkState.Absent, location: "/usr/local/bin/keypaste");
        var step = new TerminalStepViewModel(link, _program, ShellKind.Zsh, null);

        Assert.False(step.IsOn);
        Assert.Equal(0, link.Links);

        step.IsOn = true;
        await Eventually.HoldsAsync(() => !step.IsLinking && link.Links == 1, TimeSpan.FromSeconds(10), "the switch did not link");

        Assert.True(step.IsOn);
        Assert.False(step.CanSwitch);
        Assert.Equal("A terminal now runs keypaste from /usr/local/bin/keypaste.", step.Message);

        step.IsOn = false;
        Assert.True(step.IsOn);
        Assert.Equal(1, link.Links);
    }

    [Theory]
    [InlineData(CliLinkOutcome.Cancelled, "Nothing was linked. You can add the line below yourself.")]
    [InlineData(CliLinkOutcome.Failed, "keypaste couldn't link the command. You can add the line below yourself.")]
    public async Task A_link_the_person_cancels_or_that_fails_turns_the_switch_back_off_and_points_at_the_line(CliLinkOutcome outcome, string said)
    {
        var link = FakeCliLink.At(CliLinkState.Absent, answer: new CliLinkResult(outcome));
        var step = new TerminalStepViewModel(link, _program, ShellKind.Zsh, null);

        await step.LinkAsync();

        Assert.False(step.IsOn);
        Assert.True(step.CanSwitch);
        Assert.Equal(said, step.Message);
    }

    [Fact]
    public async Task Copy_hands_over_the_one_line_for_the_persons_shell_and_writes_no_file()
    {
        var copied = new List<string>();
        using var home = new TempHome();
        var before = Directory.GetFileSystemEntries(home.Path, "*", SearchOption.AllDirectories);
        var step = new TerminalStepViewModel(FakeCliLink.At(CliLinkState.Absent), _program, ShellKind.Zsh, line =>
        {
            copied.Add(line);
            return Task.FromResult(true);
        });

        await step.CopyLineCommand.ExecuteAsync(null);

        Assert.Equal(["export PATH=\"$PATH\":'/Applications/keypaste.app/Contents/MacOS'"], copied);
        Assert.Equal("Add it to ~/.zshrc yourself. keypaste never edits that file.", step.LineNote);
        Assert.Equal(before, Directory.GetFileSystemEntries(home.Path, "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(ShellKind.Bash, "/Apps/it's here", "export PATH=\"$PATH\":'/Apps/it'\\''s here'")]
    [InlineData(ShellKind.Fish, "/Apps/k", "fish_add_path --append '/Apps/k'")]
    [InlineData(ShellKind.PowerShell, "/Apps/it's", "$env:PATH += ':' + '/Apps/it''s'")]
    public void The_line_quotes_the_folder_so_nothing_in_it_runs_as_shell(ShellKind shell, string folder, string line) =>
        Assert.Equal(line, TerminalStepViewModel.PathLine(folder, shell));
}
