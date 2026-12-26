namespace Keypaste.Desktop.Session;

/// <summary>
/// Where the person says a vault should be opened from, or made.
/// </summary>
/// <remarks>
/// <para>
/// A seam rather than a direct <c>TopLevel.StorageProvider</c> call, for one reason: a cancelled
/// picker has to be a behaviour the view model answers for. With the picker in the view, cancelling
/// meant the view model was never called at all, and "a cancelled picker writes nothing" could only
/// be asserted by not calling anything — which would pass against code that wrote the vault before
/// ever opening the dialog.
/// </para>
/// <para>
/// It hands back a plain path, so no view model names an Avalonia type and the create flow can be
/// driven where there is no display at all.
/// </para>
/// </remarks>
internal interface IVaultFilePicker
{
    /// <summary>Asks which existing vault to open. Null when the person cancelled.</summary>
    Task<string?> PickExistingAsync();

    /// <summary>Asks where a new vault should go. Null when the person cancelled.</summary>
    Task<string?> PickNewAsync();

    /// <summary>Asks where an encrypted copy of the open vault should go. Null when the person cancelled.</summary>
    /// <param name="suggestedName">
    /// The file name the dialog starts with. A convenience and nothing more: what may not be written
    /// where is <see cref="Keypaste.Core.Vault.ExportTo"/>'s to refuse, whatever the file is called.
    /// </param>
    Task<string?> PickExportDestinationAsync(string suggestedName);

    /// <summary>Asks which existing keyfile to use. Null when the person cancelled.</summary>
    /// <remarks>
    /// Read, never written. What the file turns out to be is <see cref="Keypaste.Core.VaultKeyfile.Inspect"/>'s to say.
    /// </remarks>
    Task<string?> PickKeyfileAsync();

    /// <summary>Asks where a keyfile keypaste makes should go. Null when the person cancelled.</summary>
    /// <param name="suggestedName">The file name the dialog starts with.</param>
    /// <remarks>
    /// The dialog does not offer to replace a file: <see cref="Keypaste.Core.VaultKeyfile.Create"/> writes only where
    /// nothing is.
    /// </remarks>
    Task<string?> PickNewKeyfileAsync(string suggestedName) => Task.FromResult<string?>(null);

    /// <summary>Asks which file to import into the open vault: a KeePass database or another app's export. Null when the person cancelled.</summary>
    /// <remarks>Read, never written or deleted.</remarks>
    Task<string?> PickImportAsync() => Task.FromResult<string?>(null);

    /// <summary>Asks which <c>.env</c> file to import. Null when the person cancelled.</summary>
    /// <remarks>Read, never written or deleted: the app leaves the file where it was.</remarks>
    Task<string?> PickDotEnvAsync();

    /// <summary>Asks which directory a project runs in. Null when the person cancelled.</summary>
    Task<string?> PickFolderAsync();

    /// <summary>Asks which <c>.env</c> to import, the dialog opening in <paramref name="startIn"/> when there is one. Null when the person cancelled.</summary>
    Task<string?> PickDotEnvAsync(string? startIn) => PickDotEnvAsync();

    /// <summary>Asks which folder holds the <c>.env</c> to import, the dialog opening in <paramref name="startIn"/> when there is one. Null when the person cancelled.</summary>
    /// <remarks>A folder can always be chosen, where a dialog that hides dot-files cannot show <c>.env</c> itself.</remarks>
    Task<string?> PickDotEnvFolderAsync(string? startIn) => PickFolderAsync();

    /// <summary>Asks where a <c>.env.keypaste</c> of references should go. Null when the person cancelled.</summary>
    /// <param name="suggestedName">The file name the dialog starts with.</param>
    /// <param name="directory">Where the dialog opens, when the project has a mapped directory.</param>
    /// <remarks>The dialog asks before replacing a file; what it writes holds references and never a value.</remarks>
    Task<string?> PickReferenceFileAsync(string suggestedName, string? directory) => Task.FromResult<string?>(null);

    /// <summary>Asks which file to attach to an item. Null when the person cancelled.</summary>
    /// <remarks>Read, never written, opened in another program or run.</remarks>
    Task<string?> PickAttachmentAsync() => Task.FromResult<string?>(null);

    /// <summary>Asks which file to take a private key or a certificate from. Null when the person cancelled.</summary>
    /// <param name="title">What the dialog says it is for.</param>
    /// <remarks>Read, never written or deleted, and the vault keeps neither its path nor its name.</remarks>
    Task<string?> PickKeyFileAsync(string title) => Task.FromResult<string?>(null);

    /// <summary>Asks where a saved copy of an attachment should go. Null when the person cancelled.</summary>
    /// <param name="suggestedName">The file name the dialog starts with, already safe to be one.</param>
    /// <remarks>
    /// The dialog does not offer to replace a file: <c>Vault.SaveAttachment</c> writes only where
    /// nothing is.
    /// </remarks>
    Task<string?> PickAttachmentDestinationAsync(string suggestedName) => Task.FromResult<string?>(null);
}
