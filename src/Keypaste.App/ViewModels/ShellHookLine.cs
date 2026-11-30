namespace Keypaste.App.ViewModels;

/// <summary>A shell keypaste's hook loads a mapped folder's stage into.</summary>
internal enum HookShell
{
    Zsh,
    Bash,
    Fish,
    PowerShell,
}

/// <summary>The line Settings shows for adding keypaste's shell hook to the person's shell, and the file it goes in.</summary>
/// <remarks>keypaste never edits that file: the person adds the line, and <c>keypaste hook &lt;shell&gt;</c> prints the same one.</remarks>
internal static class ShellHookLine
{
    /// <summary>The shell this person uses: the one <c>SHELL</c> names, else zsh on macOS and bash elsewhere, and PowerShell on Windows.</summary>
    /// <param name="shell">The <c>SHELL</c> variable, or null.</param>
    /// <param name="windows">Whether this is Windows.</param>
    internal static HookShell Current(string? shell, bool windows)
    {
        if (windows)
        {
            return HookShell.PowerShell;
        }

        return Path.GetFileName(shell ?? string.Empty) switch
        {
            "zsh" => HookShell.Zsh,
            "bash" => HookShell.Bash,
            "fish" => HookShell.Fish,
            "pwsh" => HookShell.PowerShell,
            _ => OperatingSystem.IsMacOS() ? HookShell.Zsh : HookShell.Bash,
        };
    }

    /// <summary>The line to add, as <c>keypaste hook &lt;shell&gt;</c> prints it.</summary>
    /// <remarks>Each line must equal Core's <c>ShellScripts.InstallLine</c> for its shell, which the CLI prints.</remarks>
    internal static string For(HookShell shell) => shell switch
    {
        HookShell.Zsh => "eval \"$(keypaste hook init zsh)\"",
        HookShell.Bash => "eval \"$(keypaste hook init bash)\"",
        HookShell.Fish => "keypaste hook init fish | source",
        _ => "keypaste hook init pwsh | Out-String | Invoke-Expression",
    };

    /// <summary>The file the line goes in.</summary>
    /// <remarks>Each must equal Core's <c>ShellScripts.RcFile</c> for its shell.</remarks>
    internal static string File(HookShell shell) => shell switch
    {
        HookShell.Zsh => "~/.zshrc",
        HookShell.Bash => "~/.bashrc",
        HookShell.Fish => "~/.config/fish/config.fish",
        _ => "$PROFILE",
    };
}
