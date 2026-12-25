using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.Tests;

/// <summary>
/// A picker that answers whatever the test decided, and counts being asked.
/// </summary>
/// <remarks>
/// <b>The count is the point.</b> Every "nothing was written" assertion about a cancelled picker is
/// vacuous if the picker was never reached — it would pass against code that wrote the vault before
/// opening any dialog. A test asserts <see cref="NewCalls"/> first, and only then that the
/// directory is untouched.
/// </remarks>
internal sealed class FakeVaultFilePicker : IVaultFilePicker
{
    /// <summary>What <see cref="PickNewAsync"/> answers. Null is a cancelled picker.</summary>
    internal string? NewPath { get; set; }

    /// <summary>What <see cref="PickExistingAsync"/> answers. Null is a cancelled picker.</summary>
    internal string? ExistingPath { get; set; }

    /// <summary>What <see cref="PickExportDestinationAsync"/> answers. Null is a cancelled picker.</summary>
    internal string? ExportPath { get; set; }

    /// <summary>How many times the export picker was opened.</summary>
    internal int ExportCalls { get; private set; }

    /// <summary>The name the export picker was last asked to start with.</summary>
    internal string? SuggestedExportName { get; private set; }

    /// <summary>How many times the save picker was opened.</summary>
    internal int NewCalls { get; private set; }

    /// <summary>How many times the open picker was opened.</summary>
    internal int ExistingCalls { get; private set; }

    public Task<string?> PickExistingAsync()
    {
        ExistingCalls++;
        return Task.FromResult(ExistingPath);
    }

    /// <summary>The import picker answers as the open picker does and counts in <see cref="ExistingCalls"/>, so a test names the file once.</summary>
    public Task<string?> PickImportAsync() => PickExistingAsync();

    public Task<string?> PickNewAsync()
    {
        NewCalls++;
        return Task.FromResult(NewPath);
    }

    /// <summary>What happens while the export picker is open, such as a lock.</summary>
    internal Action? WhileExportOpen { get; set; }

    public Task<string?> PickExportDestinationAsync(string suggestedName)
    {
        ExportCalls++;
        SuggestedExportName = suggestedName;
        WhileExportOpen?.Invoke();
        return Task.FromResult(ExportPath);
    }

    /// <summary>What <see cref="PickKeyfileAsync"/> answers. Null is a cancelled picker.</summary>
    internal string? KeyfilePath { get; set; }

    /// <summary>How many times the keyfile picker was opened.</summary>
    internal int KeyfileCalls { get; private set; }

    public Task<string?> PickKeyfileAsync()
    {
        KeyfileCalls++;
        return Task.FromResult(KeyfilePath);
    }

    /// <summary>What <see cref="PickNewKeyfileAsync"/> answers. Null is a cancelled picker.</summary>
    internal string? NewKeyfilePath { get; set; }

    /// <summary>How many times the new-keyfile picker was opened.</summary>
    internal int NewKeyfileCalls { get; private set; }

    /// <summary>The name the new-keyfile picker was last asked to start with.</summary>
    internal string? SuggestedKeyfileName { get; private set; }

    public Task<string?> PickNewKeyfileAsync(string suggestedName)
    {
        NewKeyfileCalls++;
        SuggestedKeyfileName = suggestedName;
        return Task.FromResult(NewKeyfilePath);
    }

    internal string? DotEnvPath { get; set; }

    internal string? FolderPath { get; set; }

    public Task<string?> PickDotEnvAsync() => Task.FromResult(DotEnvPath);

    /// <summary>The folder the last <c>.env</c> or folder picker was asked to open in.</summary>
    internal string? StartedIn { get; private set; }

    /// <summary>What <see cref="PickDotEnvFolderAsync"/> answers. Null is a cancelled picker.</summary>
    internal string? DotEnvFolder { get; set; }

    public Task<string?> PickDotEnvAsync(string? startIn)
    {
        StartedIn = startIn;
        return Task.FromResult(DotEnvPath);
    }

    public Task<string?> PickDotEnvFolderAsync(string? startIn)
    {
        StartedIn = startIn;
        return Task.FromResult(DotEnvFolder);
    }

    public Task<string?> PickFolderAsync() => Task.FromResult(FolderPath);

    /// <summary>What <see cref="PickReferenceFileAsync"/> answers. Null is a cancelled picker.</summary>
    internal string? ReferencePath { get; set; }

    public Task<string?> PickReferenceFileAsync(string suggestedName, string? directory) => Task.FromResult(ReferencePath);

    /// <summary>What <see cref="PickKeyFileAsync"/> answers. Null is a cancelled picker.</summary>
    internal string? KeyFilePath { get; set; }

    /// <summary>What happens while the key picker is open, such as the vault's file being marked read-only.</summary>
    internal Action? WhileKeyFilePickerOpen { get; set; }

    public Task<string?> PickKeyFileAsync(string title)
    {
        WhileKeyFilePickerOpen?.Invoke();
        return Task.FromResult(KeyFilePath);
    }

    /// <summary>What <see cref="PickAttachmentAsync"/> answers. Null is a cancelled picker.</summary>
    internal string? AttachmentPath { get; set; }

    /// <summary>How many times the attach picker was opened.</summary>
    internal int AttachmentCalls { get; private set; }

    /// <summary>What happens while either attachment picker is open, such as a lock.</summary>
    internal Action? WhileAttachmentPickerOpen { get; set; }

    public Task<string?> PickAttachmentAsync()
    {
        AttachmentCalls++;
        WhileAttachmentPickerOpen?.Invoke();
        return Task.FromResult(AttachmentPath);
    }

    /// <summary>What <see cref="PickAttachmentDestinationAsync"/> answers. Null is a cancelled picker.</summary>
    internal string? AttachmentDestination { get; set; }

    /// <summary>How many times the save-attachment picker was opened.</summary>
    internal int AttachmentDestinationCalls { get; private set; }

    /// <summary>The name the save-attachment picker was last asked to start with.</summary>
    internal string? SuggestedAttachmentName { get; private set; }

    public Task<string?> PickAttachmentDestinationAsync(string suggestedName)
    {
        AttachmentDestinationCalls++;
        SuggestedAttachmentName = suggestedName;
        WhileAttachmentPickerOpen?.Invoke();
        return Task.FromResult(AttachmentDestination);
    }
}
