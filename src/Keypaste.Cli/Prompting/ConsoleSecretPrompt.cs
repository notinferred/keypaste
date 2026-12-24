using System.Diagnostics;
using System.Text;
using Keypaste.Core;

namespace Keypaste.Cli.Prompting;

/// <summary>
/// The real prompt: hidden input from a terminal, one line of UTF-8 from a pipe.
/// </summary>
/// <remarks>
/// <para>
/// <b>Redirection is checked before anything is written.</b> <c>Console.ReadKey(intercept: true)</c>
/// throws when stdin is redirected, but the two platforms disagree about when: Unix pre-checks
/// <c>Console.IsInputRedirected</c> and throws immediately, while Windows calls
/// <c>ReadConsoleInput</c> and throws only after it fails — by which point the prompt has already
/// been printed. Deciding up front makes both platforms behave identically and keeps piped runs
/// from littering stderr with prompts nobody read.
/// </para>
/// <para>
/// <b>The redirected path decodes UTF-8 explicitly</b> rather than using <c>Console.In</c>, which
/// on Windows decodes with the console input code page — typically an OEM page — and silently
/// mangles a non-ASCII password arriving through a pipe. A pipe has no code page, and every shell
/// on all three platforms writes UTF-8.
/// </para>
/// <para>
/// <b>Nothing is echoed, not even asterisks</b>, which would leak the secret's length to anyone
/// reading the screen or a recorded terminal session. Backspace therefore has no visible effect.
/// </para>
/// <para>
/// <b>The redirected path reads one byte at a time and buffers nothing.</b> A
/// <see cref="StreamReader"/> would be the obvious way to read a line, and it reads ahead — up to
/// a bufferful of stdin disappears into managed memory that nothing else can reach. For every
/// verb that is invisible, because nothing downstream wants stdin. For <c>keypaste run</c>, whose
/// child inherits it, <c>printf 'pw\nhello\n' | keypaste run p -- cat</c> would print nothing at
/// all. Byte-wise reads cost nothing at the length of a password.
/// </para>
/// </remarks>
internal sealed class ConsoleSecretPrompt : ISecretPrompt
{
    /// <summary>How often a read that can be withdrawn looks for a key, and so how soon it notices a withdrawal.</summary>
    internal static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    /// <summary>How soon after Return the next key of a paste comes, since a terminal hands a long one on in parts.</summary>
    private static readonly TimeSpan _pasteGap = TimeSpan.FromMilliseconds(100);

    /// <summary>How long a paste being discarded must have stopped before it counts as over.</summary>
    private static readonly TimeSpan _pasteEnd = TimeSpan.FromMilliseconds(300);

    private static readonly UTF8Encoding _strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly TextWriter _prompts;
    private readonly Func<ConsoleKeyInfo> _readKey;
    private readonly Func<bool> _keyAvailable;
    private readonly Func<bool> _isInputRedirected;
    private readonly Stream _redirectedInput;

    /// <summary>Creates a prompt writing to <paramref name="prompts"/> (in practice stderr).</summary>
    internal ConsoleSecretPrompt(TextWriter prompts)
        : this(prompts, () => Console.ReadKey(intercept: true), () => Console.IsInputRedirected, null)
    {
    }

    internal ConsoleSecretPrompt(
        TextWriter prompts,
        Func<ConsoleKeyInfo> readKey,
        Func<bool> isInputRedirected,
        Stream? redirectedInput)
        : this(prompts, readKey, () => Console.KeyAvailable, isInputRedirected, redirectedInput)
    {
    }

    internal ConsoleSecretPrompt(
        TextWriter prompts,
        Func<ConsoleKeyInfo> readKey,
        Func<bool> keyAvailable,
        Func<bool> isInputRedirected,
        Stream? redirectedInput)
    {
        _prompts = prompts;
        _readKey = readKey;
        _keyAvailable = keyAvailable;
        _isInputRedirected = isInputRedirected;

        // Raw stdin, decoded as UTF-8 by hand rather than by Console.In's console code page.
        _redirectedInput = redirectedInput ?? Console.OpenStandardInput();
    }

    /// <inheritdoc/>
    public bool IsInteractive => !_isInputRedirected();

    /// <inheritdoc/>
    public SecretBuffer? ReadSecret(string prompt) => ReadSecretUntilWithdrawn(prompt, CancellationToken.None);

    /// <inheritdoc/>
    /// <remarks>
    /// Keys are polled every <see cref="PollInterval"/>, so a withdrawn read stops instead of
    /// staying parked on the terminal and taking the next prompt's keys.
    /// </remarks>
    public SecretBuffer? ReadSecretUntilWithdrawn(string prompt, CancellationToken cancellationToken)
    {
        if (!IsInteractive)
        {
            return ReadRedirectedSecret(Encoding.UTF8);
        }

        return ReadTypedSecret(prompt, cancellationToken, out _);
    }

    /// <inheritdoc/>
    public SecretBuffer? ReadNewSecret(string prompt, out SecretProblem problem)
    {
        problem = SecretProblem.None;

        if (!IsInteractive)
        {
            try
            {
                return ReadRedirectedSecret(_strictUtf8, dropsMark: true);
            }
            catch (DecoderFallbackException)
            {
                problem = SecretProblem.NotUtf8;
                return null;
            }
        }

        var typed = ReadTypedSecret(prompt, CancellationToken.None, out var ended);

        if (typed is not null && DiscardsWaitingKeys(ended))
        {
            typed.Dispose();
            problem = SecretProblem.SeveralLines;
            return null;
        }

        return typed;
    }

    /// <summary>Reads keys until Return, or null when cancelled.</summary>
    private SecretBuffer? ReadTypedSecret(string prompt, CancellationToken cancellationToken, out char ended)
    {
        _prompts.Write(prompt);
        _prompts.Flush();

        ended = '\0';
        var buffer = new SecretBuffer();
        try
        {
            while (true)
            {
                var key = NextKey(cancellationToken);

                // Characters are matched before ConsoleKey values: Unix terminfo often reports
                // ConsoleKey.None for control characters that still carry the right KeyChar.
                switch (key.KeyChar)
                {
                    case '\r':
                    case '\n':
                        _prompts.WriteLine();
                        ended = key.KeyChar;
                        return buffer;

                    // '\b' is what Windows sends; U+007F is what most Unix terminals send.
                    case '\b':
                    case '\u007F':
                        buffer.Backspace();
                        continue;

                    // Ctrl+U, the readline convention for "discard the line".
                    case '\u0015':
                        buffer.Clear();
                        continue;

                    // Ctrl+C and Escape cancel. Ctrl+C usually never reaches here,
                    // because the runtime raises SIGINT or CTRL_C_EVENT first and
                    // terminates; Escape is the cancel key that reliably works.
                    case '\u0003':
                    case '\u001B':
                        _prompts.WriteLine();
                        buffer.Dispose();
                        return null;

                    // Modifier and navigation keys arrive with no character; appending '\0'
                    // would put invisible characters into the password.
                    case '\0':
                        continue;

                    default:
                        buffer.Append(key.KeyChar);
                        continue;
                }
            }
        }
        catch
        {
            buffer.Dispose();
            throw;
        }
    }

    /// <inheritdoc/>
    public bool HoldsMore() => !IsInteractive && _redirectedInput.ReadByte() >= 0;

    /// <inheritdoc/>
    public string? ReadLine(string prompt)
    {
        if (IsInteractive)
        {
            _prompts.Write(prompt);
            _prompts.Flush();
            return Console.ReadLine();
        }

        return ReadRedirectedLine();
    }

    /// <summary>Discards every key already waiting after Return until they stop coming.</summary>
    /// <param name="ended">The key that ended the line.</param>
    /// <returns>Whether there were any; the line feed of a pasted <c>CRLF</c> belongs to the Return before it.</returns>
    private bool DiscardsWaitingKeys(char ended)
    {
        if (!KeyComesWithin(_pasteGap))
        {
            return false;
        }

        if (_readKey().KeyChar == '\n' && ended == '\r' && !KeyComesWithin(_pasteGap))
        {
            return false;
        }

        while (KeyComesWithin(_pasteEnd))
        {
            _readKey();
        }

        return true;
    }

    private bool KeyComesWithin(TimeSpan wait)
    {
        var since = Stopwatch.GetTimestamp();

        while (!_keyAvailable())
        {
            if (Stopwatch.GetElapsedTime(since) >= wait)
            {
                return false;
            }

            Thread.Sleep(5);
        }

        return true;
    }

    /// <summary>The next key, waited for only while <paramref name="cancellationToken"/> allows.</summary>
    /// <exception cref="OperationCanceledException">The read was withdrawn before a key came.</exception>
    private ConsoleKeyInfo NextKey(CancellationToken cancellationToken)
    {
        while (cancellationToken.CanBeCanceled && !_keyAvailable())
        {
            cancellationToken.WaitHandle.WaitOne(PollInterval);
            cancellationToken.ThrowIfCancellationRequested();
        }

        return _readKey();
    }

    private string? ReadRedirectedLine()
    {
        using var line = ReadRedirectedSecret(Encoding.UTF8);
        return line is null ? null : new string(line.Value);
    }

    /// <summary>
    /// Reads exactly one line from the redirected stream, consuming not one byte more, decoding each byte straight into the
    /// buffer so no other copy of a secret is left behind.
    /// </summary>
    /// <remarks>
    /// Everything after the newline is left in the pipe for whoever reads next — which for
    /// <c>keypaste run</c> is the child process. One decoder reads every byte, so a multi-byte character split across the
    /// loop still arrives intact.
    /// </remarks>
    /// <param name="encoding">UTF-8, replacing what isn't, as a vault's password always was read, or throwing for it.</param>
    /// <param name="dropsMark">Whether a byte order mark at the start is left out.</param>
    private SecretBuffer? ReadRedirectedSecret(Encoding encoding, bool dropsMark = false)
    {
        var decoder = encoding.GetDecoder();
        Span<byte> read = stackalloc byte[1];
        Span<char> decoded = stackalloc char[4];
        var line = new SecretBuffer();
        var anything = false;

        try
        {
            int next;

            while ((next = _redirectedInput.ReadByte()) >= 0 && next != '\n')
            {
                anything = true;
                read[0] = (byte)next;
                var length = decoder.GetChars(read, decoded, flush: false);

                if (dropsMark && length > 0)
                {
                    dropsMark = false;

                    if (decoded[0] == '\uFEFF')
                    {
                        continue;
                    }
                }

                line.Append(decoded[..length]);
            }

            line.Append(decoded[..decoder.GetChars([], decoded, flush: true)]);

            // A CRLF pipe leaves the carriage return behind, and it would otherwise become part of
            // the password.
            if (line.Value is [.., '\r'])
            {
                line.Backspace();
            }

            // End of input. A final line with no newline still counts; nothing at all does not.
            if (next < 0 && !anything)
            {
                line.Dispose();
                return null;
            }

            return line;
        }
        catch
        {
            line.Dispose();
            throw;
        }
        finally
        {
            read.Clear();
            decoded.Clear();
        }
    }
}
