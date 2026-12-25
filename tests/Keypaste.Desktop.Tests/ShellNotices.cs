using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.Tests;

/// <summary>What the shell's floating notice says, as a person reads it at the window's foot.</summary>
internal static class ShellNotices
{
    /// <summary>The words of the notice showing now, or empty while none shows.</summary>
    internal static string Said(this ShellViewModel shell) => shell.Toasts.Shown.LastOrDefault()?.Message ?? string.Empty;
}
