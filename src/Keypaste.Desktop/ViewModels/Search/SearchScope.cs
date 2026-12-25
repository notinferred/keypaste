namespace Keypaste.Desktop.ViewModels.Search;

/// <summary>Where the search bar looks, from its scope pill.</summary>
internal enum SearchScope
{
    /// <summary>The folder or smart group Items shows, offered only while one is in view.</summary>
    ThisFolder = 0,

    /// <summary>Every item of the vault in view.</summary>
    ThisVault = 1,

    /// <summary>Every unlocked vault, offered only while more than one is unlocked.</summary>
    AllVaults = 2,
}
