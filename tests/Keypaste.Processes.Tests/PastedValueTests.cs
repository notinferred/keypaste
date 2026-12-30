using System.Diagnostics;
using System.Text;
using Keypaste.Core.Tests;
using Keypaste.Model;
using Xunit;

namespace Keypaste.Processes.Tests;

/// <summary>
/// The built keypaste asking for a value on a terminal script(1) gives it, with several lines pasted at once: nothing is saved, and
/// nothing of the paste is shown or left for the shell the command returns to, which would run it.
/// </summary>
[Trait("Level", "Process")]
public sealed class PastedValueTests
{
    private const string _master = "pasted-value-master";

    private static string Key { get; } = string.Concat(Enumerable.Range(0, 200).Select(line => $"pasted-line-{line:000}-{new string('A', 50)}\r"));

    [Theory]
    [InlineData("project set shop TLS_KEY", "Value for TLS_KEY: ")]
    [InlineData("set Work/new", "Value: ")]
    [InlineData("set Work/server --field TLS_KEY", "Value for TLS_KEY: ")]
    public void Several_lines_pasted_at_a_value_prompt_save_nothing_and_leave_the_shell_nothing(string command, string prompt)
    {
        using var home = new Home();
        var before = File.ReadAllBytes(home.Vault);
        using var terminal = Terminal.Run(home, $"{command} --vault '{home.Vault}'");
        terminal.WaitFor("Master password: ");
        terminal.Type(_master + "\r");
        terminal.WaitFor(prompt);

        terminal.Type(Key);

        var shown = terminal.ToEnd();
        Assert.Contains("EXIT-1", shown, StringComparison.Ordinal);
        Assert.Contains("--value-file", shown, StringComparison.Ordinal);
        Assert.Contains("LEFT<>", shown, StringComparison.Ordinal);
        Assert.DoesNotContain("pasted-line", shown, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(home.Vault));
    }

    [Fact]
    public void Several_lines_pasted_as_a_new_master_password_make_no_vault()
    {
        using var home = new Home();
        var made = Path.Combine(home.Root, "made.kdbx");
        using var terminal = Terminal.Run(home, $"init '{made}'");
        terminal.WaitFor("New master password: ");

        terminal.Type("same\rsame\rrest\r");

        var shown = terminal.ToEnd();
        Assert.Contains("EXIT-1", shown, StringComparison.Ordinal);
        Assert.Contains("LEFT<>", shown, StringComparison.Ordinal);
        Assert.False(File.Exists(made));
    }

    /// <summary>One line pasted with its line break, <c>CRLF</c> included, is the value, as it is from a pipe or a file.</summary>
    [Theory]
    [InlineData("\r")]
    [InlineData("\r\n")]
    public void One_line_pasted_with_its_line_break_is_saved(string lineBreak)
    {
        using var home = new Home();
        using var terminal = Terminal.Run(home, $"project set shop TOKEN --vault '{home.Vault}'");
        terminal.WaitFor("Master password: ");
        terminal.Type(_master + "\r");
        terminal.WaitFor("Value for TOKEN: ");

        terminal.Type("one-line-token" + lineBreak);

        Assert.Contains("EXIT-0", terminal.ToEnd(), StringComparison.Ordinal);
        using var vault = ClaimedVault.Open(home.Vault, _master);
        Assert.Equal("one-line-token", vault.ReadField(new EntryName("env/shop", "TOKEN"), "TOKEN"));
    }

    /// <summary>A home and a vault with one item, made by the built command.</summary>
    private sealed class Home : IDisposable
    {
        internal Home()
        {
            Assert.SkipWhen(OperatingSystem.IsWindows(), "script(1) gives the command a terminal; ConsoleSecretPromptTests covers the keys everywhere");
            Directory.CreateDirectory(Root);
            Piped($"{_master}\n{_master}\n", "init", Vault);
            Piped($"{_master}\nserver-before\n", "set", "Work/server", "--vault", Vault);
        }

        internal string Root { get; } = Directory.CreateTempSubdirectory("keypaste-paste-").FullName;

        internal string Vault => Path.Combine(Root, "v.kdbx");

        internal Dictionary<string, string> Environment => new() { ["KEYPASTE_HOME"] = Path.Combine(Root, "home"), ["TERM"] = "xterm" };

        public void Dispose() => Directory.Delete(Root, recursive: true);

        private void Piped(string input, params string[] arguments)
        {
            using var run = RunningProcess.Start(Built.Keypaste, Environment, arguments);
            run.Send(input.TrimEnd('\n'));
            run.CloseInput();
            Assert.Equal(0, run.WaitForExit());
        }
    }

    /// <summary>keypaste on a terminal of its own, then the shell it returns to, which prints its exit code and what was left to read.</summary>
    private sealed class Terminal : IDisposable
    {
        private static readonly TimeSpan _wait = TimeSpan.FromSeconds(60);

        private readonly Process _script;
        private readonly StringBuilder _shown = new();
        private readonly Task _reading;

        private Terminal(Process script)
        {
            _script = script;
            _reading = Task.Run(async () =>
            {
                var read = new char[4096];
                int length;

                while ((length = await script.StandardOutput.ReadAsync(read)) > 0)
                {
                    lock (_shown)
                    {
                        _shown.Append(read, 0, length);
                    }
                }
            });
        }

        private string Shown
        {
            get
            {
                lock (_shown)
                {
                    return _shown.ToString();
                }
            }
        }

        public void Dispose()
        {
            if (!_script.HasExited)
            {
                _script.Kill(entireProcessTree: true);
            }

            _script.Dispose();
        }

        internal static Terminal Run(Home home, string command)
        {
            // Read without canonical mode, so an unfinished line left behind is seen too.
            var line = $"'{Built.Keypaste}' {command}; printf 'EXIT-%s\\n' $?; stty -icanon -echo min 0 time 10; printf 'LEFT<%s>\\n' \"$(dd bs=65536 count=1 2>/dev/null)\"";
            var start = new ProcessStartInfo("/usr/bin/script") { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false };

            foreach (var argument in OperatingSystem.IsMacOS()
                ? (string[])["-q", "/dev/null", "/bin/sh", "-c", line]
                : ["-qfec", line, "/dev/null"])
            {
                start.ArgumentList.Add(argument);
            }

            foreach (var (name, value) in home.Environment)
            {
                start.Environment[name] = value;
            }

            return new Terminal(Process.Start(start)!);
        }

        internal void Type(string keys)
        {
            _script.StandardInput.Write(keys);
            _script.StandardInput.Flush();
        }

        internal void WaitFor(string text) =>
            Assert.True(SpinWait.SpinUntil(() => { Thread.Sleep(10); return Shown.Contains(text, StringComparison.Ordinal); }, _wait), $"'{text}' was not shown:\n{Shown}");

        internal string ToEnd()
        {
            WaitFor("LEFT<");
            Assert.True(_script.WaitForExit(_wait) && _reading.Wait(_wait), $"the terminal stayed open:\n{Shown}");
            return Shown;
        }
    }
}
