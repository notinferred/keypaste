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
