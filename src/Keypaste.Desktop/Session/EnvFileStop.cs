namespace Keypaste.Desktop.Session;

/// <summary>What stops a folder's .env from being kept up to date.</summary>
internal enum EnvFileStop
{
    /// <summary>Nothing: it holds its environment as the vault has it.</summary>
    None = 0,

    /// <summary>Someone changed it by hand, which is settled before it is written again.</summary>
    ChangedByHand = 1,

    /// <summary>Git would save it.</summary>
    NotIgnored = 2,

    /// <summary>Its folder isn't there.</summary>
    FolderGone = 3,

    /// <summary>The file was deleted.</summary>
    FileDeleted = 4,

    /// <summary>The system doesn't let it be written.</summary>
    CannotWrite = 5,
}
