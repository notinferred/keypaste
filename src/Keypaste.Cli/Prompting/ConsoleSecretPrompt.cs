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
            return ReadRedirectedSecret();
        }

        _prompts.Write(prompt);
        _prompts.Flush();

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
        using var line = ReadRedirectedSecret();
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
    private SecretBuffer? ReadRedirectedSecret()
    {
        var decoder = Encoding.UTF8.GetDecoder();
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
                line.Append(decoded[..decoder.GetChars(read, decoded, flush: false)]);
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
