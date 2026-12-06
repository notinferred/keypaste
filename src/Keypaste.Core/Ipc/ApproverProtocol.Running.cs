using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace Keypaste.Core.Ipc;

/// <summary>A program a run started with released values, which its starter lists in the app with the release's listing.</summary>
/// <param name="Listing">The listing the release's reply carried.</param>
/// <param name="Pid">The program's process ID.</param>
/// <param name="Started">Its start time as the system reports it.</param>
/// <param name="Program">Its program's file name, never its arguments.</param>
public sealed record RunStartedRequest(string Listing, int Pid, long Started, string Program)
{
    /// <summary>The vault this connection attached to.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The session this connection attached to.</summary>
    public string Session { get; init; } = string.Empty;
}

/// <summary>A listed program that ended, which its starter takes off the app's list.</summary>
/// <param name="Pid">The program's process ID.</param>
/// <param name="Started">Its start time as the system reports it.</param>
public sealed record RunEndedRequest(int Pid, long Started)
{
    /// <summary>The vault this connection attached to.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The session this connection attached to.</summary>
    public string Session { get; init; } = string.Empty;
}

/// <summary>Whether the app lists the program, or took it off its list.</summary>
/// <param name="Listed">Whether the program is listed, for a start; whether it was, for an end.</param>
/// <param name="Reason">keypaste's own words for a refusal, or empty.</param>
public sealed record RunListedReply(bool Listed, string Reason);

// What a run's starter tells the app holding the vault about the program it started, so the app lists it with Stop.
public static partial class ApproverProtocol
{
    internal const string RunStartedKind = "run-started";
    internal const string RunEndedKind = "run-ended";
    internal const string RunListedKind = "run-listed";

    /// <summary>Encodes a program's start.</summary>
    /// <param name="request">The program, and the attachment it is told under.</param>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    public static byte[] Encode(RunStartedRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return JsonSerializer.SerializeToUtf8Bytes(new RunStartedFrame(request), Wire.RunStartedFrame);
    }

    /// <summary>Encodes a program's end.</summary>
    /// <param name="request">The program, and the attachment it is told under.</param>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    public static byte[] Encode(RunEndedRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return JsonSerializer.SerializeToUtf8Bytes(new RunEndedFrame(request), Wire.RunEndedFrame);
    }

    /// <summary>Encodes whether the app lists a program.</summary>
    /// <param name="reply">The answer.</param>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    public static byte[] Encode(RunListedReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);

        return JsonSerializer.SerializeToUtf8Bytes(new RunListedFrame(reply), Wire.RunListedFrame);
    }

    /// <summary>Decodes a program's start.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="request">The decoded request.</param>
    /// <returns><see langword="true"/> when the frame names a listing, a process other than the first two and a program name of bounded length.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out RunStartedRequest? request)
    {
        request = null;

        if (!TryAttached(frame, RunStartedKind, out var vault, out var session, out var root)
            || !TryString(root, "listing", out var listing)
            || listing.Length is 0 or > 64
            || !TryProcess(root, out var pid, out var started)
            || !TryString(root, "program", out var program)
            || program.Length > 4096)
        {
            return false;
        }

        request = new RunStartedRequest(listing, pid, started, program) { Vault = vault, Session = session };
        return true;
    }

    /// <summary>Decodes a program's end.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="request">The decoded request.</param>
    /// <returns><see langword="true"/> when the frame names a process other than the first two.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out RunEndedRequest? request)
    {
        request = null;

        if (!TryAttached(frame, RunEndedKind, out var vault, out var session, out var root) || !TryProcess(root, out var pid, out var started))
        {
            return false;
        }

        request = new RunEndedRequest(pid, started) { Vault = vault, Session = session };
        return true;
    }

    /// <summary>Decodes whether the app lists a program.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="reply">The decoded reply.</param>
    /// <returns><see langword="true"/> when the frame was a well-formed reply.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out RunListedReply? reply)
    {
        reply = null;

        if (!TryParse(frame, out var document))
        {
            return false;
        }

        using (document)
        {
            var root = document.RootElement;

            if (!IsKind(root, RunListedKind) || !TryString(root, "reason", out var reason))
            {
                return false;
            }

            reply = new RunListedReply(TrueOnly(root, "listed"), reason);
            return true;
        }
    }

    private static bool TryProcess(JsonElement root, out int pid, out long started)
    {
        started = 0;

        return TryInteger(root, "pid", out pid)
            && pid > 1
            && root.TryGetProperty("started", out var element)
            && element.ValueKind == JsonValueKind.Number
            && element.TryGetInt64(out started);
    }
}

internal sealed class RunStartedFrame(RunStartedRequest request)
{
    public int V { get; } = ApproverProtocol.Version;
    public string Kind { get; } = ApproverProtocol.RunStartedKind;
    public string Vault => request.Vault;
    public string Session => request.Session;
    public string Listing => request.Listing;
    public int Pid => request.Pid;
    public long Started => request.Started;
    public string Program => request.Program;
}

internal sealed class RunEndedFrame(RunEndedRequest request)
{
    public int V { get; } = ApproverProtocol.Version;
    public string Kind { get; } = ApproverProtocol.RunEndedKind;
    public string Vault => request.Vault;
    public string Session => request.Session;
    public int Pid => request.Pid;
    public long Started => request.Started;
}

internal sealed class RunListedFrame(RunListedReply reply)
{
    public int V { get; } = ApproverProtocol.Version;
    public string Kind { get; } = ApproverProtocol.RunListedKind;
    public bool Listed => reply.Listed;
    public string Reason => reply.Reason;
}
