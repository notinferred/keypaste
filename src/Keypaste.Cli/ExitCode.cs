namespace Keypaste.Cli;

/// <summary>
/// The codes the <c>keypaste</c> command exits with: the contract scripts branch on, so each number is fixed once released.
/// </summary>
/// <remarks>A leaf below every other CLI class, so a command or helper that returns one depends on nothing above it.</remarks>
internal static class ExitCode
{
    internal const int Success = 0;
    internal const int UsageError = 1;
    internal const int InternalError = 2;

    /// <summary>The vault or entry named does not exist.</summary>
    internal const int NotFound = 3;

    /// <summary>The master password was wrong, or none was supplied.</summary>
    internal const int AuthFailed = 4;

    /// <summary>
    /// The audit log is not the file keypaste wrote.
    /// </summary>
    /// <remarks>
    /// Its own code because none of the others fits and because a script has to be able to branch on
    /// it: a tampered log is not a usage error, not a missing file, and not an internal failure, and
    /// conflating it with any of them would make "did anything touch my audit trail" unanswerable
    /// from a shell.
    /// </remarks>
    internal const int TamperDetected = 5;

    /// <summary>
    /// <c>setup</c> found AI clients and every one refused, or could not be started or reached.
    /// </summary>
    /// <remarks>Its own code so a script can tell it from finding none, which is <see cref="NotFound"/>.</remarks>
    internal const int ClientsRefused = 6;

    /// <summary><c>doctor</c> found something that needs fixing; a note alone does not count.</summary>
    internal const int NeedsFixing = 7;

    /// <summary>A person said no, in the app's prompt or at a terminal's question, or a rule they set refused it, so nothing was done.</summary>
    /// <remarks>Its own code so a script can tell a refusal from a usage error and from a failure, and need not retry one.</remarks>
    internal const int Refused = 8;

    /// <summary><c>uninstall</c> removed everything else, and names each AI tool the person takes keypaste out of by hand.</summary>
    /// <remarks>Its own code so Scoop and Homebrew's zap go on after it, and stop on anything else that was left.</remarks>
    internal const int ToolsLeft = 9;

    /// <summary>
    /// The command <c>run</c> was given exists but could not be executed. The shell convention,
    /// used because scripts already branch on it.
    /// </summary>
    internal const int CommandNotExecutable = 126;

    /// <summary>Ctrl+C stopped the command. The shell convention, 128 and SIGINT's 2, used because scripts already branch on it.</summary>
    internal const int Interrupted = 130;

    /// <summary>There is no such command. The shell convention, used because scripts already branch on it.</summary>
    internal const int CommandNotFound = 127;
}
