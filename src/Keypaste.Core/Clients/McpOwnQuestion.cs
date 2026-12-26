namespace Keypaste.Core.Clients;

/// <summary>How an AI tool records that one tool of one server may be used without the AI tool's own question.</summary>
public enum McpOwnQuestionFormat
{
    /// <summary>Rules in <c>permissions.allow</c> of a JSON file, as Claude Code and Devin keep them.</summary>
    AllowedTools,

    /// <summary>A policy file of keypaste's own, as Gemini CLI reads them.</summary>
    PolicyFile,

    /// <summary>A table for each tool in Codex's <c>config.toml</c>.</summary>
    ToolTables,
}

/// <summary>Where an AI tool can be told not to ask its own question before <c>find</c> and <c>ask</c>.</summary>
/// <remarks>
/// Only those two: finding and asking are answered by keypaste's own rules, while running, saving and changing keep both
/// questions. A tool that can't be limited to them has none of this.
/// </remarks>
/// <param name="Format">How it is written.</param>
/// <param name="Path">The file.</param>
/// <param name="IsStopped">Whether the file already stops both questions.</param>
public sealed record McpOwnQuestion(McpOwnQuestionFormat Format, string Path, bool IsStopped)
{
    /// <summary>The two tools whose question may be stopped.</summary>
    public static readonly IReadOnlyList<string> Tools = ["find", "ask"];

    /// <summary>The offer as the person reads it, naming the AI tools it is for.</summary>
    /// <param name="names">The tools' names, at least one.</param>
    public static string Offer(IReadOnlyList<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);

        var one = names.Count == 1;
        var tools = one ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1];

        return $"{tools} may also ask you before {(one ? "it uses" : "they use")} keypaste. Stop that for finding and asking? "
            + "keypaste still asks you itself. But where you let an agent read values without asking, no question is left at all. "
            + $"Running commands, saving and changing keep {(one ? tools + "'s" : "their")} own question.";
    }

    internal const string Owner = "permissions";

    internal const string List = "allow";

    /// <summary>Gets the rules naming the two tools in <see cref="McpOwnQuestionFormat.AllowedTools"/>.</summary>
    internal static IReadOnlyList<string> Rules { get; } = [.. Tools.Select(tool => $"mcp__{McpClientCatalog.ServerName}__{tool}")];

    internal static string Policy { get; } =
        $"""
        # keypaste wrote this when you chose to stop Gemini CLI's own question for finding and asking.
        [[rule]]
        mcpName = "{McpClientCatalog.ServerName}"
        toolName = [{string.Join(", ", Tools.Select(tool => $"\"{tool}\""))}]
        decision = "allow"
        priority = 100

        """.ReplaceLineEndings("\n");

    /// <summary>Looks at the file a client keeps this in.</summary>
    /// <returns>Where it goes and whether it is there, or null when the client can't be limited to the two tools or its file can't be told.</returns>
    public static McpOwnQuestion? Read(McpClient client, McpClientMachine machine)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(machine);

        if (client.OwnQuestion is not { } format || client.Configuration is not { } location || client.OwnQuestionFile is not { } file || file(machine) is not { } path)
        {
            return null;
        }

        // A variable that moves the tool's folder to somewhere keypaste doesn't follow moves this file too.
        return location.MovedOn(machine) is null ? new McpOwnQuestion(format, path, Holds(format, path)) : null;
    }

    /// <summary>Gets the lines <see cref="Edit"/> adds to stop both questions.</summary>
    public string Lines => Format switch
    {
        McpOwnQuestionFormat.AllowedTools => $"\"{Owner}\": {{\n  \"{List}\": [{string.Join(", ", Rules.Select(rule => $"\"{rule}\""))}]\n}}",
        McpOwnQuestionFormat.PolicyFile => Policy.TrimEnd(),
        _ => string.Join("\n\n", Tools.Select(tool => $"{CodexToolTables.Header(tool)}\n{CodexToolTables.Approved}")),
    };

    /// <summary>Gets what <see cref="Edit"/> takes out so both questions are asked again.</summary>
    public string Removed => Format == McpOwnQuestionFormat.AllowedTools ? string.Join('\n', Rules.Select(rule => $"\"{rule}\"")) : Lines;

    /// <summary>The edit that stops both questions, or that lets the AI tool ask them again.</summary>
    public McpOwnQuestionEdit Edit(bool stops) => new(Format, Path, stops);

    internal static bool Holds(McpOwnQuestionFormat format, string path)
    {
        try
        {
            return McpConfigFile.ReadWhole(path) is { } text && format switch
            {
                McpOwnQuestionFormat.AllowedTools => McpConfigFile.ListHolds(text, Owner, List, Rules),
                McpOwnQuestionFormat.PolicyFile => text.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(Policy)),
                _ => CodexToolTables.Hold(text),
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

/// <summary>Stops an AI tool's own question before <c>find</c> and <c>ask</c>, or lets it ask again.</summary>
/// <param name="Format">How it is written.</param>
/// <param name="Path">The file.</param>
/// <param name="Stops">Whether the questions are stopped or let back.</param>
public sealed record McpOwnQuestionEdit(McpOwnQuestionFormat Format, string Path, bool Stops) : McpSetupStep
{
    /// <inheritdoc/>
    public override string Display => (Format, Stops) switch
    {
        (McpOwnQuestionFormat.PolicyFile, true) => $"create {Path}: allow {McpClientCatalog.ServerName}'s find and ask",
        (McpOwnQuestionFormat.PolicyFile, false) => $"delete {Path}, which keypaste wrote",
        (McpOwnQuestionFormat.AllowedTools, _) =>
            $"edit {Path}: {(Stops ? "add" : "remove")} {string.Join(" and ", McpOwnQuestion.Rules)} {(Stops ? "to" : "from")} {McpOwnQuestion.Owner}.{McpOwnQuestion.List}",
        _ => $"edit {Path}: {(Stops ? "add" : "remove")} {string.Join(" and ", McpOwnQuestion.Tools.Select(CodexToolTables.Header))} with {CodexToolTables.Approved}",
    };

    /// <summary>Makes the edit and leaves everything else in the file as it is.</summary>
    internal McpConfigOutcome Apply()
    {
        var path = System.IO.Path.GetFullPath(Path);

        return Format == McpOwnQuestionFormat.PolicyFile && !Stops
            ? Delete(path)
            : McpConfigFile.Rewrite(path, Edited, written => McpOwnQuestion.Holds(Format, written) == Stops);

        (byte[]? Bytes, string Problem) Edited(byte[] original)
        {
            if (Format == McpOwnQuestionFormat.PolicyFile)
            {
                var policy = Encoding.UTF8.GetBytes(McpOwnQuestion.Policy);
                return original.Length == 0 || original.AsSpan().SequenceEqual(policy) ? (policy, string.Empty) : (null, $"{path} holds something else");
            }

            return (Format == McpOwnQuestionFormat.AllowedTools
                ? McpConfigFile.TryEditList(original, McpOwnQuestion.Owner, McpOwnQuestion.List, McpOwnQuestion.Rules, Stops, out var edited, out var error)
                : CodexToolTables.TryEdit(original, Stops, out edited, out error))
                ? (edited, string.Empty)
                : (null, $"{path} {error}");
        }
    }

    private McpConfigOutcome Delete(string path)
    {
        if (!McpOwnQuestion.Holds(Format, path))
        {
            return new McpConfigOutcome(McpConfigOutcomeKind.Unchanged, Backup: null, Problem: null);
        }

        try
        {
            File.Delete(path);
            return new McpConfigOutcome(McpConfigOutcomeKind.Written, Backup: null, Problem: null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new McpConfigOutcome(McpConfigOutcomeKind.Refused, Backup: null, $"could not delete {path}: {ex.Message}");
        }
    }
}

/// <summary>Codex's tables that let one tool of keypaste's server be used without Codex's own question.</summary>
/// <remarks>Read by line, as <see cref="CodexConfigScan"/> reads the file: only tables written as here are keypaste's to take out.</remarks>
internal static class CodexToolTables
{
    internal const string Approved = "approval_mode = \"approve\"";

    private static readonly UTF8Encoding _strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    internal static string Header(string tool) => $"[mcp_servers.{McpClientCatalog.ServerName}.tools.{tool}]";

    internal static bool Hold(ReadOnlySpan<byte> text) =>
        TryLines(text, out var lines, out _) && McpOwnQuestion.Tools.All(tool => Find(lines, tool) >= 0);

    /// <summary>The file without keypaste's own tables, or as it is when it can't be read by line.</summary>
    internal static byte[] Without(byte[] text) => TryEdit(text, stops: false, out var edited, out _) ? edited : text;

    internal static bool TryEdit(byte[] original, bool stops, out byte[] edited, out string error)
    {
        edited = [];

        if (!TryLines(original, out var lines, out error))
        {
            return false;
        }

        var ending = lines.Exists(line => line is [.., '\r']) ? "\r" : string.Empty;

        foreach (var tool in McpOwnQuestion.Tools)
        {
            var at = Find(lines, tool);

            if (!stops)
            {
                if (at >= 0)
                {
                    // The blank line keypaste put before the table goes with it.
                    var first = at > 0 && lines[at - 1].Trim().Length == 0 ? at - 1 : at;
                    lines.RemoveRange(first, at + 2 - first);

                    // A last line has no line ending, so what now ends the file loses the one it got when the table went after it.
                    if (first > 0 && first == lines.Count)
                    {
                        lines[^1] = lines[^1].TrimEnd('\r');
                    }
                }

                continue;
            }

            if (at >= 0)
            {
                continue;
            }

            if (lines.Exists(line => Bare(line).StartsWith(Header(tool), StringComparison.Ordinal)) || HasToolsInItsTable(lines))
            {
                error = $"already sets how Codex asks about keypaste's {tool}";
                return false;
            }

            // A file that ends without a line ending goes on doing so, and comes back as it was.
            if (lines[^1].Trim().Length > 0)
            {
                lines[^1] += ending;
                lines.AddRange([ending, Header(tool) + ending, Approved]);
            }
            else
            {
                lines.InsertRange(lines.Count - 1, [ending, Header(tool) + ending, Approved + ending]);
            }
        }

        edited = Encoding.UTF8.GetBytes(string.Join('\n', lines));
        return true;
    }

    private static bool TryLines(ReadOnlySpan<byte> text, out List<string> lines, out string error)
    {
        lines = [];
        error = string.Empty;

        try
        {
            var whole = _strict.GetString(text);

            if (whole.Contains("\"\"\"", StringComparison.Ordinal) || whole.Contains("'''", StringComparison.Ordinal))
            {
                error = "holds a multi-line string, inside which keypaste cannot tell a table from text";
                return false;
            }

            lines = [.. whole.Split('\n')];
            return true;
        }
        catch (DecoderFallbackException)
        {
            error = "is not valid UTF-8";
            return false;
        }
    }

    // A table holding the approval and nothing else.
    private static int Find(List<string> lines, string tool)
    {
        for (var i = 0; i + 1 < lines.Count; i++)
        {
            if (lines[i].Trim() == Header(tool) && lines[i + 1].Trim() == Approved
                && lines.Skip(i + 2).Select(line => line.Trim()).FirstOrDefault(line => line.Length > 0) is null or ['[', ..])
            {
                return i;
            }
        }

        return -1;
    }

    // Tools set inside keypaste's own table, which a table of their own would then define twice.
    private static bool HasToolsInItsTable(List<string> lines)
    {
        var inside = false;

        foreach (var line in lines.Select(Bare))
        {
            inside = line is ['[', ..] ? line.StartsWith($"[mcp_servers.{McpClientCatalog.ServerName}]", StringComparison.Ordinal) : inside;

            if (inside && (line.StartsWith("tools=", StringComparison.Ordinal) || line.StartsWith("tools.", StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return false;
    }

    private static string Bare(string line) => string.Concat(line.Where(c => c is not (' ' or '\t' or '"' or '\'' or '\r')));
}
