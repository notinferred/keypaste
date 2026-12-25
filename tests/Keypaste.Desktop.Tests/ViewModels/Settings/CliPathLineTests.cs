using Keypaste.Core.Ipc;
using Keypaste.Desktop.ViewModels.Settings;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Settings;

/// <summary>
/// Settings' line for a person without an administrator's password, which keypaste copies but never writes: it puts the app's folder
/// on <c>PATH</c> in the person's own shell's syntax, quoted so nothing in the folder's name runs as shell.
/// </summary>
[Trait("Level", "Unit")]
public sealed class CliPathLineTests
{
    [Theory]
    [InlineData(ShellKind.Zsh, "/Applications/keypaste.app/Contents/MacOS", "export PATH=\"$PATH\":'/Applications/keypaste.app/Contents/MacOS'")]
    [InlineData(ShellKind.Bash, "/Apps/it's here", "export PATH=\"$PATH\":'/Apps/it'\\''s here'")]
    [InlineData(ShellKind.Fish, "/Apps/k", "fish_add_path --append '/Apps/k'")]
    [InlineData(ShellKind.PowerShell, "/Apps/it's", "$env:PATH += ':' + '/Apps/it''s'")]
    public void The_line_quotes_the_folder_so_nothing_in_it_runs_as_shell(ShellKind shell, string folder, string line) =>
        Assert.Equal(line, SettingsViewModel.PathLine(folder, shell));
}
