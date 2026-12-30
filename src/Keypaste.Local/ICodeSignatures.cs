namespace Keypaste.Local;

/// <summary>Checks a program's code signature with the operating system.</summary>
public interface ICodeSignatures
{
    /// <summary>What a program's signature checks out as, and who signed it when that is cheap to say.</summary>
    /// <param name="executable">The program's absolute path.</param>
    /// <param name="running">On macOS, the audit token of the process running it, which is checked instead of the file; null elsewhere.</param>
    /// <returns>The state, and the signer or null.</returns>
    CodeSignature Check(string executable, MacAuditToken? running);
}

/// <summary>This system's code signatures.</summary>
public static class CodeSignatures
{
    /// <summary>What checks them, or null where the system has no code signing.</summary>
    public static ICodeSignatures? System { get; } =
        OperatingSystem.IsWindows() ? new WindowsCodeSignatures()
        : OperatingSystem.IsMacOS() ? new MacCodeSignatures()
        : null;
}
