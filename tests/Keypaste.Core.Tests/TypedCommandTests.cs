using System.Diagnostics;
using Keypaste.Core.Clients;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A command as a line to paste: a terminal gives the program exactly the words it was made of, or there is no line.</summary>
[Trait("Level", "Unit")]
public sealed class TypedCommandTests
{
    private static readonly string[] _hard =
    [
        "--", "**", "servers/staging/*", "/home/sam/My Vaults/it's mine.kdbx", "~/Vaults", "$HOME", "`id`", "a;b", "a&b", "(x)", "=ls", "--x=y", "\"quoted\"", "#x", "", "é",
    ];

    [Theory]
    [InlineData(McpClientPlatform.MacOS, " \\\n  ")]
    [InlineData(McpClientPlatform.Linux, " \\\n  ")]
    [InlineData(McpClientPlatform.Windows, "\n  ")]
    public void Over_several_lines_each_option_after_the_first_starts_its_own(McpClientPlatform platform, string joint)
    {
        McpClientCommand command = new(new McpClientProgram("claude", []), "claude", ["mcp", "add", "--scope", "user", "--transport", "stdio", "keypaste", "/bin/keypaste", "mcp", "--vault", "/My vaults/one.kdbx"], MayFail: false) { Platform = platform };
        Assert.Equal(command.Display, command.DisplayOverLines.Replace(joint, " ", StringComparison.Ordinal));
        var lines = command.DisplayOverLines.Split(joint);
        Assert.Equal(("claude mcp add --scope user", "--transport stdio keypaste /bin/keypaste mcp", 3), (lines[0], lines[1], lines.Length));
    }

    [Theory]
    [InlineData(McpClientPlatform.MacOS, "claude mcp add -- '/Applications/My Apps/keypaste' mcp --expose '**'")]
    [InlineData(McpClientPlatform.Linux, "claude mcp add -- '/Applications/My Apps/keypaste' mcp --expose '**'")]
    [InlineData(McpClientPlatform.Windows, "claude mcp add \"--\" \"/Applications/My Apps/keypaste\" mcp --expose \"**\"")]
    public void A_word_a_terminal_would_change_is_quoted(McpClientPlatform platform, string expected)
    {
        Assert.True(TypedCommand.TryWrite(["claude", "mcp", "add", "--", "/Applications/My Apps/keypaste", "mcp", "--expose", "**"], platform, out var line));
        Assert.Equal(expected, line);
    }

    [Theory]
    [InlineData("C:\\100% mine\\a.kdbx")]
    [InlineData("C:\\$home\\a.kdbx")]
    [InlineData("C:\\a`b.kdbx")]
    [InlineData("C:\\“a”.kdbx")]
    [InlineData("C:\\my vaults\\")]
    [InlineData("a\"b")]
    [InlineData("a\nb")]
    public void A_word_that_Windows_terminals_read_differently_gives_no_line(string word)
    {
        Assert.False(TypedCommand.TryWrite(["claude", word], McpClientPlatform.Windows, out var line));
        Assert.Null(line);
    }

    [Fact]
    public void A_line_break_is_never_written() => Assert.False(TypedCommand.TryWrite(["claude", "a\nb"], McpClientPlatform.MacOS, out _));

    [Fact]
    public async Task A_real_shell_reads_the_same_words()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "This is for the shells of macOS and Linux.");
        Assert.True(TypedCommand.TryWrite(["printf", "%s\\n", .. _hard], McpClientPlatform.Linux, out var line));
        Assert.Equal(_hard, await ReadAsync(new ProcessStartInfo("/bin/sh", ["-c", line])));
    }

    [Fact]
    public async Task PowerShell_reads_the_same_words()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "PowerShell comes with Windows.");
        string[] words = ["--", "**", "C:\\My Vaults\\it's mine.kdbx", "a;b", "a&b", "(x)", "--x=y", "#x", "@y", "a,b"];
        Assert.True(TypedCommand.TryWrite(["show", .. words], McpClientPlatform.Windows, out var line));
        Assert.Equal(words, await ReadAsync(new ProcessStartInfo("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", "-"]) { RedirectStandardInput = true }, "function show { foreach ($word in $args) { [Console]::WriteLine($word) } }\n" + line + "\n"));
    }

    private static async Task<string[]> ReadAsync(ProcessStartInfo start, string? typed = null)
    {
        start.RedirectStandardOutput = true;
        start.UseShellExecute = false;
        using var process = Process.Start(start)!;

        if (typed is not null)
        {
            await process.StandardInput.WriteAsync(typed);
            process.StandardInput.Close();
        }

        var output = await process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        return output.ReplaceLineEndings("\n")[..^1].Split('\n');
    }
}
