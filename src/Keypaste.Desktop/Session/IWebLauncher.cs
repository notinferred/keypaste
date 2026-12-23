namespace Keypaste.Desktop.Session;

/// <summary>Opens a web address in the person's default browser, or an AI tool's install link in that tool.</summary>
/// <remarks>
/// A seam for the reason <see cref="IVaultFilePicker"/> is one: which address reaches the platform is
/// a behaviour the item pane and the Connect pane answer for, and no view model names an Avalonia type.
/// </remarks>
internal interface IWebLauncher
{
    /// <summary>Asks the platform to open <paramref name="address"/>.</summary>
    /// <param name="address">An absolute <c>http</c> or <c>https</c> address, or a link <c>McpInstallLink</c> composed.</param>
    /// <returns>Whether the platform said it opened it.</returns>
    Task<bool> OpenAsync(Uri address);

    /// <summary>Asks the platform to show <paramref name="path"/> in Finder, Explorer or the file manager, opening neither the file nor anything around it.</summary>
    /// <param name="path">A file's full path.</param>
    /// <returns>Whether the platform said it showed it.</returns>
    Task<bool> ShowFileAsync(string path) => Task.FromResult(false);
}
