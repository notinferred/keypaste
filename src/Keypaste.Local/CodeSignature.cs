namespace Keypaste.Local;

/// <summary>What the operating system says of a program's code signature.</summary>
public enum SignatureState
{
    /// <summary>It could not be checked.</summary>
    Unknown = 0,

    /// <summary>The program carries none.</summary>
    NotSigned = 1,

    /// <summary>The program is signed ad hoc, which names nobody.</summary>
    AdHoc = 2,

    /// <summary>The program does not match its signature.</summary>
    Invalid = 3,

    /// <summary>The program matches its signature.</summary>
    Valid = 4,
}

/// <summary>A program's code signature.</summary>
/// <param name="State">What it checks out as.</param>
/// <param name="Signer">Its signer, a Windows certificate's subject or a macOS team ID, or null when none is known.</param>
public readonly record struct CodeSignature(SignatureState State, string? Signer);
