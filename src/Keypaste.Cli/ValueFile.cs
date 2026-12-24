using System.CommandLine;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Keypaste.Core;
using Keypaste.Infrastructure;

namespace Keypaste.Cli;

/// <summary>
/// <c>--value-file</c> on the verbs that set a value: the file is the value, whole, as <see cref="SecretInput.AcceptFile"/> takes it.
/// </summary>
/// <remarks>
/// The file is read before the master password is asked for, so a refusal costs nobody one, and is only read, never changed or
/// removed. Its path may be said, never what it holds.
/// </remarks>
internal static partial class ValueFile
{
    /// <summary>The most bytes a file may hold: what the app's 64 KiB request carries with room for its escapes, and the same with the vault opened here.</summary>
    internal const int MaximumBytes = 32 * 1024;

    /// <summary>What a verb that read a value from standard input says when it held more.</summary>
    internal const string ForSeveralLines = "Give a value of several lines with --value-file <file>.";

    /// <summary>What a verb says when it held more than the master password and the verb reads nothing else.</summary>
    internal const string OnlyTheMasterPassword = "Pipe only the master password.";

    /// <summary>At least a file stream's own buffer: a read this long goes past it, so the stream keeps no copy of the value.</summary>
    private const int _pastTheStreamsBuffer = 4096;

    /// <summary>How many links are followed to find where a path leads.</summary>
    private const int _mostLinks = 40;

    internal static Option<string> Option { get; } =
        Syntax.Value("--value-file", "file", $"read the value from this file, whole, up to {MaximumBytes / 1024} KiB, rather than ask for it");

    /// <summary>Reads the file <see cref="Option"/> names, saying why when it can't be the value.</summary>
    /// <param name="context">Where the reason goes, and the folder a relative path starts from.</param>
    /// <param name="verb">The verb, as a person types it after <c>keypaste</c>.</param>
    /// <param name="given">The path as typed.</param>
    /// <param name="exit">The exit code when there is no value.</param>
    /// <returns>The value, which the caller disposes, or null.</returns>
    internal static SecretBuffer? Read(CliContext context, string verb, string given, out int exit)
    {
        var path = Path.GetFullPath(given, context.WorkingDirectory);
        var value = new SecretBuffer();

        try
        {
            (exit, var problem) = ReadInto(path, value);

            if (problem is null)
            {
                var whole = value;
                value = null;
                return whole;
            }

            context.Refuse($"keypaste {verb}: {problem}");
            return null;
        }
        finally
        {
            value?.Dispose();
        }
    }

    private static (int Exit, string? Problem) ReadInto(string path, SecretBuffer value)
    {
        var shown = DisplayTextSanitizer.SanitizeLine(path);

        // Read as the file, it would give the master password's line as part of the value.
        if (IsStandardInput(path))
        {
            return (ExitCode.UsageError, $"'{shown}' is standard input, which is where the master password is read from. Give --value-file the file itself.");
        }

        if (Directory.Exists(path))
        {
            return (ExitCode.NotFound, $"'{shown}' is a folder, not a file");
        }

        if (!File.Exists(path))
        {
            return (ExitCode.NotFound, $"no file at '{shown}'");
        }

        try
        {
            using Stream stream = File.OpenRead(path);

            return Accept(stream, value) switch
            {
                PasteOutcome.Pasted => (ExitCode.Success, null),
                PasteOutcome.Empty => (ExitCode.UsageError, $"'{shown}' holds no value"),
                PasteOutcome.Refused => (ExitCode.UsageError, $"'{shown}' is not UTF-8 text, so it can't be a value. Save it as UTF-8, or attach it with keypaste set --attach."),
                _ => (ExitCode.UsageError, $"'{shown}' is larger than {MaximumBytes / 1024} KiB, the most --value-file takes. Attach it with keypaste set --attach."),
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (ExitCode.NotFound, $"could not read '{shown}': {DisplayTextSanitizer.SanitizeLine(ex.Message)}");
        }
    }

    /// <summary>Reads a stream to its end as a value, through one buffer that is zeroed.</summary>
    /// <param name="stream">The file, or the pipe a shell's <c>&lt;(command)</c> gives.</param>
    /// <param name="value">Where the value goes.</param>
    /// <returns>What <see cref="SecretInput.AcceptFile"/> made of it, or <see cref="PasteOutcome.Unavailable"/> when it holds more than <see cref="MaximumBytes"/>.</returns>
    internal static PasteOutcome Accept(Stream stream, SecretBuffer value)
    {
        // Pinned, so the garbage collector leaves no copy of it behind.
        var held = GC.AllocateArray<byte>(MaximumBytes + 1 + _pastTheStreamsBuffer, pinned: true);

        try
        {
            var length = 0;
            int read;

            while (length <= MaximumBytes && (read = stream.Read(held, length, held.Length - length)) > 0)
            {
                length += read;
            }

            return length > MaximumBytes ? PasteOutcome.Unavailable : SecretInput.AcceptFile(held.AsSpan(0, length), value);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(held);
        }
    }

    /// <summary>Whether a path, or a link it goes through, is this process's standard input.</summary>
    private static bool IsStandardInput(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return false;
        }

        // Step by step, because on Linux the last link leads to the pipe itself, which has no path.
        for (var link = 0; link < _mostLinks; link++)
        {
            if (StandardInputPath().IsMatch(path))
            {
                return true;
            }

            string? target;

            try
            {
                target = new FileInfo(path).LinkTarget;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }

            if (target is null)
            {
                return false;
            }

            path = Path.GetFullPath(target, Path.GetDirectoryName(path) ?? "/");
        }

        return false;
    }

    [GeneratedRegex("^(/dev/stdin|/dev/fd/0|/proc/[^/]+/(task/[^/]+/)?fd/0)$", RegexOptions.CultureInvariant)]
    private static partial Regex StandardInputPath();
}
