namespace Keypaste.Core.AuditRecords;

/// <summary>What a log line says was done to a project folder's <c>.env</c>.</summary>
public enum EnvFileAct
{
    /// <summary>The person turned it on.</summary>
    On = 0,

    /// <summary>Its contents were written.</summary>
    Write = 1,

    /// <summary>The changes made to it by hand went into the vault.</summary>
    Take = 2,

    /// <summary>The file was removed.</summary>
    Remove = 3,

    /// <summary>The person turned it off, whether or not the file stays.</summary>
    Off = 4,
}
