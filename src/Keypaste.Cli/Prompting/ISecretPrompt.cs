using Keypaste.Core;

namespace Keypaste.Cli.Prompting;

/// <summary>
/// Reads values from the user. Prompts are written to stderr so stdout stays data-only.
/// </summary>
/// <remarks>
/// A seam rather than direct <see cref="Console"/> use because <c>Console.SetIn</c> provably does
/// not intercept <c>Console.ReadKey</c>, so there is no way to drive the real prompt from a test.
/// Every password-handling path in the CLI would otherwise be untestable, which CONTRIBUTING.md
/// does not allow on the secret path.
/// </remarks>
internal interface ISecretPrompt
{
    /// <summary>
    /// Whether input is coming from a terminal. When false, prompts are not written and each
    /// read consumes exactly one line of stdin, in a fixed order per verb.
    /// </summary>
    bool IsInteractive { get; }

    /// <summary>Reads a secret without echoing it. Returns null at end of input.</summary>
    /// <param name="prompt">Shown to the user when interactive.</param>
    SecretBuffer? ReadSecret(string prompt);

    /// <summary>Reads a secret as <see cref="ReadSecret"/> does, until the question is withdrawn.</summary>
    /// <param name="prompt">Shown to the user when interactive.</param>
    /// <param name="cancellationToken">Stops waiting for a key; a redirected read is not stopped.</param>
    /// <exception cref="OperationCanceledException">The question was withdrawn while waiting for a key.</exception>
    SecretBuffer? ReadSecretUntilWithdrawn(string prompt, CancellationToken cancellationToken);

    /// <summary>
    /// Whether redirected input holds anything past what was read, waiting until it does or ends. It takes the byte that says so,
    /// so nothing is read after it.
    /// </summary>
    bool HoldsMore();

    /// <summary>Reads an ordinary, echoed line. Returns null at end of input.</summary>
    /// <param name="prompt">Shown to the user when interactive.</param>
    string? ReadLine(string prompt);
}
