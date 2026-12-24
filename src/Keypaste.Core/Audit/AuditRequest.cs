namespace Keypaste.Core.Audit;

/// <summary>The fixed ID every line written about one request carries, so the lines are read together.</summary>
/// <remarks>
/// A request is one message a program sent the vault's owner, with whatever it waited for: <see cref="Ipc.ApproverListener"/> begins one
/// for each message, and every line written while answering it carries its ID. A line written outside one, such as a bridge's own, gets its own.
/// </remarks>
internal static class AuditRequest
{
    private static readonly AsyncLocal<string?> _current = new();

    /// <summary>The ID of the request being answered, or null outside one.</summary>
    internal static string? Current => _current.Value;

    /// <summary>The request being answered, or a new one for a line written outside any.</summary>
    internal static string CurrentOrNew => _current.Value ?? NewId();

    /// <summary>Begins a request, which the caller's asynchronous flow then answers.</summary>
    internal static void Begin() => _current.Value = NewId();

    /// <summary>Whether a text is shaped like one of these IDs.</summary>
    internal static bool IsId(string text) => text.Length == 16 && text.All(char.IsAsciiHexDigitLower);

    private static string NewId() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
}
