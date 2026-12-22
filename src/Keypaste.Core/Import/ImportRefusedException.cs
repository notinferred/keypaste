namespace Keypaste.Core.Import;

/// <summary>Raised when an import is refused before it changes anything: its plan can't be carried out, or no longer matches the vault.</summary>
/// <remarks>Its message says that nothing was imported and why. Distinct from <see cref="VaultException"/> so a caller can tell it from a failed copy or save without reading the message.</remarks>
public sealed class ImportRefusedException : VaultException
{
    /// <summary>Creates an exception with no message.</summary>
    public ImportRefusedException()
    {
    }

    /// <summary>Creates an exception with the given message.</summary>
    /// <param name="message">That nothing was imported, and why.</param>
    public ImportRefusedException(string message)
        : base(message)
    {
    }

    /// <summary>Creates an exception with the given message and cause.</summary>
    /// <param name="message">That nothing was imported, and why.</param>
    /// <param name="innerException">The underlying failure.</param>
    public ImportRefusedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
