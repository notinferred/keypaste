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

    // What each program does with a value it is handed.
    private static readonly Dictionary<string, CommandEffect> _withValue = new (CommandEffect Effect, string Programs)[]
    {
        (CommandEffect.Shows, "cat tac less more head tail bat nl grep egrep rg ag sed awk gawk mawk nawk cut tr sort uniq strings xxd od hexdump base64 "
            + "openssl diff cmp jq yq view type get-content gc select-string findstr"),
        (CommandEffect.Copies, "cp mv dd tee rsync install ln tar zip gzip 7z copy xcopy robocopy copy-item move-item set-content out-file tee-object "
            + "pbcopy xclip xsel wl-copy clip set-clipboard git code vim vi nano emacs notepad open"),
        (CommandEffect.Sends, "curl wget nc netcat ncat scp sftp ftp ssh telnet invoke-webrequest iwr invoke-restmethod irm gh aws"),
    }.SelectMany(each => Names(each.Programs), (each, program) => (program, each.Effect)).ToDictionary(StringComparer.Ordinal);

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

    private sealed partial class Reader(IReadOnlyCollection<string> names, int length)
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

        internal bool Command(List<Word> words, Range range, Shell shell, int depth, Reference piped = Reference.None, bool writes = false, bool readsFile = false)
        {
            var (at, carried) = ProgramAt(words, shell);

            if (Failed)
            {
                return false;
            }

            Assign(words, at, shell);
            readsFile |= piped == Reference.Given;

            if (carried is not null)
            {
                return ReadLine(carried.Spelling, Shell.Sh);
            }

            if (at == words.Count)
            {
                var onlyRedirects = readsFile && writes ? CommandEffect.Copies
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
                var (command, unreadable) = ShellCommand(words, at + 1, interpreter, piped != Reference.None);
                if (command is not { } body)
                {
                    return Mark(unreadable || readsFile ? CommandEffect.CantTell : CommandEffect.Uses);
                }

                if (body >= words.Count || (interpreter == Shell.PowerShell && words[body].Text == "-"))
                {
                    return Mark(CommandEffect.CantTell);
                }

                var line = interpreter is Shell.Cmd or Shell.PowerShell && body + 1 < words.Count ? Joined(words, body) : words[body].Spelling;
                return ReadLine(line, interpreter);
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

            if (name is "" or "-" || words[at].Variable != Reference.None || Inline(name, words, at + 1, this, piped != Reference.None))
            {
                return Mark(CommandEffect.CantTell);
            }

            var carries = readsFile;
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
                _ when _withValue.TryGetValue(name, out var known) => carries ? known : variable == Reference.Other ? CommandEffect.CantTell : CommandEffect.Uses,
                _ => CommandEffect.Uses,
            };

            var output = effect == CommandEffect.Shows || (carries && name is "tee" or "tee-object");
            if (writes && output)
            {
                effect = CommandEffect.Copies;
            }

            return Mark(effect, !writes && output);

            bool ReadLine(List<Letter> line, Shell by) =>
                new ShellLine(this, line, by).Read(depth + 1, piped: readsFile ? Reference.Given : piped, writes: writes);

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
        if (name.EndsWith(".exe", StringComparison.Ordinal) || name.EndsWith(".cmd", StringComparison.Ordinal))
        {
            name = name[..^4];
        }

        // npx can be told a version, as in "node@22".
        name = name.AsSpan().LastIndexOf('@') is > 0 and var version ? name[..version] : name;

        return name.StartsWith("python", StringComparison.Ordinal) && !name.AsSpan(6).ContainsAnyExcept(_version) ? "python" : name;
    }

    // A script owns everything after its name, even a later command option or another file.
    private static (int? Body, bool Unreadable) ShellCommand(List<Word> words, int start, Shell shell, bool piped)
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
                if (option is "--" or "-")
                {
                    return (null, i + 1 < words.Count ? IsUnreadable(words[i + 1]) : piped);
                }

                if (option.Length < 2 || option[0] is not ('-' or '+'))
                {
                    return (null, IsUnreadable(words[i]));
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

                if (piped && option[0] == '-' && option[1] != '-' && option.Contains('s', StringComparison.Ordinal))
                {
                    return (null, true);
                }
            }
        }

        // With no script to run, it runs what it is piped.
        return (null, piped && !(shell == Shell.PowerShell && words.Skip(start).Any(word => word.Text.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase))));

        bool IsUnreadable(Word script) => EnvFile(script) || (piped && IsInput(script));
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
