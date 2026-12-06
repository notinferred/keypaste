using Xunit;

namespace Keypaste.Processes.Tests;

/// <summary>
/// The shell hook in real interactive zsh and bash, and fish and pwsh where installed, each on a terminal script(1) gives
/// it, loading through the app's own approver as tests/Keypaste.AppDriver holds it: a sealed folder's dev stage loads on
/// entering and unloads on leaving and on lock, earlier values come back, <c>keypaste stage</c> switches the terminal's stage,
/// which it keeps as it leaves and comes back, a <c>-c</c> shell never loads, a run there takes the stage chosen, and neither
/// tracing, history nor the temporary directory shows a value (T-65); a folder's sealed file loads only once
/// the folder is allowed, and not at all once edited after sealing (T-76).
/// KEYPASTE_SHELLS=required makes a missing zsh or bash a failure rather than a skip, for a runner that has both.
/// </summary>
[Trait("Level", "Process")]
public sealed class ShellHookTests : IDisposable
{
    private const string _dev = "sk_dev_'quoted' \"double\" $(touch pwned) `id` 100%";
    private const string _staging = "sk_staging_value_7c1e";
    private const string _earlier = "earlier-value";

    private readonly Workspace _workspace = new();
    // A short physical path: the approver's pipe lives under it, and a socket's path has at most 104 characters on macOS,
    // whose /tmp is a link the shell's working directory resolves.
    private readonly string _root = Directory.CreateDirectory(
        Path.Combine(OperatingSystem.IsMacOS() ? "/private/tmp" : "/tmp", "kph-" + Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(4)))).FullName;
    private readonly string _folder;
    private readonly string _temporary;

    public ShellHookTests()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "script(1) gives these shells a terminal; verify-shell-hook.ps1 covers Windows.");

        _folder = Path.Combine(_root, "acme");
        Directory.CreateDirectory(Path.Combine(_folder, "sub"));
        _temporary = Directory.CreateDirectory(Path.Combine(_root, "t")).FullName;

        _workspace.Keypaste("project", Workspace.Master, _dev, "set", "acme", "KP_SECRET", "--vault", _workspace.Vault);
        _workspace.Keypaste("project", Workspace.Master, _staging, "set", "--stage", "staging", "acme", "KP_SECRET", "--vault", _workspace.Vault);

        // The folder's sealed file and this computer's Yes, as `keypaste project use` writes them.
        using var use = RunningProcess.Start(Built.Keypaste, Environment(), _folder, ["project", "use", "acme", "--yes", "--vault", _workspace.Vault]);
        use.Send(Workspace.Master);
        use.CloseInput();
        Assert.True(use.WaitForExit() == 0, $"keypaste project use failed: {string.Join('\n', use.Error)}");
    }

    public void Dispose()
    {
        _workspace.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    public static TheoryData<string> Shells => new() { "zsh", "bash", "fish" };

    [Theory]
    [MemberData(nameof(Shells))]
    public void A_sealed_folder_loads_on_entering_and_unloads_on_leaving_and_on_lock(string shell)
    {
        var program = Installed(shell);
        using var held = HeldApp.Hold(_workspace.Vault, Environment(), "--approving-prompt");
        var before = Directory.GetFiles(_temporary).ToHashSet();
        using var session = HookedShell.Start(shell, program, Environment(), _root);

        session.Run($"export KP_SECRET={_earlier}");
        session.Run($"cd {_folder}/sub");
        Assert.Equal(_dev, session.Value());

        // An AI agent's command line tool starts without the loaded names, and the shell has them again afterwards.
        session.Run("claude");
        session.Saw("^AGENT<>");
        Assert.Equal(_dev, session.Value());

        session.Run(shell == "fish" ? "set fish_trace 1" : "set -x");
        session.Run("cd ..");
        session.Run(shell == "fish" ? "set -e fish_trace" : "set +x");
        Assert.Equal(_dev, session.Value());

        session.Run("keypaste stage staging");
        Assert.Equal(_staging, session.Value());

        // The hook's keypaste function tells a run the stage chosen in this terminal, which the folder's sealed file loads;
        // what the approver then asks is RunSessionTests'.
        session.Run("keypaste run -- true");
        session.Saw("keypaste run: asking the keypaste app .+'s .env.keypaste, stage 'staging'");

        held.Act("lock");
        session.Run("true");
        Assert.Equal(_earlier, session.Value());

        held.Act("unlock");
        session.Run("true");
        Assert.Equal(_staging, session.Value());

        session.Run("cd /");
        Assert.Equal(_earlier, session.Value());

        // No folder keeps a stage: the terminal keeps the one it chose, and returning reloads it under the allow.
        session.Run($"cd {_folder}");
        Assert.Equal(_staging, session.Value());
        session.Run("cd /");
        session.Run($"cd {_folder}");
        Assert.Equal(_staging, session.Value());

        var transcript = session.Exit();

        // Asked for dev, for staging, and for staging again after the lock; each return to the folder reloads under the allow.
        Assert.Equal(3, held.Driver.Output.Count(line => line.StartsWith("shell-asking project=acme", StringComparison.Ordinal)));

        foreach (var line in transcript.Where(line => line.Contains(_dev, StringComparison.Ordinal) || line.Contains(_staging, StringComparison.Ordinal)))
        {
            Assert.StartsWith(HookedShell.ValueMark, line.TrimStart(), StringComparison.Ordinal);
        }

        Assert.Equal(before, Directory.GetFiles(_temporary).ToHashSet());
        Assert.False(File.Exists(Path.Combine(_folder, "pwned")));

        foreach (var history in Directory.GetFiles(Path.Combine(_root, "home"), "*", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(history);
            Assert.DoesNotContain("sk_dev_", text, StringComparison.Ordinal);
            Assert.DoesNotContain(_staging, text, StringComparison.Ordinal);
        }
    }

    // A folder's sealed file is on the injection path: the app verifies its bytes, asks Allow this folder once, then the load.
    [Theory]
    [MemberData(nameof(Shells))]
    public void A_folder_with_a_sealed_file_loads_its_stage_once_the_folder_is_allowed(string shell)
    {
        var program = Installed(shell);
        var folder = SealedFolder();
        using var held = HeldApp.Hold(_workspace.Vault, Environment(), "--approving-prompt");
        using var session = HookedShell.Start(shell, program, Environment(), _root);

        session.Run($"cd {folder}");
        Assert.Equal(_dev, session.Value());

        session.Run("keypaste stage staging");
        Assert.Equal(_staging, session.Value());

        // The terminal keeps the stage it chose as it leaves and comes back.
        session.Run("cd /");
        Assert.Equal(string.Empty, session.Value());
        session.Run($"cd {folder}");
        Assert.Equal(_staging, session.Value());
        session.Exit();

        // The folder is asked about once and kept; dev and staging are each asked, and the return to the folder reloads under the allow.
        Assert.Equal(1, held.Driver.Output.Count(line => line.StartsWith("folder-asking project=acme", StringComparison.Ordinal)));
        Assert.Equal(2, held.Driver.Output.Count(line => line.StartsWith("shell-asking project=acme", StringComparison.Ordinal)));
        Assert.DoesNotContain(held.Driver.Output, line => line.StartsWith("seal-asking", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Shells))]
    public void A_sealed_file_edited_after_sealing_loads_nothing(string shell)
    {
        var program = Installed(shell);
        var folder = SealedFolder();
        // A line added above the seal, as an edit in the repository would, so the frame still reads and only the seal fails.
        var file = Path.Combine(folder, ".env.keypaste");
        var lines = File.ReadAllLines(file).ToList();
        lines.Insert(1, "EXTRA=kp://acme/KP_SECRET");
        File.WriteAllText(file, string.Join('\n', lines) + "\n");
        using var held = HeldApp.Hold(_workspace.Vault, Environment(), "--approving-prompt");
        using var session = HookedShell.Start(shell, program, Environment(), _root);

        session.Run($"cd {folder}");
        Assert.Equal(string.Empty, session.Value());
        session.Exit();

        Assert.Contains(held.Driver.Output, line => line.StartsWith("seal-asking project=acme", StringComparison.Ordinal));
        Assert.DoesNotContain(held.Driver.Output, line => line.StartsWith("folder-asking", StringComparison.Ordinal));
        Assert.DoesNotContain(held.Driver.Output, line => line.StartsWith("shell-asking", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Shells))]
    public void A_shell_run_with_c_never_loads(string shell)
    {
        var program = Installed(shell);
        using var held = HeldApp.Hold(_workspace.Vault, Environment(), "--approving-prompt");

        var output = HookedShell.RunCommand(shell, program, Environment(), _root, $"cd {_folder}; printf '%s<%s>\\n' {HookedShell.ValueMark} \"$KP_SECRET\"");

        Assert.Contains($"{HookedShell.ValueMark}<>", output, StringComparison.Ordinal);
        Assert.DoesNotContain(held.Driver.Output, line => line.StartsWith("shell-asking", StringComparison.Ordinal));
    }

    private Dictionary<string, string> Environment()
    {
        var environment = _workspace.Environment;
        environment["TMPDIR"] = _temporary;
        environment["KEYPASTE_VAULT"] = _workspace.Vault;
        environment["HOME"] = Directory.CreateDirectory(Path.Combine(_root, "home")).FullName;
        var tools = Directory.CreateDirectory(Path.Combine(_root, "bin")).FullName;
        var agent = Path.Combine(tools, "claude");
        File.WriteAllText(agent, "#!/bin/sh\nprintf 'AGENT<%s>\\n' \"${KP_SECRET-}\"\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(agent, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        environment["PATH"] = string.Join(Path.PathSeparator, tools, Path.GetDirectoryName(Built.Keypaste), System.Environment.GetEnvironmentVariable("PATH"));

        // The hook refuses a terminal an AI agent runs, and these tests may run under one.
        environment["CLAUDECODE"] = string.Empty;
        environment["CODEX_SANDBOX"] = string.Empty;
        return environment;
    }

    /// <summary>A folder no earlier run allowed, holding acme's sealed .env.keypaste, as <c>project export</c> writes it.</summary>
    private string SealedFolder()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "sealed")).FullName;
        using var export = RunningProcess.Start(Built.Keypaste, _workspace.Environment, folder, ["project", "export", "acme", "--vault", _workspace.Vault]);
        export.Send(Workspace.Master);
        export.CloseInput();
        Assert.True(export.WaitForExit() == 0, $"keypaste project export failed: {string.Join('\n', export.Error)}");
        File.WriteAllText(Path.Combine(folder, ".env.keypaste"), string.Join('\n', export.Output) + "\n");
        return folder;
    }

    private static string Installed(string shell)
    {
        var found = (System.Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(directory => Path.Combine(directory, shell))
            .FirstOrDefault(File.Exists);

        if (found is null && shell is "zsh" or "bash" && System.Environment.GetEnvironmentVariable("KEYPASTE_SHELLS") == "required")
        {
            throw new InvalidOperationException($"{shell} was not found, and KEYPASTE_SHELLS requires zsh and bash.");
        }

        Assert.SkipWhen(found is null, $"{shell} is not installed here");
        return found!;
    }

    /// <summary>An interactive shell with the hook installed, on the terminal script(1) gives it, typed into a line at a time.</summary>
    private sealed class HookedShell : IDisposable
    {
        /// <summary>What a printed value starts with, which no line keypaste or the shell prints does.</summary>
        internal const string ValueMark = "VALUE-MARK";

        private readonly RunningProcess _script;
        private int _marks;

        private HookedShell(RunningProcess script) => _script = script;

        internal static HookedShell Start(string shell, string program, Dictionary<string, string> environment, string root)
        {
            var session = new HookedShell(RunningProcess.Start("/usr/bin/script", environment, root, Script(Interactive(shell, program, environment, root))));
            session.Run("true");
            return session;
        }

        /// <summary>Runs one command line in a <c>-c</c> shell that reads the same startup file, and returns what it printed.</summary>
        internal static string RunCommand(string shell, string program, Dictionary<string, string> environment, string root, string command)
        {
            string[] line = [.. Interactive(shell, program, environment, root), "-c", command];
            using var script = RunningProcess.Start("/usr/bin/script", environment, root, Script(line));
            script.CloseInput();
            script.WaitForExit();
            return string.Join('\n', script.Output);
        }

        /// <summary>Types a line and waits until the shell has run it and drawn its next prompt.</summary>
        internal void Run(string line)
        {
            _marks++;
            _script.Send(line);

            // Typed as printf's arguments, so the echo of what was typed never matches what printf prints.
            _script.Send($"printf '%s-%s\\n' MARK {_marks}");
            _script.WaitForOutput($"^MARK-{_marks}\\r?$", within: TimeSpan.FromSeconds(60));
        }

        /// <summary>The loaded variable's value, or empty when it is not set.</summary>
        internal string Value()
        {
            _marks++;
            _script.Send($"printf '%s-{_marks}<%s>\\n' {ValueMark} \"$KP_SECRET\"");
            var line = _script.WaitForOutput($"^{ValueMark}-{_marks}<", within: TimeSpan.FromSeconds(60));
            return line[(line.IndexOf('<', StringComparison.Ordinal) + 1)..line.LastIndexOf('>')];
        }

        /// <summary>Waits for a line the shell printed.</summary>
        internal void Saw(string pattern) => _script.WaitForOutput(pattern);

        internal IReadOnlyList<string> Exit()
        {
            _script.Send("exit");
            _script.CloseInput();
            _script.WaitForExit();
            return _script.Output;
        }

        public void Dispose() => _script.Dispose();

        private static string[] Interactive(string shell, string program, Dictionary<string, string> environment, string root)
        {
            var home = environment["HOME"];

            switch (shell)
            {
                case "zsh":
                    environment["ZDOTDIR"] = home;
                    File.WriteAllText(Path.Combine(home, ".zshrc"), "PROMPT='%% '\nHISTFILE=$ZDOTDIR/.zsh_history\nSAVEHIST=100\nHISTSIZE=100\neval \"$(keypaste hook init zsh)\"\n");
                    return [program, "-i"];

                case "bash":
                    environment["HISTFILE"] = Path.Combine(home, ".bash_history");
                    File.WriteAllText(Path.Combine(home, ".bashrc"), "PS1='$ '\neval \"$(keypaste hook init bash)\"\n");
                    return [program, "--noprofile", "--rcfile", Path.Combine(home, ".bashrc"), "-i"];

                default:
                    environment["XDG_CONFIG_HOME"] = Path.Combine(home, ".config");
                    environment["XDG_DATA_HOME"] = Path.Combine(home, ".local", "share");
                    Directory.CreateDirectory(Path.Combine(home, ".config", "fish"));
                    File.WriteAllText(Path.Combine(home, ".config", "fish", "config.fish"), "function fish_greeting; end\nkeypaste hook init fish | source\n");
                    return [program, "-i"];
            }
        }

        /// <summary>script(1)'s arguments for running <paramref name="line"/> on a terminal of its own, as each system spells them.</summary>
        private static string[] Script(string[] line) => OperatingSystem.IsMacOS()
            ? ["-q", "/dev/null", .. line]
            : ["-qfec", string.Join(' ', line.Select(word => "'" + word.Replace("'", "'\\''", StringComparison.Ordinal) + "'")), "/dev/null"];
    }
}
