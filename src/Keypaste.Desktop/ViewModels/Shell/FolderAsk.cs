namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>What a folder dialog asks for.</summary>
internal enum FolderAsk
{
    /// <summary>A new folder's name.</summary>
    New = 0,

    /// <summary>A folder's new name.</summary>
    Rename = 1,

    /// <summary>Whether to delete a folder with what it holds.</summary>
    Delete = 2,
}
