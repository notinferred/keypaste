using System.Text.RegularExpressions;

namespace Keypaste.Core.Projects;

/// <summary>
/// The text of a <c>.env</c> keypaste keeps up to date, taken apart into its lines so that a change touches only the lines it is about:
/// every other line, with its comment, spacing, <c>export</c> and line ending, is written back exactly as it was read.
/// </summary>
internal sealed partial class KeptEnvText
{
    /// <summary>The first line of a <c>.env</c> keypaste makes where there was none.</summary>
    internal const string Header = "# Written by keypaste. Don't commit it.\n";

    /// <summary>The fewest characters a value has for a comment holding it to be recognised, since a shorter one stands in a comment by chance.</summary>
    internal const int ShortestInComment = 6;

    private static readonly UTF8Encoding _utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly IReadOnlyList<Block> _blocks;
    private readonly bool _marked;

    private KeptEnvText(IReadOnlyList<Block> blocks, bool marked)
    {
        _blocks = blocks;
        _marked = marked;
        Values = blocks.Where(block => block.Value is not null).ToDictionary(block => block.Name!, block => block.Value!, StringComparer.Ordinal);
    }

    /// <summary>A file holding nothing but <see cref="Header"/>.</summary>
    internal static KeptEnvText Empty { get; } = new([new Block(Header)], marked: false);

    /// <summary>Its variables by name.</summary>
    internal IReadOnlyDictionary<string, string> Values { get; }

    /// <summary>Its variables' names in the file's order.</summary>
    internal IEnumerable<string> Names => _blocks.Where(block => block.Value is not null).Select(block => block.Name!);

    /// <summary>How a variable's value is written, or null when the file doesn't hold it.</summary>
    internal string? WrittenOf(string name) => _blocks.FirstOrDefault(block => block.Value is not null && string.Equals(block.Name, name, StringComparison.Ordinal))?.Written;

    /// <summary>Whether it holds a <c>kp://</c> reference, so it is a file of references and not of values.</summary>
    internal bool HoldsReferences => Values.Values.Any(value => value.StartsWith(KpReferences.Scheme, StringComparison.Ordinal));

    /// <summary>How each value is written, where writing it again exactly takes more than the value: a letter of <see cref="KeptEnvForm.KindOf"/> by name.</summary>
    internal IReadOnlyDictionary<string, char> OwnForms(KeptEnvReader reader) => _blocks
        .Where(block => block.Value is { } value && !(KeptEnvForm.TryWrite(value, reader, out var written, out _) && string.Equals(written, block.Written, StringComparison.Ordinal)))
        .Select(block => (block.Name, Kind: KeptEnvForm.KindOf(block.Value!, block.Written!)))
        .Where(own => own.Kind is not null)
        .ToDictionary(own => own.Name!, own => own.Kind!.Value, StringComparer.Ordinal);

    /// <summary>Takes a file's bytes apart.</summary>
    /// <param name="bytes">The bytes.</param>
    /// <param name="text">Its lines.</param>
    /// <param name="problem">Why it could not be read, naming lines and never a value; otherwise empty.</param>
    /// <returns>Whether every line could be read.</returns>
    internal static bool TryRead(ReadOnlySpan<byte> bytes, out KeptEnvText? text, out string problem)
    {
        text = null;

        if (!DotEnv.TryDecode(bytes, out var decoded, out problem))
        {
            return false;
        }

        if (!DotEnv.TryParse(decoded, out var document))
        {
            problem = string.Join("; ", document.Problems.Select(each => each.Message));
            return false;
        }

        text = new KeptEnvText(Blocks(decoded.TrimStart(DotEnv.ByteOrderMark), document), bytes.StartsWith(Encoding.UTF8.Preamble));
        return true;
    }

    /// <summary>The bytes it is written as: UTF-8, with a byte order mark only where the file had one.</summary>
    internal byte[] ToBytes()
    {
        var bytes = _utf8.GetBytes(string.Concat(_blocks.Select(block => block.Raw)));
        return _marked ? [.. Encoding.UTF8.Preamble, .. bytes] : bytes;
    }

    /// <summary>The file holding these values and no others.</summary>
    /// <param name="values">Every variable the file holds, in the order new ones are added.</param>
    /// <param name="gone">The names that have no value here now and may have one again: each keeps its place, as a comment naming it.</param>
    /// <param name="leaving">The secret values of the stage the file leaves, whose copies in comments go with it; empty otherwise.</param>
    /// <param name="leftOut">Each name with no form, which the file doesn't hold.</param>
    /// <param name="commentsRemoved">How many comments went for holding a value that left.</param>
    /// <returns>The file.</returns>
    internal KeptEnvText With(
        IReadOnlyList<KeptEnvLine> values,
        IReadOnlySet<string> gone,
        IReadOnlyCollection<string> leaving,
        out IReadOnlyList<(string Name, KeptEnvFormProblem Problem)> leftOut,
        out int commentsRemoved)
    {
        var wanted = values.ToDictionary(line => line.Name, StringComparer.Ordinal);
        var lineEnd = _blocks.Any(block => block.Raw.EndsWith("\r\n", StringComparison.Ordinal)) ? "\r\n" : "\n";
        var assigned = _blocks.Where(block => block.Value is not null).ToList();
        var prefix = assigned.Count > 0 && assigned.TrueForAll(block => block.Prefix!.TrimStart().StartsWith("export", StringComparison.Ordinal) && !block.Prefix!.TrimStart().StartsWith(block.Name!, StringComparison.Ordinal))
            ? "export " : string.Empty;
        var secrets = leaving.Where(value => value.Length >= ShortestInComment && values.All(line => !line.Value.Contains(value, StringComparison.Ordinal))).ToList();
        HashSet<string> placed = new(StringComparer.Ordinal);
        List<Block> next = [];
        var removed = 0;

        foreach (var block in _blocks)
        {
            if (block.Name is not { } name)
            {
                if (secrets.Exists(secret => block.Raw.Contains(secret, StringComparison.Ordinal)))
                {
                    removed++;
                    continue;
                }

                next.Add(block);
                continue;
            }

            // A place whose variable is back, by keypaste or by hand, is done.
            if (block.Value is null && (Values.ContainsKey(name) || placed.Contains(name)))
            {
                continue;
            }

            var tail = block.Tail ?? string.Empty;

            if (secrets.Exists(secret => tail.Contains(secret, StringComparison.Ordinal)))
            {
                removed++;
                tail = string.Empty;
            }

            if (wanted.TryGetValue(name, out var line))
            {
                if (block.Value is not null && string.Equals(block.Value, line.Value, StringComparison.Ordinal)
                    && (line.Replaces is null || !string.Equals(block.Written, line.Replaces, StringComparison.Ordinal)) && tail == (block.Tail ?? string.Empty))
                {
                    placed.Add(name);
                    next.Add(block);
                    continue;
                }

                if (line.Written is { } written)
                {
                    placed.Add(name);
                    next.Add(Block.Assign(block.Prefix ?? $"{prefix}{name}=", name, line.Value, written, tail, block.LineEnd(lineEnd)));
                    continue;
                }
            }

            if (wanted.ContainsKey(name) || gone.Contains(name))
            {
                next.Add(Block.Place(name, tail, block.LineEnd(lineEnd)));
            }
        }

        foreach (var line in values.Where(line => line.Written is not null && placed.Add(line.Name)))
        {
            if (next.Count > 0 && !next[^1].Raw.EndsWith('\n', StringComparison.Ordinal))
            {
                next[^1] = next[^1] with { Raw = next[^1].Raw + lineEnd };
            }

            next.Add(Block.Assign($"{prefix}{line.Name}=", line.Name, line.Value, line.Written!, string.Empty, lineEnd));
        }

        leftOut = [.. values.Where(line => !placed.Contains(line.Name)).Select(line => (line.Name, line.Problem))];
        commentsRemoved = removed;
        return new KeptEnvText(next, _marked);
    }

    private static List<Block> Blocks(string original, DotEnvDocument document)
    {
        var text = DotEnv.Normalize(original);
        var lines = Lines(original);
        var starts = Starts(text);
        List<Block> blocks = [];
        var at = 0;

        foreach (var (variable, span) in document.Variables.Zip(document.Spans))
        {
            while (at < span.Line - 1)
            {
                blocks.Add(Comment(lines[at++]));
            }

            var raw = string.Concat(lines.Skip(at).Take(span.LastLine - at));
            var end = span.LastLine < starts.Count ? starts[span.LastLine] - 1 : text.Length;
            blocks.Add(new Block(raw)
            {
                Name = variable.Key,
                Value = variable.Value,
                Prefix = text[starts[span.Line - 1]..span.ValueStart],
                Written = text[span.ValueStart..span.ValueEnd],
                Tail = text[span.ValueEnd..end].TrimEnd('\r'),
            });
            at = span.LastLine;
        }

        while (at < lines.Count)
        {
            blocks.Add(Comment(lines[at++]));
        }

        return blocks;
    }

    private static Block Comment(string line) =>
        PlaceLine().Match(line) is { Success: true } match
            ? new Block(line) { Name = match.Groups["name"].Value, Tail = match.Groups["tail"].Value }
            : new Block(line);

    /// <summary>The lines, each with its own line ending.</summary>
    private static List<string> Lines(string text)
    {
        var starts = Starts(text);
        return [.. starts.Select((start, line) => text[start..(line + 1 < starts.Count ? starts[line + 1] : text.Length)]).Where(line => line.Length > 0)];
    }

    /// <summary>Where each line starts.</summary>
    private static List<int> Starts(string text)
    {
        List<int> starts = [0];

        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                starts.Add(i + 1);
            }
        }

        return starts;
    }

    [GeneratedRegex(@"^# (?<name>[A-Za-z_][A-Za-z0-9_]*) has no value here \(keypaste\)(?<tail> #[^\r\n]*)?\r?\n?$", RegexOptions.CultureInvariant)]
    private static partial Regex PlaceLine();

    /// <summary>One line of the file, or one variable's lines: a comment has no name, and a place kept for a variable has a name and no value.</summary>
    private sealed record Block(string Raw)
    {
        internal string? Name { get; init; }

        internal string? Value { get; init; }

        /// <summary>Up to and with the <c>=</c> and any spaces after it.</summary>
        internal string? Prefix { get; init; }

        internal string? Written { get; init; }

        /// <summary>What follows the value on its last line, such as a comment.</summary>
        internal string? Tail { get; init; }

        internal string LineEnd(string otherwise) =>
            Raw.EndsWith("\r\n", StringComparison.Ordinal) ? "\r\n" : Raw.EndsWith('\n', StringComparison.Ordinal) ? "\n" : otherwise;

        internal static Block Assign(string prefix, string name, string value, string written, string tail, string lineEnd)
        {
            // A comment right against an empty value would become part of the new one.
            var after = tail.StartsWith('#', StringComparison.Ordinal) ? " " + tail : tail;
            return new Block(prefix + written + after + lineEnd) { Name = name, Value = value, Prefix = prefix, Written = written, Tail = after };
        }

        internal static Block Place(string name, string tail, string lineEnd)
        {
            var comment = tail.IndexOf('#', StringComparison.Ordinal) is >= 0 and var at ? " " + tail[at..] : string.Empty;
            return new Block($"# {name} has no value here (keypaste){comment}{lineEnd}") { Name = name, Tail = comment };
        }
    }
}

/// <summary>One variable to write.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Value">Its value.</param>
/// <param name="Written">The value as it is written, or null when no form suits it.</param>
/// <param name="Problem">Why no form does.</param>
internal sealed record KeptEnvLine(string Name, string Value, string? Written, KeptEnvFormProblem Problem)
{
    /// <summary>How keypaste wrote the value for what read the file before, which is written again though the value is the same; otherwise null.</summary>
    internal string? Replaces { get; init; }

    /// <summary>Its name only, so a log line or a debugger never shows its value.</summary>
    public override string ToString() => Name;
}
