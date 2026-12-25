namespace Keypaste.Desktop.ViewModels.Sheets;

/// <summary>The kinds of file the import sheet offers, in its order.</summary>
internal enum ImportKind
{
    /// <summary>A KeePass database.</summary>
    KeePass,

    /// <summary>Another app's export.</summary>
    Export,

    /// <summary>A plaintext <c>.env</c>, which goes into a project, or a CSV.</summary>
    DotEnv,
}
