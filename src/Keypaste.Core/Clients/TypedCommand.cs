using System.Buffers;
using System.Diagnostics.CodeAnalysis;

namespace Keypaste.Core.Clients;

/// <summary>Writes a command as one line a person can paste into a terminal, where it starts exactly the words it was made of.</summary>
/// <remarks>
/// On Windows the line has to mean the same in PowerShell and in the Command Prompt, since nobody knows which one it is pasted into.
/// A word the two read differently can't be written at all, so the caller has to offer another way.
/// </remarks>
public static class TypedCommand
{
    // zsh reads a word that starts with = as a program's path, so = is never left bare.
    private static readonly SearchValues<char> _plain = SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_./:+");

    private static readonly SearchValues<char> _plainOnWindows = SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_./:+\\~");

    // PowerShell also ends a quoted word at a typographic quotation mark; the Command Prompt fills in %names% inside quotation marks.
    private static readonly SearchValues<char> _differsOnWindows = SearchValues.Create("\"$`%\u201C\u201D\u201E");

    /// <summary>Writes the line for a system's terminals.</summary>
    /// <param name="words">The program and its arguments.</param>
    /// <param name="platform">Whose terminals.</param>
    /// <param name="line">The line, when there is one.</param>
    /// <returns>Whether every word can be written so that it arrives unchanged.</returns>
    public static bool TryWrite(IReadOnlyList<string> words, McpClientPlatform platform, [NotNullWhen(true)] out string? line)
    {
        ArgumentNullException.ThrowIfNull(words);

        var written = words.Select(word => platform == McpClientPlatform.Windows ? OnWindows(word) : Elsewhere(word)).ToList();
        line = written.Contains(null) ? null : string.Join(' ', written);
        return line is not null;
    }

    private static string? Elsewhere(string word) =>
        word.Any(char.IsControl) ? null
        : word.Length > 0 && !word.AsSpan().ContainsAnyExcept(_plain) ? word
        : $"'{word.Replace("'", "'\\''", StringComparison.Ordinal)}'";

    private static string? OnWindows(string word)
    {
        if (word.Any(char.IsControl) || word.AsSpan().ContainsAny(_differsOnWindows))
        {
            return null;
        }

        // PowerShell drops a bare -- before it starts a script, which is what npm installs a tool's command as.
        if (word.Length > 0 && word[0] != '~' && word != "--" && !word.AsSpan().ContainsAnyExcept(_plainOnWindows))
        {
            return word;
        }

        return word.EndsWith('\\', StringComparison.Ordinal) ? null : $"\"{word}\"";
    }
}
