namespace Keypaste.Desktop.ViewModels.Settings;

/// <summary>The shell a person's terminal runs, which decides how a line for <c>PATH</c> is written and which file it goes in.</summary>
internal enum LoginShell
{
    /// <summary>zsh.</summary>
    Zsh,

    /// <summary>bash.</summary>
    Bash,

    /// <summary>fish.</summary>
    Fish,

    /// <summary>PowerShell.</summary>
    PowerShell,
}

/// <summary>Which <see cref="LoginShell"/> this person uses and the file it reads at its start, which keypaste never edits.</summary>
internal static class LoginShells
{
    /// <summary>The shell <paramref name="shell"/> names, else zsh, which macOS starts by default.</summary>
    /// <param name="shell">The <c>SHELL</c> variable, or null.</param>
    internal static LoginShell Current(string? shell) => Path.GetFileName(shell ?? string.Empty) switch
    {
        "bash" => LoginShell.Bash,
        "fish" => LoginShell.Fish,
        "pwsh" => LoginShell.PowerShell,
        _ => LoginShell.Zsh,
    };

    /// <summary>The file a line for every new terminal goes in.</summary>
    internal static string StartupFile(LoginShell shell) => shell switch
    {
        LoginShell.Bash => "~/.bashrc",
        LoginShell.Fish => "~/.config/fish/config.fish",
        LoginShell.PowerShell => "$PROFILE",
        _ => "~/.zshrc",
    };
}
