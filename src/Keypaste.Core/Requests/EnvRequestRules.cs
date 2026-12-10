using System.Diagnostics.CodeAnalysis;

namespace Keypaste.Core.Requests;

/// <summary>
/// What a request to release a project's env set to a command may name: the command and directory a prompt shows whole, so a
/// request that will not fit is refused before anybody is asked (THREATS.md T-30).
/// </summary>
public static class EnvRequestRules
{
    /// <summary>The longest command shown, and so the longest accepted.</summary>
    public const int MaximumCommandLength = 4096;

    /// <summary>The longest directory shown, and so the longest accepted.</summary>
    public const int MaximumDirectoryLength = 1024;

    /// <summary>How many characters a launch pass has: 32 random bytes in unpadded base64url.</summary>
    public const int PassLength = 43;

    /// <summary>Whether text has a launch pass's shape, which a request may carry for the run an app's Run confirmed.</summary>
    /// <param name="pass">The text.</param>
    /// <returns><see langword="true"/> for exactly <see cref="PassLength"/> base64url characters.</returns>
    public static bool IsWellFormedPass([NotNullWhen(true)] string? pass) =>
        pass is { Length: PassLength } && pass.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    /// <summary>Why a request cannot be asked about, or null when it can.</summary>
    /// <param name="project">The project named.</param>
    /// <param name="command">The command, one argument per item.</param>
    /// <param name="directory">The directory.</param>
    /// <param name="boundCommandLine">Whether the command must fit the prompt as one line; false only for a request held to a claim whose command was bounded when its pass was issued.</param>
    /// <returns>keypaste's own words, or null.</returns>
    public static string? Problem(string project, IReadOnlyList<string> command, string directory, bool boundCommandLine = true)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(directory);

        if (!EnvConvention.IsValidProject(project, out var invalid))
        {
            return invalid;
        }

        if (command.Count == 0 || command[0].Length == 0)
        {
            return "the request names no command";
        }

        if (boundCommandLine && CommandLine(command).Length > MaximumCommandLength)
        {
            return $"the command is longer than the {MaximumCommandLength} characters a prompt shows whole";
        }

        return directory.Length is 0 or > MaximumDirectoryLength
            ? $"the directory must be given, in at most {MaximumDirectoryLength} characters"
            : null;
    }

    /// <summary>The command as one line, quoting an argument that is empty or holds a space or a quote.</summary>
    /// <param name="command">The command, one argument per item.</param>
    /// <returns>The line a prompt shows.</returns>
    public static string CommandLine(IReadOnlyList<string> command)
    {
        ArgumentNullException.ThrowIfNull(command);

        var line = new StringBuilder();

        foreach (var argument in command)
        {
            if (line.Length > 0)
            {
                line.Append(' ');
            }

            if (argument.Length > 0 && !argument.Any(c => char.IsWhiteSpace(c) || c == '"'))
            {
                line.Append(argument);
            }
            else
            {
                line.Append('"').Append(argument.Replace("\"", "\\\"", StringComparison.Ordinal)).Append('"');
            }
        }

        return line.ToString();
    }
}
