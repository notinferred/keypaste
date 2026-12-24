using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

using static Keypaste.Core.Ipc.ApproverWire;

namespace Keypaste.Core.Ipc;

// A shell hook's request to load a project's stage, answered with an env reply, and its question whether the shell's grant still stands.
public static partial class ApproverProtocol
{
    /// <summary>Encodes a shell hook's request to load a stage.</summary>
    /// <param name="request">The stage, the shell and the attachment it is made under.</param>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    public static byte[] Encode(ShellLoadRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return JsonSerializer.SerializeToUtf8Bytes(new ShellRequestFrame(ShellLoadKind, request), Wire.ShellRequestFrame);
    }

    /// <summary>Encodes the question whether the shell a request names still holds its grant, which releases nothing.</summary>
    /// <param name="request">The stage, the shell and the attachment it is made under.</param>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    public static byte[] EncodeAlive(ShellLoadRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return JsonSerializer.SerializeToUtf8Bytes(new ShellRequestFrame(ShellAliveKind, request), Wire.ShellRequestFrame);
    }

    /// <summary>Encodes whether a shell's grant still stands.</summary>
    /// <param name="reply">The answer.</param>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    public static byte[] Encode(ShellAliveReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);

        return JsonSerializer.SerializeToUtf8Bytes(new ShellAliveReplyFrame(reply), Wire.ShellAliveReplyFrame);
    }

    /// <summary>Decodes a shell hook's request to load a stage.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="request">The decoded request.</param>
    /// <returns><see langword="true"/> when the frame was a well-formed load request.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out ShellLoadRequest? request) =>
        TryDecodeShell(frame, ShellLoadKind, out request);

    /// <summary>Decodes the question whether a shell's grant still stands.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="request">The decoded request it asks about.</param>
    /// <returns><see langword="true"/> when the frame was a well-formed question.</returns>
    public static bool TryDecodeAlive(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out ShellLoadRequest? request) =>
        TryDecodeShell(frame, ShellAliveKind, out request);

    /// <summary>Decodes whether a shell's grant still stands.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="reply">The decoded reply.</param>
    /// <returns><see langword="true"/> when the frame was a well-formed reply.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out ShellAliveReply? reply)
    {
        reply = null;

        if (!TryParse(frame, out var document))
        {
            return false;
        }

        using (document)
        {
            var root = document.RootElement;

            if (!IsKind(root, ShellAliveKind) || !TryString(root, "reason", out var reason))
            {
                return false;
            }

            reply = new ShellAliveReply(TrueOnly(root, "alive"), reason) { Held = TrueOnly(root, "held"), Changed = TrueOnly(root, "changed") };
            return true;
        }
    }

    /// <remarks>
    /// The project, stage and file lines are bounded here, before anything is resolved or shown; a shell this version does
    /// not know, a process id that names no process and a start time that is not a whole number refuse the frame.
    /// </remarks>
    private static bool TryDecodeShell(ReadOnlySpan<byte> frame, string kind, [NotNullWhen(true)] out ShellLoadRequest? request)
    {
        request = null;

        if (!TryAttached(frame, kind, out var vault, out var session, out var root)
            || !TryString(root, "project", out var project)
            || !TryString(root, "stage", out var stage)
            || !EnvProfileNames.IsValid(stage, out _)
            || !TryString(root, "directory", out var directory)
            || !TryString(root, "shell", out var shell)
            || ShellKinds.Parse(shell) == ShellKind.Unknown
            || !TryInteger(root, "shell_pid", out var pid)
            || pid <= 1
            || !TryOptionalLong(root, "shell_start", out var start)
            || !TryOptionalStrings(root, "file_lines", out var lines)
            || lines?.Count > MaximumEnvListLength
            || lines?.Any(line => line.Length > MaximumFileLineLength) == true
            || !TrySealedFile(root, out var folder, out var sealedFile))
        {
            return false;
        }

        request = new ShellLoadRequest(project, stage, directory, ShellKinds.Parse(shell), pid)
        {
            Vault = vault,
            Session = session,
            ShellStart = start,
            FileLines = lines,
            Folder = folder,
            SealedFile = sealedFile,
        };
        return true;
    }

    private static bool TryOptionalLong(JsonElement root, string name, out long? value)
    {
        value = null;

        if (!root.TryGetProperty(name, out var element))
        {
            return true;
        }

        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt64(out var number))
        {
            return false;
        }

        value = number;
        return true;
    }
}
