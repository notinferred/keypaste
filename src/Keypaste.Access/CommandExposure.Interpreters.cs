namespace Keypaste.Access;

public sealed partial class CommandExposure
{
    private static readonly Interpreter _node = new(Code: "ep", Value: "rC")
    {
        LongCode = ["--eval", "--print"],
        LongValue = ["--require", "--import", "--preload", "--loader", "--experimental-loader", "--conditions", "--env-file", "--title", "--input-type"],
    };

    private static readonly Interpreter _python = new(Code: "c", Value: "WX", Program: "m") { LongValue = ["--check-hash-based-pycs"] };

    private static readonly Interpreter _perl = new(Code: "eE", Value: "I", Attached: "MmixCDdFV");

    private static readonly Interpreter _ruby = new(Code: "e", Value: "rICXE", Attached: "iKFxTW")
    {
        LongValue = ["--encoding", "--external-encoding", "--internal-encoding", "--enable", "--disable"],
    };

    private static readonly Interpreter _php = new(Code: "rBRE", Value: "dcztSF", Program: "f")
    {
        LongCode = ["--run", "--process-begin", "--process-code", "--process-end"],
        LongValue = ["--define", "--php-ini", "--zend-extension", "--docroot", "--server", "--process-file"],
        LongProgram = ["--file"],
    };

    private static readonly Interpreter _awk = new(Code: "e", Value: "Fvil", Program: "f")
    {
        LongCode = ["--source"],
        LongValue = ["--field-separator", "--assign", "--include", "--load"],
        LongProgram = ["--file"],
        IsUnreadable = program => program.Contains("ENVIRON", StringComparison.Ordinal) || StartsCommand(program),
    };

    private static readonly Interpreter _jq = new(Value: "L", Program: "f")
    {
        LongValue = ["--indent", "--library-path"],
        LongTwoValues = ["--arg", "--argjson", "--slurpfile", "--rawfile"],
        LongProgram = ["--from-file"],
        IsUnreadable = FilterReadsEnvironment,
    };

    private static readonly Interpreter _yq = new(Value: "Iop")
    {
        LongValue = ["--indent", "--output-format", "--input-format"],
        LongProgram = ["--from-file"],
        IsUnreadable = FilterReadsEnvironment,
    };

    /// <summary>How a program that runs code reads its options, by their letters, which can stand together behind one dash.</summary>
    /// <param name="Code">Code follows.</param>
    /// <param name="Value">The rest of the word is its value, or else the next word.</param>
    /// <param name="Attached">The rest of the word is its value.</param>
    /// <param name="Program">What runs follows, and all after that is for it.</param>
    private sealed record Interpreter(string Code = "", string Value = "", string Attached = "", string Program = "")
    {
        internal string[] LongCode { get; init; } = [];

        internal string[] LongValue { get; init; } = [];

        internal string[] LongTwoValues { get; init; } = [];

        internal string[] LongProgram { get; init; } = [];

        /// <summary>Whether the program text, which is its first argument, reads the environment or starts a command; null where that argument names a script.</summary>
        internal Func<string, bool>? IsUnreadable { get; init; }
    }

    private static Interpreter? InterpreterOf(string name) => name switch
    {
        "node" or "nodejs" or "bun" => _node,
        "python" => _python,
        "perl" => _perl,
        "ruby" => _ruby,
        "php" => _php,
        "awk" or "gawk" or "mawk" or "nawk" => _awk,
        "jq" => _jq,
        "yq" => _yq,
        _ => null,
    };

    // Whether the command carries or is piped code of its own, or for a program whose every use does, code that reaches past its input.
    private static bool Inline(string name, List<Word> words, int start, Reader reader, bool piped)
    {
        if (name is "eval" or "source" or "." or "invoke-expression" or "iex")
        {
            return true;
        }

        if (name == "deno")
        {
            return words.Skip(start).FirstOrDefault(word => word.Text is not ['-', ..])?.Text == "eval" || (piped && (start == words.Count || words.Skip(start).Any(IsInput)));
        }

        if (InterpreterOf(name) is not { } interpreter)
        {
            return false;
        }

        var at = start;

        while (at < words.Count && words[at].Text is ['-', _, ..] and not "--")
        {
            var option = words[at++].Text;

            if (option.StartsWith("--", StringComparison.Ordinal))
            {
                var equals = option.IndexOf('=', StringComparison.Ordinal);
                var flag = equals < 0 ? option : option[..equals];

                if (interpreter.LongCode.Contains(flag))
                {
                    return true;
                }

                if (interpreter.LongProgram.Contains(flag))
                {
                    return piped && at < words.Count && IsInput(words[at]);
                }

                at += equals >= 0 ? 0 : interpreter.LongValue.Contains(flag) ? 1 : interpreter.LongTwoValues.Contains(flag) ? 2 : 0;
                continue;
            }

            for (var i = 1; i < option.Length; i++)
            {
                if (interpreter.Code.Contains(option[i], StringComparison.Ordinal))
                {
                    return true;
                }

                if (interpreter.Program.Contains(option[i], StringComparison.Ordinal))
                {
                    return piped && i == option.Length - 1 && at < words.Count && IsInput(words[at]);
                }

                var takesNext = interpreter.Value.Contains(option[i], StringComparison.Ordinal);

                if (takesNext || interpreter.Attached.Contains(option[i], StringComparison.Ordinal))
                {
                    at += takesNext && i == option.Length - 1 ? 1 : 0;
                    break;
                }
            }
        }

        at += at < words.Count && words[at].Text == "--" ? 1 : 0;

        if (interpreter.IsUnreadable is not { } isUnreadable)
        {
            return piped && (at >= words.Count || IsInput(words[at]) || (name == "bun" && words.Skip(at).Any(IsInput)));
        }

        at += name == "yq" && at < words.Count && words[at].Text is "e" or "eval" or "ea" or "eval-all" ? 1 : 0;

        // A value the shell puts in the text itself is judged as one the program is handed.
        return at < words.Count && words[at] is { Variable: not Reference.Given } program && (isUnreadable(program.Text) || reader.Names(program.Text));
    }

    // What a program reads its input from in place of a file.
    private static bool IsInput(Word word) => word.Text is "-" or "/dev/stdin" or "/dev/fd/0";

    // A call of "system", with or without a space before what it is given.
    private static bool StartsCommand(string program)
    {
        for (var at = program.IndexOf("system", StringComparison.Ordinal); at >= 0; at = program.IndexOf("system", at + 6, StringComparison.Ordinal))
        {
            if ((at == 0 || !IsPartOfName(program[at - 1])) && program.AsSpan(at + 6).TrimStart() is ['(', ..])
            {
                return true;
            }
        }

        return false;
    }

    // "env" and "strenv" as names of their own, not a field of that name.
    private static bool FilterReadsEnvironment(string filter)
    {
        if (filter.Contains("$ENV", StringComparison.Ordinal))
        {
            return true;
        }

        for (var at = filter.IndexOf("env", StringComparison.Ordinal); at >= 0; at = filter.IndexOf("env", at + 3, StringComparison.Ordinal))
        {
            var start = filter.AsSpan(0, at).EndsWith("str", StringComparison.Ordinal) ? at - 3 : at;
            var before = start > 0 ? filter[start - 1] : ' ';
            var after = at + 3 < filter.Length ? filter[at + 3] : ' ';

            if (!IsPartOfName(before) && before is not ('.' or '$' or '"') && !IsPartOfName(after) && after is not (':' or '"'))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsPartOfName(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';
}
