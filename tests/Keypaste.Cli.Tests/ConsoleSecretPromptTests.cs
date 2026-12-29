using System.Diagnostics;
using System.Globalization;
using System.Text;
using Keypaste.Cli.Prompting;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// The hidden-input loop itself. The keystroke source is injected precisely so this is
/// reachable: <c>Console.SetIn</c> does not intercept <c>Console.ReadKey</c>, so without the
/// seam none of this behaviour could be asserted at all (docs/development.md requires tests on the secret path).
/// </summary>
/// <remarks>
/// Control characters are written as <c>(char)0x..</c> rather than escape sequences so they
/// survive every editor, diff and code review unambiguously.
/// </remarks>
[Trait("Level", "Integration")]
public sealed class ConsoleSecretPromptTests
{
    internal const char Backspace = (char)0x08;
    internal const char Delete = (char)0x7F;
    internal const char CtrlU = (char)0x15;
    internal const char Escape = (char)0x1B;
    internal const char Enter = (char)0x0D;

    [Fact]
    public void Interactive_ReadsUntilEnter_AndEchoesNothing()
    {
        using var prompts = new StringWriter(CultureInfo.InvariantCulture);
        var prompt = Build(prompts, "hunter2" + Enter);

        using var secret = prompt.ReadSecret(CliHarness.MasterPasswordPrompt);

        Assert.NotNull(secret);
        Assert.Equal("hunter2", new string(secret.Value));

        Assert.Contains(CliHarness.MasterPasswordPrompt, prompts.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", prompts.ToString(), StringComparison.Ordinal);
    }

    /// <summary>Not even asterisks: their count leaks the password's length.</summary>
    [Fact]
    public void Interactive_WritesNoMaskCharacters()
    {
        using var prompts = new StringWriter(CultureInfo.InvariantCulture);
        var prompt = Build(prompts, "abcdef" + Enter);

        using var secret = prompt.ReadSecret("Password: ");

        Assert.NotNull(secret);
        Assert.DoesNotContain("*", prompts.ToString(), StringComparison.Ordinal);
    }

    /// <summary>Windows sends U+0008 for backspace; most Unix terminals send U+007F.</summary>
    [Fact]
    public void Interactive_AcceptsBothBackspaceEncodings()
    {
        Assert.Equal("ac", Type("ab" + Backspace + "c" + Enter));
        Assert.Equal("ac", Type("ab" + Delete + "c" + Enter));
    }

    [Fact]
    public void Interactive_CtrlU_ClearsWhatWasTypedSoFar()
    {
        Assert.Equal("xy", Type("abc" + CtrlU + "xy" + Enter));
    }

    [Fact]
    public void Interactive_BackspaceOnAnEmptyBufferIsHarmless()
    {
        Assert.Equal("a", Type(Backspace.ToString() + Backspace + "a" + Enter));
    }

    [Fact]
    public void Interactive_EscapeCancels()
    {
        using var prompts = new StringWriter(CultureInfo.InvariantCulture);
        var prompt = Build(prompts, "secret" + Escape);

        Assert.Null(prompt.ReadSecret("Password: "));
    }

    /// <summary>
    /// Modifier and navigation keys arrive with no character. Appending them would put
    /// invisible characters into the password, which then fails to open the vault later with no
    /// explanation the user could act on.
    /// </summary>
    [Fact]
    public void Interactive_IgnoresKeysWithNoCharacter()
    {
        Assert.Equal("ab", Type("a\0b" + Enter));
    }

    [Fact]
    public void Interactive_AcceptsNonAsciiCharacters()
    {
        Assert.Equal("pässwörd", Type("pässwörd" + Enter));
    }

    /// <summary>A read that can be withdrawn waits for each key by polling, and reads what is typed as a blocking read does.</summary>
    [Fact]
    public void Interactive_ACancellableRead_ReadsUntilEnter()
    {
        using var prompts = new StringWriter(CultureInfo.InvariantCulture);
        var keystrokes = "hunter2" + Enter;
        var index = 0;
        var prompt = new ConsoleSecretPrompt(
            prompts, () => Key(keystrokes[index++]), () => index < keystrokes.Length, () => false, null);

        using var secret = prompt.ReadSecretUntilWithdrawn("Password: ", TestContext.Current.CancellationToken);

        Assert.Equal("hunter2", new string(secret!.Value));
    }

    /// <summary>A withdrawn read stops waiting and never reads a key, so it takes nothing typed for the next prompt.</summary>
    [Fact]
    public async Task Interactive_ACancelledRead_StopsWithoutReadingAKey()
    {
        using var prompts = new StringWriter(CultureInfo.InvariantCulture);
        using var withdraw = new CancellationTokenSource();
        var polls = 0;
        var prompt = new ConsoleSecretPrompt(
            prompts,
            ThrowingKeySource,
            () =>
            {
                Interlocked.Increment(ref polls);
                return false;
            },
            () => false,
            null);

        var reading = Task.Run(() => prompt.ReadSecretUntilWithdrawn("Password: ", withdraw.Token), TestContext.Current.CancellationToken);
        await Eventually.HoldsAsync(() => Volatile.Read(ref polls) > 0, TimeSpan.FromSeconds(5), "the read never polled for a key");
        await withdraw.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// The piped path: no prompt is written at all, and exactly one line is consumed per read.
    /// This is how CI and the compatibility gate drive every verb.
    /// </summary>
    [Fact]
    public void Redirected_ReadsOneLinePerPrompt_AndWritesNoPrompt()
    {
        using var prompts = new StringWriter(CultureInfo.InvariantCulture);
        using var input = Piped("first-line\nsecond-line\n");
        var prompt = new ConsoleSecretPrompt(prompts, ThrowingKeySource, () => true, input);

        using var first = prompt.ReadSecret(CliHarness.MasterPasswordPrompt);
        using var second = prompt.ReadSecret("Password: ");

        Assert.Equal("first-line", new string(first!.Value));
        Assert.Equal("second-line", new string(second!.Value));
        Assert.Empty(prompts.ToString());
        Assert.False(prompt.IsInteractive);
    }

    /// <summary>
    /// The read must consume the line and nothing beyond it. A <see cref="StreamReader"/> would
    /// buffer ahead and swallow the rest, which is invisible until a second value is read
    /// from the same pipe and is empty.
    /// </summary>
    [Fact]
    public void Redirected_LeavesEverythingAfterTheLine_ForWhoeverReadsNext()
    {
        using var prompts = new StringWriter(CultureInfo.InvariantCulture);
        using var input = Piped("master-password\nthis belongs to the next reader\nand this\n");
        var prompt = new ConsoleSecretPrompt(prompts, ThrowingKeySource, () => true, input);

        using var secret = prompt.ReadSecret(CliHarness.MasterPasswordPrompt);
        Assert.Equal("master-password", new string(secret!.Value));

        using var rest = new StreamReader(input, Encoding.UTF8);
        Assert.Equal("this belongs to the next reader\nand this\n", rest.ReadToEnd());
    }

    /// <summary>A pipe written on Windows carries CRLF, and the CR is not part of the password.</summary>
    [Fact]
    public void Redirected_StripsACarriageReturn()
    {
        using var prompts = new StringWriter(CultureInfo.InvariantCulture);
        using var input = Piped("hunter2\r\n");
        var prompt = new ConsoleSecretPrompt(prompts, ThrowingKeySource, () => true, input);

        using var secret = prompt.ReadSecret("Password: ");
        Assert.Equal("hunter2", new string(secret!.Value));
    }

    /// <summary>
    /// A pipe has no code page and every shell writes UTF-8, so the bytes are decoded as UTF-8
    /// rather than through <c>Console.In</c>. Reading byte-wise must not split a character.
    /// </summary>
    [Fact]
    public void Redirected_DecodesMultiByteCharacters()
    {
        using var prompts = new StringWriter(CultureInfo.InvariantCulture);
        using var input = Piped("pässwörd-é中\n");
        var prompt = new ConsoleSecretPrompt(prompts, ThrowingKeySource, () => true, input);

        using var secret = prompt.ReadSecret("Password: ");
        Assert.Equal("pässwörd-é中", new string(secret!.Value));
    }

    [Fact]
    public void Redirected_ReadsAFinalLineWithNoNewline()
    {
        using var prompts = new StringWriter(CultureInfo.InvariantCulture);
        using var input = Piped("no-trailing-newline");
        var prompt = new ConsoleSecretPrompt(prompts, ThrowingKeySource, () => true, input);

        using var secret = prompt.ReadSecret("Password: ");
        Assert.Equal("no-trailing-newline", new string(secret!.Value));
    }

    [Fact]
    public void Redirected_ReturnsNullAtEndOfInput()
    {
        using var prompts = new StringWriter(CultureInfo.InvariantCulture);
        using var input = Piped(string.Empty);
        var prompt = new ConsoleSecretPrompt(prompts, ThrowingKeySource, () => true, input);

        Assert.Null(prompt.ReadSecret(CliHarness.MasterPasswordPrompt));
    }

    private static ConsoleKeyInfo Key(char key) => new(key, ConsoleKey.None, false, false, false);

    /// <summary>Stdin as the CLI really sees it: a byte stream, not a decoded reader.</summary>
    private static MemoryStream Piped(string text) => new(Encoding.UTF8.GetBytes(text));

    private static string Type(string keystrokes)
    {
        using var prompts = new StringWriter(CultureInfo.InvariantCulture);
        var prompt = Build(prompts, keystrokes);

        using var secret = prompt.ReadSecret("Password: ");

        Assert.NotNull(secret);
        return new string(secret.Value);
    }

    private static ConsoleSecretPrompt Build(TextWriter prompts, string keystrokes)
    {
        var index = 0;
        return new ConsoleSecretPrompt(
            prompts,
            () =>
            {
                var c = keystrokes[index++];
                return new ConsoleKeyInfo(c, ConsoleKey.None, false, false, false);
            },
            () => false,
            null);
    }

    /// <summary>Proves the redirected path never touches the keystroke source.</summary>
    private static ConsoleKeyInfo ThrowingKeySource()
    {
        throw new InvalidOperationException("ReadKey must not be called when stdin is redirected");
    }

    /// <summary>Lines waiting after Return are discarded and refused, also when the terminal hands the paste on in parts.</summary>
    [Theory]
    [InlineData("first\rsecond\rthird")]
    [InlineData("first\r\r")]
    [InlineData("first\r\nsecond")]
    [InlineData("first\r|second\r|third\r")]
    [InlineData("\rsecond\r")]
    public void Interactive_ANewSecret_OfSeveralPastedLines_IsRefusedAndNoneIsLeft(string pasted)
    {
        var (secret, problem, left) = Paste(pasted);

        using (secret)
        {
            Assert.Null(secret);
            Assert.Equal(SecretProblem.SeveralLines, problem);
            Assert.Equal(0, left);
        }
    }

    /// <summary>A paste whose next line comes 200 ms after the first, as over a slow connection, is still one paste.</summary>
    [Fact]
    public void Interactive_ANewSecret_PastedWithAPauseAfterItsFirstLine_IsRefused()
    {
        using var prompts = new StringWriter(CultureInfo.InvariantCulture);
        var keys = new Queue<char>("first\rsecond\r");
        var returned = 0L;

        bool Available() => keys.Count > 0 && Stopwatch.GetElapsedTime(returned) >= TimeSpan.FromMilliseconds(200);

        ConsoleKeyInfo Next()
        {
            var next = keys.Dequeue();

            if (next == '\r' && returned == 0)
            {
                returned = Stopwatch.GetTimestamp();
            }

            return Key(next);
        }

        var prompt = new ConsoleSecretPrompt(prompts, Next, Available, () => false, null);
        using var secret = prompt.ReadNewSecret("Value: ", out var problem);

        Assert.Null(secret);
        Assert.Equal(SecretProblem.SeveralLines, problem);
        Assert.Empty(keys);
    }

    [Theory]
    [InlineData("first\r")]
    [InlineData("first\n")]
    [InlineData("first\r\n")]
    public void Interactive_ANewSecret_OfOneLine_IsRead(string pasted)
    {
        var (secret, problem, left) = Paste(pasted);

        using (secret)
        {
            Assert.Equal("first", new string(secret!.Value));
            Assert.Equal(SecretProblem.None, problem);
            Assert.Equal(0, left);
        }
    }

    /// <summary>Reads a new secret from keys already waiting, where <c>|</c> is a moment with none, as between the parts of a long paste.</summary>
    private static (SecretBuffer? Secret, SecretProblem Problem, int Left) Paste(string pasted)
    {
        using var prompts = new StringWriter(CultureInfo.InvariantCulture);
        var keys = new Queue<char>(pasted);

        bool Available()
        {
            if (keys.TryPeek(out var next) && next == '|')
            {
                keys.Dequeue();
                return false;
            }

            return keys.Count > 0;
        }

        var prompt = new ConsoleSecretPrompt(prompts, () => Key(keys.Dequeue()), Available, () => false, null);
        var secret = prompt.ReadNewSecret("Value: ", out var problem);
        return (secret, problem, keys.Count);
    }
}
