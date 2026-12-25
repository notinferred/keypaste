namespace Keypaste.Desktop.ViewModels.Security;

/// <summary>What one read of the audit log found.</summary>
internal enum AuditReadKind
{
    /// <summary>Nothing is at the path.</summary>
    Missing,

    /// <summary>The file could not be read at all; <see cref="AuditHistory.Error"/> says why.</summary>
    Unreadable,

    /// <summary>The file was read but its chain could not be checked, so nothing from it is shown.</summary>
    Unchecked,

    /// <summary>Read and checked, and the chain holds.</summary>
    Intact,

    /// <summary>Read and checked, and the chain is broken; the rows are still shown.</summary>
    Broken,
}
