using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Keypaste.Cli.Prompting;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// A value is saved whole or not at all, with the vault opened here and with the app holding it: lines piped beyond what a verb
/// reads write nothing, and <c>--value-file</c> gives a value of several lines as the file holds it. Input is piped as bytes
/// through the real prompt, and what was saved is read back from the vault's file.
/// </summary>
[Trait("Level", "Integration")]
public sealed class WholeValueTests : IDisposable
{
    private const string _master = "whole-value-master";
    private const string _heldText = "One line";

    private readonly CliHarness _harness = new();
    private readonly string _pipe = "keypaste-tests-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));

    public WholeValueTests()
    {
        _harness.SeedVault(_master, ("Work/server", "server-before"));

        using (var vault = ClaimedVault.Open(_harness.VaultPath, _master))
        {
            vault.SetFields(new EntryName("Work", "server"), [new FieldWrite(_heldText, "text-before", Type: FieldType.Text)]);
            vault.Save();
        }

        // Set by the command, so the vault holds today's shapes and opening it saves no upgrade of its own.
        _harness.Prompt.Enqueue(_master, "deploy-before");
        _harness.AssertExit(ExitCode.Success, _harness.Run("project", "set", "shop", "DEPLOY_KEY", "--vault", _harness.VaultPath));

        _harness.Environment[ApproverEndpoint.EnvironmentVariable] = _pipe;
        _harness.Environment[KeypasteHome.EnvironmentVariable] = _harness.Directory;
    }

    public void Dispose() => _harness.Dispose();

    /// <summary>A made-up key of 200 lines, no two alike, so a cut or reordered one never compares equal.</summary>
    private static string Key(string lineBreak = "\n") => string.Concat(
        Enumerable.Range(0, 200).Select(line => (line switch
        {
            0 => "-----BEGIN " + "PRIVATE KEY-----",
            199 => "-----END " + "PRIVATE KEY-----",
            _ => $"{line:000}+/{new string('A', 59)}",
        }) + lineBreak));

    /// <summary>Every way a value is written, with the app open and with it closed.</summary>
    public static TheoryData<string, bool> Writes()
    {
        var data = new TheoryData<string, bool>();

        foreach (var write in new[] { "set new", "set", "set --field", "set new --username", "set --username", "project set new", "project set" })
        {
            data.Add(write, true);
            data.Add(write, false);
        }

        return data;
    }

    private static string[] Verb(string write) => write switch
    {
        "set new" => ["set", "Work/new"],
        "set" => ["set", "Work/server"],
        "set --field" => ["set", "Work/server", "--field", "TLS_KEY"],
        "set new --username" => ["set", "Work/new", "--username", "alex"],
        "set --username" => ["set", "Work/server", "--username", "alex"],
        "project set new" => ["project", "set", "shop", "TLS_KEY"],
        "project set" => ["project", "set", "shop", "DEPLOY_KEY"],
        _ => throw new ArgumentOutOfRangeException(nameof(write), write, null),
    };

    private string? Saved(string write)
    {
        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);

        return write switch
        {
            "set new" or "set new --username" => vault.Find(new EntryName("Work", "new"))?.Password,
            "set" or "set --username" => vault.Find(new EntryName("Work", "server"))!.Password,
            "set --field" => Field(vault, "TLS_KEY"),
            "project set new" => Variable(vault, "TLS_KEY"),
            _ => Variable(vault, "DEPLOY_KEY"),
        };
    }

    private static string? Field(Vault vault, string name) => vault.ReadField(new EntryName("Work", "server"), name);

    private static string? Variable(Vault vault, string key) =>
        vault.ReadEntries().Where(entry => entry.GroupPath == "env/shop")
            .Select(entry => vault.ReadField(EntryName.Of(entry), key)).OfType<string>().SingleOrDefault();

    private string FileOf(byte[] bytes, string name = "value.txt")
    {
        var path = Path.Combine(_harness.Directory, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private string FileOf(string text) => FileOf(Encoding.UTF8.GetBytes(text));

    private void Pipe(Stream stdin) => _harness.Input = new ConsoleSecretPrompt(
        _harness.Stderr, () => throw new InvalidOperationException("a piped run read a key"), () => true, stdin);

    /// <summary>Runs a verb with <paramref name="piped"/> on its standard input, after the master password when nothing holds the vault.</summary>
    /// <returns>The exit code, and what the person was asked.</returns>
    private Task<(int Exit, IReadOnlyList<string> Asked)> RunAsync(bool appOpen, string piped, params string[] args) =>
        RunAsync(appOpen, Encoding.UTF8.GetBytes(piped), args);

    private Task<(int Exit, IReadOnlyList<string> Asked)> RunAsync(bool appOpen, byte[] piped, params string[] args)
    {
        Pipe(new MemoryStream([.. Encoding.UTF8.GetBytes(appOpen ? string.Empty : _master + "\n"), .. piped]));
        return OnInputAsync(appOpen, args);
    }

    /// <summary>Runs a verb on the input a test piped itself.</summary>
    private async Task<(int Exit, IReadOnlyList<string> Asked)> OnInputAsync(bool appOpen, params string[] args)
    {
        string[] whole = [.. args, "--vault", _harness.VaultPath];
        _harness.ResetOutput();

        if (!appOpen)
        {
            return (_harness.Run(whole), []);
        }

        await using var owner = UnlockedOwner.Start(_harness, _pipe, _master, ApprovalAnswer.ApprovedOnce);
        Assert.True(VaultClaim.TryAcquire(_harness.Directory, _harness.VaultPath, OwnerKind.DesktopApp, out var claim, out var refusal), refusal);

        using (claim)
        {
            var exit = _harness.Run(whole);
            Assert.DoesNotContain(owner.AuditLines(), line => line.Contains("PRIVATE KEY", StringComparison.Ordinal) || line.Contains("+/AAAA", StringComparison.Ordinal));
            return (exit, owner.Channel.LastEdit is { } edit ? [edit.Item, .. edit.Changes] : []);
        }
    }

    private void AssertSaysNothingOfTheKey(IEnumerable<string> asked)
    {
        foreach (var said in asked.Append(_harness.Out).Append(_harness.Err))
        {
            Assert.DoesNotContain("PRIVATE KEY", said, StringComparison.Ordinal);
            Assert.DoesNotContain("+/AAAA", said, StringComparison.Ordinal);
        }
    }

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task Several_lines_piped_write_nothing_and_name_the_file_option(string write, bool appOpen)
    {
        var before = File.ReadAllBytes(_harness.VaultPath);
        string[] args = write.EndsWith("--username", StringComparison.Ordinal) ? [.. Verb(write), "--password"] : Verb(write);

        var (exit, asked) = await RunAsync(appOpen, Key(), args);

        _harness.AssertExit(ExitCode.UsageError, exit);
        Assert.Empty(asked);
        Assert.Contains("stdin held more lines than this command reads", _harness.Err, StringComparison.Ordinal);
        Assert.Contains("--value-file", _harness.Err, StringComparison.Ordinal);
        Assert.Empty(_harness.Out);
        AssertSaysNothingOfTheKey(asked);
        Assert.Equal(before, File.ReadAllBytes(_harness.VaultPath));
    }

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task A_key_file_is_saved_byte_for_byte_and_shown_to_nobody(string write, bool appOpen)
    {
        var file = FileOf(Key());

        var (exit, asked) = await RunAsync(appOpen, string.Empty, [.. Verb(write), "--value-file", file, "--json"]);

        _harness.AssertExit(ExitCode.Success, exit);
        Assert.Equal(Key(), Saved(write));
        Assert.Equal(appOpen, asked.Count > 0);
        AssertSaysNothingOfTheKey(asked);
        using var done = JsonDocument.Parse(_harness.Out);
        Assert.False(string.IsNullOrEmpty(done.RootElement.GetProperty("outcome").GetString()), _harness.Out);
        Assert.Equal(Key(), File.ReadAllText(file));
    }

    [Theory]
    [InlineData("tok-1", "tok-1")]
    [InlineData("tok-1\n", "tok-1")]
    [InlineData("tok-1\r\n", "tok-1")]
    [InlineData("\uFEFFtok-1\r\n", "tok-1")]
    [InlineData("  tok\t1 \n", "  tok\t1 ")]
    [InlineData("pässwörd-é中-😀\n", "pässwörd-é中-😀")]
    [InlineData("first\nsecond", "first\nsecond")]
    [InlineData("first\nsecond\n", "first\nsecond\n")]
    [InlineData("first\r\nsecond\r\n", "first\r\nsecond\r\n")]
    [InlineData("\uFEFFfirst\nsecond\n", "first\nsecond\n")]
    [InlineData("tok-1\n\n", "tok-1\n\n")]
    public async Task A_file_is_the_value_whole_but_for_the_line_break_after_a_single_line(string held, string saved)
    {
        foreach (var appOpen in new[] { true, false })
        {
            foreach (var write in new[] { "set", "set --field", "project set" })
            {
                var (exit, _) = await RunAsync(appOpen, string.Empty, [.. Verb(write), "--value-file", FileOf(held)]);

                _harness.AssertExit(ExitCode.Success, exit);
                Assert.Equal(saved, Saved(write));
            }
        }
    }

    public static TheoryData<string, byte[], string, bool> Refused()
    {
        var data = new TheoryData<string, byte[], string, bool>();

        foreach (var appOpen in new[] { true, false })
        {
            data.Add("empty", [], "holds no value", appOpen);
            data.Add("a line break", "\n"u8.ToArray(), "holds no value", appOpen);
            data.Add("only a byte order mark", [0xEF, 0xBB, 0xBF], "holds no value", appOpen);
            data.Add("binary", [0x30, 0x82, 0x04, 0xA4, 0x02, 0x01, 0x00], "is not UTF-8 text", appOpen);
            data.Add("Latin-1", [0x70, 0xE4, 0x73, 0x73], "is not UTF-8 text", appOpen);
            data.Add("UTF-16", [0xFF, 0xFE, 0x61, 0x00, 0x62, 0x00], "is not UTF-8 text", appOpen);
            data.Add("a NUL", "ab\0cd"u8.ToArray(), "is not UTF-8 text", appOpen);
            data.Add("an escape", "ab\u001B[31m"u8.ToArray(), "is not UTF-8 text", appOpen);
            data.Add("too big", [.. Enumerable.Repeat((byte)'a', (32 * 1024) + 1)], "larger than 32 KiB", appOpen);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task A_file_that_cannot_be_a_value_writes_nothing(string what, byte[] held, string says, bool appOpen)
    {
        var before = File.ReadAllBytes(_harness.VaultPath);
        var file = FileOf(held);

        foreach (var write in new[] { "set", "set --field", "project set" })
        {
            var (exit, asked) = await RunAsync(appOpen, string.Empty, [.. Verb(write), "--value-file", file]);

            Assert.True(exit == ExitCode.UsageError, $"{what} exits {exit}: {_harness.Err}");
            Assert.Contains(says, _harness.Err, StringComparison.Ordinal);
            Assert.Contains(file, _harness.Err, StringComparison.Ordinal);
            Assert.Empty(asked);
            Assert.Empty(_harness.Out);
        }

        Assert.Equal(before, File.ReadAllBytes(_harness.VaultPath));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_file_of_the_most_bytes_taken_is_saved_whole(bool appOpen)
    {
        var value = string.Concat(Enumerable.Range(0, 32 * 1024 / 64).Select(line => $"{line:0000}{new string('k', 59)}\n"));
        Assert.Equal(32 * 1024, value.Length);

        var (exit, _) = await RunAsync(appOpen, string.Empty, "set", "Work/server", "--value-file", FileOf(value));

        _harness.AssertExit(ExitCode.Success, exit);
        Assert.Equal(value, Saved("set"));
    }

    /// <summary>A value the app's request can't carry, since every quote and bracket takes six bytes there, is refused with the limit rather than cut.</summary>
    [Fact]
    public async Task A_file_too_large_for_one_request_to_the_app_writes_nothing()
    {
        var before = File.ReadAllBytes(_harness.VaultPath);

        var (exit, asked) = await RunAsync(appOpen: true, string.Empty, "set", "Work/server", "--value-file", FileOf(new string('<', 32 * 1024)));

        _harness.AssertExit(ExitCode.InternalError, exit);
        Assert.Contains("64 KiB", _harness.Err, StringComparison.Ordinal);
        Assert.Empty(asked);
        Assert.Equal(before, File.ReadAllBytes(_harness.VaultPath));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_file_that_cannot_be_read_exits_as_one_that_is_not_there(bool appOpen)
    {
        var before = File.ReadAllBytes(_harness.VaultPath);
        var missing = Path.Combine(_harness.Directory, "missing.pem");
        List<(string Path, string Says)> given = [(missing, $"no file at '{missing}'"), (_harness.Directory, "is a folder")];

        if (!OperatingSystem.IsWindows() && Environment.UserName != "root")
        {
            var locked = FileOf("tok"u8.ToArray(), "locked.txt");
            File.SetUnixFileMode(locked, UnixFileMode.None);
            given.Add((locked, "could not read"));
        }

        foreach (var (path, says) in given)
        {
            var (exit, asked) = await RunAsync(appOpen, string.Empty, "set", "Work/server", "--value-file", path);

            _harness.AssertExit(ExitCode.NotFound, exit);
            Assert.Contains(says, _harness.Err, StringComparison.Ordinal);
            Assert.Empty(asked);
        }

        Assert.Equal(before, File.ReadAllBytes(_harness.VaultPath));
    }

    /// <summary>Standard input may start with the master password, which must never land in an item, so no name for it is read as the file.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Standard_input_is_never_the_file(bool appOpen)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no path for standard input");
        var before = File.ReadAllBytes(_harness.VaultPath);
        var link = Path.Combine(_harness.Directory, "link");
        File.CreateSymbolicLink(link, "/dev/stdin");

        foreach (var path in new[] { "/dev/stdin", "/dev/fd/0", link })
        {
            var (exit, asked) = await RunAsync(appOpen, Key(), "set", "Work/server", "--value-file", path);

            _harness.AssertExit(ExitCode.UsageError, exit);
            Assert.Contains("is standard input", _harness.Err, StringComparison.Ordinal);
            Assert.Empty(asked);
        }

        Assert.Equal(before, File.ReadAllBytes(_harness.VaultPath));
    }

    /// <summary>A shell's <c>&lt;(command)</c> gives a pipe, which is read to its end like a file.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_pipe_given_as_the_file_is_read_to_its_end(bool appOpen)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows shells give no pipe as a path");
        await using var writer = new AnonymousPipeServerStream(PipeDirection.Out);

        // Named before the writer can finish: disposing a pipe nobody named closes the end to read, and another file could take its number.
        var path = $"/dev/fd/{writer.GetClientHandleAsString()}";
        var writing = Task.Run(
            async () =>
            {
                await writer.WriteAsync(Encoding.UTF8.GetBytes(Key()), TestContext.Current.CancellationToken);
                await writer.DisposeAsync();
            },
            TestContext.Current.CancellationToken);

        var (exit, _) = await RunAsync(appOpen, string.Empty, "set", "Work/server", "--value-file", path);
        await writing;
        writer.DisposeLocalCopyOfClientHandle();

        _harness.AssertExit(ExitCode.Success, exit);
        Assert.Equal(Key(), Saved("set"));
    }

    [Theory]
    [InlineData("set Work/server --generate", "--value-file and --generate both give the value; use one")]
    [InlineData("set Work/server --username alex --password", "--password and --value-file both give the password; use one")]
    [InlineData("set Work/server --attach other.txt", "--attach is given on its own")]
    [InlineData("set Work/server --field ONE --field TWO", "--value-file gives one value")]
    [InlineData("project set shop DEPLOY_KEY=inline-value", "give a value or --value-file, not both")]
    [InlineData("project set shop DEPLOY_KEY --generate", "--value-file and --generate both give the value; use one")]
    public async Task A_file_beside_another_source_of_the_value_is_refused(string command, string says)
    {
        var before = File.ReadAllBytes(_harness.VaultPath);

        foreach (var appOpen in new[] { true, false })
        {
            var (exit, asked) = await RunAsync(appOpen, string.Empty, [.. command.Split(' '), "--value-file", FileOf(Key())]);

            _harness.AssertExit(ExitCode.UsageError, exit);
            Assert.Contains(says, _harness.Err, StringComparison.Ordinal);
            Assert.Empty(asked);
        }

        Assert.Equal(before, File.ReadAllBytes(_harness.VaultPath));
    }

    /// <summary>A value piped to a run that reads none is refused rather than left out unsaid, whatever gives the value instead.</summary>
    [Theory]
    [InlineData("set Work/server --value-file")]
    [InlineData("set Work/server --field TLS_KEY --value-file")]
    [InlineData("project set shop DEPLOY_KEY --value-file")]
    [InlineData("set Work/server --attach")]
    public async Task A_value_piped_beside_a_file_writes_nothing(string command)
    {
        var before = File.ReadAllBytes(_harness.VaultPath);

        foreach (var appOpen in new[] { true, false })
        {
            var (exit, asked) = await RunAsync(appOpen, "piped-value\n", [.. command.Split(' '), FileOf(Key())]);

            _harness.AssertExit(ExitCode.UsageError, exit);
            Assert.Contains("stdin held more lines than this command reads", _harness.Err, StringComparison.Ordinal);
            Assert.DoesNotContain("piped-value", _harness.Err, StringComparison.Ordinal);
            Assert.Empty(asked);
        }

        Assert.Equal(before, File.ReadAllBytes(_harness.VaultPath));
    }

    [Theory]
    [InlineData("set Work/server --generate")]
    [InlineData("project set shop DEPLOY_KEY --generate")]
    [InlineData("project set shop DEPLOY_KEY=inline-value")]
    public async Task A_value_piped_beside_one_given_another_way_writes_nothing(string command)
    {
        var before = File.ReadAllBytes(_harness.VaultPath);

        foreach (var appOpen in new[] { true, false })
        {
            var (exit, asked) = await RunAsync(appOpen, "piped-value\n", command.Split(' '));

            _harness.AssertExit(ExitCode.UsageError, exit);
            Assert.Contains("stdin held more lines than this command reads", _harness.Err, StringComparison.Ordinal);
            Assert.Empty(asked);
        }

        Assert.Equal(before, File.ReadAllBytes(_harness.VaultPath));
    }

    /// <summary>As the app's paste does: a type that keeps one line, given or held, takes no value of several, and none is guessed for one.</summary>
    [Theory]
    [InlineData("set Work/server --field SERVER --type text", "keeps one line")]
    [InlineData("set Work/server --field LOGIN --type email", "keeps one line")]
    [InlineData("set Work/server --field One#line", "keeps one line")]
    [InlineData("project set shop HOST --type text", "keeps one line")]
    public async Task A_type_of_one_line_takes_no_value_of_several(string command, string says)
    {
        var before = File.ReadAllBytes(_harness.VaultPath);
        string[] args = [.. command.Split(' ').Select(word => word.Replace('#', ' '))];

        foreach (var appOpen in new[] { true, false })
        {
            var (exit, asked) = await RunAsync(appOpen, string.Empty, [.. args, "--value-file", FileOf("first-part\nsecond-part\n")]);

            _harness.AssertExit(ExitCode.UsageError, exit);
            Assert.Contains(says, _harness.Err, StringComparison.Ordinal);
            Assert.DoesNotContain("first-part", _harness.Err, StringComparison.Ordinal);
            Assert.Empty(asked);
        }

        Assert.Equal(before, File.ReadAllBytes(_harness.VaultPath));
    }

    [Theory]
    [InlineData("Region", "first\r\nsecond\r\n", FieldType.Note)]
    [InlineData("Website", "first\nsecond\n", FieldType.Note)]
    [InlineData("API_TOKEN", "first\nsecond\n", FieldType.Secret)]
    public async Task A_new_field_of_several_lines_is_given_a_type_that_keeps_them(string field, string value, FieldType type)
    {
        foreach (var appOpen in new[] { true, false })
        {
            var name = $"{field}{(appOpen ? string.Empty : " 2")}";
            var (exit, _) = await RunAsync(appOpen, string.Empty, "set", "Work/server", "--field", name, "--value-file", FileOf(value));

            _harness.AssertExit(ExitCode.Success, exit);
            using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
            Assert.Equal(value, Field(vault, name));
            Assert.Equal(type, vault.Fields(new EntryName("Work", "server"))!.Single(held => held.Name == name).Type);
        }
    }

    /// <summary>A vault whose records need tidying is saved as it opens, before any verb runs; a refused value reaches none of that save.</summary>
    [Fact]
    public async Task A_refusal_on_a_vault_tidied_as_it_opens_keeps_every_value()
    {
        using (var vault = ClaimedVault.Open(_harness.VaultPath, _master))
        {
            ProjectVariables.Set(vault, "older", "KEPT", "kept-before");
            vault.Save();
        }

        var before = File.ReadAllBytes(_harness.VaultPath);

        var (exit, _) = await RunAsync(appOpen: false, Key(), "set", "Work/server");

        _harness.AssertExit(ExitCode.UsageError, exit);
        Assert.NotEqual(before, File.ReadAllBytes(_harness.VaultPath));
        Assert.Equal("server-before", Saved("set"));
        Assert.Equal("deploy-before", Saved("project set"));
    }

    /// <summary>
    /// Details alone on a new item never read its password from a pipe: with the app open the first line may be the master password a
    /// script pipes, and the run that opens the vault itself refuses the same.
    /// </summary>
    [Theory]
    [InlineData(true, _master + "\n")]
    [InlineData(false, "")]
    [InlineData(false, "new-password\n")]
    public async Task Details_piped_for_a_new_item_ask_for_the_password_option(bool appOpen, string piped)
    {
        var before = File.ReadAllBytes(_harness.VaultPath);

        var (exit, asked) = await RunAsync(appOpen, piped, "set", "Work/new", "--username", "alex");

        _harness.AssertExit(ExitCode.UsageError, exit);
        Assert.Contains("'Work/new' is a new item", _harness.Err, StringComparison.Ordinal);
        Assert.Contains("--password", _harness.Err, StringComparison.Ordinal);
        Assert.Empty(asked);
        Assert.Equal(before, File.ReadAllBytes(_harness.VaultPath));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Details_and_a_password_piped_for_a_new_item_are_saved(bool appOpen)
    {
        var (exit, _) = await RunAsync(appOpen, "new-password\n", "set", "Work/new", "--username", "alex", "--password");

        _harness.AssertExit(ExitCode.Success, exit);
        Assert.Equal("new-password", Saved("set new"));
    }

    /// <summary>Bytes that are no UTF-8 are refused, where they were saved as other characters.</summary>
    [Theory]
    [InlineData("set", true)]
    [InlineData("set", false)]
    [InlineData("set --field", true)]
    [InlineData("set --field", false)]
    [InlineData("project set", true)]
    [InlineData("project set", false)]
    public async Task A_piped_value_that_is_not_text_writes_nothing(string write, bool appOpen)
    {
        var before = File.ReadAllBytes(_harness.VaultPath);

        foreach (var piped in new byte[][] { [0x70, 0xE4, 0x73, 0x0A], [0x70, 0xC3, 0x0A], [0x70, 0xC3] })
        {
            var (exit, asked) = await RunAsync(appOpen, piped, Verb(write));

            _harness.AssertExit(ExitCode.UsageError, exit);
            Assert.Contains("UTF-8", _harness.Err, StringComparison.Ordinal);
            Assert.Empty(asked);
        }

        Assert.Equal(before, File.ReadAllBytes(_harness.VaultPath));
    }

    [Theory]
    [InlineData("set", true)]
    [InlineData("set", false)]
    [InlineData("project set", true)]
    [InlineData("project set", false)]
    public async Task A_piped_values_byte_order_mark_is_no_part_of_it(string write, bool appOpen)
    {
        var (exit, _) = await RunAsync(appOpen, "\uFEFFpässwörd\uFEFF\n", Verb(write));

        _harness.AssertExit(ExitCode.Success, exit);
        Assert.Equal("pässwörd\uFEFF", Saved(write));
    }

    [Fact]
    public void A_new_master_password_that_is_not_text_makes_no_vault()
    {
        var made = Path.Combine(_harness.Directory, "made.kdbx");
        Pipe(new MemoryStream([0x70, 0xE4, 0x0A, 0x70, 0xE4, 0x0A]));

        _harness.AssertExit(ExitCode.UsageError, _harness.Run("init", made));

        Assert.Contains("UTF-8", _harness.Err, StringComparison.Ordinal);
        Assert.False(File.Exists(made));
    }

    /// <summary>A vault made when such bytes became U+FFFD still opens with the bytes that made it.</summary>
    [Fact]
    public void A_vault_made_with_a_password_that_was_not_text_still_opens()
    {
        var made = Path.Combine(_harness.Directory, "made.kdbx");
        _harness.Prompt.Enqueue("p\uFFFD", "p\uFFFD");
        _harness.AssertExit(ExitCode.Success, _harness.Run("init", made));
        Pipe(new MemoryStream([0x70, 0xE4, 0x0A]));

        _harness.AssertExit(ExitCode.Success, _harness.Run("ls", "--vault", made));
    }

    /// <summary>A new variable guessed a private key says that <c>run</c> will refuse it, and one given a type or already there says nothing.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_variable_guessed_a_private_key_says_run_refuses_it(bool appOpen)
    {
        const string says = "--type secret";
        var file = FileOf(Key());

        var (exit, _) = await RunAsync(appOpen, string.Empty, "project", "set", "shop", "TLS_KEY", "--value-file", file);
        _harness.AssertExit(ExitCode.Success, exit);
        Assert.Contains("private key", _harness.Err, StringComparison.Ordinal);
        Assert.Contains(says, _harness.Err, StringComparison.Ordinal);

        (exit, _) = await RunAsync(appOpen, string.Empty, "project", "set", "shop", "OTHER_KEY", "--type", "secret", "--value-file", file);
        _harness.AssertExit(ExitCode.Success, exit);
        Assert.DoesNotContain(says, _harness.Err, StringComparison.Ordinal);

        (exit, _) = await RunAsync(appOpen, string.Empty, "project", "set", "shop", "DEPLOY_KEY", "--value-file", file);
        _harness.AssertExit(ExitCode.Success, exit);
        Assert.DoesNotContain(says, _harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_paths_control_characters_never_reach_the_terminal()
    {
        foreach (var name in new[] { "a\u001B[2Jb", "a\nb" })
        {
            var (exit, _) = await RunAsync(appOpen: false, string.Empty, "set", "Work/server", "--value-file", name);

            _harness.AssertExit(ExitCode.NotFound, exit);
            Assert.DoesNotContain(name, _harness.Err, StringComparison.Ordinal);
            Assert.DoesNotContain('\u001B', _harness.Err);
        }
    }

    /// <summary>A pipe its writer leaves open and silent holds nothing more, so the value read from it is saved.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_pipe_left_open_and_silent_still_saves_the_value(bool appOpen)
    {
        using var stdin = new OpenPipe((appOpen ? string.Empty : _master + "\n") + "server-after\n");
        Pipe(stdin);

        var (exit, _) = await OnInputAsync(appOpen, "set", "Work/server");

        _harness.AssertExit(ExitCode.Success, exit);
        Assert.Equal("server-after", Saved("set"));
    }

    /// <summary>One byte after the value is more input, whether or not its line ever ends.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_unfinished_line_after_the_value_writes_nothing(bool appOpen)
    {
        var before = File.ReadAllBytes(_harness.VaultPath);
        using var stdin = new OpenPipe((appOpen ? string.Empty : _master + "\n") + "first\nsec");
        Pipe(stdin);

        var (exit, asked) = await OnInputAsync(appOpen, "set", "Work/server");

        _harness.AssertExit(ExitCode.UsageError, exit);
        Assert.Empty(asked);
        Assert.Equal(before, File.ReadAllBytes(_harness.VaultPath));
    }

    [Fact]
    public void A_new_master_password_of_several_lines_changes_no_vault()
    {
        var before = File.ReadAllBytes(_harness.VaultPath);
        Pipe(new MemoryStream(Encoding.UTF8.GetBytes($"{_master}\nsame\nsame\nrest\n")));

        _harness.AssertExit(ExitCode.UsageError, _harness.Run("unlock-methods", "--password", "--vault", _harness.VaultPath));

        Assert.Contains("stdin held more lines than this command reads", _harness.Err, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(_harness.VaultPath));
    }

    [Fact]
    public void A_new_vaults_password_of_several_lines_makes_no_vault()
    {
        var made = Path.Combine(_harness.Directory, "made.kdbx");
        Pipe(new MemoryStream("same\nsame\nrest\n"u8.ToArray()));

        _harness.AssertExit(ExitCode.UsageError, _harness.Run("init", made));

        Assert.Contains("stdin held more lines than this command reads", _harness.Err, StringComparison.Ordinal);
        Assert.False(File.Exists(made));
    }

    /// <summary><c>keypaste run</c> reads the master password's line alone and leaves the rest of its input to the command.</summary>
    [Fact]
    public void Run_leaves_the_rest_of_its_input_to_the_command()
    {
        using var stdin = new MemoryStream(Encoding.UTF8.GetBytes(_master + "\n" + Key()));
        Pipe(stdin);

        _harness.AssertExit(ExitCode.Success, _harness.Run("run", "shop", "--vault", _harness.VaultPath, "--", "cat"));

        using var rest = new StreamReader(stdin);
        Assert.Equal(Key(), rest.ReadToEnd());
    }

    /// <summary>The one buffer a file's bytes pass through is zeroed, whether they become the value or are refused.</summary>
    [Theory]
    [InlineData("first\nsecond\n", PasteOutcome.Pasted)]
    [InlineData("first\0second", PasteOutcome.Refused)]
    public void The_buffer_a_file_is_read_into_is_wiped(string held, PasteOutcome outcome)
    {
        using var file = new WatchedFile(Encoding.UTF8.GetBytes(held));
        using var value = new SecretBuffer();

        Assert.Equal(outcome, ValueFile.Accept(file, value));

        Assert.NotNull(file.ReadInto);
        Assert.All(file.ReadInto, kept => Assert.Equal(0, kept));
        Assert.True(file.Least >= 4096, $"a read of {file.Least} bytes stays in a file stream's own buffer");
    }

    /// <summary>A file that remembers the array it was read into and the shortest read asked of it.</summary>
    private sealed class WatchedFile(byte[] bytes) : MemoryStream(bytes)
    {
        internal byte[]? ReadInto { get; private set; }

        internal int Least { get; private set; } = int.MaxValue;

        public override int Read(byte[] buffer, int offset, int count)
        {
            ReadInto = buffer;
            Least = Math.Min(Least, count);
            return base.Read(buffer, offset, count);
        }
    }

    /// <summary>Standard input that gives its bytes and then waits, as a pipe whose writer stays open does, until it is disposed.</summary>
    private sealed class OpenPipe(string text) : MemoryStream(Encoding.UTF8.GetBytes(text))
    {
        private readonly ManualResetEventSlim _closed = new();

        public override int ReadByte()
        {
            var read = base.ReadByte();

            if (read < 0)
            {
                _closed.Wait();
            }

            return read;
        }

        protected override void Dispose(bool disposing)
        {
            _closed.Set();
            base.Dispose(disposing);
        }
    }
}
