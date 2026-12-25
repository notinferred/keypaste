namespace Keypaste.Core.Projects;

/// <summary>
/// The text of a <c>.env</c> keypaste keeps up to date, taken apart into its lines so that a change touches only the lines it is about:
/// every other line, with its comment, spacing, <c>export</c> and line ending, is written back exactly as it was read.
/// </summary>
internal sealed class KeptEnvText
{
    /// <summary>The first line of a <c>.env</c> keypaste makes where there was none.</summary>
    internal const string Header = "# Written by keypaste. Don't commit it.\n";

    /// <summary>The fewest characters a value has for a comment holding it to be recognised, since a shorter one stands in a comment by chance.</summary>
    internal const int ShortestInComment = 6;

    private static readonly UTF8Encoding _utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly IReadOnlyList<Block> _blocks;
    private readonly bool _marked;
    private readonly KeptEnvReader _reader;

    private KeptEnvText(IReadOnlyList<Block> blocks, bool marked, KeptEnvReader reader)
    {
        _blocks = blocks;
        _marked = marked;
        _reader = reader;
        Values = blocks.Where(block => block.Value is not null).ToDictionary(block => block.Name!, block => block.Value!, StringComparer.Ordinal);
    }

    /// <summary>A file holding nothing but <see cref="Header"/>.</summary>
    internal static KeptEnvText Empty { get; } = new([new Block(Header)], marked: false, KeptEnvReader.Any);

    /// <summary>Its variables by name, as its reader reads them.</summary>
    internal IReadOnlyDictionary<string, string> Values { get; }

    /// <summary>Its variables' names in the file's order.</summary>
    internal IEnumerable<string> Names => _blocks.Where(block => block.Value is not null).Select(block => block.Name!);

    /// <summary>How a variable's value is written, or null when the file doesn't hold it.</summary>
    internal string? WrittenOf(string name) => Find(name)?.Written;

    /// <summary>Whether it holds a <c>kp://</c> reference, so it is a file of references and not of values.</summary>
    internal bool HoldsReferences => Values.Values.Any(value => value.StartsWith(KpReferences.Scheme, StringComparison.Ordinal));

    /// <summary>Takes a file's bytes apart.</summary>
    /// <param name="bytes">The bytes.</param>
    /// <param name="text">Its lines.</param>
    /// <param name="problem">Why it could not be read, naming lines and never a value; otherwise empty.</param>
    /// <param name="reader">What reads the file.</param>
    /// <returns>Whether every line could be read.</returns>
    internal static bool TryRead(ReadOnlySpan<byte> bytes, out KeptEnvText? text, out string problem, KeptEnvReader reader = KeptEnvReader.Any)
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

        text = new KeptEnvText(Blocks(decoded.TrimStart(DotEnv.ByteOrderMark), document, reader), bytes.StartsWith(Encoding.UTF8.Preamble), reader);
        return true;
    }

    /// <summary>The bytes it is written as: UTF-8, with a byte order mark only where the file had one.</summary>
    internal byte[] ToBytes()
    {
        var bytes = _utf8.GetBytes(string.Concat(_blocks.Select(block => block.Raw)));
        return _marked ? [.. Encoding.UTF8.Preamble, .. bytes] : bytes;
    }

    /// <summary>Whether the file gives a variable this value, to a reader that keypaste wrote it for or in the person's own way of writing it.</summary>
    /// <param name="name">The variable.</param>
    /// <param name="isIt">Whether a value is the one asked about.</param>
    /// <param name="wrote">Whether keypaste wrote the file, so that a line in its form for the reader is read as that reader reads it alone; otherwise any reader's reading counts.</param>
    internal bool Gives(string name, Func<string, bool> isIt, bool wrote) => Find(name) is { } block && Gives(block, isIt, _reader, wrote);

    /// <summary>The file holding these values and no others. A line that gives its value already stays as it is.</summary>
    /// <param name="values">Every variable the file holds, in the order new ones are added.</param>
    /// <param name="reader">What reads it.</param>
    /// <param name="leaving">The secret values of the stage the file leaves, whose copies in comments go with it; empty otherwise.</param>
    /// <param name="leftOut">Each name with no form, which the file doesn't hold.</param>
    /// <param name="commentsRemoved">How many comments went for holding a value that left.</param>
    /// <returns>The file.</returns>
    internal KeptEnvText With(
        IReadOnlyList<KeptEnvLine> values,
        KeptEnvReader reader,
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
            var comment = block.Name is null ? block.Raw : block.Tail ?? string.Empty;
            var leaks = secrets.Exists(secret => HoldsWhole(comment, secret));
            removed += leaks ? 1 : 0;

            if (block.Name is not { } name)
            {
                if (!leaks)
                {
                    next.Add(block);
                }

                continue;
            }

            var tail = leaks ? string.Empty : comment;

            if (wanted.TryGetValue(name, out var line))
            {
                var stays = Gives(block, value => string.Equals(value, line.Value, StringComparison.Ordinal), reader, wrote: true)
                    && (line.Replaces is null || !string.Equals(block.Written, line.Replaces, StringComparison.Ordinal));

                if (stays && !leaks)
                {
                    placed.Add(name);
                    next.Add(block with { Value = line.Value });
                    continue;
                }

                if ((stays ? block.Written : line.Written) is { } written)
                {
                    placed.Add(name);
                    next.Add(Block.Assign(block.Prefix!, name, line.Value, written, tail, block.LineEnd(lineEnd)));
                    continue;
                }
            }

            // The variable goes, and a note beside it stays, since it is the person's.
            if (tail.IndexOf('#', StringComparison.Ordinal) is >= 0 and var at)
            {
                next.Add(new Block(tail[at..] + block.LineEnd(lineEnd)));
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
        return new KeptEnvText(next, _marked, reader);
    }

    private static bool Gives(Block block, Func<string, bool> isIt, KeptEnvReader reader, bool wrote)
    {
        var read = KeptEnvForm.ReadAs(block.Parsed!, block.Written!, reader);

        // A person's own line may be written in a way only their program explains, so the text itself counts too.
        return isIt(read)
            || (wrote ? !(KeptEnvForm.TryWrite(read, reader, out var written, out _) && string.Equals(written, block.Written, StringComparison.Ordinal)) && isIt(block.Parsed!)
                : Enum.GetValues<KeptEnvReader>().Any(other => isIt(KeptEnvForm.ReadAs(block.Parsed!, block.Written!, other))));
    }

    /// <summary>Whether a comment holds a value by itself and not as a part of a longer word.</summary>
    private static bool HoldsWhole(string comment, string value)
    {
        for (var at = comment.IndexOf(value, StringComparison.Ordinal); at >= 0; at = comment.IndexOf(value, at + 1, StringComparison.Ordinal))
        {
            if ((at == 0 || !char.IsLetterOrDigit(comment[at - 1])) && (at + value.Length == comment.Length || !char.IsLetterOrDigit(comment[at + value.Length])))
            {
                return true;
            }
        }

        return false;
    }

    private Block? Find(string name) => _blocks.FirstOrDefault(block => block.Value is not null && string.Equals(block.Name, name, StringComparison.Ordinal));

    private static List<Block> Blocks(string original, DotEnvDocument document, KeptEnvReader reader)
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
                blocks.Add(new Block(lines[at++]));
            }

            var raw = string.Concat(lines.Skip(at).Take(span.LastLine - at));
            var end = span.LastLine < starts.Count ? starts[span.LastLine] - 1 : text.Length;
            var written = text[span.ValueStart..span.ValueEnd];
            blocks.Add(new Block(raw)
            {
                Name = variable.Key,
                Value = KeptEnvForm.ReadAs(variable.Value, written, reader),
                Parsed = variable.Value,
                Prefix = text[starts[span.Line - 1]..span.ValueStart],
                Written = written,
                Tail = text[span.ValueEnd..end].TrimEnd('\r'),
            });
            at = span.LastLine;
        }

        while (at < lines.Count)
        {
            blocks.Add(new Block(lines[at++]));
        }

        return blocks;
    }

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

    /// <summary>One line of the file, or one variable's lines; a comment or an empty line has no name.</summary>
    private sealed record Block(string Raw)
    {
        internal string? Name { get; init; }

        internal string? Value { get; init; }

        /// <summary>The value as keypaste itself reads the line, before what reads the file is thought of.</summary>
        internal string? Parsed { get; init; }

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
            return new Block(prefix + written + after + lineEnd) { Name = name, Value = value, Parsed = value, Prefix = prefix, Written = written, Tail = after };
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
