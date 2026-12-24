using System.Diagnostics;
using System.Text;
using Keypaste.Core.Ipc;
using Keypaste.Core.Shell;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// What the shell hook prints is read back by each shell byte for byte and runs nothing in a value, and the names that
/// change how a shell runs are never loaded (T-65).
/// </summary>
[Trait("Level", "Process")]
public sealed class ShellExportTests : IDisposable
{
    private static readonly HashSet<string> _none = [];

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-shell-export-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    public static TheoryData<string> Adversarial => new()
    {
        "plain",
        string.Empty,
        "it's 'single' quoted",
        "'\\''",
        "\"double\" and \\\" escaped",
        "line one\nline two\r\nline three\n",
        "$(touch pwned-subst)",
        "`touch pwned-backtick`",
        "${HOME} $HOME $$ $? $0 $(( 1 + 1 ))",
        "100% %s %n %PATH% %%",
        "\\ trailing backslash \\",
        "‘typographic’ “quotes” ‚‛ „",
        "!! !$ history",
        "; touch pwned-semicolon && touch pwned-and | cat",
        "-- --state none -n -e",
        "tab\there and bell\u0007 and escape\u001b[31m",
        "émoji 🔑 and 中文",
        "  spaced  ",
        "*?[a-z] ~ globs",
    };

    [Theory]
    [MemberData(nameof(Adversarial))]
    public void Zsh_reads_every_value_back_exactly_and_runs_nothing(string value) =>
        AssertRoundTrip("/bin/zsh", ["-f", "-c"], ShellKind.Zsh, value);

    [Theory]
    [MemberData(nameof(Adversarial))]
    public void Bash_reads_every_value_back_exactly_and_runs_nothing(string value) =>
        AssertRoundTrip("/bin/bash", ["--norc", "--noprofile", "-c"], ShellKind.Bash, value);

    [Theory]
    [MemberData(nameof(Adversarial))]
    public void Fish_reads_every_value_back_exactly_and_runs_nothing(string value) =>
        AssertRoundTrip(Installed("fish"), ["--no-config", "-c"], ShellKind.Fish, value);

    [Theory]
    [MemberData(nameof(Adversarial))]
    public void PowerShell_sets_every_value_from_json_data_exactly(string value)
    {
        var pwsh = Installed(OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh");
        var json = ShellExport.Script(ShellKind.PowerShell, [], [new EnvVariable("KP_VALUE", value)], HookState.Empty, _none);

        Assert.DoesNotContain("'", json, StringComparison.Ordinal);
        Assert.True(json.All(char.IsAscii), "the JSON line is ASCII whatever the console's code page");

        // The hook's own way of applying it: ConvertFrom-Json and SetEnvironmentVariable, never Invoke-Expression.
        const string apply =
            "$data = [Console]::In.ReadToEnd() | ConvertFrom-Json; "
            + "foreach ($pair in $data.set) { [Environment]::SetEnvironmentVariable($pair.n, $pair.v, 'Process') }; "
            + "[Console]::Out.Write([Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes([string][Environment]::GetEnvironmentVariable('KP_VALUE', 'Process'))))";

        var output = Run(pwsh, ["-NoProfile", "-NonInteractive", "-Command", apply], json);

        Assert.Equal(value, Encoding.UTF8.GetString(Convert.FromBase64String(output.Trim())));
        Assert.Empty(Directory.GetFiles(_directory));
    }

    [Theory]
    [InlineData(ShellKind.Zsh)]
    [InlineData(ShellKind.Bash)]
    [InlineData(ShellKind.Fish)]
    [InlineData(ShellKind.PowerShell)]
    public void A_value_holding_NUL_is_refused_never_cut_short(ShellKind shell)
    {
        var loaded = ShellExport.Admit([new EnvVariable("TOKEN", "before\0after"), new EnvVariable("OTHER", "ok")], out var refused);

        Assert.Equal(["OTHER"], loaded.Select(variable => variable.Key));
        Assert.Equal("TOKEN", Assert.Single(refused).Name);
        Assert.Contains("NUL", refused[0].Why, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => ShellExport.Script(shell, [], [new EnvVariable("TOKEN", "before\0after")], HookState.Empty, _none));
    }

    public static TheoryData<string> Refused => new(
        [.. ShellExport.RefusedNames, "path", "Path", "home", "ifs", "LD_PRELOAD", "LD_LIBRARY_PATH", "DYLD_INSERT_LIBRARIES",
         "fish_function_path", "FISH_greeting", "KEYPASTE_VAULT", "KEYPASTE_HOME", "keypaste_hook",
         "1ABC", "A-B", "A B", "A;touch x", "A$(id)", "", "A=B", "Ä"]);

    [Theory]
    [MemberData(nameof(Refused))]
    public void Every_refused_name_is_refused_named_and_never_printed(string name)
    {
        var loaded = ShellExport.Admit([new EnvVariable(name, "sk_live_refused")], out var refused);

        Assert.Empty(loaded);
        Assert.Equal(name, Assert.Single(refused).Name);
        Assert.NotEmpty(refused[0].Why);

        foreach (var shell in new[] { ShellKind.Zsh, ShellKind.Bash, ShellKind.Fish, ShellKind.PowerShell })
        {
            Assert.Throws<ArgumentException>(() => ShellExport.Script(shell, [], [new EnvVariable(name, "sk_live_refused")], HookState.Empty, _none));
            Assert.Throws<ArgumentException>(() => ShellExport.Script(shell, [name], [], HookState.Empty, _none));
        }
    }

    [Theory]
    [InlineData("PS1")]
    [InlineData("PS4")]
    [InlineData("PROMPT_COMMAND")]
    [InlineData("BASH_ENV")]
    [InlineData("ENV")]
    [InlineData("ZDOTDIR")]
    [InlineData("NODE_OPTIONS")]
    [InlineData("PSModulePath")]
    [InlineData("SHELL")]
    [InlineData("RPROMPT")]
    [InlineData("PROMPT")]
    public void The_named_shell_variables_are_in_the_list(string name) => Assert.True(ShellExport.IsRefused(name, out _));

    [Theory]
    [InlineData("API_TOKEN")]
    [InlineData("DATABASE_URL")]
    [InlineData("_PRIVATE")]
    [InlineData("AWS_SECRET_ACCESS_KEY")]
    [InlineData("PATHS")]
    [InlineData("HOMEBREW_TOKEN")]
    [InlineData("database_url")]
    [InlineData("_private_key")]
    public void Ordinary_names_load(string name) => Assert.False(ShellExport.IsRefused(name, out _));

    [Fact]
    public void Posix_output_has_no_here_document_or_here_string()
    {
        var script = ShellExport.Script(ShellKind.Bash, ["OLD"], [new EnvVariable("NEW", "<<EOF\nx\nEOF")], HookState.Empty, _none);

        Assert.DoesNotContain("<<", script.Replace(ShellExport.PosixQuoted("<<EOF\nx\nEOF"), string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/bin/zsh", "-f")]
    [InlineData("/bin/bash", "--norc")]
    public void Unloading_restores_an_earlier_value_and_unsets_a_new_one(string program, string flag)
    {
        var shell = program.EndsWith("zsh", StringComparison.Ordinal) ? ShellKind.Zsh : ShellKind.Bash;
        HashSet<string> exported = ["HAD"];
        var load = ShellExport.Script(shell, [], [new EnvVariable("HAD", "loaded"), new EnvVariable("LOCAL", "loaded"), new EnvVariable("NEW", "loaded")], HookState.Empty, exported);
        var unload = ShellExport.Script(shell, ["HAD", "LOCAL", "NEW"], [], HookState.Empty, exported);
        const string shown = "printf '%s|%s|%s|' \"$HAD\" \"$LOCAL\" \"${NEW-unset}\"; /usr/bin/env | /usr/bin/grep -c '^LOCAL='; ";

        var output = Run(program, [flag, "-c", $"export HAD=earlier\nLOCAL=mine\n{load}{shown}\n{unload}{shown}\n/usr/bin/env | /usr/bin/grep -c EARLIER || true"], null);

        Assert.Equal(["loaded|loaded|loaded|1", "earlier|mine|unset|0", "0"], output.Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public void Undoing_the_hook_puts_back_what_was_there_before_it_and_keeps_the_rest()
    {
        var state = new HookState { Loaded = ["HAD", "NEW"], Shell = "zsh:4711" };

        var before = HookState.Undone(new Dictionary<string, string>
        {
            ["HAD"] = "dev",
            ["KEYPASTE_EARLIER_HAD"] = "mine",
            ["NEW"] = "dev",
            ["OTHER"] = "kept",
            [HookState.EnvironmentVariable] = state.Encode(),
        });

        Assert.Equal([("HAD", "mine"), ("OTHER", "kept")], before.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => (pair.Key, pair.Value)));
    }

    [Fact]
    public void State_round_trips_names_only_and_reads_anything_else_as_empty()
    {
        var state = new HookState { Folder = "/w/acme", Vault = "/v.kdbx", Project = "acme", Stage = "dev", Loaded = ["A", "B"], Declined = true };
        var encoded = state.Encode();

        Assert.Matches("^v1\\.[A-Za-z0-9_-]+$", encoded);
        var read = HookState.Parse(encoded);
        Assert.Equal(["A", "B"], read.Loaded);
        Assert.Equal(("/w/acme", "acme", "dev", true), (read.Folder, read.Project, read.Stage, read.Declined));

        Assert.Same(HookState.Empty, HookState.Parse(HookState.None));
        Assert.Same(HookState.Empty, HookState.Parse("v1.!!!"));
        Assert.Same(HookState.Empty, HookState.Parse(null));
        Assert.Empty(HookState.Parse(new HookState { Loaded = ["PATH", "A;rm"] }.Encode()).Loaded);
    }

    private void AssertRoundTrip(string program, string[] flags, ShellKind shell, string value)
    {
        var script = ShellExport.Script(shell, [], [new EnvVariable("KP_VALUE", value)], HookState.Empty, _none);
        var output = Run(program, [.. flags, script + "printf %s \"$KP_VALUE\""], null);

        Assert.Equal(value, output);
        Assert.Empty(Directory.GetFiles(_directory));
    }

    private static string Installed(string name)
    {
        var found = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(directory => Path.Combine(directory, name))
            .FirstOrDefault(File.Exists);

        Assert.SkipWhen(found is null, $"{name} is not installed here");
        return found!;
    }

    private string Run(string program, string[] arguments, string? input)
    {
        Assert.SkipUnless(File.Exists(program), $"{program} is not here");

        var start = new ProcessStartInfo(program)
        {
            WorkingDirectory = _directory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardInputEncoding = new UTF8Encoding(false),
        };

        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        // The test host's own runtime would otherwise be the one a .NET shell such as pwsh starts on.
        foreach (var name in start.Environment.Keys.Where(name => name.StartsWith("DOTNET_", StringComparison.Ordinal)).ToList())
        {
            start.Environment.Remove(name);
        }

        using var process = Process.Start(start)!;
        process.StandardInput.Write(input ?? string.Empty);
        process.StandardInput.Close();
        var error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        var output = process.StandardOutput.ReadToEnd();
        Assert.True(process.WaitForExit(TimeSpan.FromSeconds(30)), $"{program} did not finish");
        Assert.True(process.ExitCode == 0, $"{program} exited {process.ExitCode}: {error.Result}");
        return output;
    }
}
