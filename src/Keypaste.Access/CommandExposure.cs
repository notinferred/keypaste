using System.Buffers;

namespace Keypaste.Access;

/// <summary>What the command appears to do with a value, in increasing order of strictness.</summary>
public enum CommandEffect
{
    /// <summary>The program gets the value. What the program itself does with it is unknown.</summary>
    Uses = 0,

    /// <summary>Writes the value to its output.</summary>
    Shows = 1,

    /// <summary>Leaves a copy of the value elsewhere.</summary>
    Copies = 2,

    /// <summary>Sends the value to another address.</summary>
    Sends = 3,

    /// <summary>The command contains code or syntax that cannot be judged.</summary>
    CantTell = 4,
}

/// <summary>One program in a command.</summary>
/// <param name="Range">The program and its arguments in the displayed line, in UTF-16 code units.</param>
/// <param name="Effect">What that part appears to do.</param>
/// <param name="Address">The receiving host and any visible port, or null when absent or unreadable.</param>
public sealed record CommandPart(Range Range, CommandEffect Effect, string? Address = null);

/// <summary>What a command's arguments indicate about where its environment values go.</summary>
/// <remarks>A script, a program under another name or code written in a way it doesn't know can do more than its arguments say.</remarks>
public sealed partial class CommandExposure
{
    // Access cannot reference Messages. These are the run's bounds.
    private const int _maximumLength = 4096;
    private const int _maximumArguments = 256;
    private const int _maximumNames = 32;

    // Each shell can reinterpret its command once. A fixed depth bounds both the stack and visits per letter.
    private const int _maximumDepth = 12;
    private static readonly SearchValues<char> _version = SearchValues.Create("0123456789.");

    private CommandExposure(IReadOnlyList<CommandPart> parts)
    {
        Parts = parts;
        Strictest = parts.Max(part => part.Effect);
    }

    /// <summary>The parts in display order. A substitution lies inside the command that takes its output.</summary>
    public IReadOnlyList<CommandPart> Parts { get; }

    /// <summary>The strictest effect of any part, including any the reader could not take apart.</summary>
    public CommandEffect Strictest { get; }

    /// <summary>Reads the arguments as started, interpreting shell syntax only in a shell's command.</summary>
    /// <param name="command">The program followed by its separate arguments.</param>
    /// <param name="names">The names the program is given, without their values.</param>
    /// <returns>The parts as marked in the line shown by <c>EnvRequestRules.CommandLine</c>.</returns>
    public static CommandExposure Judge(IReadOnlyList<string> command, IReadOnlyCollection<string> names)
    {
        if (command is null or { Count: 0 or > _maximumArguments } || names is null or { Count: > _maximumNames }
            || names.Any(name => name is null or { Length: > _maximumLength } || !EnvConvention.IsValidKey(name, out _)))
        {
            return Unreadable();
        }

        List<Word> words = [];
        var position = 0;
        foreach (var argument in command)
        {
            if (argument is null || argument.Length > _maximumLength - position || argument.Contains('\0', StringComparison.Ordinal))
            {
                return Unreadable();
            }

            var quoted = CommandQuoting.Needs(argument);
            position += (words.Count == 0 ? 0 : 1) + (quoted ? 1 : 0);
            List<Letter> spelling = new(argument.Length);
            foreach (var c in argument)
            {
                var start = position;
                position += c == '"' ? 2 : 1;
                spelling.Add(new(c, start, position));
            }

            position += quoted ? 1 : 0;
            words.Add(new(argument, spelling));
        }

        if (position > _maximumLength || string.IsNullOrWhiteSpace(words[0].Text))
        {
            return Unreadable();
        }

        Reader reader = new(names, position);
        reader.Command(words, 0..position, Shell.None, 0);
        IReadOnlyList<CommandPart> parts = [.. reader.Marks.OfType<CommandPart>()];
        return reader.Failed || parts.Count == 0 ? Unreadable() : new(parts);

        static CommandExposure Unreadable() => new([new(Range.All, CommandEffect.CantTell)]);
    }

    private enum Shell { None, Sh, Fish, Cmd, PowerShell }

    private enum Reference { None, Other, Given }

    // A decoded letter can occupy several places on screen after quoting by more than one shell.
    private readonly record struct Letter(char Value, int Start, int End);

    private sealed record Word(string Text, List<Letter> Spelling, Reference Variable = Reference.None, bool Pattern = false, bool Quoted = false);

    private sealed class Reader(IReadOnlyCollection<string> names, int length)
    {
        // What was given a value this run is given, in any case, as some shells take it.
        private readonly HashSet<string> _assigned = new(StringComparer.OrdinalIgnoreCase);

        // A substitution is read before its enclosing command. Indexing by start keeps display order without a sort.
        internal CommandPart?[] Marks { get; } = new CommandPart?[length];

        internal bool Failed { get; set; }

        internal bool Given(ReadOnlySpan<char> name, Shell shell)
        {
            var comparison = shell is Shell.Cmd or Shell.PowerShell ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            foreach (var candidate in names)
            {
                if (name.Equals(candidate, comparison))
                {
                    return true;
                }
            }

            return Assigned(name);
        }

        internal bool Assigned(ReadOnlySpan<char> name) => _assigned.GetAlternateLookup<ReadOnlySpan<char>>().Contains(name);

        /// <summary>Whether a program's text holds a given name.</summary>
        internal bool Names(string text) => names.Any(name => text.Contains(name, StringComparison.Ordinal));

        internal void Assign(string name) => _assigned.Add(name);

        // What a variable is assigned from a given one holds the value too.
        private void Assign(List<Word> words, int program, Shell shell)
        {
            AssignEach(words.Take(program));

            if (program == words.Count)
            {
                return;
            }

            var isSet = words[program].Text.Equals("set", StringComparison.OrdinalIgnoreCase);

            if (isSet && shell == Shell.Fish)
            {
                if (words.Skip(program + 1).SkipWhile(word => word.Text is ['-', ..]).FirstOrDefault() is { } variable && words.Skip(program + 1).Any(word => word.Variable == Reference.Given))
                {
                    Assign(variable.Text);
                }
            }
            else if (words[program].Text is "export" or "declare" or "typeset" or "local" or "readonly" || (isSet && shell == Shell.Cmd))
            {
                AssignEach(words.Skip(program + 1));
            }

            void AssignEach(IEnumerable<Word> assignments)
            {
                foreach (var word in assignments.Where(word => word.Variable == Reference.Given))
                {
                    Assign(word.Text.Split('=', 2)[0]);
                }
            }
        }

        // "$x = $env:KEY", with or without the spaces, and the "$x in" of a loop.
        private bool PowerShellAssigns(List<Word> words)
        {
            var text = words[0].Text;
            var equals = text.IndexOf('=', StringComparison.Ordinal);

            if (equals < 0 && (words.Count < 2 || words[1].Text.ToLowerInvariant() is not ("=" or "+=" or "in" or ['=', ..])))
            {
                return false;
            }

            if (words.Any(word => word.Variable == Reference.Given || EnvFile(word)))
            {
                var name = equals < 0 ? text[1..] : text[1..equals].TrimEnd('+');
                Assign(name.StartsWith("env:", StringComparison.OrdinalIgnoreCase) ? name[4..] : name);
            }

            // The same letters in quotes are text that is written out.
            return equals < 0 || !words[0].Quoted;
        }

        internal bool Command(List<Word> words, Range range, Shell shell, int depth, bool piped = false, bool writes = false, bool readsFile = false)
        {
            var at = ProgramAt(words, shell);
            Assign(words, at, shell);
            if (at == words.Count)
            {
                var onlyRedirects = (readsFile || piped) && writes ? CommandEffect.Copies
                    : readsFile ? CommandEffect.CantTell : CommandEffect.Uses;
                Marks[range.Start.Value] = new(range, onlyRedirects);
                return false;
            }

            var name = Program(words[at].Text);
            var interpreter = name switch
            {
                "sh" or "bash" or "dash" or "zsh" or "ksh" => Shell.Sh,
                "fish" => Shell.Fish,
                "cmd" => Shell.Cmd,
                "powershell" or "pwsh" => Shell.PowerShell,
                _ => Shell.None,
            };

            if (interpreter != Shell.None)
            {
                var (command, unreadable) = ShellCommand(words, at + 1, interpreter);
                if (command is not { } body)
                {
                    return Mark(unreadable || piped || readsFile ? CommandEffect.CantTell : CommandEffect.Uses);
                }

                if (body >= words.Count || (interpreter == Shell.PowerShell && words[body].Text == "-"))
                {
                    return Mark(CommandEffect.CantTell);
                }

                var line = interpreter is Shell.Cmd or Shell.PowerShell && body + 1 < words.Count ? Joined(words, body) : words[body].Spelling;
                return new ShellLine(this, line, interpreter).Read(depth + 1, piped: piped || readsFile, writes: writes);
            }

            if (shell == Shell.PowerShell && words[at].Text.StartsWith('$', StringComparison.Ordinal))
            {
                if (at == 0 && PowerShellAssigns(words))
                {
                    var holds = words.Exists(word => word.Variable == Reference.Given || EnvFile(word));
                    return Mark(holds && writes ? CommandEffect.Copies : CommandEffect.Uses, holds && !writes);
                }

                var shows = words[at].Variable == Reference.Given;
                return Mark(shows ? writes ? CommandEffect.Copies : CommandEffect.Shows : CommandEffect.Uses, shows && !writes);
            }

            if (name.Length == 0 || words[at].Variable != Reference.None || Inline(name, words, at + 1, this))
            {
                return Mark(CommandEffect.CantTell);
            }

            var carries = piped || readsFile;
            var variable = Reference.None;
            var lists = name == "env" || at + 1 == words.Count;
            for (var i = at + 1; i < words.Count; i++)
            {
                var word = words[i];
                carries |= EnvFile(word) || word.Variable == Reference.Given;
                if (word.Variable > variable)
                {
                    variable = word.Variable;
                }

                lists |= word.Text is "-p" or "-0" || Given(word.Text, shell);
            }

            var effect = name switch
            {
                "printenv" or "env" or "export" or "set" or "declare" when lists => CommandEffect.Shows,
                "echo" or "printf" or "write-output" or "write-host" when variable == Reference.Given => CommandEffect.Shows,
                "cat" or "tac" or "less" or "more" or "head" or "tail" or "bat" or "nl" or "grep" or "egrep" or "rg" or "ag"
                    or "sed" or "awk" or "gawk" or "mawk" or "nawk" or "cut" or "sort" or "uniq" or "strings" or "xxd" or "od" or "hexdump" or "base64"
                    or "openssl" or "diff" or "cmp" or "jq" or "yq" or "view" or "type" or "get-content" or "gc" or "select-string"
                    or "findstr" => WhenCarried(CommandEffect.Shows),
                "cp" or "mv" or "dd" or "tee" or "rsync" or "install" or "ln" or "tar" or "zip" or "gzip" or "7z" or "copy"
                    or "xcopy" or "robocopy" or "copy-item" or "move-item" or "set-content" or "out-file" or "tee-object" or "pbcopy"
                    or "xclip" or "xsel" or "wl-copy" or "clip" or "set-clipboard" or "git" or "code" or "vim" or "vi" or "nano"
                    or "emacs" or "notepad" or "open" => WhenCarried(CommandEffect.Copies),
                "curl" or "wget" or "nc" or "netcat" or "ncat" or "scp" or "sftp" or "ftp" or "ssh" or "telnet"
                    or "invoke-webrequest" or "iwr" or "invoke-restmethod" or "irm" or "gh" or "aws" => WhenCarried(CommandEffect.Sends),
                _ => CommandEffect.Uses,
            };

            var output = effect == CommandEffect.Shows || (carries && name is "tee" or "tee-object");
            if (writes && output)
            {
                effect = CommandEffect.Copies;
            }

            return Mark(effect, !writes && output);

            CommandEffect WhenCarried(CommandEffect known) => carries ? known : variable == Reference.Other ? CommandEffect.CantTell : CommandEffect.Uses;

            bool Mark(CommandEffect result, bool passesValue = false)
            {
                Marks[range.Start.Value] = new(range, result, result == CommandEffect.Sends ? Address(name, words, at + 1) : null);
                return passesValue;
            }
        }
    }

    private static string Program(string word)
    {
        var name = word[(word.AsSpan().LastIndexOfAny('/', '\\') + 1)..].ToLowerInvariant();
        if (name.EndsWith(".exe", StringComparison.Ordinal))
        {
            name = name[..^4];
        }

        return name.StartsWith("python", StringComparison.Ordinal) && !name.AsSpan(6).ContainsAnyExcept(_version) ? "python" : name;
    }

    private static int ProgramAt(List<Word> words, Shell shell)
    {
        var at = 0;
        if (shell is Shell.Sh or Shell.Fish)
        {
            while (at < words.Count && Assignment(words[at].Text))
            {
                at++;
            }
        }

        while (at + 1 < words.Count)
        {
            var wrapper = Program(words[at].Text);
            if (wrapper is not ("env" or "sudo" or "nohup" or "time" or "timeout" or "nice" or "xargs" or "command" or "exec" or "npx" or "stdbuf"))
            {
                break;
            }

            var next = at + 1;
            while (next < words.Count && words[next].Text.StartsWith('-', StringComparison.Ordinal))
            {
                var option = words[next++].Text;
                if (option == "--")
                {
                    break;
                }

                if ((wrapper, option) is ("sudo", "-u" or "-g" or "-h" or "--user" or "--group" or "-C" or "-D")
                    or ("env", "-u" or "--unset" or "-C" or "--chdir") or ("time", "-o" or "-f")
                    or ("xargs", "-I" or "-n" or "-P" or "-s" or "-d" or "-E" or "-L") or ("nice", "-n")
                    or ("timeout", "-s" or "-k") or ("stdbuf", "-i" or "-o" or "-e") or ("npx", "-p" or "--package"))
                {
                    next++;
                }
            }

            if (wrapper == "timeout")
            {
                next++;
            }

            while (wrapper is "env" or "sudo" && next < words.Count && Assignment(words[next].Text))
            {
                next++;
            }

            if (next >= words.Count)
            {
                break;
            }

            at = next;
        }

        return at;

        static bool Assignment(string value) => value.IndexOf('=', StringComparison.Ordinal) is > 0 and var equals
            && EnvConvention.IsValidKey(value[..equals], out _);
    }

    // A script owns everything after its name, even a later command option or another file.
    private static (int? Body, bool Unreadable) ShellCommand(List<Word> words, int start, Shell shell)
    {
        for (var i = start; i < words.Count; i++)
        {
            var option = words[i].Text;
            if (shell == Shell.Cmd && option.Equals("/c", StringComparison.OrdinalIgnoreCase))
            {
                return (i + 1, false);
            }

            if (shell == Shell.PowerShell)
            {
                var flag = option.ToLowerInvariant();
                if (flag is "-c" or "-command")
                {
                    return (i + 1, false);
                }

                if (flag == "-ec" || (flag.Length > 1 && "-encodedcommand".StartsWith(flag, StringComparison.Ordinal)))
                {
                    return (null, true);
                }

                if (flag is "-file" or "-f")
                {
                    return (null, i + 1 >= words.Count || EnvFile(words[i + 1]));
                }
            }

            if (shell is Shell.Sh or Shell.Fish)
            {
                if (option == "--")
                {
                    return (null, i + 1 < words.Count && EnvFile(words[i + 1]));
                }

                if (option.Length < 2 || option[0] is not ('-' or '+'))
                {
                    return (null, EnvFile(words[i]));
                }

                if (option is "-o" or "-O" or "+o" or "+O" or "--init-file" or "--rcfile")
                {
                    i++;
                    if (i >= words.Count || (option is "--init-file" or "--rcfile" && EnvFile(words[i])))
                    {
                        return (null, true);
                    }

                    continue;
                }

                if (option == "--command" || (option[0] == '-' && option[1] != '-' && option.Contains('c', StringComparison.Ordinal)))
                {
                    return (i + 1, false);
                }
            }
        }

        return (null, false);
    }

    private static List<Letter> Joined(List<Word> words, int start)
    {
        List<Letter> line = [];
        for (var i = start; i < words.Count; i++)
        {
            var next = words[i].Spelling;
            if (line.Count > 0 && next.Count > 0)
            {
                line.Add(new(' ', line[^1].End, next[0].Start));
            }

            line.AddRange(next);
        }

        return line;
    }
}
