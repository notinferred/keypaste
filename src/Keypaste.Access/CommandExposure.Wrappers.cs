namespace Keypaste.Access;

public sealed partial class CommandExposure
{
    private static readonly Dictionary<string, Wrapper> _wrappers = new(StringComparer.Ordinal)
    {
        ["env"] = new("-u --unset -C --chdir"),
        ["sudo"] = new("-u -g -h --user --group -C -D"),
        ["nohup"] = new(),
        ["time"] = new("-o -f"),
        ["timeout"] = new("-s -k"),
        ["nice"] = new("-n"),
        ["xargs"] = new("-I -n -P -s -d -E -L"),
        ["command"] = new(),
        ["exec"] = new(),
        ["stdbuf"] = new("-i -o -e"),
        ["npx"] = new("-p --package -w --workspace --prefix") { Line = ["-c", "--call"] },
        ["npm"] = new("-p --package -w --workspace --prefix --registry --loglevel") { Starts = ["exec", "x"], Line = ["-c", "--call"] },
        ["poetry"] = new("-C --directory -P --project") { Starts = ["run"] },
        ["uv"] = new("-p --python --with --with-editable --with-requirements --env-file --extra --no-extra --group --no-group --only-group --package --directory --project "
            + "--index --default-index -i --index-url --extra-index-url -f --find-links --cache-dir --config-file -P --upgrade-package --color")
        {
            Starts = ["run"],
        },
    };

    /// <summary>A program that starts the one named after it.</summary>
    /// <param name="Values">Its options that take the next word.</param>
    private sealed record Wrapper(string Values = "")
    {
        /// <summary>The word that has it start a program, where it does other things too.</summary>
        internal string[] Starts { get; init; } = [];

        /// <summary>Its options that take a line for a shell in place of a program.</summary>
        internal string[] Line { get; init; } = [];

        internal bool TakesNext(string option) => Names(Values).Contains(option);
    }

    private static string[] Names(string listed) => listed.Split(' ');

    private sealed partial class Reader
    {
        /// <summary>Where the program stands that is started in the end, or the shell line that is run in its place.</summary>
        private (int At, Word? Line) ProgramAt(List<Word> words, Shell shell)
        {
            var at = 0;

            while (shell is Shell.Sh or Shell.Fish && at < words.Count && Assignment(words[at].Text))
            {
                at++;
            }

            while (at + 1 < words.Count && Program(words[at].Text) is var name && _wrappers.TryGetValue(name, out var wrapper))
            {
                var next = at + 1;

                if (wrapper.Starts.Length > 0)
                {
                    while (next < words.Count && words[next].Text is ['-', ..] before)
                    {
                        next += wrapper.TakesNext(before) ? 2 : 1;
                    }

                    if (next >= words.Count || !wrapper.Starts.Contains(words[next++].Text))
                    {
                        break;
                    }
                }

                var ended = false;

                // A dash alone is code on its input, but for "env" an option.
                while (!ended && next < words.Count && words[next].Text is ['-', ..] option && (option != "-" || name == "env"))
                {
                    if (name == "env" && SplitAt(option) is { } split)
                    {
                        if (!Splice(words, next, split))
                        {
                            return (at, null);
                        }

                        continue;
                    }

                    if (Array.Find(wrapper.Line, each => option == each || option.StartsWith(each + "=", StringComparison.Ordinal)) is { } line)
                    {
                        var isNext = option == line;
                        Failed |= isNext && next + 1 >= words.Count;
                        return (at, Failed ? null : isNext ? words[next + 1] : After(words[next], line.Length + 1));
                    }

                    ended = option == "--";
                    next += wrapper.TakesNext(option) ? 2 : 1;
                }

                next += name == "timeout" ? 1 : 0;

                while (name is "env" or "sudo" && next < words.Count && Assignment(words[next].Text))
                {
                    next++;
                }

                if (next >= words.Count)
                {
                    break;
                }

                // npm takes the first "--" for itself wherever it stands.
                if (name == "npm" && !ended && words.FindIndex(next, word => word.Text == "--") is var dashes and >= 0)
                {
                    words.RemoveAt(dashes);
                }

                at = next;
            }

            return (at, null);

            static bool Assignment(string value) => value.IndexOf('=', StringComparison.Ordinal) is > 0 and var equals
                && EnvConvention.IsValidKey(value[..equals], out _);
        }

        // Where the text starts that "env" takes apart, in "-S", "-iS" or "--split-string", or null for another option.
        private static int? SplitAt(string option)
        {
            const string Long = "--split-string";

            if (option.StartsWith(Long, StringComparison.Ordinal) && (option.Length == Long.Length || option[Long.Length] == '='))
            {
                return Math.Min(option.Length, Long.Length + 1);
            }

            var at = option.IndexOf('S', StringComparison.Ordinal);
            return at > 0 && option.AsSpan(1, at - 1).IndexOfAnyExcept("i0v") < 0 ? at + 1 : null;
        }

        // Puts the words of a split text where it stood, among which "env" reads on for its options.
        private bool Splice(List<Word> words, int at, int start)
        {
            var isNext = start == words[at].Text.Length;
            var text = !isNext ? After(words[at], start) : at + 1 < words.Count ? words[at + 1] : null;

            if (text is null || Split(text) is not { } split)
            {
                Failed = true;
                return false;
            }

            words.RemoveRange(at, isNext ? 2 : 1);
            words.InsertRange(at, split);
            return true;
        }

        // The rules of "env -S": quotes and backslashes much as in a shell, a variable only as ${NAME}, and no other syntax.
        private List<Word>? Split(Word line)
        {
            if (line.Variable != Reference.None)
            {
                return null;
            }

            List<Word> words = [];
            List<Letter> letters = [];
            var variable = Reference.None;
            var quote = '\0';
            var quoted = false;

            for (var at = 0; at < line.Text.Length; at++)
            {
                var letter = line.Spelling[at];
                var c = letter.Value;

                if (c == quote || (quote == '\0' && c is '"' or '\''))
                {
                    quote = c == quote ? '\0' : c;
                    quoted = true;
                }
                else if (quote == '\0' && char.IsWhiteSpace(c))
                {
                    End();
                }
                else if (quote == '\0' && c == '#' && letters.Count == 0 && !quoted)
                {
                    break;
                }
                else if (c == '\\' && (quote != '\'' || line.Text.AsSpan(at + 1) is ['\'' or '\\', ..]))
                {
                    if (++at == line.Text.Length)
                    {
                        return null;
                    }

                    var escaped = line.Spelling[at];

                    if (escaped.Value == 'c')
                    {
                        break;
                    }

                    if (escaped.Value == '_' && quote == '\0')
                    {
                        End();
                        continue;
                    }

                    letters.Add(new(escaped.Value is '_' or 'f' or 'n' or 'r' or 't' or 'v' ? ' ' : escaped.Value, letter.Start, escaped.End));
                }
                else if (c == '$' && quote != '\'')
                {
                    var rest = line.Text.AsSpan(at + 1);
                    var length = rest.IndexOf('}');

                    if (length < 0 || rest[0] != '{')
                    {
                        return null;
                    }

                    var close = at + 1 + length;
                    variable = Given(rest[1..length], Shell.Sh) ? Reference.Given : variable == Reference.None ? Reference.Other : variable;
                    letters.Add(new('$', letter.Start, line.Spelling[close].End));
                    at = close;
                }
                else
                {
                    letters.Add(letter);
                }
            }

            End();
            return quote == '\0' ? words : null;

            void End()
            {
                if (letters.Count > 0 || quoted)
                {
                    words.Add(new(new string([.. letters.Select(letter => letter.Value)]), letters, variable, Quoted: quoted));
                }

                (letters, variable, quoted) = ([], Reference.None, false);
            }
        }

        private static Word After(Word word, int length) => word with { Text = word.Text[length..], Spelling = word.Spelling[length..] };
    }
}
