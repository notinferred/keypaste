namespace Keypaste.Desktop.ViewModels.Vaults;

/// <summary>Where the vault screen is.</summary>
internal enum FirstRunStep
{
    /// <summary>The KeePass files found on this computer, to open one of them, then Create a vault.</summary>
    Choose,

    /// <summary>The unlock screen's own form: creating a vault, or opening a KeePass file.</summary>
    Form,
}
