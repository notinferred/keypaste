using System.Diagnostics;
using System.Runtime.Versioning;
using Keypaste.Cli.Clipboard;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>What macOS itself answers, on a pasteboard of the test's own, so the person's clipboard is never touched.</summary>
[Trait("Level", "Integration")]
[SupportedOSPlatform("macos")]
public sealed class MacClipboardTests : IDisposable
{
    private const string _secret = "sk_live_the_sécret 🔑";

    private readonly string _name = $"com.keypaste.tests.{Guid.NewGuid():n}";

    [Fact]
    public void A_copy_is_ours_until_it_is_cleared_and_pasting_it_changes_nothing()
    {
        var clipboard = Ours();
        Assert.Equal(ClipboardStatus.Ok, clipboard.TrySet(_secret, clearedLater: true, out _));

        // Another process pastes it, twice.
        Assert.Equal(_secret, Script("pb.stringForType('public.utf8-plain-text').js"));
        Assert.Equal(_secret, Script("pb.stringForType('public.utf8-plain-text').js"));
        Assert.True(clipboard.IsStillOurs());

        Assert.Equal(ClipboardStatus.Ok, clipboard.TryClear(out _));
        Assert.Equal("0", Script("pb.types.count"));
        Assert.False(clipboard.IsStillOurs());
    }

    [Theory]
    [InlineData("pb.setStringForType('something else', 'public.utf8-plain-text')")]
    [InlineData("pb.setStringForType('sk_live_the_sécret 🔑', 'public.utf8-plain-text')")]
    [InlineData("pb.setDataForType($('png').dataUsingEncoding(4), 'public.png')")]
    [InlineData("true")]
    public void Anything_another_program_copies_or_clears_is_not_ours(string write)
    {
        var clipboard = Ours();
        clipboard.TrySet(_secret, clearedLater: true, out _);

        Script($"pb.clearContents; {write}");

        Assert.False(clipboard.IsStillOurs());
    }

    [Fact]
    public void Of_two_copies_only_the_later_is_ours()
    {
        var first = Ours();
        var second = Ours();
        first.TrySet(_secret, clearedLater: true, out _);
        second.TrySet(_secret, clearedLater: true, out _);

        Assert.False(first.IsStillOurs());
        Assert.True(second.IsStillOurs());
    }

    [Fact]
    public void Nothing_copied_cannot_be_judged() => Assert.Null(Ours().IsStillOurs());

    public void Dispose()
    {
        if (OperatingSystem.IsMacOS())
        {
            Script("pb.releaseGlobally; true");
        }
    }

    private MacClipboard Ours()
    {
        if (!OperatingSystem.IsMacOS())
        {
            Assert.Skip("Only macOS has a pasteboard to ask.");
        }

        return new MacClipboard(_name);
    }

    /// <summary>Runs JavaScript in another process, with <c>pb</c> the test's own pasteboard, and gives what it evaluates to.</summary>
    private string Script(string script)
    {
        var start = new ProcessStartInfo("/usr/bin/osascript", ["-l", "JavaScript", "-e", $"ObjC.import('AppKit'); const pb = $.NSPasteboard.pasteboardWithName('{_name}'); {script}"])
        {
            RedirectStandardOutput = true,
        };

        using var process = Process.Start(start)!;
        var said = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        return said.TrimEnd('\n');
    }
}
