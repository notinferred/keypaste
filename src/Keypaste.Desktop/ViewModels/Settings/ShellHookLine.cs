using Keypaste.Core.Ipc;
using Keypaste.Core.Shell;

namespace Keypaste.Desktop.ViewModels.Settings;

/// <summary>The line Settings shows for adding keypaste's shell hook to the person's shell, and the file it goes in.</summary>
/// <remarks>keypaste never edits that file: the person adds the line, and <c>keypaste hook &lt;shell&gt;</c> prints the same one.</remarks>
internal static class ShellHookLine
{
    /// <summary>The shell this person uses: the one <c>SHELL</c> names, else zsh on macOS and bash elsewhere, and PowerShell on Windows.</summary>
    /// <param name="shell">The <c>SHELL</c> variable, or null.</param>
    /// <param name="windows">Whether this is Windows.</param>
    internal static ShellKind Current(string? shell, bool windows)
    {
        if (windows)
        {
            return ShellKind.PowerShell;
        }

        return Path.GetFileName(shell ?? string.Empty) switch
        {
            "zsh" => ShellKind.Zsh,
            "bash" => ShellKind.Bash,
            "fish" => ShellKind.Fish,
            "pwsh" => ShellKind.PowerShell,
            _ => OperatingSystem.IsMacOS() ? ShellKind.Zsh : ShellKind.Bash,
        };
    }

    /// <summary>The line to add, the one <c>keypaste hook &lt;shell&gt;</c> prints.</summary>
    internal static string For(ShellKind shell) => ShellScripts.InstallLine(shell);

    /// <summary>The file the line goes in.</summary>
    internal static string File(ShellKind shell) => ShellScripts.RcFile(shell);
}
