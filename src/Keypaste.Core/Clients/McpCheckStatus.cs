namespace Keypaste.Core.Clients;

/// <summary>What an answer to <c>ask</c> says of itself in its <c>_meta</c>, for <see cref="McpConnectionCheck"/>; a client shows it to no model.</summary>
public static class McpCheckStatus
{
    /// <summary>The property's name.</summary>
    public const string Key = "keypaste/status";

    /// <summary>The answer carries what was asked for.</summary>
    public const string Allowed = "allowed";

    /// <summary>The answer is a denial and carries no value.</summary>
    public const string Denied = "denied";
}
