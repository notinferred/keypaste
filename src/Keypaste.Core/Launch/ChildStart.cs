namespace Keypaste.Core.Launch;

/// <summary>What is asked of the operating system to start.</summary>
/// <param name="FileName">The command. Resolved by the OS, not by keypaste.</param>
/// <param name="Arguments">Its arguments, passed without any shell interpretation.</param>
/// <param name="Environment">
/// The child's <b>complete</b> environment, not a delta. The merge has already happened and has
/// already been checked.
/// </param>
/// <param name="WorkingDirectory">Where the child starts, or null for the launcher's own directory.</param>
/// <param name="CommandLine">
/// The arguments as one Windows command line, passed verbatim in place of
/// <paramref name="Arguments"/>. Only <c>cmd.exe</c> needs it: it parses its own command line
/// rather than by the C runtime's rules, so no quoting of an argument list reaches it intact.
/// </param>
public readonly record struct ChildStart(
    string FileName,
    IReadOnlyList<string> Arguments,
    IReadOnlyDictionary<string, string> Environment,
    string? WorkingDirectory = null,
    string? CommandLine = null);

/// <summary>How an attempt to run a child ended.</summary>
public enum ChildOutcome
{
    /// <summary>The child ran and exited. Its exit code is its own.</summary>
    Exited = 0,

    /// <summary>There is no such command.</summary>
    NotFound = 1,

    /// <summary>The command exists but could not be executed.</summary>
    NotExecutable = 2,

    /// <summary>It could not be started, for some other reason.</summary>
    Failed = 3,
}
