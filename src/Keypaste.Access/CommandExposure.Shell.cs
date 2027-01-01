namespace Keypaste.Access;

public sealed partial class CommandExposure
{
    private sealed class ShellLine(Reader reader, List<Letter> line, Shell shell)
    {
        private int _at;

        private char Current => At(_at);
        private char Next => At(_at + 1);
        private char At(int index) => index < line.Count ? line[index].Value : '\0';
        private bool Unix => shell is Shell.Sh or Shell.Fish;

        internal bool Read(int depth, char close = '\0', Reference piped = Reference.None, bool writes = false)
        {
            Stack<string> blocks = [];
            var emitted = false;
            var needsCommand = false;
            var input = piped == Reference.None ? Reference.None : Reference.Other;
            reader.Failed |= depth > _maximumDepth;
            while (!reader.Failed)
            {
                SkipSpace();
                if (Current == '\0' || Current == close)
                {
                    reader.Failed = Current != close || blocks.Count > 0 || needsCommand;
                    if (Current != '\0')
                    {
                        _at++;
                    }

                    break;
                }

                if (Current is '\r' or '\n' || (shell == Shell.PowerShell && Current == '&' && Next != '&'))
                {
                    _at++;
                    continue;
                }

                if (Separator(Current))
                {
                    reader.Failed = true;
                    break;
                }

                var output = Part(depth, close, blocks, piped, writes);
                var pipe = IsPipe;
                var doubled = Current is '&' or '|' && Current == Next;
                emitted |= output && !pipe;
                piped = !pipe ? input : output ? Reference.Given : Reference.Other;
                needsCommand = pipe || doubled;
                if (Separator(Current))
                {
                    _at += doubled || (pipe && Next == '&') ? 2 : 1;
                }
            }

            return emitted;
        }

        private bool IsPipe => Current == '|' && Next != '|';

        private void SkipSpace()
        {
            while (Current is ' ' or '\t')
            {
                _at++;
            }

            if (Current == '#' && shell != Shell.Cmd)
            {
                while (Current is not ('\0' or '\n' or '\r'))
                {
                    _at++;
                }
            }
        }

        private bool Part(int depth, char close, Stack<string> blocks, Reference piped, bool writes)
        {
            List<Word> words = [];
            var start = -1;
            var end = 0;
            var readsFile = false;
            var redirected = false;
            var header = false;
            bool? group = null;
            while (!reader.Failed)
            {
                SkipSpace();
                var c = Current;
                if (c == '\0' || c == close || Separator(c))
                {
                    break;
                }

                var level = depth + blocks.Count;
                if (c == '&' && Next == '>' && Unix)
                {
                    _at++;
                    c = '>';
                }

                if (c is ')' or '}' || (group.HasValue && c is not ('>' or '<')))
                {
                    reader.Failed = true;
                    return false;
                }

                if (c == '(' || (c == '{' && (shell == Shell.PowerShell || (Unix && char.IsWhiteSpace(Next)))))
                {
                    if (words.Count != 0)
                    {
                        reader.Failed = true;
                        return false;
                    }

                    _at++;
                    group = Read(level + 1, c == '(' ? ')' : '}', piped, writes);
                    continue;
                }

                start = start < 0 ? line[_at].Start : start;
                if (c is '>' or '<')
                {
                    _at++;
                    if ((c == '>' && Current == '>') || Current == '&')
                    {
                        _at++;
                    }

                    SkipSpace();
                    if (Current is '\0' or '<' or '>' or ')' or '(' || Current == close || Separator(Current))
                    {
                        reader.Failed = true;
                        return false;
                    }

                    var target = ReadWord(level, close);
                    redirected |= c == '>';
                    readsFile |= c == '<' && (EnvFile(target) || target.Variable == Reference.Given);
                }
                else
                {
                    var word = ReadWord(level, close);
                    if (!reader.Failed && !header && words.Count == 0 && !word.Quoted && Keyword(word.Text, blocks, ref header, level, close))
                    {
                        reader.Failed |= depth + blocks.Count > _maximumDepth;
                        start = -1;
                        continue;
                    }

                    words.Add(word);
                }

                end = line[_at - 1].End;
            }

            if (header && words.Exists(word => word.Variable == Reference.Given))
            {
                reader.Assign(words[0].Text);
            }

            if (reader.Failed || header || start < 0)
            {
                return group == true;
            }

            return reader.Command(words, start..end, shell, depth + blocks.Count, group == true ? Reference.Given : piped, redirected || (writes && !IsPipe), readsFile);
        }

        private bool Keyword(string word, Stack<string> blocks, ref bool header, int depth, char close)
        {
            if (shell == Shell.Cmd)
            {
                return CmdCondition(word.ToLowerInvariant(), depth, close);
            }

            if (shell == Shell.PowerShell)
            {
                var keyword = word.ToLowerInvariant();
                if (keyword is "if" or "elseif" or "foreach" or "for" or "while")
                {
                    SkipSpace();
                    if (Current != '(')
                    {
                        reader.Failed = true;
                        return true;
                    }

                    _at++;
                    Read(depth + 1, ')');
                    return true;
                }

                return keyword == "else";
            }

            switch (word)
            {
                case "if":
                case "while":
                case "until":
                case "for":
                    header = word == "for";
                    blocks.Push(shell == Shell.Fish ? "end" : word == "if" ? "then" : "do");
                    return true;
                case "then":
                case "do":
                case "fi":
                case "done":
                case "end" when shell == Shell.Fish:
                    reader.Failed = !blocks.TryPop(out var expected) || !string.Equals(word, expected, StringComparison.Ordinal);
                    if (word is "then" or "do")
                    {
                        blocks.Push(word == "then" ? "fi" : "done");
                    }

                    return true;
                case "elif":
                    reader.Failed = !blocks.TryPop(out var last) || last != "fi";
                    blocks.Push("then");
                    return true;
                case "else":
                    reader.Failed = !blocks.TryPeek(out var ending) || ending is not ("fi" or "end");
                    return true;
                case "!":
                case "and" or "or" when shell == Shell.Fish:
                    return true;
                default:
                    return false;
            }
        }

        private bool CmdCondition(string word, int depth, char close)
        {
            if (word == "if")
            {
                var condition = Take();
                if (condition == "/i")
                {
                    condition = Take();
                }

                if (condition == "not")
                {
                    condition = Take();
                }

                if (condition is "exist" or "defined" or "errorlevel")
                {
                    Take();
                }
                else if (!condition.Contains("==", StringComparison.Ordinal))
                {
                    reader.Failed = true;
                }

                return true;
            }

            if (word != "for")
            {
                return false;
            }

            if (!Take().StartsWith('%', StringComparison.Ordinal) || Take() != "in")
            {
                reader.Failed = true;
                return true;
            }

            SkipSpace();
            if (Current != '(')
            {
                reader.Failed = true;
                return true;
            }

            _at++;
            SkipSpace();
            while (!reader.Failed && Current != ')')
            {
                Take();
                SkipSpace();
            }

            if (!reader.Failed)
            {
                _at++;
                if (Take() != "do")
                {
                    reader.Failed = true;
                }
            }

            return true;

            string Take()
            {
                SkipSpace();
                if (Current is '\0' or '(' or ')' or '>' or '<' || Current == close || Separator(Current))
                {
                    reader.Failed = true;
                    return "";
                }

                return ReadWord(depth, close).Text.ToLowerInvariant();
            }
        }

        private bool Separator(char c) =>
            c is '\n' or '\r' or '|' || (c == '&' && (!Unix || Next != '>')) || (c == ';' && shell != Shell.Cmd);

        private Word ReadWord(int depth, char close)
        {
            List<Letter> letters = [];
            var variable = Reference.None;
            var quote = '\0';
            var quoted = false;
            var pattern = false;
            var braces = 0;
            while (!reader.Failed && Current != '\0')
            {
                var c = Current;
                if (quote == '\0' && (c is ' ' or '\t' or '(' or ')' or '>' or '<' or '&' || Separator(c) || (c == close && braces == 0)))
                {
                    break;
                }

                var letter = line[_at++];
                if (c == quote)
                {
                    if (shell == Shell.PowerShell && Current == quote)
                    {
                        letters.Add(letter with { End = line[_at++].End });
                    }
                    else
                    {
                        quote = '\0';
                    }

                    continue;
                }

                if (quote == '\0' && (c == '"' || (c == '\'' && shell != Shell.Cmd)))
                {
                    quote = c;
                    quoted = true;
                    continue;
                }

                if (Escapes(c, quote))
                {
                    quoted = true;
                    if (Current == '\0')
                    {
                        reader.Failed = true;
                        break;
                    }

                    var escaped = line[_at++];
                    if (escaped.Value != '\n')
                    {
                        letters.Add(escaped with { Start = letter.Start });
                    }

                    continue;
                }

                if (quote != '\'')
                {
                    var substitution = c == '$' && Current == '(' && shell != Shell.Cmd;
                    if (substitution || (Unix && c == '`'))
                    {
                        _at += substitution ? 1 : 0;
                        var carries = Read(depth + 1, substitution ? ')' : '`');
                        variable = carries ? Reference.Given : variable == Reference.None ? Reference.Other : variable;
                        letters.Add(new('$', letter.Start, line[_at - 1].End));
                        continue;
                    }

                    if (shell == Shell.Cmd ? c is '%' or '!' : c == '$')
                    {
                        var braced = c == '$' && Current == '{';
                        braces += braced ? 1 : 0;
                        var reference = Variable(c, braced);
                        if (reference > variable)
                        {
                            variable = reference;
                        }
                    }
                    else if (braces > 0 && c == '}')
                    {
                        braces--;
                    }

                    pattern |= quote == '\0' && Unix && c is '*' or '?';
                }

                letters.Add(letter);
            }

            reader.Failed |= quote != '\0' || braces > 0;
            return new(new string([.. letters.Select(letter => letter.Value)]), letters, variable, pattern, quoted);
        }

        private bool Escapes(char c, char quote) => shell switch
        {
            Shell.Cmd => c == '^' && quote == '\0',
            Shell.PowerShell => c == '`' && quote != '\'',
            Shell.Fish when quote == '\'' => c == '\\' && Current is '\'' or '\\',
            _ => c == '\\' && (quote == '\0' || (quote == '"' && Current is '$' or '`' or '"' or '\\' or '\n')),
        };

        private Reference Variable(char marker, bool braced)
        {
            var start = _at + (braced ? 1 : 0);
            var isEnvironment = At(start) is 'e' or 'E' && At(start + 1) is 'n' or 'N' && At(start + 2) is 'v' or 'V' && At(start + 3) == ':';
            start += shell == Shell.PowerShell && isEnvironment ? 4 : 0;

            var end = start;
            while (char.IsAsciiLetterOrDigit(At(end)) || At(end) == '_')
            {
                end++;
            }

            if (end == start)
            {
                return shell == Shell.PowerShell ? Reference.Other : Reference.None;
            }

            if (shell == Shell.Cmd && At(end) != marker)
            {
                return marker == '%' && end == start + 1 ? Reference.Other : Reference.None;
            }

            var name = string.Create(end - start, (line, start), static (span, from) =>
            {
                for (var i = 0; i < span.Length; i++)
                {
                    span[i] = from.line[from.start + i].Value;
                }
            });
            return (shell == Shell.PowerShell && !isEnvironment ? reader.Assigned(name) : reader.Given(name, shell)) ? Reference.Given : Reference.Other;
        }
    }
}
