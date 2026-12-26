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

    /// <summary>It was changed by hand into something keypaste can't read.</summary>
    Unreadable = 6,

    /// <summary>Its environment is gone from the vault.</summary>
    EnvironmentGone = 7,

    /// <summary>Git already saves it, whatever .gitignore says.</summary>
    GitSavesIt = 8,

    /// <summary>Git couldn't say whether it would save it.</summary>
    GitCantSay = 9,

    /// <summary>The vault has a change that isn't saved yet, which the file follows by itself.</summary>
    Waiting = 10,

    /// <summary>This computer doesn't remember the person choosing it, as with a restored or copied vault.</summary>
    NotConfirmed = 11,

    /// <summary>It can't be given some of the keys, and the person hasn't said what becomes of them.</summary>
    LeavesOut = 12,

    /// <summary>The vault doesn't have it on, as one restored from an earlier copy may not.</summary>
    NotKept = 13,
}
