namespace Keypaste.Messages.Requests;

/// <summary>
/// The bounds a run's command and directory keep, so a prompt shows both whole (THREATS.md T-30).
/// </summary>
public static class EnvRequestRules
{
    /// <summary>The longest command shown, and so the longest accepted.</summary>
    public const int MaximumCommandLength = 4096;

    /// <summary>The longest directory shown, and so the longest accepted.</summary>
    public const int MaximumDirectoryLength = 1024;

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
